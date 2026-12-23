using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>Writes the primary key of a row as text for a form, and finds rows by such texts.</summary>
internal sealed class RowKeys<T>
    where T : class
{
    /// <summary>No page shows more rows, so a longer list of keys was not sent by the panel.</summary>
    public const int Most = 1000;

    private readonly PropertyInfo[] _parts;

    public RowKeys(IEntityType entity)
    {
        var properties = entity.FindPrimaryKey()?.Properties;
        _parts = properties is null || properties.Any(p => p.PropertyInfo is null)
            ? Array.Empty<PropertyInfo>()
            : properties.Select(p => p.PropertyInfo!).ToArray();
    }

    /// <summary>False for an entity without a key, or with a key that the class has no property for: its rows can only be shown.</summary>
    public bool Exist => _parts.Length > 0;

    public string Of(T row) => string.Join(',', _parts.Select(p => Uri.EscapeDataString(ValueText.Write(p.GetValue(row)))));

    /// <summary>The condition for the rows with these keys, or null when one can't be a key.</summary>
    public Expression<Func<T, bool>>? Match(IReadOnlyCollection<string> keys)
    {
        if (!Exist || keys.Count is 0 or > Most)
        {
            return null;
        }

        var row = Expression.Parameter(typeof(T), "row");
        var rows = new List<Expression>(keys.Count);
        foreach (var key in keys)
        {
            var texts = key.Split(',');
            if (texts.Length != _parts.Length)
            {
                return null;
            }

            Expression? match = null;
            for (var i = 0; i < _parts.Length; i++)
            {
                if (!ValueText.TryParse(_parts[i].PropertyType, Uri.UnescapeDataString(texts[i]), out var value, out _))
                {
                    return null;
                }

                var part = Expression.Equal(Expression.Property(row, _parts[i]), Conditions.Value(value, _parts[i].PropertyType));
                match = match is null ? part : Expression.AndAlso(match, part);
            }

            rows.Add(match!);
        }

        return Expression.Lambda<Func<T, bool>>(Conditions.Any(rows), row);
    }

    /// <summary>Adds the key to the order, so rows with the same value keep their place from page to page.</summary>
    public IOrderedQueryable<T> ThenBy(IOrderedQueryable<T>? ordered, IQueryable<T> rows, bool descending)
    {
        foreach (var part in _parts)
        {
            var row = Expression.Parameter(typeof(T), "row");
            var by = Expression.Lambda(Expression.Property(row, part), row);
            ordered = Conditions.Order(ordered, rows, by, descending);
        }

        return ordered ?? rows.OrderBy(_ => 1);
    }
}
