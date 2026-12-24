using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.Manuals;

/// <summary>A page that has a manual.</summary>
/// <param name="Key">The key used to hide it, such as <c>auth/users</c>.</param>
/// <param name="Title">Name of the page.</param>
/// <param name="IsProject">True for a page of the application, false for one of the panel or its packages.</param>
public sealed record ManualPage(string Key, string Title, bool IsProject = false);

/// <summary>A text in one language (<c>en</c> or <c>bn</c>).</summary>
public sealed record ManualText(string Lang, string Text);

public sealed record ManualStepView(string? Target, IReadOnlyList<ManualText> Texts);

/// <param name="Title">Name of the needed page.</param>
/// <param name="Path">App path of the page, or null when the user may not open it.</param>
/// <param name="Texts">Why the page comes first.</param>
public sealed record ManualNeedView(string Title, string? Path, IReadOnlyList<ManualText> Texts);

public sealed record ManualLink(string Lang, string Label, string Url);

/// <summary>The manual of the current page for the current user, in the chosen language.</summary>
public sealed class ManualView
{
    public required string Key { get; init; }
    public required IReadOnlyList<ManualText> Heading { get; init; }
    public required IReadOnlyList<ManualText> Intro { get; init; }
    public required IReadOnlyList<ManualText> NeedsHeading { get; init; }
    public required IReadOnlyList<ManualNeedView> Needs { get; init; }
    public required IReadOnlyList<ManualStepView> Steps { get; init; }
    public required IReadOnlyList<ManualLink> Docs { get; init; }

    /// <summary>Label of the button that numbers the steps on the page.</summary>
    public required string ShowLabel { get; init; }

    /// <summary>App path of the Panel settings, or null when the user may not open them.</summary>
    public string? SettingsPath { get; init; }

    public required string SettingsLabel { get; init; }
}

/// <summary>Finds the manual of a page. The application's manuals win over the panel's own.</summary>
public interface IPageManuals
{
    /// <summary>Every page with a manual, for the Panel settings.</summary>
    IReadOnlyList<ManualPage> Pages { get; }

    /// <summary>The manual to show on <paramref name="path"/> (app-relative), or null: there is none, or the settings hide it.</summary>
    Task<ManualView?> FindAsync(string path, AccessSnapshot? user, CancellationToken ct = default);
}

internal sealed class PageManualService : IPageManuals
{
    private const string Site = "https://super-admin.org/";

    private sealed record Entry(string Key, PageManual Manual, Regex[] Paths, bool HasParameters, bool IsOwn, bool IsProject);

    private readonly string _base;
    private readonly string? _settingsPath;
    private readonly IPanelSettings _settings;
    private readonly IAccessService _access;
    private readonly List<Entry> _entries = new();

    public PageManualService(IOptions<SuperAdminOptions> options, IPanelSettings settings, IAccessService access)
    {
        _settings = settings;
        _access = access;

        var o = options.Value;
        _base = o.BasePath;
        _settingsPath = o.UI.EffectivePages.HasFlag(SuperAdminPages.Management) ? new SuperAdminPaths(o).PanelSettings : null;

        foreach (var (key, manual) in o.Manuals)
        {
            Add(key, manual, own: true);
        }

        foreach (var (key, group, manual) in BuiltInManuals.All())
        {
            if (o.UI.EffectivePages.HasFlag(group))
            {
                Add(key, manual, own: false);
            }
        }

        // "posts/new" before "posts/{id}", and the application's manuals before the panel's own.
        _entries = _entries.OrderByDescending(e => e.IsOwn).ThenBy(e => e.HasParameters).ToList();
        Pages = _entries.Select(e => new ManualPage(e.Key, TitleOf(e), e.IsProject)).ToList();
    }

    public IReadOnlyList<ManualPage> Pages { get; }

    public async Task<ManualView?> FindAsync(string path, AccessSnapshot? user, CancellationToken ct = default)
    {
        var normalized = PathNormalizer.Normalize(path);
        var entry = _entries.FirstOrDefault(e => e.Paths.Any(p => p.IsMatch(normalized)));
        if (entry is null)
        {
            return null;
        }

        var settings = await _settings.GetAsync(ct);
        if (!settings.ShowManual || !(entry.IsProject ? settings.ShowProjectManuals : settings.ShowPanelManuals) || settings.HiddenManuals.Contains(entry.Key))
        {
            return null;
        }

        var language = settings.ManualLanguage;
        var manual = entry.Manual;
        var needs = new List<ManualNeedView>(manual.Needs.Count);
        foreach (var need in manual.Needs)
        {
            var key = Key(need.Page);
            var needed = _entries.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            needs.Add(new ManualNeedView(
                needed is null ? need.Page : TitleOf(needed),
                await OpenableAsync(user, PathOf(key), ct),
                Texts(language, need.English, need.Bangla)));
        }

        var bangla = language == ManualLanguage.Bangla;
        return new ManualView
        {
            Key = entry.Key,
            Heading = Texts(language, "How to use this page", "এই পেজটি কীভাবে ব্যবহার করবেন"),
            Intro = Texts(language, manual.English, manual.Bangla),
            NeedsHeading = Texts(language, "Before you start", "শুরু করার আগে"),
            Needs = needs,
            Steps = manual.Steps.Select(s => new ManualStepView(string.IsNullOrWhiteSpace(s.Target) ? null : s.Target, Texts(language, s.English, s.Bangla))).ToList(),
            Docs = Links(language, manual),
            ShowLabel = bangla ? "পেজে ধাপগুলো দেখান" : "Show the steps on the page",
            SettingsPath = _settingsPath is null ? null : await OpenableAsync(user, _settingsPath, ct),
            SettingsLabel = bangla ? "ম্যানুয়াল সেটিংস" : "Manual settings",
        };
    }

    private static string TitleOf(Entry entry) => string.IsNullOrWhiteSpace(entry.Manual.Title) ? entry.Key : entry.Manual.Title;

    private void Add(string page, PageManual manual, bool own)
    {
        var key = Key(page);
        if (_entries.Any(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            return; // the application replaced the manual of this page
        }

        // Only the packages of Super Admin set Docs, so the rest of what the application added is about its own pages.
        var project = own && manual.Docs is null && !BuiltInManuals.All().Any(b => Key(b.Key).Equals(key, StringComparison.OrdinalIgnoreCase));
        var paths = manual.MorePaths.Select(Key).Prepend(key).Select(PathOf);
        _entries.Add(new Entry(key, manual, paths.Select(RoutePatternCompiler.Compile).ToArray(), HasParameters(key), own, project));
    }

    /// <summary>
    /// "auth/users" is a page of the panel, "/reports" a page anywhere in the app, and "dashboard" the panel's first page.
    /// An app path inside the panel ("/admin/auth/users") is the same page as its short form.
    /// </summary>
    private string Key(string page)
    {
        page = page.Trim();
        if (page.StartsWith('/'))
        {
            var path = PathNormalizer.Normalize(page);
            if (_base.Length > 0
                && !path.Equals(_base, StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith(_base + "/", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }

            page = path[_base.Length..];
        }

        page = page.Trim('/');
        return page.Length == 0 ? "dashboard" : page;
    }

    private string PathOf(string key)
    {
        if (key.StartsWith('/'))
        {
            return key;
        }

        return key.Equals("dashboard", StringComparison.OrdinalIgnoreCase) ? (_base.Length == 0 ? "/" : _base) : _base + "/" + key;
    }

    private static bool HasParameters(string path) => path.Contains('{') || path.Contains('*');

    private async Task<string?> OpenableAsync(AccessSnapshot? user, string path, CancellationToken ct) =>
        user is not null && !HasParameters(path) && await _access.CanAccessUrlAsync(user, "GET", path, ct) ? path : null;

    /// <summary>The text in the chosen language; in the other one when it was left empty.</summary>
    private static IReadOnlyList<ManualText> Texts(ManualLanguage language, string? english, string? bangla)
    {
        var en = string.IsNullOrWhiteSpace(english) ? null : new ManualText("en", english);
        var bn = string.IsNullOrWhiteSpace(bangla) ? null : new ManualText("bn", bangla);
        var texts = language switch
        {
            ManualLanguage.Bangla => new[] { bn ?? en },
            ManualLanguage.Both => new[] { en, bn },
            _ => new[] { en ?? bn },
        };
        return texts.OfType<ManualText>().ToArray();
    }

    private static IReadOnlyList<ManualLink> Links(ManualLanguage language, PageManual manual)
    {
        if (!string.IsNullOrWhiteSpace(manual.DocsUrl))
        {
            return new[]
            {
                language == ManualLanguage.Bangla
                    ? new ManualLink("bn", "পূর্ণ ম্যানুয়াল", manual.DocsUrl)
                    : new ManualLink("en", "Full manual", manual.DocsUrl),
            };
        }

        if (manual.Docs is null)
        {
            return Array.Empty<ManualLink>();
        }

        var english = new ManualLink("en", "Full manual with pictures", Site + "dotnet/manual/" + manual.Docs);
        var bangla = new ManualLink("bn", "ছবিসহ পূর্ণ ম্যানুয়াল", Site + "bn/dotnet/manual/" + manual.Docs);
        return language switch
        {
            ManualLanguage.Bangla => new[] { bangla },
            ManualLanguage.Both => new[] { english, bangla },
            _ => new[] { english },
        };
    }
}
