using System.Collections.Frozen;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Management;

namespace SuperAdmin.Rbac.Settings;

/// <summary>Reads and saves the choices of the Panel settings page (<c>panel.*</c> rows of <c>sa_settings</c>).</summary>
public interface IPanelSettings
{
    /// <summary>The last settings this instance read, for code that cannot wait. Reads the database once if there are none yet.</summary>
    PanelSettings Current { get; }

    /// <summary>The settings that apply now. Cached, and shared by every app instance like the permissions.</summary>
    Task<PanelSettings> GetAsync(CancellationToken ct = default);

    /// <summary>What was chosen on the page, without the defaults of the configuration.</summary>
    Task<PanelSettingsInput> GetStoredAsync(CancellationToken ct = default);

    /// <summary>Saves every choice. A value left null forgets the choice, so the configuration applies again.</summary>
    Task SaveAsync(AccessSnapshot actor, PanelSettingsInput input, CancellationToken ct = default);

    /// <summary>
    /// Picks the template of every admin, as on the Templates page. Null forgets the choice, so <see cref="UiOptions.Template"/> applies again.
    /// A name that isn't a template throws <see cref="SuperAdminValidationException"/>.
    /// </summary>
    Task SaveTemplateAsync(AccessSnapshot actor, string? name, CancellationToken ct = default);

    /// <summary>Saves the switches of the user hierarchy, as on the Users page. Only super administrators may.</summary>
    Task SaveHierarchyAsync(AccessSnapshot actor, HierarchyInput input, CancellationToken ct = default);
}

internal sealed class PanelSettingsService : IPanelSettings
{
    public const int TitleMaxLength = 60;

    internal const string Prefix = "panel.";
    private const string TitleKey = Prefix + "title";
    private const string TwoFactorKey = Prefix + "two_factor";
    private const string OperationLogKey = Prefix + "operation_log";
    private const string ManualKey = Prefix + "manual";
    private const string ManualPanelKey = Prefix + "manual_panel";
    private const string ManualProjectKey = Prefix + "manual_project";
    private const string ManualLanguageKey = Prefix + "manual_language";
    private const string ManualHiddenKey = Prefix + "manual_hidden";
    private const string TemplateKey = Prefix + "template";

    private readonly RbacCache _cache;
    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly SuperAdminEventDispatcher _events;
    private readonly TimeProvider _time;
    private readonly SuperAdminTemplates _templates;

    public PanelSettingsService(
        RbacCache cache,
        IDbContextFactory<SuperAdminDbContext> dbs,
        IOptionsMonitor<SuperAdminOptions> options,
        SuperAdminEventDispatcher events,
        TimeProvider time,
        SuperAdminTemplates templates)
    {
        _cache = cache;
        _dbs = dbs;
        _options = options;
        _events = events;
        _time = time;
        _templates = templates;
    }

    public PanelSettings Current => Apply(_cache.CurrentSettings());

    public async Task<PanelSettings> GetAsync(CancellationToken ct = default) => Apply(await _cache.GetSettingsAsync(ct));

    public async Task<PanelSettingsInput> GetStoredAsync(CancellationToken ct = default) => Parse(await _cache.GetSettingsAsync(ct));

    public async Task SaveAsync(AccessSnapshot actor, PanelSettingsInput input, CancellationToken ct = default)
    {
        var title = Rules.OptionalText(input.Title, "Name", TitleMaxLength);
        if (input.TwoFactor is TwoFactorMode.Optional or TwoFactorMode.Required && !HasAccountPages(_options.CurrentValue))
        {
            throw new SuperAdminValidationException("Two-factor sign-in needs the panel's account pages (UI:Pages with Account), which this application turned off.");
        }

        var values = new Dictionary<string, string?>
        {
            [TitleKey] = title,
            [TwoFactorKey] = Format(input.TwoFactor),
            [OperationLogKey] = Format(input.OperationLog),
            [ManualKey] = ShowOrHide(input.ShowManual),
            [ManualPanelKey] = ShowOrHide(input.ShowPanelManuals),
            [ManualProjectKey] = ShowOrHide(input.ShowProjectManuals),
            [ManualLanguageKey] = Format(input.ManualLanguage),
            [ManualHiddenKey] = string.Join('\n', input.HiddenManuals.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase)),
        };

        await StoreAsync(actor, values, ct);
    }

    public async Task SaveTemplateAsync(AccessSnapshot actor, string? name, CancellationToken ct = default)
    {
        string? value = null;
        if (!string.IsNullOrWhiteSpace(name))
        {
            value = _templates.Find(name)?.Name ?? throw new SuperAdminValidationException($"There is no template \"{name.Trim()}\".");
        }

        await StoreAsync(actor, new Dictionary<string, string?> { [TemplateKey] = value }, ct);
    }

    public async Task SaveHierarchyAsync(AccessSnapshot actor, HierarchyInput input, CancellationToken ct = default)
    {
        if (!actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException("Only super administrators change the hierarchy settings.");
        }

        var values = new Dictionary<string, string?>
        {
            [HierarchySettings.EnabledKey] = HierarchySettings.Write(input.Enabled),
            [HierarchySettings.PermissionsKey] = HierarchySettings.Write(input.InheritPermissions),
            [HierarchySettings.RowsKey] = HierarchySettings.Write(input.InheritRows),
            [HierarchySettings.UsersKey] = HierarchySettings.Write(input.LimitUsers),
        };
        await StoreAsync(actor, values.Where(v => v.Value is not null).ToDictionary(v => v.Key, v => v.Value), ct);
    }

    private async Task StoreAsync(AccessSnapshot actor, Dictionary<string, string?> values, CancellationToken ct)
    {
        await using (var db = await _dbs.CreateDbContextAsync(ct))
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var keys = values.Keys.ToList();
            var rows = await db.Settings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
            foreach (var (key, value) in values)
            {
                rows.TryGetValue(key, out var row);
                if (string.IsNullOrEmpty(value))
                {
                    if (row is not null)
                    {
                        db.Settings.Remove(row);
                    }
                }
                else if (row is null)
                {
                    db.Settings.Add(new SaSetting { Key = key, Value = value, UpdatedAt = now });
                }
                else if (row.Value != value)
                {
                    row.Value = value;
                    row.UpdatedAt = now;
                }
            }

            await db.SaveChangesAsync(ct);
        }

        await _cache.InvalidateAsync(ct);
        await _events.PanelSettingsChangedAsync(new PanelSettingsChangedEvent(EventActor.From(actor), _time.GetUtcNow()), ct);
    }

    private PanelSettings Apply(IReadOnlyDictionary<string, string> rows)
    {
        var stored = Parse(rows);
        var template = rows.GetValueOrDefault(TemplateKey);
        var o = _options.CurrentValue;
        return new PanelSettings
        {
            Title = stored.Title ?? o.Title,
            HasOwnTitle = stored.Title is not null,

            // The code and setup pages are account pages: without them a stored choice would lock users out.
            TwoFactor = HasAccountPages(o) ? stored.TwoFactor ?? o.Auth.TwoFactor : o.Auth.TwoFactor,
            OperationLog = stored.OperationLog,
            ShowManual = stored.ShowManual ?? o.Manual.Show,
            ShowPanelManuals = stored.ShowPanelManuals ?? o.Manual.ShowPanel,
            ShowProjectManuals = stored.ShowProjectManuals ?? o.Manual.ShowProject,
            Hierarchy = HierarchySettings.From(rows, o.Hierarchy),
            ManualLanguage = stored.ManualLanguage ?? o.Manual.Language,
            HiddenManuals = stored.HiddenManuals.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            Template = _templates.Resolve(template).Name,
            HasOwnTemplate = _templates.Find(template) is not null,
        };
    }

    private static bool HasAccountPages(SuperAdminOptions o) => o.UI.EffectivePages.HasFlag(SuperAdminPages.Account);

    private static PanelSettingsInput Parse(IReadOnlyDictionary<string, string> rows) => new()
    {
        Title = rows.GetValueOrDefault(TitleKey),
        TwoFactor = Read<TwoFactorMode>(rows, TwoFactorKey),
        OperationLog = Read<OperationLogCoverage>(rows, OperationLogKey),
        ShowManual = ReadShow(rows, ManualKey),
        ShowPanelManuals = ReadShow(rows, ManualPanelKey),
        ShowProjectManuals = ReadShow(rows, ManualProjectKey),
        ManualLanguage = Read<ManualLanguage>(rows, ManualLanguageKey),
        HiddenManuals = (rows.GetValueOrDefault(ManualHiddenKey) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(),
    };

    private static bool? ReadShow(IReadOnlyDictionary<string, string> rows, string key) =>
        rows.GetValueOrDefault(key) switch { "show" => true, "hide" => false, _ => null };

    private static string? ShowOrHide(bool? value) => value switch { true => "show", false => "hide", null => null };

    // Unknown text (a typo in the table, a value of a newer version) counts as "not chosen".
    private static T? Read<T>(IReadOnlyDictionary<string, string> rows, string key) where T : struct, Enum =>
        rows.TryGetValue(key, out var text) && Enum.GetNames<T>().Contains(text, StringComparer.OrdinalIgnoreCase)
            ? Enum.Parse<T>(text, ignoreCase: true)
            : null;

    private static string? Format<T>(T? value) where T : struct, Enum => value?.ToString().ToLowerInvariant();
}
