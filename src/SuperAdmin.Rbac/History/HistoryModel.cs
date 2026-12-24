using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Rbac.History;

/// <summary>Finds entities and rows by the names of their tables and by their keys.</summary>
internal static class HistoryModel
{
    /// <summary>Deleting a row loads at most this many rows that the database would delete or change with it.</summary>
    public const int MostDependents = 1000;

    private static readonly MethodInfo LoadMethod = Method(nameof(LoadRowAsync));
    private static readonly MethodInfo EntryMethod = Method(nameof(EntryOf));
    private static readonly MethodInfo DependentsMethod = Method(nameof(LoadRowsAsync));

    public static string? TableOf(IReadOnlyEntityType type) => type.GetSchemaQualifiedTableName();

    /// <summary>
    /// The two sides of a table that only links rows of two others: its key is their two keys, and it has nothing else.
    /// Null for every other table.
    /// </summary>
    public static (IForeignKey First, IForeignKey Second)? Sides(IEntityType type)
    {
        var keys = type.GetForeignKeys().ToList();
        if (keys.Count != 2 || type.FindPrimaryKey() is not { } primary || type.GetProperties().Count() != primary.Properties.Count
            || !keys.All(k => k.PrincipalKey.IsPrimaryKey()) || keys[0].Properties.Intersect(keys[1].Properties).Any())
        {
            return null;
        }

        return keys.SelectMany(k => k.Properties).ToHashSet().SetEquals(primary.Properties) ? (keys[0], keys[1]) : null;
    }

    /// <summary>The name of the links seen from one side. When both sides are the same table, it also names the column of this side.</summary>
    public static string RelationName(IEntityType join, IForeignKey subject)
    {
        var (first, second) = Sides(join)!.Value;
        var table = TableOf(join)!;
        return TableOf(first.PrincipalEntityType) == TableOf(second.PrincipalEntityType) ? table + ":" + subject.Properties[0].Name : table;
    }

    /// <summary>The links that a name of <see cref="RelationName"/> means, for a row of the table.</summary>
    public static (IEntityType Join, IForeignKey Subject, IForeignKey Other)? FindRelation(IModel model, string relation, string subjectTable)
    {
        foreach (var join in model.GetEntityTypes())
        {
            if (Sides(join) is not var (first, second))
            {
                continue;
            }

            foreach (var (subject, other) in new[] { (first, second), (second, first) })
            {
                if (TableOf(subject.PrincipalEntityType) == subjectTable && RelationName(join, subject) == relation)
                {
                    return (join, subject, other);
                }
            }
        }

        return null;
    }

    /// <summary>The entity of a table. When several share it, the values tell which one.</summary>
    public static IEntityType? Find(IModel model, string table, JsonObject? values = null)
    {
        var types = model.GetEntityTypes().Where(t => !t.IsOwned() && t.FindPrimaryKey() is not null && TableOf(t) == table).ToList();
        if (values is not null && types.Count > 1 && types[0].GetRootType().FindDiscriminatorProperty() is { } discriminator
            && values.TryGetPropertyValue(discriminator.Name, out var kind))
        {
            var text = HistoryValues.Text(kind);
            var exact = types.FirstOrDefault(t => HistoryValues.Text(HistoryValues.Write(discriminator, t.GetDiscriminatorValue())) == text);
            if (exact is not null)
            {
                return exact;
            }
        }

        return types.FirstOrDefault(t => t.BaseType is null) ?? types.FirstOrDefault();
    }

    /// <summary>The row with the key, tracked, or null. The filters of the model don't hide it.</summary>
    public static Task<EntityEntry?> LoadAsync(DbContext db, IEntityType type, string key, CancellationToken ct)
    {
        var properties = type.FindPrimaryKey()!.Properties;
        return HistoryValues.ReadKey(properties, key) is { } values
            ? LoadAsync(db, type, properties, values, ct)
            : Task.FromResult<EntityEntry?>(null);
    }

    public static Task<EntityEntry?> LoadAsync(DbContext db, IEntityType type, IReadOnlyList<IProperty> properties, IReadOnlyList<object?> values, CancellationToken ct) =>
        (Task<EntityEntry?>)LoadMethod.MakeGenericMethod(type.ClrType).Invoke(null, new object[] { db, type, properties, values, ct })!;

    /// <summary>A new row, not tracked yet, with the values that its class gives it.</summary>
    public static EntityEntry New(DbContext db, IEntityType type)
    {
        var row = type.ClrType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes) is not null
            ? Activator.CreateInstance(type.ClrType, nonPublic: true)!
            : RuntimeHelpers.GetUninitializedObject(type.ClrType);
        return (EntityEntry)EntryMethod.MakeGenericMethod(type.ClrType).Invoke(null, new[] { db, type, row })!;
    }

    /// <summary>
    /// Loads the rows that the database would delete or change together with the deleted ones, and does the same to them here.
    /// Returns false when there are too many: those are left to the database.
    /// </summary>
    public static async Task<bool> IncludeDependentsAsync(DbContext db, CancellationToken ct)
    {
        var room = MostDependents;
        var isComplete = true;
        var next = db.ChangeTracker.Entries().Where(e => e.State == EntityState.Deleted && !e.Metadata.IsOwned()).ToList();
        while (next.Count > 0)
        {
            var found = new List<EntityEntry>();
            foreach (var principals in next.GroupBy(e => e.Metadata))
            {
                foreach (var key in principals.Key.GetReferencingForeignKeys().Where(k => !k.IsOwnership && !k.DeclaringEntityType.IsOwned()))
                {
                    if (key.DeleteBehavior is not (DeleteBehavior.Cascade or DeleteBehavior.SetNull) || key.DeclaringEntityType.FindPrimaryKey() is null)
                    {
                        continue;
                    }

                    foreach (var part in principals.Chunk(50))
                    {
                        var values = part.Select(p => (IReadOnlyList<object?>)key.PrincipalKey.Properties.Select(k => p.Property(k).OriginalValue).ToList()).ToList();
                        var rows = await (Task<List<EntityEntry>?>)DependentsMethod.MakeGenericMethod(key.DeclaringEntityType.ClrType)
                            .Invoke(null, new object[] { db, key.DeclaringEntityType, key.Properties, values, room, ct })!;
                        if (rows is null)
                        {
                            isComplete = false;
                            continue;
                        }

                        foreach (var row in rows.Where(r => r.State is EntityState.Unchanged or EntityState.Modified))
                        {
                            if (key.DeleteBehavior == DeleteBehavior.Cascade)
                            {
                                room--;
                                row.State = EntityState.Deleted;
                                found.Add(row);
                                continue;
                            }

                            foreach (var property in key.Properties.Where(p => p.IsNullable))
                            {
                                row.Property(property).CurrentValue = null;
                            }
                        }
                    }
                }
            }

            next = found;
        }

        return isComplete;
    }

    private static async Task<EntityEntry?> LoadRowAsync<T>(
        DbContext db, IEntityType type, IReadOnlyList<IProperty> properties, IReadOnlyList<object?> values, CancellationToken ct)
        where T : class
    {
        var row = await Rows<T>(db, type).Where(Matches<T>(properties, new[] { values })).FirstOrDefaultAsync(ct);
        return row is null ? null : EntryOf<T>(db, type, row);
    }

    private static async Task<List<EntityEntry>?> LoadRowsAsync<T>(
        DbContext db, IEntityType type, IReadOnlyList<IProperty> properties, IReadOnlyList<IReadOnlyList<object?>> values, int most, CancellationToken ct)
        where T : class
    {
        var query = Rows<T>(db, type).Where(Matches<T>(properties, values));
        return await query.CountAsync(ct) > most ? null : (await query.ToListAsync(ct)).Select(r => (EntityEntry)EntryOf<T>(db, type, r)).ToList();
    }

    private static IQueryable<T> Rows<T>(DbContext db, IEntityType type)
        where T : class =>
        SetOf<T>(db, type).IgnoreQueryFilters().AsTracking();

    private static DbSet<T> SetOf<T>(DbContext db, IEntityType type)
        where T : class =>
        type.HasSharedClrType ? db.Set<T>(type.Name) : db.Set<T>();

    private static EntityEntry<T> EntryOf<T>(DbContext db, IEntityType type, T row)
        where T : class =>
        SetOf<T>(db, type).Entry(row);

    /// <summary>A condition for rows whose properties have one of the lists of values.</summary>
    private static Expression<Func<T, bool>> Matches<T>(IReadOnlyList<IProperty> properties, IReadOnlyList<IReadOnlyList<object?>> values)
    {
        var row = Expression.Parameter(typeof(T), "row");
        var any = values
            .Select(list => properties
                .Select((p, i) => (Expression)Expression.Equal(
                    Expression.Call(typeof(EF), nameof(EF.Property), new[] { p.ClrType }, row, Expression.Constant(p.Name)),
                    Value(p.ClrType, list[i])))
                .Aggregate(Expression.AndAlso))
            .Aggregate(Expression.OrElse);
        return Expression.Lambda<Func<T, bool>>(any, row);
    }

    // As a captured variable, so the database gets a parameter and EF compiles the query once.
    private static Expression Value(Type type, object? value)
    {
        var box = Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(type), value)!;
        return Expression.Field(Expression.Constant(box), nameof(StrongBox<int>.Value));
    }

    private static MethodInfo Method(string name) => typeof(HistoryModel).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
}
