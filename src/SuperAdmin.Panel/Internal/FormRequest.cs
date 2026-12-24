using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SuperAdmin.Rbac.History;

namespace SuperAdmin.Panel.Internal;

/// <summary>What the parts of a form share while they show a row or read a request: the values sent, the problems and the files.</summary>
internal sealed class FormRequest
{
    private readonly Dictionary<object, IReadOnlyList<PanelOption>> _options = new();
    private readonly List<(IReadOnlyList<IFormFile> Files, string Folder, Action<IReadOnlyList<string>> Place)> _uploads = new();

    private readonly DbContext? _database;

    public FormRequest(PanelContext context, DbContext? database, IFormCollection? posted, bool isNew, string filesUrl)
    {
        Context = context;
        _database = database;
        Posted = posted;
        IsNew = isNew;
        FilesUrl = filesUrl;
    }

    public PanelContext Context { get; }

    /// <summary>The DbContext of the resource. A form page has none: its forms can't hold what reads the database.</summary>
    public DbContext Database => _database ?? throw new InvalidOperationException("A form page has no DbContext.");

    /// <summary>The values that the admin sent, or null while the page shows the row as it is.</summary>
    public IFormCollection? Posted { get; }

    public bool IsNew { get; }

    /// <summary>The row of the page, so a menu can leave out what doesn't fit it.</summary>
    public object? Row { get; set; }

    public string FilesUrl { get; }

    public string PathBase => Context.Http.Request.PathBase.Value ?? "";

    /// <summary>The problems by the names of the inputs.</summary>
    public Dictionary<string, string> Problems { get; } = new(StringComparer.Ordinal);

    /// <summary>How many problems the page shows so far, so a tab or a fieldset with one can open.</summary>
    public int ProblemsShown { get; set; }

    /// <summary>Numbers the tabs and fieldsets of the page.</summary>
    public int Counter { get; set; }

    /// <summary>The files that this request saved.</summary>
    public List<string> Stored { get; } = new();

    /// <summary>The files that a row no longer refers to once it is saved, with the property that held the path.</summary>
    public List<(object Row, string Property, string Path)> Replaced { get; } = new();

    public string[] Values(string name) => Posted is null ? Array.Empty<string>() : Posted[name].OfType<string>().ToArray();

    public string? Value(string name) => Posted is null ? null : Posted[name].OfType<string>().FirstOrDefault();

    public IReadOnlyList<IFormFile> Files(string name) =>
        Posted?.Files.GetFiles(name).Where(f => f.Length > 0).ToList() ?? (IReadOnlyList<IFormFile>)Array.Empty<IFormFile>();

    public void Problem(string name, string message) => Problems.TryAdd(name, message);

    /// <summary>The choices of a part, loaded once for the request.</summary>
    public async Task<IReadOnlyList<PanelOption>> OptionsAsync(object part, Func<Task<IReadOnlyList<PanelOption>>> load)
    {
        if (!_options.TryGetValue(part, out var options))
        {
            options = await load();
            _options[part] = options;
        }

        return options;
    }

    /// <summary>Saves the files once every value is fine, then gives the row their paths.</summary>
    public void Upload(IReadOnlyList<IFormFile> files, string folder, Action<IReadOnlyList<string>> place) => _uploads.Add((files, folder, place));

    public async Task StoreAsync(IPanelFileStore store)
    {
        foreach (var (files, folder, place) in _uploads)
        {
            var paths = new List<string>(files.Count);
            foreach (var file in files)
            {
                await using var content = file.OpenReadStream();
                var path = await store.SaveAsync(folder, FileRules.NewName(Path.GetExtension(file.FileName).ToLowerInvariant()), content, Context.Cancelled);
                Stored.Add(path);
                paths.Add(path);
            }

            place(paths);
        }
    }

    /// <summary>
    /// Takes away the files that the saved row no longer refers to. While the change history keeps the request, they go to the trash,
    /// where a rollback finds them. A file that can't go there stays, with a warning in the log.
    /// </summary>
    public async Task ForgetReplacedAsync(IPanelFileStore store, ILogger log)
    {
        var history = Context.KeepsHistory ? Context.Services.GetService<IChangeHistory>() : null;
        if (history?.IsRecording != true || Context.Services.GetService<IDeletedFiles>() is not PanelTrash trash)
        {
            await ForgetAsync(store, Replaced.Select(r => r.Path), log);
            return;
        }

        foreach (var (row, property, path) in Replaced.Where(r => FileRules.IsPanelMade(r.Path)).DistinctBy(r => r.Path).ToList())
        {
            string? name;
            try
            {
                name = await trash.PutAsync(path, CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                log.LogWarning(error, "The file {Path} could not go to the trash, so it stays.", path);
                continue;
            }

            if (name is not null)
            {
                // A part of a JSON column is no row of its own.
                var isRow = Database.Model.FindRuntimeEntityType(row.GetType()) is { } type && !type.IsOwned();
                history.FileDeleted(Database, isRow ? row : Row!, property, path, name);
            }

            await ForgetAsync(store, new[] { path }, log);
        }
    }

    /// <summary>Deletes files that the panel made. A file that can't be deleted stays, with a warning in the log.</summary>
    public async Task ForgetAsync(IPanelFileStore store, IEnumerable<string> paths, ILogger log)
    {
        foreach (var path in paths.Where(FileRules.IsPanelMade).Distinct().ToList())
        {
            try
            {
                await store.DeleteAsync(path, CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                log.LogWarning(error, "The file {Path} could not be deleted.", path);
            }
        }
    }
}
