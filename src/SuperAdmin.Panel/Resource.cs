using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using SuperAdmin.Panel.Internal;
using SuperAdmin.Rbac.History;

namespace SuperAdmin.Panel;

/// <summary>The admin pages of one entity. Derive from <see cref="Resource{TEntity, TContext}"/>.</summary>
public abstract class PanelResource
{
    private protected PanelResource()
    {
    }

    /// <summary>Checks the pages against the model of the DbContext and maps their endpoints.</summary>
    internal abstract void Map(IEndpointRouteBuilder endpoints, ResourceInfo info, IServiceProvider scope);
}

/// <summary>
/// The admin pages of one entity:
/// <code>
/// public sealed class PostResource : Resource&lt;Post, BlogDbContext&gt;
/// {
///     protected override void Grid(Grid&lt;Post&gt; grid)
///     {
///         grid.Column(p => p.Title).Sortable().Searchable();
///         grid.Column(p => p.Published).Switch();
///     }
/// }
/// </code>
/// Register it with <c>AddSuperAdminPanel(panel => panel.Resource&lt;PostResource&gt;("posts", "Posts"))</c>.
/// One instance serves all requests, so take services from the <see cref="PanelContext"/> and not from the constructor.
/// </summary>
/// <typeparam name="TEntity">The entity.</typeparam>
/// <typeparam name="TContext">Your DbContext, registered with <c>AddDbContext</c> or <c>AddDbContextFactory</c>.</typeparam>
public abstract class Resource<TEntity, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] TContext> : PanelResource
    where TEntity : class
    where TContext : DbContext
{
    /// <summary>
    /// The property that holds the id of the admin user a row belongs to, an <c>int</c> or a <c>long</c>:
    /// <code>protected override Expression&lt;Func&lt;Order, object?&gt;&gt; Owner => o => o.SellerId;</code>
    /// While the user hierarchy is on, an admin then works with their own rows and those of the users below them, on every page of the
    /// resource. Administrators work with all rows. A new row belongs to the admin who makes it.
    /// </summary>
    protected virtual Expression<Func<TEntity, object?>>? Owner => null;

    /// <summary>Whether the change history keeps the changes of this resource. Override it with false for rows that are not worth it.</summary>
    protected virtual bool KeepsHistory => true;

    /// <summary>Describes the list. Without it, the list shows the fields of the entity.</summary>
    protected virtual void Grid(Grid<TEntity> grid)
    {
    }

    /// <summary>
    /// Describes the create and edit pages. Without it, the resource has none, and the list links to the pages that
    /// <c>grid.CreateUrl</c> and <c>grid.EditUrl</c> name, if any.
    /// </summary>
    protected virtual void Form(Form<TEntity> form)
    {
    }

    /// <summary>
    /// Describes the detail page of a row, at <c>/admin/posts/{id}</c>. Without it, the page shows the columns of the list and
    /// the inputs of the form.
    /// </summary>
    protected virtual void Show(Show<TEntity> show)
    {
    }

    /// <summary>
    /// Shows the rows as a tree that the admin orders by dragging, in place of the list. A row names its parent in a property
    /// such as <c>ParentId</c>, and its place among its siblings in a property such as <c>Order</c>.
    /// </summary>
    protected virtual void Tree(Tree<TEntity> tree)
    {
    }

    /// <summary>
    /// Runs before a row is saved, from its form or from a change in the list. What it changes on the DbContext is saved with the row.
    /// <see cref="PanelContext.IsNew"/> tells a new row. Throw a <see cref="PanelRefusedException"/> to stop the change and show the admin why.
    /// </summary>
    protected virtual Task SavingAsync(TEntity row, PanelContext context) => Task.CompletedTask;

    /// <summary>Runs after a row is saved, from its form or from a change in the list.</summary>
    protected virtual Task SavedAsync(TEntity row, PanelContext context) => Task.CompletedTask;

    /// <summary>
    /// Runs before rows are deleted. What it changes on the DbContext is saved with them.
    /// Throw a <see cref="PanelRefusedException"/> to keep the rows and show the admin why.
    /// </summary>
    protected virtual Task DeletingAsync(IReadOnlyList<TEntity> rows, PanelContext context) => Task.CompletedTask;

    /// <summary>Runs after rows are deleted, for example to delete their files.</summary>
    protected virtual Task DeletedAsync(IReadOnlyList<TEntity> rows, PanelContext context) => Task.CompletedTask;

    /// <summary>Deletes the rows. Override it to mark them as deleted instead. The panel saves the changes.</summary>
    protected virtual void Remove(TContext database, IReadOnlyList<TEntity> rows) => database.RemoveRange(rows);

    internal override void Map(IEndpointRouteBuilder endpoints, ResourceInfo info, IServiceProvider scope)
    {
        if (scope.GetService(typeof(TContext)) is not TContext database)
        {
            throw new InvalidOperationException($"{typeof(TContext).Name} is not registered. Add it with AddDbContext or AddDbContextFactory.");
        }

        var entity = database.Model.FindEntityType(typeof(TEntity))
                     ?? throw new InvalidOperationException($"{typeof(TEntity).Name} is not an entity of {typeof(TContext).Name}.");
        info = info with { KeepsHistory = KeepsHistory };
        var owner = Owner is { } property ? new RowOwner<TEntity>(entity, property) : null;
        var grid = new Grid<TEntity>(entity);
        Grid(grid);
        if (owner is not null)
        {
            grid.Query(owner.Only);
        }

        var form = new Form<TEntity>(entity);
        Form(form);
        var hasForm = form.Items.Count > 0;
        if (hasForm)
        {
            form.Check();
            if (form.CanCreate && typeof(TEntity).GetConstructor(Type.EmptyTypes) is null)
            {
                throw new InvalidOperationException($"{typeof(TEntity).Name} needs a public constructor without parameters for the create page, or call form.DisableCreate().");
            }

            // The list links to the form, unless the application named other pages.
            if (form.CanCreate && grid.NewUrl is null)
            {
                grid.CreateUrl(info.Path + "/create");
            }

            if (form.CanEdit && grid.RowEditUrl is null && grid.Keys.Exist)
            {
                grid.EditUrl(row => FormEndpoints<TEntity, TContext>.EditPath(info, grid.Keys.Of(row)));
            }
        }

        Tree<TEntity>? tree = null;
        if (Overrides(nameof(Tree)))
        {
            tree = new Tree<TEntity>(entity);
            Tree(tree);
            if (owner is not null)
            {
                tree.Query(owner.Only);
            }

            tree.Complete();
        }

        form.BindTree(tree);
        grid.Complete();

        // Each row has a detail page, unless the entity has no key to find it by.
        Show<TEntity>? show = null;
        if (grid.Keys.Exist)
        {
            show = new Show<TEntity>(entity);
            if (Overrides(nameof(Show)))
            {
                Show(show);
                show.Check();
            }
            else
            {
                show.Default(grid, hasForm ? form : null);
            }

            if (grid.RowShowUrl is null)
            {
                grid.ShowUrl(row => PanelSite.ShowPath(info, grid.Keys.Of(row)));
            }
        }

        if (KeepsHistory && entity.GetSchemaQualifiedTableName() is { } table && scope.GetService(typeof(IChangeHistory)) is IChangeHistory history)
        {
            history.Describe(typeof(TContext), table, info.Title, show is null ? null : info.Path + "/{id}");
        }

        var hooks = new Hooks(this, owner);
        new ListEndpoints<TEntity, TContext>(info, grid, hooks, tree).Map(endpoints);
        if (tree is not null)
        {
            new TreeEndpoints<TEntity, TContext>(info, grid, tree, show is not null, hasForm && form.CanEdit).Map(endpoints);
        }

        if (hasForm)
        {
            new FormEndpoints<TEntity, TContext>(info, grid, form, hooks, show is not null).Map(endpoints);
        }

        if (show is not null)
        {
            new ShowEndpoints<TEntity, TContext>(info, grid, show, hasForm && form.CanEdit).Map(endpoints);
        }
    }

    /// <summary>Whether the class of the resource overrides a method that describes a page.</summary>
    private bool Overrides(string name)
    {
        for (var at = GetType(); at is not null && at != typeof(Resource<TEntity, TContext>); at = at.BaseType)
        {
            if (at.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } method && method.GetBaseDefinition() != method)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Opens the protected methods to the endpoints.</summary>
    internal sealed class Hooks(Resource<TEntity, TContext> resource, RowOwner<TEntity>? owner)
    {
        public async Task SavingAsync(TEntity row, PanelContext context)
        {
            if (context.IsNew)
            {
                owner?.Give(row, context);
            }

            await resource.SavingAsync(row, context);
            owner?.Check(row, context);
        }

        public Task SavedAsync(TEntity row, PanelContext context) => resource.SavedAsync(row, context);

        public Task DeletingAsync(IReadOnlyList<TEntity> rows, PanelContext context) => resource.DeletingAsync(rows, context);

        public Task DeletedAsync(IReadOnlyList<TEntity> rows, PanelContext context) => resource.DeletedAsync(rows, context);

        public void Remove(TContext database, IReadOnlyList<TEntity> rows) => resource.Remove(database, rows);
    }
}
