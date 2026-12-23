using Sample.Panel;
using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>
/// The admin pages of variants: the list, the detail page and the form.
/// Written by "superadmin make-resource Variant". Change it as you like: see https://super-admin.org/dotnet/resources.
/// </summary>
public sealed class VariantResource : Resource<Variant, ShopDbContext>
{
    protected override void Grid(Grid<Variant> grid)
    {
        grid.Column(v => v.Id).Sortable();
        grid.Column(v => v.Product!.Name, "Product").Sortable();
        grid.Column(v => v.Sku).Sortable().Searchable();
        grid.Column(v => v.Color).Sortable().Searchable();
        grid.Column(v => v.Price).Sortable().Format("N2");
        grid.Column(v => v.Stock).Sortable();

        grid.Filter(filter =>
        {
            filter.Like(v => v.Sku);
            filter.Equal(v => v.ProductId, "Product")
                .Options(c => c.Get<ShopDbContext>().Products.OrderBy(p => p.Name).Select(p => new PanelOption(p.Id, p.Name)));
        });
    }

    protected override void Show(Show<Variant> show)
    {
        show.Field(v => v.Id);
        show.Field(v => v.Product!.Name, "Product");
        show.Field(v => v.Sku);
        show.Field(v => v.Color);
        show.Field(v => v.Price);
        show.Field(v => v.Stock);
    }

    protected override void Form(Form<Variant> form)
    {
        form.BelongsTo(v => v.Product, p => p.Name);
        form.Text(v => v.Sku);
        form.Color(v => v.Color);
        form.Decimal(v => v.Price);
        form.Number(v => v.Stock);
    }
}
