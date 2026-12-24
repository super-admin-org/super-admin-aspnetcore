using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;

namespace SuperAdmin.Rbac.History;

/// <summary>
/// Keeps what admins change, with the values before and after. The panel's own tables and the resources of SuperAdmin.Panel are kept
/// without any code. For your own pages, call <see cref="Track"/> with the DbContext before it saves.
/// </summary>
public interface IChangeHistory
{
    /// <summary>Whether changes are kept now: the history is on, and an admin's request or <see cref="Begin"/> is running.</summary>
    bool IsRecording { get; }

    /// <summary>
    /// Keeps what this DbContext saves from now on, while <see cref="IsRecording"/>. Calling it again does no harm.
    /// <c>ExecuteUpdate</c>, <c>ExecuteDelete</c>, SQL, and owned and complex types pass by it.
    /// </summary>
    void Track(DbContext database);

    /// <summary>
    /// Keeps the changes of code that runs outside of an admin's request, such as a job or an event of a Blazor component.
    /// They are written as one entry of the history when the result is disposed:
    /// <code>await using (history.Begin(admin)) { history.Track(db); await db.SaveChangesAsync(); }</code>
    /// </summary>
    IAsyncDisposable Begin(AccessSnapshot actor, string? path = null);

    /// <summary>
    /// Names a DbContext whose changes can be rolled back. SuperAdmin.Panel does this for its resources. Call it at startup for a
    /// DbContext that only your own code tracks.
    /// </summary>
    void AddContext(Type database);

    /// <summary>Names a table for the history: the title of its rows, and the page of a row, where <c>{id}</c> stands for its key.</summary>
    void Describe(Type database, string table, string title, string? url = null);

    /// <summary>
    /// Call it after <c>Remove</c> and before saving: loads the rows that the database would delete with the removed ones, so that the
    /// history has them too. More than 1000 of them are left to the database and not kept.
    /// </summary>
    Task IncludeDependentsAsync(DbContext database, CancellationToken ct = default);

    /// <summary>Keeps that a file of a row went to the trash (see <see cref="IDeletedFiles"/>).</summary>
    /// <param name="database">The DbContext of the row.</param>
    /// <param name="row">The row, after it was saved.</param>
    /// <param name="property">The property that held the file's path.</param>
    /// <param name="path">The path that the property held.</param>
    /// <param name="trash">The name of the file in the trash.</param>
    void FileDeleted(DbContext database, object row, string property, string path, string trash);
}

/// <summary>Brings deleted files back when a change is rolled back. SuperAdmin.Panel registers one for its file inputs.</summary>
public interface IDeletedFiles
{
    /// <summary>Whether the trash has the file.</summary>
    Task<bool> IsInTrashAsync(string trash, CancellationToken ct);

    /// <summary>Whether a file is at the path now.</summary>
    Task<bool> ExistsAsync(string path, CancellationToken ct);

    /// <summary>Puts the file back at its path.</summary>
    Task RestoreAsync(string path, string trash, CancellationToken ct);

    /// <summary>Deletes the file from the trash, after its history was deleted.</summary>
    Task DiscardAsync(string trash, CancellationToken ct);
}

/// <summary>What the history is recording for one request.</summary>
internal sealed class HistoryScope(ChangeHistory owner, AccessSnapshot actor, string? ip, string? path, HistoryScope? outer) : IAsyncDisposable
{
    private List<SaChange>? _changes = new();

    public HistoryScope? Outer => outer;

    public void Add(IEnumerable<SaChange> changes)
    {
        lock (this)
        {
            // Work that goes on after the request ended has no entry to go to.
            _changes?.AddRange(changes);
        }
    }

    public ValueTask DisposeAsync()
    {
        List<SaChange>? changes;
        lock (this)
        {
            changes = _changes;
            _changes = null;
        }

        if (changes is null)
        {
            return ValueTask.CompletedTask;
        }

        owner.End(this);
        return changes.Count == 0 ? ValueTask.CompletedTask : new ValueTask(owner.WriteAsync(changes, actor, ip, path));
    }
}

internal sealed partial class ChangeHistory : IChangeHistory
{
    public const string Created = "created";
    public const string Updated = "updated";
    public const string Deleted = "deleted";
    public const string Relation = "relation";
    public const string File = "file";

    /// <summary>Stamps change by themselves, and a row that comes back gets new ones.</summary>
    private static readonly HashSet<string> Stamps = new() { nameof(SaUser.ConcurrencyStamp), nameof(SaUser.SecurityStamp) };

    /// <summary>What changes without an admin changing it.</summary>
    private static readonly HashSet<string> Incidental = new()
    {
        nameof(SaUser.UpdatedAt), nameof(SaUser.LastLoginAt), nameof(SaUser.LastLoginIp), nameof(SaUser.AccessFailedCount), nameof(SaUser.LockoutEnd),
        nameof(SaUser.TwoFactorLastStep),
    };

    private static readonly Dictionary<Type, string> OwnTitles = new()
    {
        [typeof(SaUser)] = "Users", [typeof(SaRole)] = "Roles", [typeof(SaPermission)] = "Permissions",
        [typeof(SaPermissionRoute)] = "Permission URLs", [typeof(SaMenu)] = "Menu", [typeof(SaSetting)] = "Panel settings",
    };

    private readonly AsyncLocal<HistoryScope?> _scope = new();
    private readonly ConditionalWeakTable<DbContext, Tracker> _trackers = new();
    private readonly ConcurrentDictionary<Type, bool> _contexts = new();
    private readonly ConcurrentDictionary<string, HistorySubject> _subjects = new();
    private readonly IServiceScopeFactory _scopes;
    private readonly IOptionsMonitor<SuperAdminOptions> _options;
    private readonly SuperAdminRequestClassifier _classifier;
    private readonly TimeProvider _time;
    private readonly ILogger<ChangeHistory> _log;

    public ChangeHistory(
        IServiceScopeFactory scopes, IOptionsMonitor<SuperAdminOptions> options, SuperAdminRequestClassifier classifier, TimeProvider time, ILogger<ChangeHistory> log)
    {
        _scopes = scopes;
        _options = options;
        _classifier = classifier;
        _time = time;
        _log = log;
        _contexts[typeof(SuperAdminDbContext)] = true;
    }

    public bool IsRecording => _scope.Value is not null && _options.CurrentValue.History.Enabled;

    /// <summary>The DbContexts whose rows can be rolled back.</summary>
    public IEnumerable<Type> Contexts => _contexts.Keys.OrderBy(t => t != typeof(SuperAdminDbContext));

    public IReadOnlyDictionary<string, HistorySubject> Subjects => _subjects;

    public IAsyncDisposable Begin(AccessSnapshot actor, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Begin(actor, null, path);
    }

    public HistoryScope Begin(AccessSnapshot actor, string? ip, string? path)
    {
        var scope = new HistoryScope(this, actor, ip, path, _scope.Value);
        _scope.Value = scope;
        return scope;
    }

    public void End(HistoryScope scope)
    {
        if (_scope.Value == scope)
        {
            _scope.Value = scope.Outer;
        }
    }

    public void AddContext(Type database)
    {
        if (!typeof(DbContext).IsAssignableFrom(database))
        {
            throw new ArgumentException($"{database.Name} is not a DbContext.", nameof(database));
        }

        _contexts[database] = true;
    }

    public void Describe(Type database, string table, string title, string? url = null)
    {
        AddContext(database);
        _subjects.TryAdd(table, new HistorySubject(database, title, url));
    }

    public void Track(DbContext database)
    {
        ArgumentNullException.ThrowIfNull(database);

        // The panel's own DbContext has an interceptor.
        if (database is SuperAdminDbContext)
        {
            return;
        }

        var tracker = TrackerOf(database);

        // A pooled DbContext loses its events when it goes back to the pool, so "tracked before" means nothing.
        database.SavingChanges -= tracker.Saving;
        database.SavedChanges -= tracker.Saved;
        database.SaveChangesFailed -= tracker.Failed;
        database.SavingChanges += tracker.Saving;
        database.SavedChanges += tracker.Saved;
        database.SaveChangesFailed += tracker.Failed;
    }

    /// <summary>Sends what the DbContext saves to a list instead of the request's changes. Null ends it.</summary>
    /// <param name="database">The DbContext.</param>
    /// <param name="changes">The list.</param>
    /// <param name="subjects">Rows whose links change: the links are theirs, and not those of the row at the other end.</param>
    public void Redirect(DbContext database, List<SaChange>? changes, IEnumerable<(string Table, string Id)>? subjects = null)
    {
        var tracker = TrackerOf(database);
        tracker.Changes = changes;
        tracker.Subjects = subjects?.ToHashSet() ?? new HashSet<(string, string)>();
        Track(database);
    }

    public async Task IncludeDependentsAsync(DbContext database, CancellationToken ct = default)
    {
        if ((IsRecording || TrackerOf(database).Changes is not null) && !await HistoryModel.IncludeDependentsAsync(database, ct))
        {
            _log.LogWarning(
                "SuperAdmin: more than {Most} rows of {Context} are deleted with their parent. The change history does not have them.",
                HistoryModel.MostDependents, database.GetType().Name);
        }
    }

    public void FileDeleted(DbContext database, object row, string property, string path, string trash)
    {
        var entry = database.Entry(row);
        if (IsRecording && Subject(entry) is var (table, id))
        {
            _scope.Value!.Add(new[]
            {
                new SaChange { Action = File, SubjectType = table, SubjectId = id, Relation = property, OldValues = Json(new JsonObject { ["path"] = path, ["trash"] = trash }) },
            });
        }
    }

    /// <summary>The title of a table's rows, such as <c>Users</c>.</summary>
    public string TitleOf(string table, IEntityType? type = null) =>
        _subjects.TryGetValue(table, out var subject) ? subject.Title
        : type is not null && OwnTitles.TryGetValue(type.ClrType, out var own) ? own
        : Sentence(table[(table.LastIndexOf('.') + 1)..]);

    public bool IsMasked(IProperty property, object? value) =>
        value is not (null or bool)
        && (_classifier.ShouldRedact(property.Name)
            || property.PropertyInfo is { } member
            && (member.IsDefined(typeof(System.Text.Json.Serialization.JsonIgnoreAttribute), true) || IsPassword(member)));

    /// <summary>Whether the history has the property at all.</summary>
    public static bool Keeps(IProperty property, bool isUpdate)
    {
        if (property.ValueGenerated is ValueGenerated.OnAddOrUpdate or ValueGenerated.OnUpdate or ValueGenerated.OnUpdateSometimes || property.GetComputedColumnSql() is not null)
        {
            return false;
        }

        if (!IsOwn(property.DeclaringType.ClrType))
        {
            return !isUpdate || property.Name != "UpdatedAt";
        }

        return !Stamps.Contains(property.Name) && !(isUpdate && Incidental.Contains(property.Name));
    }

    public static bool IsOwn(Type type) => type.Assembly == typeof(SaUser).Assembly;

    public async Task WriteAsync(List<SaChange> changes, AccessSnapshot actor, string? ip, string? path)
    {
        try
        {
            var batch = Guid.NewGuid().ToString();
            var now = _time.GetUtcNow().UtcDateTime;
            await using var scope = _scopes.CreateAsyncScope();
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>().CreateDbContextAsync();
            foreach (var change in changes)
            {
                if (change.SubjectId.Length > 190 || change.SubjectType.Length > 190 || change.Relation?.Length > 190)
                {
                    _log.LogWarning("SuperAdmin: the key of a row of {Table} is too long for the change history.", change.SubjectType);
                    continue;
                }

                change.Batch = batch;
                change.UserId = actor.UserId;
                change.UserName = Cut(actor.UserName, 190);
                change.Ip = Cut(ip, 45);
                change.Path = Cut(path, 500);
                change.CreatedAt = now;
                db.Changes.Add(change);
            }

            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // The change itself is saved, so the admin's request goes on.
            _log.LogError(ex, "SuperAdmin: {Count} entries of the change history could not be written.", changes.Count);
        }

        static string? Cut(string? text, int most) => text?.Length > most ? text[..most] : text;
    }

    public void Saving(DbContext database)
    {
        var tracker = TrackerOf(database);
        tracker.Pending = null;
        if (tracker.Changes is null && !IsRecording)
        {
            return;
        }

        try
        {
            tracker.Pending = Capture(database);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "SuperAdmin: the changes of {Context} could not be read for the change history.", database.GetType().Name);
        }
    }

    public void Saved(DbContext database)
    {
        var tracker = TrackerOf(database);
        if (tracker.Pending is not { } pending)
        {
            return;
        }

        tracker.Pending = null;
        try
        {
            var changes = Changes(pending, tracker.Subjects);
            if (changes.Count == 0)
            {
                return;
            }

            _contexts.TryAdd(database.GetType(), true);
            if (tracker.Changes is { } list)
            {
                list.AddRange(changes);
            }
            else
            {
                _scope.Value?.Add(changes);
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "SuperAdmin: the changes of {Context} could not be added to the change history.", database.GetType().Name);
        }
    }

    public void Failed(DbContext database) => TrackerOf(database).Pending = null;

    /// <summary>Reads the changes before they are saved: afterwards the old values are gone.</summary>
    private List<Pending> Capture(DbContext database)
    {
        var pending = new List<Pending>();

        // Entries() looks for changes first.
        foreach (var entry in database.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted) || Skips(entry))
            {
                continue;
            }

            var sides = HistoryModel.Sides(entry.Metadata);
            var item = new Pending(entry, entry.State, sides);
            if (sides is null)
            {
                if (item.State == EntityState.Deleted)
                {
                    item.Old = Values(entry, original: true, onlyChanged: false);
                }
                else if (item.State == EntityState.Modified)
                {
                    item.Old = Values(entry, original: true, onlyChanged: true);
                    item.New = Values(entry, original: false, onlyChanged: true);
                }
            }

            pending.Add(item);
        }

        return pending;
    }

    /// <summary>The entries of one save: rows created (parents first), changed, links, rows deleted (children first).</summary>
    private List<SaChange> Changes(List<Pending> pending, HashSet<(string, string)> subjects)
    {
        var changes = new List<SaChange>();
        foreach (var item in Ordered(pending.Where(p => p.State == EntityState.Added && p.Sides is null).ToList()))
        {
            Add(item, Created, null, Values(item.Entry, original: false, onlyChanged: false));
        }

        foreach (var item in pending.Where(p => p.State == EntityState.Modified && p.New is { Count: > 0 }))
        {
            Add(item, Updated, item.Old, item.New);
        }

        changes.AddRange(Links(pending, subjects));
        foreach (var item in Enumerable.Reverse(Ordered(pending.Where(p => p.State == EntityState.Deleted && p.Sides is null).ToList())))
        {
            Add(item, Deleted, item.Old, null);
        }

        return changes;

        void Add(Pending item, string action, JsonObject? old, JsonObject? now)
        {
            if (Subject(item.Entry) is var (table, id))
            {
                changes.Add(new SaChange { Action = action, SubjectType = table, SubjectId = id, OldValues = Json(old), NewValues = Json(now) });
            }
        }
    }

    /// <summary>Links between two rows show as one change of the row that the admin edited, not as rows of their own.</summary>
    private static IEnumerable<SaChange> Links(List<Pending> pending, HashSet<(string, string)> subjects)
    {
        var rows = pending.Where(p => p.Sides is null).Select(p => (Key: Subject(p.Entry), p.State)).Where(p => p.Key is not null).ToList();
        var deleted = rows.Where(r => r.State == EntityState.Deleted).Select(r => r.Key!.Value).ToHashSet();
        var touched = rows.Select(r => r.Key!.Value).ToHashSet();
        foreach (var links in pending.Where(p => p.Sides is not null).GroupBy(p => p.Entry.Metadata))
        {
            var (first, second) = HistoryModel.Sides(links.Key)!.Value;
            var all = links.Select(l => (First: KeyOf(l.Entry, first), Second: KeyOf(l.Entry, second), IsNew: l.State == EntityState.Added)).ToList();
            var isFirst = IsFirst();
            var (subject, table) = isFirst ? (first, HistoryModel.TableOf(first.PrincipalEntityType)!) : (second, HistoryModel.TableOf(second.PrincipalEntityType)!);
            foreach (var group in all.GroupBy(l => isFirst ? l.First : l.Second))
            {
                yield return new SaChange
                {
                    Action = Relation,
                    SubjectType = table,
                    SubjectId = group.Key,
                    Relation = HistoryModel.RelationName(links.Key, subject),
                    OldValues = List(group.Where(l => !l.IsNew)),
                    NewValues = List(group.Where(l => l.IsNew)),
                };
            }

            string? List(IEnumerable<(string First, string Second, bool IsNew)> some)
            {
                var keys = some.Select(l => (JsonNode?)JsonValue.Create(isFirst ? l.Second : l.First)).ToArray();
                return keys.Length == 0 ? null : new JsonArray(keys).ToJsonString(Secrets.Json);
            }

            bool IsFirst()
            {
                var (one, two) = (HistoryModel.TableOf(first.PrincipalEntityType)!, HistoryModel.TableOf(second.PrincipalEntityType)!);
                var (ones, twos) = (all.Select(l => l.First).Distinct().ToList(), all.Select(l => l.Second).Distinct().ToList());
                foreach (var known in new[] { subjects, deleted, touched })
                {
                    var (hasOne, hasTwo) = (ones.All(k => known.Contains((one, k))), twos.All(k => known.Contains((two, k))));
                    if (hasOne != hasTwo && (known != touched || ones.Count == twos.Count))
                    {
                        return hasOne;
                    }
                }

                return ones.Count <= twos.Count;
            }
        }
    }

    private static string KeyOf(EntityEntry entry, IForeignKey key)
    {
        // The foreign key's properties, in the order of the key that they point to.
        var byPrincipal = key.PrincipalKey.Properties.Zip(key.Properties).ToDictionary(p => p.First, p => p.Second);
        return HistoryValues.Key(key.PrincipalKey.Properties, p => entry.Property(byPrincipal[p]).CurrentValue);
    }

    /// <summary>The rows with each one after the rows that it refers to.</summary>
    private static List<Pending> Ordered(List<Pending> items)
    {
        var byKey = new Dictionary<(string, string), Pending>();
        foreach (var item in items)
        {
            if (Subject(item.Entry) is { } key)
            {
                byKey.TryAdd(key, item);
            }
        }

        var ordered = new List<Pending>(items.Count);
        var seen = new HashSet<Pending>();
        foreach (var item in items)
        {
            // By hand and not recursive: a long chain of rows would overflow the stack.
            var stack = new Stack<(Pending Item, bool IsDone)>();
            stack.Push((item, false));
            while (stack.TryPop(out var next))
            {
                if (next.IsDone)
                {
                    ordered.Add(next.Item);
                    continue;
                }

                if (!seen.Add(next.Item))
                {
                    continue;
                }

                stack.Push((next.Item, true));
                foreach (var key in next.Item.Entry.Metadata.GetForeignKeys().Where(k => k.PrincipalKey.IsPrimaryKey()))
                {
                    var values = key.Properties.Select(p => next.Item.Value(p)).ToList();
                    if (!values.Contains(null) && HistoryModel.TableOf(key.PrincipalEntityType) is { } table
                        && byKey.TryGetValue((table, HistoryValues.Key(key.PrincipalKey.Properties, p => values[Index(key.PrincipalKey.Properties, p)])), out var parent))
                    {
                        stack.Push((parent, false));
                    }
                }
            }
        }

        return ordered;

        static int Index(IReadOnlyList<IProperty> properties, IProperty property) => properties.TakeWhile(p => p != property).Count();
    }

    private bool Skips(EntityEntry entry)
    {
        var type = entry.Metadata;
        if (type.IsOwned() || type.FindPrimaryKey() is null || HistoryModel.TableOf(type) is not { } table || entry.Entity is SaChange or SaOperationLog)
        {
            return true;
        }

        if (entry.Entity is SaSetting setting)
        {
            // The others are the panel's own notes, such as the version of the permissions.
            return !setting.Key.StartsWith(Settings.PanelSettingsService.Prefix, StringComparison.Ordinal);
        }

        return _options.CurrentValue.History.Except.Any(name =>
            name.Equals(type.ClrType.Name, StringComparison.OrdinalIgnoreCase) || name.Equals(table, StringComparison.OrdinalIgnoreCase)
            || name.Equals(type.GetTableName(), StringComparison.OrdinalIgnoreCase));
    }

    private JsonObject Values(EntityEntry entry, bool original, bool onlyChanged)
    {
        var values = new JsonObject();
        foreach (var property in entry.Properties)
        {
            var metadata = property.Metadata;
            if (!Keeps(metadata, onlyChanged)
                || (onlyChanged && (!property.IsModified || metadata.GetValueComparer().Equals(property.OriginalValue, property.CurrentValue))))
            {
                continue;
            }

            values[metadata.Name] = Write(metadata, original ? property.OriginalValue : property.CurrentValue);
        }

        return values;
    }

    /// <summary>The value without its secrets.</summary>
    public JsonNode? Write(IProperty property, object? value)
    {
        if (IsMasked(property, value))
        {
            return JsonValue.Create(Secrets.Mask);
        }

        // Text may be JSON with a secret in it.
        return Secrets.Clean(HistoryValues.Write(property, value), null, _classifier.ShouldRedact);
    }

    /// <summary>The table and the key of a row.</summary>
    public static (string Table, string Id)? Subject(EntityEntry entry) =>
        HistoryModel.TableOf(entry.Metadata) is { } table && entry.Metadata.FindPrimaryKey() is { } key
            ? (table, HistoryValues.Key(key.Properties, p => entry.Property(p).CurrentValue))
            : null;

    private static string? Json(JsonObject? values) => values?.ToJsonString(Secrets.Json);

    private static bool IsPassword(System.Reflection.PropertyInfo member) =>
        member.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.DataTypeAttribute), true)
            .Any(a => ((System.ComponentModel.DataAnnotations.DataTypeAttribute)a).DataType == System.ComponentModel.DataAnnotations.DataType.Password);

    private static string Sentence(string name)
    {
        var words = Words().Replace(name, " ").Trim().ToLowerInvariant();
        return words.Length == 0 ? name : char.ToUpperInvariant(words[0]) + words[1..];
    }

    private Tracker TrackerOf(DbContext database) => _trackers.GetValue(database, _ => new Tracker(this));

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|[_-]+")]
    private static partial Regex Words();

    /// <param name="Context">The DbContext that has the table.</param>
    /// <param name="Title">The title of its rows.</param>
    /// <param name="Url">The page of a row, with <c>{id}</c> for its key.</param>
    internal sealed record HistorySubject(Type Context, string Title, string? Url);

    private sealed class Tracker
    {
        public Tracker(ChangeHistory history)
        {
            Saving = (db, _) => history.Saving((DbContext)db!);
            Saved = (db, _) => history.Saved((DbContext)db!);
            Failed = (db, _) => history.Failed((DbContext)db!);
        }

        public EventHandler<SavingChangesEventArgs> Saving { get; }

        public EventHandler<SavedChangesEventArgs> Saved { get; }

        public EventHandler<SaveChangesFailedEventArgs> Failed { get; }

        public List<Pending>? Pending { get; set; }

        /// <summary>Where the changes go. Null means the request.</summary>
        public List<SaChange>? Changes { get; set; }

        public HashSet<(string Table, string Id)> Subjects { get; set; } = new();
    }

    private sealed class Pending(EntityEntry entry, EntityState state, (IForeignKey First, IForeignKey Second)? sides)
    {
        public EntityEntry Entry => entry;

        public EntityState State => state;

        public (IForeignKey First, IForeignKey Second)? Sides => sides;

        public JsonObject? Old { get; set; }

        public JsonObject? New { get; set; }

        /// <summary>The value that tells where the row belonged: EF clears the current one when the parent is deleted too.</summary>
        public object? Value(IProperty property) =>
            state == EntityState.Deleted ? Entry.Property(property).OriginalValue ?? Entry.Property(property).CurrentValue : Entry.Property(property).CurrentValue;
    }
}

/// <summary>Watches the DbContext of the panel's own tables.</summary>
internal sealed class ChangeInterceptor(ChangeHistory history) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData e, InterceptionResult<int> result)
    {
        history.Saving(e.Context!);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData e, InterceptionResult<int> result, CancellationToken ct = default)
    {
        history.Saving(e.Context!);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData e, int result)
    {
        history.Saved(e.Context!);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData e, int result, CancellationToken ct = default)
    {
        history.Saved(e.Context!);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData e) => history.Failed(e.Context!);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData e, CancellationToken ct = default)
    {
        history.Failed(e.Context!);
        return Task.CompletedTask;
    }
}

/// <summary>Keeps the changes of each request of a signed-in admin. Runs after the guard.</summary>
internal sealed class ChangeHistoryMiddleware(RequestDelegate next, ChangeHistory history)
{
    public async Task InvokeAsync(HttpContext context)
    {
        // The connection of a Blazor circuit is one request that lasts as long as the page is open.
        if (!context.Items.TryGetValue(SuperAdminDefaults.SnapshotItemKey, out var item) || item is not AccessSnapshot admin
            || HttpMethods.IsConnect(context.Request.Method) || context.WebSockets.IsWebSocketRequest
            || context.Request.Path.Value?.Contains("/_blazor", StringComparison.OrdinalIgnoreCase) == true)
        {
            await next(context);
            return;
        }

        await using (history.Begin(admin, context.Connection.RemoteIpAddress?.ToString(), context.Request.Path.Value))
        {
            await next(context);
        }
    }
}
