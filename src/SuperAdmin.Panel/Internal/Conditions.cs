using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace SuperAdmin.Panel.Internal;

internal enum FilterKind
{
    Like,
    StartsWith,
    EndsWith,
    Equal,
    NotEqual,
    In,
    NotIn,
    Between,
    Above,
    Below,
    Day,
    Month,
    Year,
    Time,
    Group,
    Where,
}

/// <summary>Builds conditions that every EF Core provider can translate. Values become SQL parameters.</summary>
internal static class Conditions
{
    private static readonly MethodInfo ToLower = typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;

    private static readonly MethodInfo[] Orders = typeof(Queryable).GetMethods()
        .Where(m => m.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending)
                    && m.GetParameters().Length == 2)
        .ToArray();

    private sealed class Holder<TValue>(object? value)
    {
        public readonly TValue? Value = (TValue?)value;
    }

    /// <summary>A value as a local variable of a query holds it, so EF Core sends it as a parameter.</summary>
    public static Expression Value(object? value, Type type)
    {
        var holder = Activator.CreateInstance(typeof(Holder<>).MakeGenericType(type), new[] { value })!;
        return Expression.Field(Expression.Constant(holder), "Value");
    }

    /// <summary>One of the conditions, as a balanced tree: a long chain would be too deep to translate.</summary>
    public static Expression Any(IReadOnlyList<Expression> conditions) => Join(conditions, 0, conditions.Count, Expression.OrElse);

    public static Expression All(IReadOnlyList<Expression> conditions) => Join(conditions, 0, conditions.Count, Expression.AndAlso);

    private static Expression Join(IReadOnlyList<Expression> parts, int from, int to, Func<Expression, Expression, Expression> join)
    {
        if (to - from == 1)
        {
            return parts[from];
        }

        var middle = (from + to) / 2;
        return join(Join(parts, from, middle, join), Join(parts, middle, to, join));
    }

    /// <summary>True when the database can't sort decimal values: SQLite before EF Core 10.</summary>
    public static bool SortsDecimalsAsDouble(Microsoft.EntityFrameworkCore.DbContext database) =>
        database.Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite"
        && typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly.GetName().Version!.Major < 10;

    public static IOrderedQueryable<T> Order<T>(IOrderedQueryable<T>? ordered, IQueryable<T> rows, LambdaExpression by, bool descending, bool decimalAsDouble = false)
    {
        if (decimalAsDouble && (by.ReturnType == typeof(decimal) || by.ReturnType == typeof(decimal?)))
        {
            var target = by.ReturnType == typeof(decimal) ? typeof(double) : typeof(double?);
            by = Expression.Lambda(Expression.Convert(by.Body, target), by.Parameters);
        }

        var name = (ordered is null ? nameof(Queryable.OrderBy) : nameof(Queryable.ThenBy)) + (descending ? "Descending" : "");
        var method = Orders.Single(m => m.Name == name).MakeGenericMethod(typeof(T), by.ReturnType);
        return (IOrderedQueryable<T>)method.Invoke(null, new object[] { ordered ?? rows, by })!;
    }

    public static Expression Contains(Expression text, string value, string method = nameof(string.Contains)) =>
        Expression.Call(
            Expression.Call(text, ToLower),
            typeof(string).GetMethod(method, new[] { typeof(string) })!,
            Value(value.ToLowerInvariant(), typeof(string)));

    /// <summary>The condition of a filter with one value, or a problem for the admin.</summary>
    public static Expression? For(FilterKind kind, Expression field, IProperty? property, string text, out string problem)
    {
        problem = "";
        var type = field.Type;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        switch (kind)
        {
            case FilterKind.Like:
                return Contains(field, text);
            case FilterKind.StartsWith or FilterKind.EndsWith:
                return Contains(field, text, kind.ToString());
            case FilterKind.Day or FilterKind.Month or FilterKind.Year:
                var most = kind == FilterKind.Day ? 31 : kind == FilterKind.Month ? 12 : 9999;
                if (!int.TryParse(text, out var number) || number < 1 || number > most)
                {
                    problem = $"Enter a whole number from 1 to {most}.";
                    return null;
                }

                return WithValue(field, date => Expression.Equal(Expression.Property(date, kind.ToString()), Value(number, typeof(int))));
            case FilterKind.Time:
                if (!TimeOnly.TryParse(text, out var time))
                {
                    problem = "Enter a time.";
                    return null;
                }

                time = new TimeOnly(time.Hour, time.Minute);
                if (target == typeof(TimeOnly))
                {
                    // Not every provider reads the hour of a time, but all compare times.
                    var from = Expression.GreaterThanOrEqual(field, Value(time, type));
                    return time.AddMinutes(1) is var next && next > time ? Expression.AndAlso(from, Expression.LessThan(field, Value(next, type))) : from;
                }

                return WithValue(field, at => Expression.AndAlso(
                    Expression.Equal(Expression.Property(at, "Hour"), Value(time.Hour, typeof(int))),
                    Expression.Equal(Expression.Property(at, "Minute"), Value(time.Minute, typeof(int)))));
        }

        if (!ValueText.TryParse(type, text, out var value, out problem) || value is null)
        {
            return null;
        }

        // A day of a field with a time is everything from its start to the start of the next day.
        if (target == typeof(DateTime) || target == typeof(DateTimeOffset))
        {
            var (from, to) = Day(value, property);
            Expression start = Value(from, type), end = Value(to, type);
            return kind switch
            {
                FilterKind.Equal => Expression.AndAlso(Expression.GreaterThanOrEqual(field, start), Expression.LessThan(field, end)),
                FilterKind.NotEqual => Expression.Not(Expression.AndAlso(Expression.GreaterThanOrEqual(field, start), Expression.LessThan(field, end))) is var not && type != target
                    ? Expression.OrElse(Expression.Equal(field, Expression.Constant(null, type)), not)
                    : not,
                FilterKind.Above => Expression.GreaterThanOrEqual(field, end),
                FilterKind.Below => Expression.LessThan(field, start),
                _ => null,
            };
        }

        var wanted = Value(value, type);
        return kind switch
        {
            FilterKind.Equal => Expression.Equal(field, wanted),
            FilterKind.NotEqual => Expression.NotEqual(field, wanted), // EF Core keeps the rows without a value, as C# does
            FilterKind.Above => Expression.GreaterThan(field, wanted),
            FilterKind.Below => Expression.LessThan(field, wanted),
            _ => null,
        };
    }

    /// <summary>From one value up to and including another. Either text may be empty.</summary>
    public static Expression? Between(Expression field, IProperty? property, string from, string to, out string problem)
    {
        problem = "";
        var type = field.Type;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        var parts = new List<Expression>(2);
        if (from.Length > 0)
        {
            if (!ValueText.TryParse(type, from, out var value, out problem))
            {
                return null;
            }

            parts.Add(Expression.GreaterThanOrEqual(field, Value(IsMoment(target) ? Day(value!, property).From : value, type)));
        }

        if (to.Length > 0)
        {
            if (!ValueText.TryParse(type, to, out var value, out problem))
            {
                return null;
            }

            parts.Add(IsMoment(target)
                ? Expression.LessThan(field, Value(Day(value!, property).To, type))
                : Expression.LessThanOrEqual(field, Value(value, type)));
        }

        return parts.Count == 0 ? Expression.Constant(true) : All(parts);
    }

    private static bool IsMoment(Type type) => type == typeof(DateTime) || type == typeof(DateTimeOffset);

    private static (object From, object To) Day(object value, IProperty? property)
    {
        if (value is DateTimeOffset moment)
        {
            var from = new DateTimeOffset(moment.UtcDateTime.Date, TimeSpan.Zero);
            return (from, NextDay(from.UtcDateTime) is var next ? new DateTimeOffset(next, TimeSpan.Zero) : from);
        }

        var day = (DateTime)FitKind(((DateTime)value).Date, property)!;
        return (day, NextDay(day));
    }

    /// <summary>PostgreSQL wants UTC for "timestamp with time zone", and anything but UTC for "timestamp without time zone".</summary>
    public static object? FitKind(object? value, IProperty? property)
    {
        if (value is not DateTime moment)
        {
            return value;
        }

        var store = (property?.FindTypeMapping() as RelationalTypeMapping)?.StoreType ?? "";
        var isUtc = store.Contains("with time zone", StringComparison.OrdinalIgnoreCase) || store.Equals("timestamptz", StringComparison.OrdinalIgnoreCase);
        return DateTime.SpecifyKind(moment, isUtc ? DateTimeKind.Utc : DateTimeKind.Unspecified);
    }

    private static DateTime NextDay(DateTime day) => day.Date == DateTime.MaxValue.Date ? day : day.AddDays(1);

    private static Expression WithValue(Expression field, Func<Expression, Expression> condition) =>
        Nullable.GetUnderlyingType(field.Type) is null
            ? condition(field)
            : Expression.AndAlso(Expression.NotEqual(field, Expression.Constant(null, field.Type)), condition(Expression.Property(field, "Value")));
}

/// <summary>Puts one parameter in place of another, to join expressions of the same row.</summary>
internal sealed class Rebind(ParameterExpression from, Expression to) : ExpressionVisitor
{
    public static Expression Body(LambdaExpression lambda, Expression row) => new Rebind(lambda.Parameters[0], row).Visit(lambda.Body);

    protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
}
