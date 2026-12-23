using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SuperAdmin.Rbac.Authorization;

namespace SuperAdmin.Rbac.Events;

/// <summary>
/// Hooks for sign-in and management events, for example to write your own audit table.
/// Implement only the methods you need (the others do nothing) and register the class:
/// <code>services.AddScoped&lt;ISuperAdminEvents, MyAuditEvents&gt;();</code>
/// Several implementations may be registered; each is called in turn.
/// Handlers run after the change is saved. An exception in a handler is logged and does not undo the change.
/// </summary>
public interface ISuperAdminEvents
{
    Task SignedInAsync(SignedInEvent e, CancellationToken ct) => Task.CompletedTask;

    Task SignInFailedAsync(SignInFailedEvent e, CancellationToken ct) => Task.CompletedTask;

    Task SignedOutAsync(SignedOutEvent e, CancellationToken ct) => Task.CompletedTask;

    Task UserChangedAsync(UserChangedEvent e, CancellationToken ct) => Task.CompletedTask;

    Task RoleChangedAsync(RoleChangedEvent e, CancellationToken ct) => Task.CompletedTask;

    Task PermissionChangedAsync(PermissionChangedEvent e, CancellationToken ct) => Task.CompletedTask;

    Task MenuChangedAsync(MenuChangedEvent e, CancellationToken ct) => Task.CompletedTask;

    /// <summary>The Panel settings page was saved. Read the new values from <c>IPanelSettings</c>.</summary>
    Task PanelSettingsChangedAsync(PanelSettingsChangedEvent e, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Why a sign-in failed. The login page shows the same message for all of them.</summary>
public enum SignInFailureReason
{
    UnknownUser,
    WrongPassword,
    LockedOut,
    Inactive,
    RateLimited,

    /// <summary>The password was right, the two-factor code was not.</summary>
    InvalidTwoFactorCode,
}

public enum ChangeKind
{
    Created,
    Updated,
    Deleted,
}

public enum UserChangeKind
{
    Created,
    Updated,
    Deleted,
    PasswordChanged,
    ProfileUpdated,
    Unlocked,
    ForcedLogout,
    TwoFactorEnabled,
    TwoFactorDisabled,

    /// <summary>An administrator turned two-factor sign-in off for the user (lost phone).</summary>
    TwoFactorReset,

    RecoveryCodesRegenerated,
}

/// <summary>Who made a change. <see cref="UserId"/> is 0 for <see cref="AccessSnapshot.System"/>.</summary>
public sealed record EventActor(int UserId, string UserName)
{
    public static EventActor From(AccessSnapshot actor) => new(actor.UserId, actor.UserName);
}

public sealed record SignedInEvent(int UserId, string UserName, string? Ip, bool Persistent, DateTimeOffset At);

/// <summary><see cref="UserId"/> is null when the user name does not exist.</summary>
public sealed record SignInFailedEvent(string UserName, int? UserId, SignInFailureReason Reason, string? Ip, DateTimeOffset At);

public sealed record SignedOutEvent(int? UserId, string? UserName, string? Ip, DateTimeOffset At);

public sealed record UserChangedEvent(UserChangeKind Kind, int UserId, string UserName, EventActor Actor, DateTimeOffset At);

public sealed record RoleChangedEvent(ChangeKind Kind, int RoleId, string Slug, EventActor Actor, DateTimeOffset At);

public sealed record PermissionChangedEvent(ChangeKind Kind, int PermissionId, string Slug, EventActor Actor, DateTimeOffset At);

public sealed record MenuChangedEvent(ChangeKind Kind, int MenuId, string Title, EventActor Actor, DateTimeOffset At);

public sealed record PanelSettingsChangedEvent(EventActor Actor, DateTimeOffset At);

/// <summary>Calls every registered <see cref="ISuperAdminEvents"/> in its own scope. Infrastructure; register handlers instead of using it.</summary>
public sealed class SuperAdminEventDispatcher
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SuperAdminEventDispatcher> _log;

    public SuperAdminEventDispatcher(IServiceScopeFactory scopes, ILogger<SuperAdminEventDispatcher> log)
    {
        _scopes = scopes;
        _log = log;
    }

    public Task SignedInAsync(SignedInEvent e, CancellationToken ct) => RaiseAsync(nameof(SignedInAsync), h => h.SignedInAsync(e, ct));

    public Task SignInFailedAsync(SignInFailedEvent e, CancellationToken ct) => RaiseAsync(nameof(SignInFailedAsync), h => h.SignInFailedAsync(e, ct));

    public Task SignedOutAsync(SignedOutEvent e, CancellationToken ct) => RaiseAsync(nameof(SignedOutAsync), h => h.SignedOutAsync(e, ct));

    public Task UserChangedAsync(UserChangedEvent e, CancellationToken ct) => RaiseAsync(nameof(UserChangedAsync), h => h.UserChangedAsync(e, ct));

    public Task RoleChangedAsync(RoleChangedEvent e, CancellationToken ct) => RaiseAsync(nameof(RoleChangedAsync), h => h.RoleChangedAsync(e, ct));

    public Task PermissionChangedAsync(PermissionChangedEvent e, CancellationToken ct) =>
        RaiseAsync(nameof(PermissionChangedAsync), h => h.PermissionChangedAsync(e, ct));

    public Task MenuChangedAsync(MenuChangedEvent e, CancellationToken ct) => RaiseAsync(nameof(MenuChangedAsync), h => h.MenuChangedAsync(e, ct));

    public Task PanelSettingsChangedAsync(PanelSettingsChangedEvent e, CancellationToken ct) =>
        RaiseAsync(nameof(PanelSettingsChangedAsync), h => h.PanelSettingsChangedAsync(e, ct));

    private async Task RaiseAsync(string name, Func<ISuperAdminEvents, Task> call)
    {
        await using var scope = _scopes.CreateAsyncScope();
        foreach (var handler in scope.ServiceProvider.GetServices<ISuperAdminEvents>())
        {
            try
            {
                await call(handler);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogError(ex, "SuperAdmin: event handler {Handler}.{Event} failed.", handler.GetType().Name, name);
            }
        }
    }
}
