using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace SuperAdmin.Panel;

/// <summary>
/// Keeps the files of the file and image inputs. The default, <see cref="LocalPanelFileStore"/>, writes them under
/// <c>wwwroot/uploads</c>. Register your own to keep them elsewhere, such as in a bucket:
/// <code>builder.Services.AddSingleton&lt;IPanelFileStore, BucketFileStore&gt;();</code>
/// </summary>
public interface IPanelFileStore
{
    /// <summary>Saves a file and returns the path that the database keeps, such as <c>covers/3f2a….png</c>.</summary>
    /// <param name="folder">The folder of the input, such as <c>covers</c>. Empty for the top folder.</param>
    /// <param name="name">A new name for the file, made by the panel, with its extension.</param>
    /// <param name="content">The content of the file.</param>
    /// <param name="cancelled">Cancelled when the browser closes the request.</param>
    Task<string> SaveAsync(string folder, string name, Stream content, CancellationToken cancelled);

    /// <summary>Deletes a file that <see cref="SaveAsync"/> saved, after the row no longer refers to it.</summary>
    Task DeleteAsync(string path, CancellationToken cancelled);

    /// <summary>
    /// Opens a file that <see cref="SaveAsync"/> saved, or returns null when there is none. The change history needs it to keep the
    /// files that a change removes. A store without it deletes them for good, so a rollback brings back only the values.
    /// </summary>
    Task<Stream?> OpenAsync(string path, CancellationToken cancelled) => Task.FromResult<Stream?>(null);
}

/// <summary>Keeps the files in a folder of the server: <see cref="SuperAdminPanelOptions.FilesFolder"/>, by default <c>wwwroot/uploads</c>.</summary>
public sealed class LocalPanelFileStore : IPanelFileStore
{
    private readonly string _root;

    public LocalPanelFileStore(IOptions<SuperAdminPanelOptions> options, IWebHostEnvironment environment)
    {
        var folder = options.Value.FilesFolder
                     ?? Path.Combine(environment.WebRootPath ?? Path.Combine(environment.ContentRootPath, "wwwroot"), "uploads");
        _root = Path.GetFullPath(folder);
    }

    public async Task<string> SaveAsync(string folder, string name, Stream content, CancellationToken cancelled)
    {
        var path = folder.Length == 0 ? name : folder + "/" + name;
        var file = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(target, cancelled);
        return path;
    }

    public Task DeleteAsync(string path, CancellationToken cancelled)
    {
        var file = Full(path);
        if (File.Exists(file))
        {
            File.Delete(file);
        }

        return Task.CompletedTask;
    }

    public Task<Stream?> OpenAsync(string path, CancellationToken cancelled)
    {
        var file = Full(path);
        return Task.FromResult<Stream?>(File.Exists(file)
            ? new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true)
            : null);
    }

    /// <summary>The file on the disk. A path that leads out of the folder is refused.</summary>
    private string Full(string path)
    {
        var file = Path.GetFullPath(Path.Combine(_root, path));
        return file.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? file
            : throw new ArgumentException($"The path \"{path}\" leads out of the folder of the files.", nameof(path));
    }
}

/// <summary>What the file inputs take.</summary>
internal static partial class FileRules
{
    /// <summary>The pictures that an image input takes, and whose first bytes are checked.</summary>
    public static readonly IReadOnlyList<string> Images = new[] { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".avif" };

    /// <summary>What a file input takes without <c>Accept</c>.</summary>
    public static readonly IReadOnlyList<string> Files = Images.Concat(new[]
    {
        ".pdf", ".txt", ".csv", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf", ".zip", ".mp3", ".mp4", ".webm",
    }).ToArray();

    /// <summary>A browser would run these from the site of the application, so no input takes them.</summary>
    private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".xhtml", ".shtml", ".svg", ".svgz", ".xml", ".xsl", ".js", ".mjs", ".css", ".swf", ".php", ".asp", ".aspx", ".cshtml",
        ".jsp", ".exe", ".dll", ".bat", ".cmd", ".ps1", ".sh", ".config",
    };

    public static string Folder(string folder)
    {
        folder = (folder ?? "").Trim().Trim('/');
        return FolderPattern().IsMatch(folder)
            ? folder
            : throw new ArgumentException($"The folder \"{folder}\" may have letters, digits, - and _, with a / between its parts.", nameof(folder));
    }

    public static IReadOnlyList<string> Extensions(string[] extensions)
    {
        var list = new List<string>();
        foreach (var extension in extensions ?? Array.Empty<string>())
        {
            var dotted = "." + extension.Trim().TrimStart('.').ToLowerInvariant();
            if (!ExtensionPattern().IsMatch(dotted))
            {
                throw new ArgumentException($"\"{extension}\" is not a file extension.", nameof(extensions));
            }

            if (Refused.Contains(dotted))
            {
                throw new ArgumentException($"Files of the type {dotted} can run scripts in the browser, so no input takes them.", nameof(extensions));
            }

            list.Add(dotted);
        }

        return list.Count > 0 ? list.Distinct().ToList() : throw new ArgumentException("Name at least one extension.", nameof(extensions));
    }

    /// <summary>Only files that the panel named, with a new GUID, are deleted: a path that the application wrote may be shared.</summary>
    public static bool IsPanelMade(string? path) => path is not null && PanelMade().IsMatch(path);

    public static string NewName(string extension) => Guid.NewGuid().ToString("N") + extension;

    /// <summary>The extension, lowercase with the dot, or null when the input does not take the file.</summary>
    public static string? Allowed(string fileName, IReadOnlyList<string> extensions)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        return extension.Length > 1 && extensions.Contains(extension) && !Refused.Contains(extension) ? extension : null;
    }

    /// <summary>Whether the first bytes are those of a picture of the type that the extension names.</summary>
    public static bool LooksLike(string extension, ReadOnlySpan<byte> head) => extension switch
    {
        ".jpg" or ".jpeg" => head.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        ".png" => head.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        ".gif" => head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8),
        ".webp" => head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8),
        ".avif" => head.Length >= 12 && head[4..8].SequenceEqual("ftyp"u8) && (head[8..12].SequenceEqual("avif"u8) || head[8..12].SequenceEqual("avis"u8)),
        _ => true,
    };

    [GeneratedRegex("^([A-Za-z0-9_-]+(/[A-Za-z0-9_-]+)*)?$")]
    private static partial Regex FolderPattern();

    [GeneratedRegex(@"^\.[a-z0-9]{1,10}$")]
    private static partial Regex ExtensionPattern();

    [GeneratedRegex(@"^([A-Za-z0-9_-]+/)*[0-9a-f]{32}\.[a-z0-9]{1,10}$")]
    private static partial Regex PanelMade();
}
