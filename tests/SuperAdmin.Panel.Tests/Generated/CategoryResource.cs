using Sample.Panel;
using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>
/// The admin pages of categories: the list, the detail page and the form.
/// Written by "superadmin make-resource Category". Change it as you like: see https://super-admin.org/dotnet/resources.
/// </summary>
public sealed class CategoryResource : Resource<Category, ShopDbContext>
{
    protected override void Grid(Grid<Category> grid)
    {
        grid.Column(c => c.Id).Sortable();
        grid.Column(c => c.Name).Sortable().Searchable();
        grid.Column(c => c.Position).Sortable();

        grid.Filter(filter =>
        {
            filter.Like(c => c.Name);
        });
    }

    protected override void Tree(Tree<Category> tree)
    {
        // The rows show as a tree in place of the list. The admin drags them, then presses Save order.
        tree.Parent(c => c.ParentId).Order(c => c.Position).Title(c => c.Name);
    }

    protected override void Show(Show<Category> show)
    {
        show.Field(c => c.Id);
        show.Field(c => c.Name);
        show.Field(c => c.ParentId);
        show.Field(c => c.Position);

        show.Many(c => c.Products, "Products", rows =>
        {
            rows.Column(p => p.Id).Sortable();
            rows.Column(p => p.Name).Sortable();
            rows.Column(p => p.Sku).Sortable();
            rows.Column(p => p.Price).Sortable();
            rows.Column(p => p.Stock).Sortable();
        });
    }

    protected override void Form(Form<Category> form)
    {
        form.Text(c => c.Name);
        form.TreeParent(c => c.ParentId);
    }
}
