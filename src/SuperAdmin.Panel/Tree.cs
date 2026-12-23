using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using SuperAdmin.Panel.Internal;

namespace SuperAdmin.Panel;

/// <summary>
/// Shows the rows as a tree in place of the list, for an entity whose rows have a parent, such as categories. The admin drags rows to
/// order them or to put them below another row, then saves.
/// <code>
/// protected override void Tree(Tree&lt;Category&gt; tree) => tree.MaxDepth(3);
/// protected override void Form(Form&lt;Category&gt; form)
/// {
///     form.TreeParent(c => c.ParentId, "Parent");
///     form.Text(c => c.Name);
/// }
/// </code>
/// The tree uses the properties <c>ParentId</c>, <c>Order</c> (or <c>Position</c>, <c>SortOrder</c>) and <c>Title</c> (or <c>Name</c>), unless
/// <see cref="Parent"/>, <see cref="Order"/> and <see cref="Title"/> name others. A top row has the parent null, or 0 when the property
/// can't be null.
/// </summary>
public sealed class Tree<T>
    where T : class
{
    private readonly IEntityType _entity;
    private PropertyInfo? _parent;
    private PropertyInfo? _order;
    private Expression<Func<T, string?>>? _title;

    internal Tree(IEntityType entity)
    {
        _entity = entity;
        Keys = new RowKeys<T>(entity);
    }

    internal RowKeys<T> Keys { get; }

    internal IProperty ParentProperty { get; private set; } = null!;

    internal IProperty OrderProperty { get; private set; } = null!;

    internal IProperty KeyProperty { get; private set; } = null!;

    internal Func<T, string?> TitleOf { get; private set; } = null!;

    /// <summary>The parent of a top row: null, or the default value of the parent's type.</summary>
    internal object? Top { get; private set; }

    internal Func<T, object?>? BranchContent { get; private set; }

    internal List<Func<IQueryable<T>, PanelContext, IQueryable<T>>> Queries { get; } = new();

    internal List<string> Includes { get; } = new();

    internal int? Depth { get; private set; }

    internal bool CanCreate { get; private set; } = true;

    internal bool CanSave { get; private set; } = true;

    internal bool CanRefresh { get; private set; } = true;

    /// <summary>The property that holds the key of the parent row.</summary>
    public Tree<T> Parent<TKey>(Expression<Func<T, TKey>> field)
    {
        _parent = Member(field, nameof(Parent));
        return this;
    }

    /// <summary>The whole number that orders the rows below one parent.</summary>
    public Tree<T> Order<TNumber>(Expression<Func<T, TNumber>> field)
    {
        _order = Member(field, nameof(Order));
        return this;
    }

    /// <summary>The text of a row in the tree and in the menu of <c>TreeParent</c>.</summary>
    public Tree<T> Title(Expression<Func<T, string?>> field)
    {
        _title = field ?? throw new ArgumentNullException(nameof(field));
        return this;
    }

    /// <summary>
    /// What each row shows in place of its title: text, which is escaped, an <c>IHtmlContent</c>, which is not, or a <see cref="PanelWidget"/>.
    /// Load the relationships that it reads with <see cref="Include"/>.
    /// </summary>
    public Tree<T> Branch(Func<T, object?> content)
    {
        BranchContent = content ?? throw new ArgumentNullException(nameof(content));
        return this;
    }

    /// <summary>Limits the rows, such as to the categories of one shop. Rows that it leaves out can't be moved.</summary>
    public Tree<T> Query(Func<IQueryable<T>, IQueryable<T>> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        Queries.Add((rows, _) => query(rows));
        return this;
    }

    /// <summary>Limits the rows for the request, such as to the shop of the admin.</summary>
    public Tree<T> Query(Func<IQueryable<T>, PanelContext, IQueryable<T>> query)
    {
        Queries.Add(query ?? throw new ArgumentNullException(nameof(query)));
        return this;
    }

    /// <summary>Loads a relationship that <see cref="Branch"/> reads, such as <c>c => c.Products</c>.</summary>
    public Tree<T> Include(Expression<Func<T, object?>> relationship)
    {
        ArgumentNullException.ThrowIfNull(relationship);
        var found = IncludeFinder.Find(_entity, relationship);
        if (found.Count == 0)
        {
            throw new InvalidOperationException($"\"{relationship.Body}\" is not a relationship of {typeof(T).Name}.");
        }

        Includes.AddRange(found.Where(f => !Includes.Contains(f)));
        return this;
    }

    /// <summary>Refuses an order with rows more than this many levels deep. 1 keeps every row at the top.</summary>
    public Tree<T> MaxDepth(int depth)
    {
        Depth = depth >= 1 ? depth : throw new ArgumentOutOfRangeException(nameof(depth), "The depth is 1 or more.");
        return this;
    }

    /// <summary>Hides the New button.</summary>
    public Tree<T> DisableCreate()
    {
        CanCreate = false;
        return this;
    }

    /// <summary>Keeps the order as it is: no dragging, no Save.</summary>
    public Tree<T> DisableSave()
    {
        CanSave = false;
        return this;
    }

    /// <summary>Hides the Refresh button.</summary>
    public Tree<T> DisableRefresh()
    {
        CanRefresh = false;
        return this;
    }

    /// <summary>Finds the default properties and checks their types.</summary>
    internal void Complete()
    {
        if (_entity.FindPrimaryKey()?.Properties is not [{ PropertyInfo: not null } key])
        {
            throw new InvalidOperationException($"A tree needs a primary key of one property on {typeof(T).Name}.");
        }

        KeyProperty = key;
        ParentProperty = Mapped(_parent ?? Find("ParentId", "ParentID") ?? throw Missing("a parent", "Parent(c => c.ParentId)"), "parent");
        var keyType = Nullable.GetUnderlyingType(key.ClrType) ?? key.ClrType;
        var parentType = ParentProperty.ClrType;
        if ((Nullable.GetUnderlyingType(parentType) ?? parentType) != keyType)
        {
            throw new InvalidOperationException($"The parent \"{ParentProperty.Name}\" is {ValueText.TypeName(parentType)}, but the key of {typeof(T).Name} is {ValueText.TypeName(key.ClrType)}.");
        }

        Top = ParentProperty.IsNullable || !parentType.IsValueType ? null : Activator.CreateInstance(parentType);
        OrderProperty = Mapped(_order ?? Find("Order", "Position", "SortOrder") ?? throw Missing("an order", "Order(c => c.Position)"), "order");
        if (!ValueText.IsWhole(OrderProperty.ClrType) || Nullable.GetUnderlyingType(OrderProperty.ClrType) is not null)
        {
            throw new InvalidOperationException($"The order \"{OrderProperty.Name}\" is {ValueText.TypeName(OrderProperty.ClrType)}. It must be a whole number that can't be null, such as int.");
        }

        if (_title is null)
        {
            var title = Find("Title", "Name") ?? throw Missing("a title", "Title(c => c.Name)");
            if (title.PropertyType != typeof(string))
            {
                throw new InvalidOperationException($"The title \"{title.Name}\" is not a text. Name one with Title(c => ...).");
            }

            var row = Expression.Parameter(typeof(T), "row");
            _title = Expression.Lambda<Func<T, string?>>(Expression.Property(row, title), row);
        }

        TitleOf = _title.Compile();
    }

    private IProperty Mapped(PropertyInfo member, string what) =>
        _entity.FindProperty(member.Name) is { } property && property.PropertyInfo is not null
            ? property
            : throw new InvalidOperationException($"The {what} \"{member.Name}\" of the tree is not a column of {typeof(T).Name}.");

    private static PropertyInfo? Find(params string[] names) =>
        names.Select(n => typeof(T).GetProperty(n, BindingFlags.Public | BindingFlags.Instance)).FirstOrDefault(p => p is not null && p.CanWrite);

    private static InvalidOperationException Missing(string what, string example) =>
        new($"The tree can't find {what} on {typeof(T).Name}. Name it with {example}.");

    private static PropertyInfo Member(LambdaExpression field, string option) =>
        field?.Body is MemberExpression { Member: PropertyInfo property } member && member.Expression == field.Parameters[0]
            ? property
            : throw new InvalidOperationException($"{option} needs a property of {typeof(T).Name}.");
}
