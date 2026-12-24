using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Settings;

/// <summary>Which requests of admin users the operation log keeps.</summary>
public enum OperationLogCoverage
{
    /// <summary>Nothing.</summary>
    Off,

    /// <summary>Requests that save or delete something: POST, PUT, PATCH and DELETE.</summary>
    Changes,

    /// <summary>Every page and every change.</summary>
    All,
}

/// <summary>
/// The choices made on the Panel settings page. Null (or an empty title) means "not chosen":
/// the value of the application's configuration applies.
/// </summary>
public sealed class PanelSettingsInput
{
    /// <summary>Name of the panel, at most 60 characters.</summary>
    public string? Title { get; set; }

    public TwoFactorMode? TwoFactor { get; set; }

    public OperationLogCoverage? OperationLog { get; set; }

    /// <summary>Whether pages show their user manual.</summary>
    public bool? ShowManual { get; set; }

    /// <summary>Whether the panel's own pages show theirs.</summary>
    public bool? ShowPanelManuals { get; set; }

    /// <summary>Whether the application's pages show theirs.</summary>
    public bool? ShowProjectManuals { get; set; }

    public ManualLanguage? ManualLanguage { get; set; }

    /// <summary>Pages whose manual does not show, as <see cref="Manuals.ManualPage.Key"/> values.</summary>
    public List<string> HiddenManuals { get; set; } = new();
}

/// <summary>The settings that apply now: the choices of the Panel settings page on top of <see cref="SuperAdminOptions"/>.</summary>
public sealed class PanelSettings
{
    private static readonly FrozenSet<string> Changes =
        new[] { "POST", "PUT", "PATCH", "DELETE" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Name of the panel: browser tab, sign-in page and authenticator app.</summary>
    public required string Title { get; init; }

    /// <summary>True when the title was chosen on the Panel settings page. It then also replaces the package's default logo.</summary>
    public bool HasOwnTitle { get; init; }

    public TwoFactorMode TwoFactor { get; init; }

    /// <summary>Null when the <c>OperationLog</c> section of the configuration decides.</summary>
    public OperationLogCoverage? OperationLog { get; init; }

    public bool ShowManual { get; init; } = true;

    /// <summary>Whether the panel's own pages show their manual, while <see cref="ShowManual"/> is on.</summary>
    public bool ShowPanelManuals { get; init; } = true;

    /// <summary>Whether the application's pages show their manual, while <see cref="ShowManual"/> is on.</summary>
    public bool ShowProjectManuals { get; init; }

    public ManualLanguage ManualLanguage { get; init; }

    public IReadOnlySet<string> HiddenManuals { get; init; } = FrozenSet<string>.Empty;

    /// <summary>The name of the template that applies: the one picked on the Templates page, or <see cref="UiOptions.Template"/>.</summary>
    public string Template { get; init; } = SuperAdminTemplates.BootstrapClassic;

    /// <summary>True when an admin picked the template on the Templates page.</summary>
    public bool HasOwnTemplate { get; init; }

    /// <summary>The switches of the user hierarchy.</summary>
    public HierarchySettings Hierarchy { get; init; } = new(false, true, true, true, 1);

    /// <summary>Two-factor sign-in is required and the user has not set up an authenticator app yet.</summary>
    public bool RequiresTwoFactorSetup(AccessSnapshot user) => TwoFactor == TwoFactorMode.Required && !user.TwoFactorEnabled;

    /// <summary>Whether the panel chose to log requests with this method, or null when the configuration decides.</summary>
    internal bool? LogsMethod(string method) => OperationLog switch
    {
        null => null,
        OperationLogCoverage.Off => false,
        OperationLogCoverage.Changes => Changes.Contains(method),
        _ => !(HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method)),
    };
}
