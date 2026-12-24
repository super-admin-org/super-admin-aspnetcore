using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SuperAdmin.Rbac.Authorization;
using SuperAdmin.Rbac.Caching;
using SuperAdmin.Rbac.Data;
using SuperAdmin.Rbac.Domain;
using SuperAdmin.Rbac.Events;
using SuperAdmin.Rbac.Hierarchy;
using SuperAdmin.Rbac.Management;
using SuperAdmin.Rbac.Settings;

namespace SuperAdmin.Rbac.History;

/// <summary>Which changes the list shows. Everything is optional.</summary>
public sealed class ChangeFilter
{
    /// <summary>A part of the user name.</summary>
    public string? User { get; set; }

    /// <summary><c>created</c>, <c>updated</c>, <c>deleted</c>, <c>relation</c> or <c>file</c>.</summary>
    public string? Action { get; set; }

    /// <summary>The table of the rows.</summary>
    public string? Table { get; set; }

    /// <summary>The key of the row.</summary>
    public string? RecordId { get; set; }

    /// <summary>The first day, in UTC.</summary>
    public DateOnly? From { get; set; }

    /// <summary>The last day, in UTC.</summary>
    public DateOnly? To { get; set; }

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 30;
}

/// <summary>A value that changed again after the change that is to be rolled back.</summary>
/// <param name="Record">The row, such as <c>Users #3</c>.</param>
/// <param name="Field">The property.</param>
/// <param name="Current">Its value now. A rollback overwrites it.</param>
public sealed record ChangeConflict(string Record, string Field, string Current);

/// <param name="Done">False when nothing was rolled back, because <paramref name="Conflicts"/> need a confirmation first.</param>
/// <param name="Conflicts">Values that changed again meanwhile.</param>
/// <param name="Notes">What could not come back, such as a password.</param>
public sealed record RollbackResult(bool Done, IReadOnlyList<ChangeConflict> Conflicts, IReadOnlyList<string> Notes);

public sealed record HistoryStats(bool IsRecording, int Entries, DateTime? Oldest);

/// <summary>Reads the change history and rolls changes back. Only for super administrators.</summary>
public sealed class ChangeHistoryService
{
    internal const string Denied = "Only administrators open this page.";
    private const string AlreadyDone = "This was already rolled back.";
    private const string Nothing = "Nothing was rolled back. ";

    /// <summary>Properties that name a row, for the links of a change.</summary>
    private static readonly string[] NameProperties = { "DisplayName", "Name", "Title", "UserName", "Label", "Email" };

    /// <summary>The pages of the panel's own rows.</summary>
    private static readonly Dictionary<Type, string> OwnPages = new()
    {
        [typeof(SaUser)] = "/auth/users/details/{id}", [typeof(SaRole)] = "/auth/roles/edit/{id}",
        [typeof(SaPermission)] = "/auth/permissions/edit/{id}", [typeof(SaMenu)] = "/auth/menu/edit/{id}",
    };

    private readonly IDbContextFactory<SuperAdminDbContext> _dbs;
    private readonly ChangeHistory _history;
    private readonly IServiceScopeFactory _scopes;
    private readonly IRbacCache _cache;
    private readonly IPanelSettings _settings;
    private readonly IPasswordHasher<SaUser> _hasher;
    private readonly SuperAdminEventDispatcher _events;
    private readonly IHttpContextAccessor _http;
    private readonly Microsoft.Extensions.Options.IOptionsMonitor<SuperAdminOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ChangeHistoryService> _log;

    /// <summary>Infrastructure: take the service from the container.</summary>
    public ChangeHistoryService(IServiceProvider services)
    {
        _dbs = services.GetRequiredService<IDbContextFactory<SuperAdminDbContext>>();
        _history = services.GetRequiredService<ChangeHistory>();
        _scopes = services.GetRequiredService<IServiceScopeFactory>();
        _cache = services.GetRequiredService<IRbacCache>();
        _settings = services.GetRequiredService<IPanelSettings>();
        _hasher = services.GetRequiredService<IPasswordHasher<SaUser>>();
        _events = services.GetRequiredService<SuperAdminEventDispatcher>();
        _http = services.GetRequiredService<IHttpContextAccessor>();
        _options = services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<SuperAdminOptions>>();
        _time = services.GetRequiredService<TimeProvider>();
        _log = services.GetRequiredService<ILogger<ChangeHistoryService>>();
    }

    /// <summary>The newest changes first.</summary>
    public async Task<PagedResult<SaChange>> ListAsync(ChangeFilter filter, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var query = db.Changes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filter.User))
        {
            var user = filter.User.Trim().ToUpperInvariant();
            query = query.Where(c => c.UserName != null && c.UserName.ToUpper().Contains(user));
        }

        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            query = query.Where(c => c.Action == filter.Action);
        }

        if (!string.IsNullOrWhiteSpace(filter.Table))
        {
            query = query.Where(c => c.SubjectType == filter.Table);
        }

        if (!string.IsNullOrWhiteSpace(filter.RecordId))
        {
            var id = filter.RecordId.Trim();
            query = query.Where(c => c.SubjectId == id);
        }

        if (filter.From is { } from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(c => c.CreatedAt >= start);
        }

        if (filter.To is { } to && to < DateOnly.MaxValue)
        {
            var end = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(c => c.CreatedAt < end);
        }

        var page = Math.Max(1, filter.Page);
        var size = Math.Clamp(filter.PageSize, 10, 200);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(c => c.Id).Skip((int)Math.Min((page - 1L) * size, int.MaxValue)).Take(size).ToListAsync(ct);
        return new PagedResult<SaChange>(items, total, page, size);
    }

    public async Task<SaChange?> GetAsync(long id, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Changes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
    }

    /// <summary>Every change of one request, in the order that they happened.</summary>
    public async Task<IReadOnlyList<SaChange>> GetRequestAsync(string batch, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return await db.Changes.AsNoTracking().Where(c => c.Batch == batch).OrderBy(c => c.Id).ToListAsync(ct);
    }

    /// <summary>The tables that have entries, with their titles.</summary>
    public async Task<IReadOnlyList<(string Table, string Title)>> GetTablesAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var tables = await db.Changes.AsNoTracking().Select(c => c.SubjectType).Distinct().ToListAsync(ct);
        return tables.Select(t => (t, TitleOf(db, t))).OrderBy(t => t.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<HistoryStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        return new HistoryStats(
            _options.CurrentValue.History.Enabled, await db.Changes.CountAsync(ct), await db.Changes.OrderBy(c => c.Id).Select(c => (DateTime?)c.CreatedAt).FirstOrDefaultAsync(ct));
    }

    /// <summary>The row of a change for the admin, such as <c>Users #3</c>.</summary>
    public string LabelOf(SaChange change)
    {
        using var db = _dbs.CreateDbContext();
        return LabelOf(db, change);
    }

    /// <summary>The page of the row in the panel, or null when it has none.</summary>
    public string? UrlOf(SaChange change)
    {
        if (change.Action == ChangeHistory.Deleted && change.RolledBackAt is null)
        {
            return null;
        }

        string? url;
        if (_history.Subjects.TryGetValue(change.SubjectType, out var subject))
        {
            url = subject.Url;
        }
        else
        {
            using var db = _dbs.CreateDbContext();
            url = HistoryModel.Find(db.Model, change.SubjectType)?.ClrType is { } type && OwnPages.TryGetValue(type, out var page)
                ? _options.CurrentValue.BasePath + page
                : null;
        }

        return url?.Replace("{id}", Uri.EscapeDataString(change.SubjectId), StringComparison.Ordinal);
    }

    /// <summary>The names of the rows that a change of links added or removed, by their keys. A row that is gone has none.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetLinkNamesAsync(SaChange change, CancellationToken ct = default)
    {
        const int most = 50;
        var names = new Dictionary<string, string>();
        await using var contexts = new Contexts(_scopes, _history);
        if (change.Action != ChangeHistory.Relation || contexts.FindRelation(change) is not var (db, relation))
        {
            return names;
        }

        var type = relation.Other.PrincipalEntityType;
        var property = NameProperties.Select(type.FindProperty).FirstOrDefault(p => p is not null);
        if (property is null)
        {
            return names;
        }

        foreach (var key in HistoryValues.Keys(change.OldValues).Concat(HistoryValues.Keys(change.NewValues)).Distinct().Take(most))
        {
            if (await HistoryModel.LoadAsync(db, type, key, ct) is { } row && _history.Write(property, row.Property(property).CurrentValue) is { } name)
            {
                names[key] = HistoryValues.Text(name);
            }
        }

        return names;
    }

    /// <summary>The values that a rollback would overwrite although they changed again. Throws when the rollback is not possible.</summary>
    public async Task<IReadOnlyList<ChangeConflict>> GetConflictsAsync(AccessSnapshot actor, long id, bool wholeRequest = false, CancellationToken ct = default)
    {
        RequireSuperAdmin(actor);
        return await CheckAsync(actor, await SelectAsync(id, wholeRequest, ct), ct);
    }

    /// <summary>
    /// Puts the old values back: of one change, or of every change of its request. When values changed again meanwhile, nothing happens
    /// until <paramref name="confirmed"/> is true. The rollback is a change of the history too, so it can be rolled back itself.
    /// Throws a <see cref="SuperAdminValidationException"/> when it is not possible.
    /// </summary>
    public async Task<RollbackResult> RollBackAsync(AccessSnapshot actor, long id, bool wholeRequest = false, bool confirmed = false, CancellationToken ct = default)
    {
        RequireSuperAdmin(actor);
        var entries = await SelectAsync(id, wholeRequest, ct);
        IReadOnlyList<ChangeConflict> conflicts;
        try
        {
            conflicts = await CheckAsync(actor, entries, ct);
        }
        catch (SuperAdminValidationException refused)
        {
            throw new SuperAdminValidationException(Nothing + refused.Message);
        }

        if (conflicts.Count > 0 && !confirmed)
        {
            return new RollbackResult(false, conflicts, Array.Empty<string>());
        }

        await ClaimAsync(entries, ct);
        var run = new Run(actor);
        try
        {
            await ApplyAsync(entries, run, ct);
        }
        catch (Exception ex)
        {
            await ReleaseAsync(entries.Where(e => !run.Finished.Contains(e.Id)).ToList());
            await FinishAsync(entries, run);
            var start = run.Finished.Count == 0 ? Nothing : "Only a part was rolled back. ";
            switch (ex)
            {
                case SuperAdminValidationException refused:
                    throw new SuperAdminValidationException(start + refused.Message);
                case DbException or DbUpdateException:
                    _log.LogError(ex, "SuperAdmin: change {Id} could not be rolled back.", id);
                    throw new SuperAdminValidationException(start + "The database refused the old values. The reason is in the application log.");
                default:
                    throw;
            }
        }

        await FinishAsync(entries, run);
        return new RollbackResult(true, conflicts, run.Notes);
    }

    /// <summary>Deletes entries older than some days, with their files in the trash. Those changes can't be rolled back any more.</summary>
    public async Task<int> PruneAsync(int days, CancellationToken ct = default)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var cutoff = _time.GetUtcNow().UtcDateTime.AddDays(-Math.Clamp(days, 0, 36500));
        var old = db.Changes.Where(c => c.CreatedAt < cutoff);
        var files = await old.Where(c => c.Action == ChangeHistory.File).Select(c => c.OldValues).ToListAsync(ct);
        var deleted = await old.ExecuteDeleteAsync(ct);
        await using var scope = _scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IDeletedFiles>() is { } trash)
        {
            foreach (var file in files.Select(FileOf))
            {
                await trash.DiscardAsync(file.Trash, ct);
            }
        }

        return deleted;
    }

    private static void RequireSuperAdmin(AccessSnapshot actor)
    {
        if (!actor.IsSuperAdmin)
        {
            throw new SuperAdminValidationException(Denied);
        }
    }

    /// <summary>The changes to undo, the newest first.</summary>
    private async Task<List<SaChange>> SelectAsync(long id, bool wholeRequest, CancellationToken ct)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var entry = await db.Changes.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct)
                    ?? throw new SuperAdminValidationException("This change is no longer in the history.");
        var open = await db.Changes.AsNoTracking().Where(c => c.Batch == entry.Batch && c.RolledBackAt == null).OrderByDescending(c => c.Id).ToListAsync(ct);
        if (wholeRequest)
        {
            return open.Count > 0 ? open : throw new SuperAdminValidationException(Nothing + AlreadyDone);
        }

        if (entry.RolledBackAt is not null)
        {
            throw new SuperAdminValidationException(Nothing + AlreadyDone);
        }

        // A path that comes back needs its file.
        var values = HistoryValues.Object(entry.OldValues).Select(v => HistoryValues.Text(v.Value)).ToList();
        var files = entry.Action is ChangeHistory.Updated or ChangeHistory.Deleted
            ? open.Where(c => c.Action == ChangeHistory.File && c.SubjectType == entry.SubjectType && c.SubjectId == entry.SubjectId
                              && values.Any(v => v.Contains(FileOf(c.OldValues).Path, StringComparison.Ordinal)))
            : Enumerable.Empty<SaChange>();
        return files.Prepend(entry).ToList();
    }

    /// <summary>
    /// Plays the rollback through without changing anything. Refuses what is not possible, and returns what changed again meanwhile.
    /// </summary>
    private async Task<IReadOnlyList<ChangeConflict>> CheckAsync(AccessSnapshot actor, List<SaChange> entries, CancellationToken ct)
    {
        var conflicts = new List<ChangeConflict>();
        var rows = new Dictionary<(string, string), Row>();
        await using var contexts = new Contexts(_scopes, _history);
        foreach (var entry in entries)
        {
            if (entry.Action == ChangeHistory.File)
            {
                await CheckFileAsync(contexts, entry, ct);
                continue;
            }

            if (entry.Action == ChangeHistory.Relation)
            {
                var relation = contexts.FindRelation(entry)
                               ?? throw new SuperAdminValidationException($"The panel doesn't have the model of \"{entry.Relation}\".");
                if (entries.Count == 1 && await HistoryModel.LoadAsync(relation.Db, relation.Relation.Subject.PrincipalEntityType, entry.SubjectId, ct) is null)
                {
                    throw Gone(entry);
                }

                continue;
            }

            var (db, type) = contexts.Find(entry);
            var key = (entry.SubjectType, entry.SubjectId);
            if (!rows.TryGetValue(key, out var row))
            {
                var current = await HistoryModel.LoadAsync(db, type, entry.SubjectId, ct);
                rows[key] = row = new Row(current is not null, new Dictionary<string, JsonNode?>());
                if (current is not null)
                {
                    foreach (var property in current.Metadata.GetProperties())
                    {
                        row.Values[property.Name] = _history.Write(property, current.Property(property).CurrentValue);
                    }
                }
            }

            if (entry.Action == ChangeHistory.Deleted)
            {
                if (row.Exists)
                {
                    throw new SuperAdminValidationException($"{Label(entry)} already exists again.");
                }

                rows[key] = new Row(true, HistoryValues.Object(entry.OldValues).ToDictionary(v => v.Key, v => v.Value));
                continue;
            }

            if (!row.Exists)
            {
                throw Gone(entry);
            }

            if (entry.Action == ChangeHistory.Created && type.ClrType == typeof(SaUser) && entry.SubjectId == HistoryValues.Text(JsonValue.Create(actor.UserId)))
            {
                throw new SuperAdminValidationException("You cannot roll back the creation of your own account.");
            }

            foreach (var (name, value) in HistoryValues.Object(entry.NewValues))
            {
                if (type.FindProperty(name) is not { } property || !ChangeHistory.Keeps(property, isUpdate: true) || HistoryValues.IsLeftOut(value))
                {
                    continue;
                }

                row.Values.TryGetValue(name, out var now);
                if (!HistoryValues.IsLeftOut(now) && !HistoryValues.AreSame(property, value, now))
                {
                    conflicts.Add(new ChangeConflict(Label(entry), name, HistoryValues.Text(now)));
                }
            }

            if (entry.Action == ChangeHistory.Created)
            {
                rows[key] = new Row(false, new Dictionary<string, JsonNode?>());
                continue;
            }

            foreach (var (name, value) in HistoryValues.Object(entry.OldValues))
            {
                row.Values[name] = value;
            }
        }

        return conflicts.Distinct().ToList();

        string Label(SaChange entry) => LabelOf(contexts.Own, entry);

        SuperAdminValidationException Gone(SaChange entry) => new($"{Label(entry)} no longer exists.");
    }

    private static async Task CheckFileAsync(Contexts contexts, SaChange entry, CancellationToken ct)
    {
        var (path, trash) = FileOf(entry.OldValues);
        if (contexts.Services.GetService<IDeletedFiles>() is not { } files || !await files.IsInTrashAsync(trash, ct))
        {
            throw new SuperAdminValidationException($"The deleted file {path} is no longer in the trash.");
        }

        if (await files.ExistsAsync(path, ct))
        {
            throw new SuperAdminValidationException($"Another file is now at {path}.");
        }
    }

    /// <summary>Marks the entries first, so two admins can't roll the same change back at once.</summary>
    private async Task ClaimAsync(List<SaChange> entries, CancellationToken ct)
    {
        await using var db = await _dbs.CreateDbContextAsync(ct);
        var now = _time.GetUtcNow().UtcDateTime;
        var claimed = new List<SaChange>();
        foreach (var part in entries.Chunk(500))
        {
            foreach (var entry in part)
            {
                if (await db.Changes.Where(c => c.Id == entry.Id && c.RolledBackAt == null).ExecuteUpdateAsync(s => s.SetProperty(c => c.RolledBackAt, now), ct) == 0)
                {
                    await ReleaseAsync(claimed);
                    throw new SuperAdminValidationException(Nothing + AlreadyDone);
                }

                claimed.Add(entry);
            }
        }
    }

    private async Task ReleaseAsync(List<SaChange> entries)
    {
        await using var db = await _dbs.CreateDbContextAsync();
        foreach (var ids in entries.Select(e => e.Id).Chunk(500))
        {
            await db.Changes.Where(c => ids.Contains(c.Id)).ExecuteUpdateAsync(s => s.SetProperty(c => c.RolledBackAt, (DateTime?)null));
        }
    }

    /// <summary>Undoes the changes, each DbContext in one transaction, then brings the files back.</summary>
    private async Task ApplyAsync(List<SaChange> entries, Run run, CancellationToken ct)
    {
        await using var contexts = new Contexts(_scopes, _history);
        foreach (var part in entries.Where(e => e.Action != ChangeHistory.File).GroupBy(contexts.ContextOf))
        {
            var db = part.Key;
            var changes = new List<SaChange>();
            var notes = new List<string>();
            _history.Redirect(db, changes, part.Where(e => e.Action == ChangeHistory.Relation).Select(e => (e.SubjectType, e.SubjectId)));
            try
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    // A strategy that tries again starts from nothing.
                    db.ChangeTracker.Clear();
                    changes.Clear();
                    notes.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(ct);
                    await UndoAsync(contexts, db, part.ToList(), run.Actor, notes, ct);
                    await transaction.CommitAsync(ct);
                });
            }
            finally
            {
                _history.Redirect(db, null);
            }

            run.Changes.AddRange(changes);
            run.Notes.AddRange(notes);
            run.Finished.UnionWith(part.Select(e => e.Id));
        }

        foreach (var entry in entries.Where(e => e.Action == ChangeHistory.File))
        {
            var (path, trash) = FileOf(entry.OldValues);
            try
            {
                await contexts.Services.GetRequiredService<IDeletedFiles>().RestoreAsync(path, trash, ct);
                run.Finished.Add(entry.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogError(ex, "SuperAdmin: the deleted file {Path} could not be brought back.", path);
                run.Notes.Add($"The deleted file {path} could not be brought back. The reason is in the application log.");
                await ReleaseAsync(new List<SaChange> { entry });
            }
        }
    }

    private async Task UndoAsync(Contexts contexts, DbContext db, List<SaChange> entries, AccessSnapshot actor, List<string> notes, CancellationToken ct)
    {
        // Changes of one kind on one table go to the database together: EF puts them in the right order.
        (string, string)? open = null;
        var restored = new List<(EntityEntry Row, Dictionary<IProperty, object?> Values)>();
        foreach (var entry in entries)
        {
            var kind = (entry.Action, entry.Relation ?? entry.SubjectType);
            if (open is not null && open != kind)
            {
                await SaveAsync();
            }

            open = kind;
            switch (entry.Action)
            {
                case ChangeHistory.Created:
                    var created = await RowAsync(entry);
                    created.State = EntityState.Deleted;
                    break;
                case ChangeHistory.Updated:
                    PutBack(await RowAsync(entry), entry, notes, isNew: false);
                    break;
                case ChangeHistory.Deleted:
                    var type = contexts.Find(entry).Type;
                    var row = HistoryModel.New(db, type);
                    restored.Add((row, PutBack(row, entry, notes, isNew: true)));
                    row.State = EntityState.Added;
                    break;
                case ChangeHistory.Relation:
                    await LinkAsync(contexts, db, entry, isAlone: entries.Count == 1, notes, ct);
                    break;
                default:
                    throw new SuperAdminValidationException($"The panel can't roll back a change of the kind \"{entry.Action}\".");
            }
        }

        await SaveAsync();
        if (db is SuperAdminDbContext own)
        {
            await CheckAccountsAsync(own, actor, entries, ct);
        }

        async Task<EntityEntry> RowAsync(SaChange entry) =>
            await HistoryModel.LoadAsync(db, contexts.Find(entry).Type, entry.SubjectId, ct)
            ?? throw new SuperAdminValidationException($"{LabelOf(contexts.Own, entry)} no longer exists.");

        async Task SaveAsync()
        {
            if (open?.Item1 == ChangeHistory.Created)
            {
                await _history.IncludeDependentsAsync(db, ct);
            }

            if (restored.Count == 0)
            {
                await db.SaveChangesAsync(ct);
                return;
            }

            await SaveWithKeysAsync(db, restored[0].Row.Metadata, ct);

            // A column with a default takes it in place of a value like 0 or false.
            foreach (var (row, values) in restored)
            {
                foreach (var (property, value) in values.Where(v => !v.Key.IsPrimaryKey() && v.Key.ValueGenerated != ValueGenerated.Never))
                {
                    if (!property.GetValueComparer().Equals(row.Property(property).CurrentValue, value))
                    {
                        row.Property(property).CurrentValue = value;
                    }
                }
            }

            restored.Clear();
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>SQL Server takes a key for an identity column only when it is told to, and for one table at a time.</summary>
    private static async Task SaveWithKeysAsync(DbContext db, IEntityType type, CancellationToken ct)
    {
        var isIdentity = DatabaseProvider.Of(db) == DatabaseKind.SqlServer && type.FindPrimaryKey()!.Properties is [{ ValueGenerated: ValueGenerated.OnAdd } key]
                         && (key.FindAnnotation("SqlServer:ValueGenerationStrategy")?.Value is { } strategy
                             ? strategy.ToString() == "IdentityColumn"
                             : key.ClrType.IsPrimitive && key.GetDefaultValueSql() is null);
        if (!isIdentity)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        // Only the name of the table goes into the statement, delimited by the provider.
        var table = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<ISqlGenerationHelper>(db).DelimitIdentifier(type.GetTableName()!, type.GetSchema());
        var on = "SET IDENTITY_INSERT " + table + " ON";
        var off = "SET IDENTITY_INSERT " + table + " OFF";
        await db.Database.ExecuteSqlRawAsync(on, ct);
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync(off, ct);
    }

    /// <summary>Gives a row its old values. A secret was never kept: a row keeps its own, and one that comes back is without it.</summary>
    private Dictionary<IProperty, object?> PutBack(EntityEntry row, SaChange entry, List<string> notes, bool isNew)
    {
        using var own = _dbs.CreateDbContext();
        var label = LabelOf(own, entry);
        var set = new Dictionary<IProperty, object?>();
        var type = row.Metadata;
        if (isNew)
        {
            var key = type.FindPrimaryKey()!.Properties;
            var values = HistoryValues.ReadKey(key, entry.SubjectId) ?? throw new SuperAdminValidationException($"The old key of {label} no longer fits its table.");
            for (var i = 0; i < key.Count; i++)
            {
                Set(key[i], values[i]);
            }
        }

        foreach (var (name, value) in HistoryValues.Object(entry.OldValues))
        {
            if (type.FindProperty(name) is not { } property || property.IsPrimaryKey() || !ChangeHistory.Keeps(property, !isNew))
            {
                continue;
            }

            if (HistoryValues.IsLeftOut(value))
            {
                var reason = HistoryValues.IsMasked(value) ? "is a secret and was never stored" : "could not be stored";
                if (!isNew)
                {
                    notes.Add($"{label}: \"{name}\" {reason}, so it keeps its current value.");
                }
                else if (row.Entity is SaUser user && name == nameof(SaUser.PasswordHash))
                {
                    Set(property, _hasher.HashPassword(user, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")));
                    notes.Add($"{label} has a random password now. Set a new one before the user logs in.");
                }
                else
                {
                    if (property.IsNullable || property.ClrType == typeof(string))
                    {
                        Set(property, property.IsNullable ? null : "");
                    }

                    notes.Add($"{label}: \"{name}\" {reason}, so it is empty now.");
                }

                continue;
            }

            object? old;
            try
            {
                old = HistoryValues.Read(property, value);
            }
            catch (FormatException)
            {
                throw new SuperAdminValidationException($"The old value of \"{name}\" no longer fits its column.");
            }

            if (old is null && !property.IsNullable)
            {
                // The column became required meanwhile, or Oracle read '' as NULL.
                if (property.ClrType != typeof(string))
                {
                    throw new SuperAdminValidationException($"The old value of \"{name}\" no longer fits its column.");
                }

                old = "";
            }

            Set(property, old);
        }

        if (!isNew && ChangeHistory.IsOwn(type.ClrType))
        {
            var now = _time.GetUtcNow().UtcDateTime;
            if (type.FindProperty(nameof(SaUser.UpdatedAt)) is { } updated)
            {
                Set(updated, now);
            }

            if (type.FindProperty(nameof(SaUser.ConcurrencyStamp)) is { } stamp)
            {
                Set(stamp, Stamp.New());
            }

            if (row.Entity is SaUser { IsActive: false } user)
            {
                user.SecurityStamp = Stamp.New();
            }
        }

        return set;

        void Set(IProperty property, object? value)
        {
            row.Property(property).CurrentValue = value;
            set[property] = value;
        }
    }

    /// <summary>Adds the links that a change removed, and removes the ones that it added.</summary>
    private async Task LinkAsync(Contexts contexts, DbContext db, SaChange entry, bool isAlone, List<string> notes, CancellationToken ct)
    {
        var (join, subject, other) = contexts.FindRelation(entry)!.Value.Relation;
        var label = LabelOf(contexts.Own, entry);
        var subjectKey = HistoryValues.ReadKey(subject.PrincipalKey.Properties, entry.SubjectId);
        if (subjectKey is null || await HistoryModel.LoadAsync(db, subject.PrincipalEntityType, entry.SubjectId, ct) is null)
        {
            // Its creation is undone in this rollback too, or the row is gone and its links with it.
            if (isAlone)
            {
                throw new SuperAdminValidationException($"{label} no longer exists.");
            }

            return;
        }

        var skipped = 0;
        foreach (var (key, isAdded) in HistoryValues.Keys(entry.NewValues).Select(k => (k, true)).Concat(HistoryValues.Keys(entry.OldValues).Select(k => (k, false))))
        {
            if (HistoryValues.ReadKey(other.PrincipalKey.Properties, key) is not { } otherKey)
            {
                continue;
            }

            var values = subject.Properties.Zip(subjectKey).Concat(other.Properties.Zip(otherKey)).ToDictionary(v => v.First, v => v.Second);
            var properties = join.FindPrimaryKey()!.Properties;
            var link = await HistoryModel.LoadAsync(db, join, properties, properties.Select(p => values[p]).ToList(), ct);
            if (isAdded)
            {
                if (link is not null)
                {
                    link.State = EntityState.Deleted;
                }

                continue;
            }

            if (link is not null)
            {
                continue;
            }

            if (await HistoryModel.LoadAsync(db, other.PrincipalEntityType, key, ct) is null)
            {
                skipped++;
                continue;
            }

            link = HistoryModel.New(db, join);
            foreach (var (property, value) in values)
            {
                link.Property(property).CurrentValue = value;
            }

            link.State = EntityState.Added;
        }

        if (skipped > 0)
        {
            notes.Add($"{label}: {skipped} {(skipped == 1 ? "link leads to a row that is gone, so it is" : "links lead to rows that are gone, so they are")} left out.");
        }
    }

    /// <summary>What the Users page never allows, a rollback doesn't either: no panel without an administrator, no circle in the tree.</summary>
    private async Task CheckAccountsAsync(SuperAdminDbContext db, AccessSnapshot actor, List<SaChange> entries, CancellationToken ct)
    {
        var users = HistoryModel.TableOf(db.Model.FindEntityType(typeof(SaUser))!);
        if (await Rules.CountActiveSuperAdminsAsync(db, null, null, ct) == 0)
        {
            throw new SuperAdminValidationException("This is the last active super administrator. Keep at least one.");
        }

        if (actor.UserId > 0 && !await db.Users.AnyAsync(u => u.Id == actor.UserId && u.IsActive && u.Roles.Any(r => r.Role!.IsSuperAdmin), ct))
        {
            throw new SuperAdminValidationException("You cannot remove your own super administrator role.");
        }

        if (entries.All(e => e.SubjectType != users))
        {
            return;
        }

        var tree = await UserTree.LoadAsync(db, ct);
        var root = tree.Root((await _settings.GetAsync(ct)).Hierarchy.TopUserId);
        foreach (var id in entries.Where(e => e.SubjectType == users).Select(e => int.TryParse(e.SubjectId, out var id) ? id : 0).Where(tree.Has).Distinct())
        {
            if (tree.ParentOf(id) is not int parent)
            {
                continue;
            }

            if (tree.Below(id).Append(id).Contains(parent))
            {
                throw new SuperAdminValidationException(HierarchyRules.InvalidParent);
            }

            if (!tree.Has(parent))
            {
                (await db.Users.FirstAsync(u => u.Id == id, ct)).ParentId = root == id ? null : root;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Writes the rollback to the history, clears the cache and tells the event handlers.</summary>
    private async Task FinishAsync(List<SaChange> entries, Run run)
    {
        if (run.Finished.Count == 0)
        {
            return;
        }

        if (run.Changes.Count > 0 && _options.CurrentValue.History.Enabled)
        {
            foreach (var change in run.Changes)
            {
                change.RollbackOf = (entries.FirstOrDefault(e => IsSame(e, change) && e.Relation == change.Relation) ?? entries.FirstOrDefault(e => IsSame(e, change)) ?? entries[0]).Id;
            }

            var http = _http.HttpContext;
            await _history.WriteAsync(run.Changes, run.Actor, http?.Connection.RemoteIpAddress?.ToString(), http?.Request.Path.Value);
        }

        await using var db = await _dbs.CreateDbContextAsync();
        var types = new[] { typeof(SaUser), typeof(SaRole), typeof(SaPermission), typeof(SaPermissionRoute), typeof(SaMenu), typeof(SaSetting) }
            .ToDictionary(t => HistoryModel.TableOf(db.Model.FindEntityType(t)!)!);
        var own = entries.Where(e => run.Finished.Contains(e.Id) && types.ContainsKey(e.SubjectType)).ToList();
        if (own.Count == 0)
        {
            return;
        }

        await _cache.InvalidateAsync();
        var (actor, at, none) = (EventActor.From(run.Actor), _time.GetUtcNow(), CancellationToken.None);
        foreach (var row in own.GroupBy(e => (e.SubjectType, e.SubjectId)))
        {
            var kind = row.Any(e => e.Action == ChangeHistory.Created) ? ChangeKind.Deleted : row.Any(e => e.Action == ChangeHistory.Deleted) ? ChangeKind.Created : ChangeKind.Updated;
            _ = int.TryParse(row.Key.SubjectId, out var id);
            var type = types[row.Key.SubjectType];
            if (type == typeof(SaUser))
            {
                var name = await db.Users.Where(u => u.Id == id).Select(u => u.UserName).FirstOrDefaultAsync() ?? Kept(nameof(SaUser.UserName));
                await _events.UserChangedAsync(new UserChangedEvent(Enum.Parse<UserChangeKind>(kind.ToString()), id, name, actor, at), none);
            }
            else if (type == typeof(SaRole))
            {
                var slug = await db.Roles.Where(r => r.Id == id).Select(r => r.Slug).FirstOrDefaultAsync() ?? Kept(nameof(SaRole.Slug));
                await _events.RoleChangedAsync(new RoleChangedEvent(kind, id, slug, actor, at), none);
            }
            else if (type == typeof(SaPermission))
            {
                var slug = await db.Permissions.Where(p => p.Id == id).Select(p => p.Slug).FirstOrDefaultAsync() ?? Kept(nameof(SaPermission.Slug));
                await _events.PermissionChangedAsync(new PermissionChangedEvent(kind, id, slug, actor, at), none);
            }
            else if (type == typeof(SaMenu))
            {
                var title = await db.Menus.Where(m => m.Id == id).Select(m => m.Title).FirstOrDefaultAsync() ?? Kept(nameof(SaMenu.Title));
                await _events.MenuChangedAsync(new MenuChangedEvent(kind, id, title, actor, at), none);
            }

            string Kept(string property) =>
                row.Select(e => HistoryValues.Text(HistoryValues.Object(e.NewValues)[property] ?? HistoryValues.Object(e.OldValues)[property])).FirstOrDefault(v => v.Length > 0) ?? "";
        }

        if (own.Any(e => types[e.SubjectType] == typeof(SaSetting)))
        {
            await _events.PanelSettingsChangedAsync(new PanelSettingsChangedEvent(actor, at), none);
        }

        static bool IsSame(SaChange a, SaChange b) => a.SubjectType == b.SubjectType && a.SubjectId == b.SubjectId;
    }

    private string TitleOf(DbContext own, string table) => _history.TitleOf(table, HistoryModel.Find(own.Model, table));

    private string LabelOf(DbContext own, SaChange change) => TitleOf(own, change.SubjectType) + " #" + change.SubjectId;

    private static (string Path, string Trash) FileOf(string? json)
    {
        var values = HistoryValues.Object(json);
        return (HistoryValues.Text(values["path"]), HistoryValues.Text(values["trash"]));
    }

    /// <summary>What a rollback did so far.</summary>
    private sealed record Run(AccessSnapshot Actor)
    {
        public HashSet<long> Finished { get; } = new();

        public List<SaChange> Changes { get; } = new();

        public List<string> Notes { get; } = new();
    }

    private sealed record Row(bool Exists, Dictionary<string, JsonNode?> Values);

    /// <summary>The DbContexts of one operation, in a scope of their own.</summary>
    private sealed class Contexts(IServiceScopeFactory scopes, ChangeHistory history) : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope = scopes.CreateAsyncScope();

        public IServiceProvider Services => _scope.ServiceProvider;

        public DbContext Own => Services.GetRequiredService<SuperAdminDbContext>();

        /// <summary>The DbContext and the entity of a changed row.</summary>
        public (DbContext Db, IEntityType Type) Find(SaChange change)
        {
            foreach (var db in Databases(change.SubjectType))
            {
                if (HistoryModel.Find(db.Model, change.SubjectType, HistoryValues.Object(change.Action == ChangeHistory.Deleted ? change.OldValues : null)) is { } type)
                {
                    return (db, type);
                }
            }

            throw new SuperAdminValidationException($"The panel doesn't have the model of \"{change.SubjectType}\".");
        }

        public (DbContext Db, (IEntityType Join, IForeignKey Subject, IForeignKey Other) Relation)? FindRelation(SaChange change)
        {
            foreach (var db in Databases(change.SubjectType))
            {
                if (HistoryModel.FindRelation(db.Model, change.Relation ?? "", change.SubjectType) is { } relation)
                {
                    return (db, relation);
                }
            }

            return null;
        }

        public DbContext ContextOf(SaChange change) => change.Action == ChangeHistory.Relation ? FindRelation(change)!.Value.Db : Find(change).Db;

        public ValueTask DisposeAsync() => _scope.DisposeAsync();

        /// <summary>The DbContext that the table was described for comes first.</summary>
        private IEnumerable<DbContext> Databases(string table)
        {
            var described = history.Subjects.TryGetValue(table, out var subject) ? subject.Context : null;
            return history.Contexts.OrderBy(t => t != described).Select(t => Services.GetService(t)).OfType<DbContext>();
        }
    }
}
