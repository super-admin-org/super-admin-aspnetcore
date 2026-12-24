using System.Globalization;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>The property that names the admin user of a row. The user hierarchy decides whose rows an admin reaches.</summary>
internal sealed class RowOwner<T>
    where T : class
{
    public const string Denied = "You may only give rows to yourself or to the users below you.";

    /// <summary>Oracle takes at most 1000 values in a list.</summary>
    private const int MostInList = 500;

    private readonly ValuePath<T> _path;

    public RowOwner(IEntityType entity, Expression<Func<T, object?>> owner)
    {
        _path = ValuePath<T>.Of(entity, owner);
        if (!_path.IsOwn || !Fits(_path.Property!.ClrType) || _path.Property.PropertyInfo is not { CanWrite: true })
        {
            throw new InvalidOperationException($"\"{owner.Body}\" can't be the owner of a row: name a property of {typeof(T).Name} that holds the id of an admin user, of the type int or long.");
        }
    }

    /// <summary>A new row belongs to the admin who makes it, unless the form named another user.</summary>
    public void Give(T row, PanelContext context)
    {
        if (IdOf(row) is null or 0)
        {
            var property = _path.Property!;
            property.PropertyInfo!.SetValue(row, Convert.ChangeType(context.User.UserId, Kind(property.ClrType), CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Refuses to save a row that the admin would not reach any more.</summary>
    public void Check(T row, PanelContext context)
    {
        if (context.User.RowOwnerIds is { } owners && !(IdOf(row) is { } id and <= int.MaxValue and >= int.MinValue && owners.Contains((int)id)))
        {
            throw new PanelRefusedException(Denied);
        }
    }

    public IQueryable<T> Only(IQueryable<T> rows, PanelContext context) => Only(rows, _path.Expression, context);

    /// <summary>The rows whose owner is the admin or, with "Inherit list rows", a user below. Every row when nothing limits the admin.</summary>
    public static IQueryable<T> Only(IQueryable<T> rows, LambdaExpression owner, PanelContext context)
    {
        if (context.User.RowOwnerIds is not { } owners)
        {
            return rows;
        }

        var body = owner.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert } convert && convert.Type == typeof(object))
        {
            body = convert.Operand;
        }

        if (!Fits(body.Type))
        {
            throw new InvalidOperationException($"\"{owner.Body}\" can't be the owner of a row: it must be the id of an admin user, of the type int or long.");
        }

        var conditions = new List<Expression>();
        foreach (var ids in owners.Order().Chunk(MostInList))
        {
            var values = Array.CreateInstance(body.Type, ids.Length);
            for (var i = 0; i < ids.Length; i++)
            {
                values.SetValue(Convert.ChangeType(ids[i], Kind(body.Type), CultureInfo.InvariantCulture), i);
            }

            conditions.Add(ids.Length == 1
                ? Expression.Equal(body, Conditions.Value(values.GetValue(0), body.Type))
                : Expression.Call(typeof(Enumerable), nameof(Enumerable.Contains), new[] { body.Type },
                    Conditions.Value(values, typeof(IEnumerable<>).MakeGenericType(body.Type)), body));
        }

        return conditions.Count == 0 ? rows.Where(_ => false) : rows.Where(Expression.Lambda<Func<T, bool>>(Conditions.Any(conditions), owner.Parameters));
    }

    private long? IdOf(T row) => _path.Read(row) is { } value ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : null;

    private static Type Kind(Type type) => Nullable.GetUnderlyingType(type) ?? type;

    private static bool Fits(Type type) => Kind(type) == typeof(int) || Kind(type) == typeof(long);
}
