using Sample.Panel;
using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>
/// The admin pages of products: the list, the detail page and the form.
/// Written by "superadmin make-resource Product". Change it as you like: see https://super-admin.org/dotnet/resources.
/// </summary>
public sealed class ProductResource : Resource<Product, ShopDbContext>
{
    protected override void Grid(Grid<Product> grid)
    {
        // The admin drags the rows into an order.
        grid.Sortable(p => p.Position);

        grid.Column(p => p.Id).Sortable();
        grid.Column(p => p.Name).Sortable().Searchable();
        grid.Column(p => p.Sku).Sortable().Searchable();
        grid.Column(p => p.Description).Sortable().Limit(60).Hide();
        grid.Column(p => p.Price).Sortable().Format("N2");
        grid.Column(p => p.Stock).Sortable();
        grid.Column(p => p.Status).Sortable().Label();
        grid.Column(p => p.Published).Sortable().Switch();
        grid.Column(p => p.Featured).Sortable().Switch();
        grid.Column(p => p.Category!.Name, "Category").Sortable().Hide();
        grid.Column(p => p.Photo).Sortable().Hide();
        grid.Column(p => p.Sizes).Label().Hide();
        grid.Column(p => p.Details).Sortable().Hide();
        grid.Column(p => p.ManualBytes).Sortable().Hide();
        grid.Column(p => p.Popularity).Sortable().Hide();
        grid.Column(p => p.CreatedAt).Sortable().Format("yyyy-MM-dd HH:mm").Hide();
        grid.Column(p => p.ReleasedOn).Sortable().Hide();
        grid.Column(p => p.Tags.Select(t => t.Name), "Tags").Label().Hide();

        grid.Filter(filter =>
        {
            filter.Like(p => p.Name);
            filter.In(p => p.Status);
            filter.Equal(p => p.Published);
            filter.Equal(p => p.Featured);
            filter.Equal(p => p.CategoryId, "Category")
                .Options(c => c.Get<ShopDbContext>().Categories.OrderBy(x => x.Name).Select(x => new PanelOption(x.Id, x.Name)));
            filter.Between(p => p.CreatedAt);
            filter.Between(p => p.ReleasedOn);
        });
    }

    protected override void Show(Show<Product> show)
    {
        show.Field(p => p.Id);
        show.Field(p => p.Name);
        show.Field(p => p.Sku);
        show.Field(p => p.Description);
        show.Field(p => p.Price);
        show.Field(p => p.Stock);
        show.Field(p => p.Status).Label();
        show.Field(p => p.Published);
        show.Field(p => p.Featured);
        show.Field(p => p.Category!.Name, "Category");
        show.Field(p => p.Photo);
        show.Field(p => p.Sizes).Label();
        show.Field(p => p.Details);
        show.Field(p => p.ManualBytes);
        show.Field(p => p.Popularity);
        show.Field(p => p.CreatedAt);
        show.Field(p => p.ReleasedOn);
        show.Field(p => p.Position);
        show.Field(p => p.Tags.Select(t => t.Name), "Tags").Label();

        show.Many(p => p.Variants, "Variants", rows =>
        {
            rows.Column(v => v.Id).Sortable();
            rows.Column(v => v.Sku).Sortable();
            rows.Column(v => v.Color).Sortable();
            rows.Column(v => v.Price).Sortable();
            rows.Column(v => v.Stock).Sortable();
        });
    }

    protected override void Form(Form<Product> form)
    {
        form.Text(p => p.Name);
        form.Text(p => p.Sku);
        form.Textarea(p => p.Description);
        form.Decimal(p => p.Price);
        form.Number(p => p.Stock);
        form.Select(p => p.Status);
        form.Switch(p => p.Published);
        form.Switch(p => p.Featured);
        form.BelongsTo(p => p.Category, c => c.Name);
        form.Image(p => p.Photo);
        form.Tags(p => p.Sizes);
        form.Text(p => p.Details);
        form.Number(p => p.ManualBytes);
        form.Number(p => p.Popularity);
        form.Date(p => p.ReleasedOn);
        form.BelongsToMany(p => p.Tags, t => t.Name);
    }
}
