using Sample.Panel;
using SuperAdmin.Panel;

namespace SuperAdmin.Panel.Tests.Generated;

/// <summary>
/// The admin pages of prices: the list, the detail page and the form.
/// Written by "superadmin make-resource Price". Change it as you like: see https://super-admin.org/dotnet/resources.
/// </summary>
public sealed class PriceResource : Resource<Price, ShopDbContext>
{
    protected override void Grid(Grid<Price> grid)
    {
        grid.Column(p => p.Product!.Name, "Product").Sortable();
        grid.Column(p => p.Currency).Sortable().Searchable();
        grid.Column(p => p.Amount).Sortable().Format("N2");

        grid.Filter(filter =>
        {
            filter.Like(p => p.Currency);
            filter.Equal(p => p.ProductId, "Product")
                .Options(c => c.Get<ShopDbContext>().Products.OrderBy(p => p.Name).Select(p => new PanelOption(p.Id, p.Name)));
        });
    }

    protected override void Show(Show<Price> show)
    {
        show.Field(p => p.Product!.Name, "Product");
        show.Field(p => p.Currency);
        show.Field(p => p.Amount);
    }

    protected override void Form(Form<Price> form)
    {
        form.BelongsTo(p => p.Product, x => x.Name);
        form.Text(p => p.Currency);
        form.Decimal(p => p.Amount);
    }
}
