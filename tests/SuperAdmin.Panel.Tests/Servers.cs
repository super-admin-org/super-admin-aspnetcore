using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace SuperAdmin.Panel.Tests;

/// <summary>
/// The list tests run once on SQLite files and once on each database server that an environment variable names.
/// Each run creates two new databases on the server, for the shop and the lab, and deletes them at the end.
/// <list type="bullet">
/// <item>SA_TEST_POSTGRES: Host=localhost;Database=sa_tests;Username=postgres;Password=...</item>
/// <item>SA_TEST_MYSQL: Server=127.0.0.1;Port=3306;Database=sa_tests;User Id=root;Password=...</item>
/// </list>
/// The user of the connection string must be allowed to create databases.
/// </summary>
internal static class Servers
{
    public static string? ConnectionString(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? text : null;

    /// <summary>The connection string of the server, for a database of this name.</summary>
    public static string WithDatabase(string connectionString, string database)
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        builder["Database"] = database;
        return builder.ConnectionString;
    }

    public static void Use(DbContextOptionsBuilder db, string server, string connectionString)
    {
        switch (server)
        {
            case "postgres": db.UseNpgsql(connectionString); break;
#if !NO_MYSQL_ORACLE
            case "mysql": db.UseMySQL(connectionString).ReplaceService<IModelCustomizer, OracleMySqlConverters>(); break;
#endif
            default: throw new ArgumentOutOfRangeException(nameof(server), server, "No such database server.");
        }
    }
}

#if !NO_MYSQL_ORACLE
/// <summary>
/// The MySQL provider of Oracle can't store a list of numbers or texts in a column, and can't read DateOnly or TimeOnly values. An
/// application on it keeps such properties as JSON text, DateTime and TimeSpan, with value converters, as this does.
/// </summary>
internal sealed class OracleMySqlConverters(ModelCustomizerDependencies dependencies) : RelationalModelCustomizer(dependencies)
{
    private static readonly ValueConverter<DateOnly, DateTime> Day = new(d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d));
    private static readonly ValueConverter<TimeOnly, TimeSpan> Time = new(t => t.ToTimeSpan(), t => TimeOnly.FromTimeSpan(t));

    public override void Customize(ModelBuilder model, DbContext context)
    {
        base.Customize(model, context);
        foreach (var entity in model.Model.GetEntityTypes().ToList())
        {
            foreach (var property in entity.ClrType.GetProperties())
            {
                if (property.PropertyType == typeof(List<string>))
                {
                    AsJson<string>(model, entity.ClrType, property.Name);
                }
                else if (property.PropertyType == typeof(List<int>))
                {
                    AsJson<int>(model, entity.ClrType, property.Name);
                }
                else if ((Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType) is var type && (type == typeof(DateOnly) || type == typeof(TimeOnly)))
                {
                    model.Entity(entity.ClrType).Property(property.Name).HasConversion(type == typeof(DateOnly) ? Day : Time);
                }
            }
        }
    }

    private static void AsJson<TValue>(ModelBuilder model, Type entity, string name) =>
        model.Entity(entity).Property<List<TValue>>(name).HasConversion(
            list => JsonSerializer.Serialize(list, (JsonSerializerOptions?)null),
            text => JsonSerializer.Deserialize<List<TValue>>(text, (JsonSerializerOptions?)null) ?? new List<TValue>(),
            new ValueComparer<List<TValue>>((a, b) => a!.SequenceEqual(b!), list => list.Aggregate(0, (hash, value) => HashCode.Combine(hash, value)), list => list.ToList()));
}
#endif

/// <summary>The tests of this class need the database server that the environment variable names, and are skipped without it.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class NeedsServerAttribute(string variable) : Attribute
{
    public string Variable => variable;

    public static string? SkipReason(ITypeInfo testClass) =>
        testClass.GetCustomAttributes(typeof(NeedsServerAttribute)).FirstOrDefault()?.GetConstructorArguments().FirstOrDefault() is string variable
        && Servers.ConnectionString(variable) is null
            ? $"Set {variable} to a connection string to run these tests against a real database."
            : null;
}

/// <summary>A fact that is skipped when its class needs a database server that is not set.</summary>
[XunitTestCaseDiscoverer("SuperAdmin.Panel.Tests.ShopFactDiscoverer", "SuperAdmin.Panel.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class ShopFactAttribute : FactAttribute
{
}

/// <summary>A theory that is skipped when its class needs a database server that is not set.</summary>
[XunitTestCaseDiscoverer("SuperAdmin.Panel.Tests.ShopTheoryDiscoverer", "SuperAdmin.Panel.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class ShopTheoryAttribute : TheoryAttribute
{
}

public sealed class ShopFactDiscoverer(IMessageSink sink) : IXunitTestCaseDiscoverer
{
    private readonly FactDiscoverer _discoverer = new(sink);

    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo attribute) =>
        Skipped.Of(sink, options, method) ?? _discoverer.Discover(options, method, attribute);
}

public sealed class ShopTheoryDiscoverer(IMessageSink sink) : IXunitTestCaseDiscoverer
{
    private readonly TheoryDiscoverer _discoverer = new(sink);

    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions options, ITestMethod method, IAttributeInfo attribute) =>
        Skipped.Of(sink, options, method) ?? _discoverer.Discover(options, method, attribute);
}

internal static class Skipped
{
    public static IXunitTestCase[]? Of(IMessageSink sink, ITestFrameworkDiscoveryOptions options, ITestMethod method) =>
        NeedsServerAttribute.SkipReason(method.TestClass.Class) is { } reason
            ? new IXunitTestCase[]
            {
                new XunitSkippedDataRowTestCase(sink, options.MethodDisplayOrDefault(), options.MethodDisplayOptionsOrDefault(), method, reason),
            }
            : null;
}
