using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.History;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// Keeps the files that a row no longer refers to in a folder that the website does not serve, so a rollback of the change history
/// can bring them back.
/// </summary>
internal sealed partial class PanelTrash : IDeletedFiles
{
    private readonly IPanelFileStore _store;
    private readonly string _folder;

    public PanelTrash(IPanelFileStore store, IOptions<SuperAdminPanelOptions> options, IWebHostEnvironment environment)
    {
        _store = store;
        _folder = Path.GetFullPath(options.Value.TrashFolder ?? Path.Combine(environment.ContentRootPath, "App_Data", "super-admin-trash"));
    }

    /// <summary>Moves a file of the store to the trash. Returns its name there, or null when the store can't read its files or has no such file.</summary>
    public async Task<string?> PutAsync(string path, CancellationToken ct)
    {
        await using var content = await _store.OpenAsync(path, ct);
        if (content is null)
        {
            return null;
        }

        Directory.CreateDirectory(_folder);
        var name = FileRules.NewName(Path.GetExtension(path));
        var file = Path.Combine(_folder, name);
        try
        {
            await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await content.CopyToAsync(target, ct);
        }
        catch
        {
            File.Delete(file);
            throw;
        }

        return name;
    }

    public Task<bool> IsInTrashAsync(string trash, CancellationToken ct) => Task.FromResult(FileOf(trash) is { } file && File.Exists(file));

    public async Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        await using var content = await _store.OpenAsync(path, ct);
        return content is not null;
    }

    public async Task RestoreAsync(string path, string trash, CancellationToken ct)
    {
        if (FileOf(trash) is not { } file || !FileRules.IsPanelMade(path))
        {
            throw new IOException($"The file {path} can't come back from the trash.");
        }

        var at = path.LastIndexOf('/');
        await using (var content = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        {
            var saved = await _store.SaveAsync(at < 0 ? "" : path[..at], path[(at + 1)..], content, ct);
            if (saved != path)
            {
                // The row would point to nothing: this store chooses its own names.
                await _store.DeleteAsync(saved, CancellationToken.None);
                throw new IOException($"The file store put {path} at {saved}.");
            }
        }

        File.Delete(file);
    }

    public Task DiscardAsync(string trash, CancellationToken ct)
    {
        if (FileOf(trash) is { } file && File.Exists(file))
        {
            File.Delete(file);
        }

        return Task.CompletedTask;
    }

    /// <summary>The file on the disk, or null for a name that the trash did not give.</summary>
    private string? FileOf(string name) => TrashName().IsMatch(name) ? Path.Combine(_folder, name) : null;

    [GeneratedRegex(@"\A[0-9a-f]{32}\.[a-z0-9]{1,10}\z")]
    private static partial Regex TrashName();
}
