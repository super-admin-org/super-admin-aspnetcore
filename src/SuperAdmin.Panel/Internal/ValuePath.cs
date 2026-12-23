using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;

namespace SuperAdmin.Panel.Internal;

/// <summary>
/// The value of a column or a filter: how to read it from a row, how to use it in a query, and the relationships it needs.
/// </summary>
internal sealed class ValuePath<T>
    where T : class
{
    private ValuePath(LambdaExpression expression, string? path, MemberInfo? member, IProperty? property, IReadOnlyList<string> includes, Func<T, object?> read)
    {
        Expression = expression;
        Path = path;
        Member = member;
        Property = property;
        Includes = includes;
        Read = read;
    }

    public LambdaExpression Expression { get; }

    /// <summary>The names of the members, such as <c>Category.Name</c>, or null for an expression that does more than read one.</summary>
    public string? Path { get; }

    /// <summary>The last member of the path.</summary>
    public MemberInfo? Member { get; }

    /// <summary>The database column behind the value, or null. Only such a value can be sorted, searched and filtered.</summary>
    public IProperty? Property { get; }

    /// <summary>The value is a column of the entity itself, so a cell can change it.</summary>
    public bool IsOwn => Property is not null && !Path!.Contains('.');

    /// <summary>The relationships that the list must load to read the value.</summary>
    public IReadOnlyList<string> Includes { get; }

    public Func<T, object?> Read { get; }

    /// <summary>
    /// The heading when the application gives none. <c>Category.Name</c> becomes "Category", since the name is what the
    /// admin knows a category by; another field of it becomes "Category code".
    /// </summary>
    public string Title()
    {
        if (Member is null)
        {
            throw new InvalidOperationException($"\"{Expression.Body}\" is not a plain field, so it needs a title.");
        }

        var parts = Path!.Split('.');
        return parts.Length == 1 ? ValueText.TitleOf(Member)
            : Member.Name is "Name" or "Title" ? ValueText.Words(parts[^2])
            : ValueText.Words(parts[^2]) + " " + ValueText.TitleOf(Member).ToLowerInvariant();
    }

    public static ValuePath<T> Of(IEntityType entity, LambdaExpression expression)
    {
        var includes = IncludeFinder.Find(entity, expression);
        var members = Members(expression);
        if (members is null)
        {
            return new ValuePath<T>(expression, null, null, null, includes, Compile(expression));
        }

        ITypeBase? type = entity;
        IProperty? property = null;
        for (var i = 0; i < members.Count && type is not null; i++)
        {
            var name = members[i].Name;
            if (i == members.Count - 1)
            {
                property = type.FindProperty(name);
                break;
            }

            type = (type as IEntityType)?.FindNavigation(name)?.TargetEntityType ?? (ITypeBase?)type.FindComplexProperty(name)?.ComplexType;
        }

        var path = string.Join('.', members.Select(m => m.Name));
        return new ValuePath<T>(expression, path, members[^1], property, includes, CompilePath(members));
    }

    /// <summary><c>p => p.Category.Name</c> gives Category and Name. Null for any other expression.</summary>
    private static List<MemberInfo>? Members(LambdaExpression expression)
    {
        var members = new List<MemberInfo>();
        var body = Unwrap(expression.Body);
        while (body is MemberExpression { Expression: { } inner } member)
        {
            if (Nullable.GetUnderlyingType(inner.Type) is not null)
            {
                return null; // .Value or .HasValue
            }

            members.Insert(0, member.Member);
            body = Unwrap(inner);
        }

        return body is ParameterExpression && members.Count > 0 ? members : null;
    }

    private static Expression Unwrap(Expression e) => e is UnaryExpression { NodeType: ExpressionType.Convert } convert ? Unwrap(convert.Operand) : e;

    /// <summary>Reads the members one by one, and gives null when one on the way is null.</summary>
    private static Func<T, object?> CompilePath(List<MemberInfo> members)
    {
        var row = System.Linq.Expressions.Expression.Parameter(typeof(T), "row");
        return System.Linq.Expressions.Expression.Lambda<Func<T, object?>>(Read(row, 0), row).Compile();

        Expression Read(Expression from, int index)
        {
            var owner = members[index].DeclaringType!;
            var value = System.Linq.Expressions.Expression.MakeMemberAccess(
                owner.IsAssignableFrom(from.Type) ? from : System.Linq.Expressions.Expression.Convert(from, owner), members[index]);
            if (index == members.Count - 1)
            {
                return System.Linq.Expressions.Expression.Convert(value, typeof(object));
            }

            if (value.Type.IsValueType)
            {
                return Read(value, index + 1);
            }

            var step = System.Linq.Expressions.Expression.Variable(value.Type);
            return System.Linq.Expressions.Expression.Block(
                typeof(object),
                new[] { step },
                System.Linq.Expressions.Expression.Assign(step, value),
                System.Linq.Expressions.Expression.Condition(
                    System.Linq.Expressions.Expression.ReferenceEqual(step, System.Linq.Expressions.Expression.Constant(null)),
                    System.Linq.Expressions.Expression.Constant(null, typeof(object)),
                    Read(step, index + 1)));
        }
    }

    private static Func<T, object?> Compile(LambdaExpression expression)
    {
        var read = System.Linq.Expressions.Expression.Lambda<Func<T, object?>>(
            System.Linq.Expressions.Expression.Convert(expression.Body, typeof(object)), expression.Parameters).Compile();
        return row =>
        {
            try
            {
                return read(row);
            }
            catch (NullReferenceException)
            {
                return null; // p => p.Category!.Name.ToUpper() of a row without a category
            }
        };
    }
}

/// <summary>Finds the relationships that an expression reads, as EF Core's <c>Include</c> names them, such as <c>Orders.Customer</c>.</summary>
internal sealed class IncludeFinder : ExpressionVisitor
{
    private readonly Dictionary<ParameterExpression, (string Path, IEntityType Type)> _scope = new();
    private readonly List<string> _found = new();

    public static IReadOnlyList<string> Find(IEntityType entity, LambdaExpression expression)
    {
        var finder = new IncludeFinder();
        finder._scope[expression.Parameters[0]] = ("", entity);
        finder.Visit(expression.Body);
        return finder._found;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (Resolve(node) is null && node.Expression is not null)
        {
            Visit(node.Expression);
        }

        return node;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (Resolve(node) is null)
        {
            Visit(node.Object);
            foreach (var argument in node.Arguments)
            {
                Visit(argument);
            }
        }

        return node;
    }

    private (string Path, IEntityType Type)? Resolve(Expression? node)
    {
        switch (node)
        {
            case ParameterExpression parameter:
                return _scope.TryGetValue(parameter, out var known) ? known : null;
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.Quote } unary:
                return Resolve(unary.Operand);
            case MemberExpression member when Resolve(member.Expression) is { } from:
                INavigationBase? navigation = (INavigationBase?)from.Type.FindNavigation(member.Member.Name) ?? from.Type.FindSkipNavigation(member.Member.Name);
                if (navigation is null)
                {
                    return null;
                }

                var path = from.Path.Length == 0 ? navigation.Name : from.Path + "." + navigation.Name;
                if (!navigation.TargetEntityType.IsOwned() && !_found.Contains(path))
                {
                    _found.Add(path);
                }

                return (path, navigation.TargetEntityType);
            case MethodCallExpression call when (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(Queryable))
                                                && call.Arguments.Count > 0 && Resolve(call.Arguments[0]) is { } source:
                foreach (var argument in call.Arguments.Skip(1))
                {
                    if (argument is LambdaExpression { Parameters.Count: > 0 } lambda)
                    {
                        _scope[lambda.Parameters[0]] = source;
                        Visit(lambda.Body);
                    }
                    else
                    {
                        Visit(argument);
                    }
                }

                // Where, OrderBy, Take and First keep the rows. Select and Count give something else.
                return call.Type == source.Type.ClrType || ElementOf(call.Type) == source.Type.ClrType ? source : null;
            default:
                return null;
        }
    }

    private static Type? ElementOf(Type type) => type.IsGenericType ? type.GetGenericArguments()[0] : type.GetElementType();
}
