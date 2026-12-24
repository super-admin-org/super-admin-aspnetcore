using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;
using SuperAdmin.Panel;

namespace Sample.Panel;

/// <summary>A list with most of the options.</summary>
public sealed class ProductResource : Resource<Product, ShopDbContext>
{
    protected override void Grid(Grid<Product> grid)
    {
        // The admin drags the rows into the order of the website.
        grid.Sortable(p => p.Position);

        grid.Column(p => p.Id).Sortable();
        grid.Column(p => p.Photo).Image();
        grid.Column(p => p.Name).Sortable().Searchable().Editable().Filter();
        grid.Column(p => p.Sku).Searchable().Copyable().QrCode();
        grid.Column(p => p.CategoryId, "Category").Sortable()
            .Select(c => c.Get<ShopDbContext>().Categories.OrderBy(x => x.Name).Select(x => new PanelOption(x.Id, x.Name)));
        grid.Column(p => p.Tags.Select(t => t.Name), "Tags").Label();
        grid.Column(p => p.Price).Sortable().Format("N2").Prefix("$").Editable().TotalRow()
            .Validate((product, price) => product.Published && price == 0 ? "A published product needs a price." : null);
        grid.Column(p => p.Status).Sortable()
            .Label((ProductStatus.Draft, "secondary"), (ProductStatus.Review, "warning"), (ProductStatus.Published, "success"));
        grid.SwitchGroup("Flags", p => p.Published, p => p.Featured);
        grid.Column(p => p.Popularity).ProgressBar().Help("How often visitors open the product, from 0 to 100.");
        grid.Column(p => p.CreatedAt, "Created").Sortable().Format("d MMM yyyy")
            .Expand(p => p.Description ?? "No description.");

        // These wait in the column menu.
        grid.Column(p => p.Stock).Sortable().Editable().TotalRow().Hide();
        grid.Column(p => p.Sizes).Checkbox(new PanelOption("S", "Small"), new PanelOption("M", "Medium"), new PanelOption("L", "Large")).Hide();
        grid.Column(p => p.Details).Table().Hide();
        grid.Column(p => p.ManualBytes, "Manual").FileSize().Hide();
        grid.Column(p => p.ReleasedOn, "Released").Sortable().Editable().Hide();
        grid.Column("Words", p => (p.Description ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length).Hide();

        grid.Filter(filter =>
        {
            filter.In(p => p.Status).Selector();
            filter.Equal(p => p.CategoryId, "Category")
                .Options(c => c.Get<ShopDbContext>().Categories.OrderBy(x => x.Name).Select(x => new PanelOption(x.Id, x.Name)));
            filter.Between(p => p.Price);
            filter.Between(p => p.CreatedAt, "Created");
            filter.Group(p => p.Stock);
            filter.Where("tag", "Tag", (products, tag) => products.Where(p => p.Tags.Any(t => t.Name == tag))).Help("The whole name of a tag.");
            filter.Tab("low", "Low stock", products => products.Where(p => p.Stock < 5));
            filter.Tab("featured", "Featured", products => products.Where(p => p.Featured));
        });

        grid.RowAction("publish", "Publish", async (product, context) =>
        {
            if (product.Price == 0)
            {
                return PanelResult.Refuse("Set a price first.");
            }

            product.Status = ProductStatus.Published;
            product.Published = true;
            await context.Get<ShopDbContext>().SaveChangesAsync(context.Cancelled);
            return PanelResult.Success($"{product.Name} is published.");
        }).Icon("icon-upload").When(p => !p.Published);

        grid.BatchAction<PriceChange>("change-price", "Change price", async (products, change, context) =>
        {
            foreach (var product in products)
            {
                product.Price = Math.Round(product.Price * (100 + change.Percent) / 100, 2);
            }

            await context.Get<ShopDbContext>().SaveChangesAsync(context.Cancelled);
            return PanelResult.Success($"The price of {products.Count} products changed by {change.Percent}%.");
        }).Icon("icon-percent");

        grid.GridAction("count", "Count stock", async context =>
            PanelResult.Dialog($"There are {await context.Get<ShopDbContext>().Products.SumAsync(p => p.Stock)} items in stock.")).Icon("icon-calculator");

        grid.Header(async (products, context) => await products.CountAsync(p => p.Stock == 0, context.Cancelled) is > 0 and var empty
            ? new HtmlString($"<div class=\"alert alert-warning m-0\">Sold out: {empty}.</div>")
            : null);

        grid.PerPage(10).FixColumns(2, 1).DoubleClick().HotKeys();
    }

    /// <summary>The detail page, at /admin/products/{id}. The list links to it by itself.</summary>
    protected override void Show(Show<Product> show)
    {
        show.Title(p => p.Name);
        show.Field(p => p.Photo).Image();
        show.Field(p => p.Name);
        show.Field(p => p.Sku).Copyable();
        show.Field(p => p.Price).Format("N2").Prefix("$");
        show.Field(p => p.Status)
            .Label((ProductStatus.Draft, "secondary"), (ProductStatus.Review, "warning"), (ProductStatus.Published, "success"));
        show.Field(p => p.Tags.Select(t => t.Name), "Tags").Label();
        show.Divider();
        show.Field(p => p.Description);
        show.Field(p => p.CreatedAt, "Created").Format("d MMM yyyy");
        show.Content((product, context) => Task.FromResult<PanelWidget?>(product.Stock == 0
            ? new SuperAdmin.Panel.Widgets.Alert { Style = "warning", Title = "Out of stock", Text = "Visitors can't order this product until its stock is above 0." }
            : null));
        show.One(p => p.Category, "Category", category => category.Field(c => c.Name));
        show.Many(p => p.Variants, "Variants", variants =>
        {
            variants.Column(v => v.Sku).Sortable();
            variants.Column(v => v.Color);
            variants.Column(v => v.Stock).Sortable();
        });
        show.Tool("Same category", "icon-filter", p => p.CategoryId is { } id ? $"~/admin/products?f.CategoryId={id}" : null);
    }

    /// <summary>The create and edit pages. The list links to them by itself.</summary>
    protected override void Form(Form<Product> form)
    {
        form.Tab("Product", tab =>
        {
            tab.Text(p => p.Name).Required();
            tab.Row(row =>
            {
                row.Text(p => p.Sku).Unique().Width(4);
                row.BelongsTo(p => p.Category, c => c.Name).Width(4);
                row.Select(p => p.Status).Width(4);
            });
            tab.Textarea(p => p.Description).Rows(3);
            tab.Row(row =>
            {
                row.Currency(p => p.Price).Range(0, 100000)
                    .Validate((product, price) => product.Published && price == 0 ? "A published product needs a price." : null);
                row.Number(p => p.Stock).Range(0, 1_000_000);
            });
            tab.Switch(p => p.Published).When(true, more => more.Date(p => p.ReleasedOn).Help("The day the product went on sale."));
            tab.Switch(p => p.Featured);
        });
        form.Tab("Look", tab =>
        {
            tab.Image(p => p.Photo).Directory("products").Help("A JPEG, PNG, GIF, WebP or AVIF picture.");
            tab.Checkbox(p => p.Sizes).Options(("S", "Small"), ("M", "Medium"), ("L", "Large")).Buttons();
            tab.BelongsToMany(p => p.Tags, t => t.Name);
            tab.Slider(p => p.Popularity);
        });
        form.Tab("Variants", tab => tab.HasMany(p => p.Variants, variant =>
        {
            variant.Text(v => v.Sku).Required();
            variant.Text(v => v.Color);
            variant.Currency(v => v.Price);
            variant.Number(v => v.Stock);
        }));
        form.Tab("More", tab =>
        {
            tab.Textarea(p => p.Details).Rows(4).Help("JSON, such as {\"color\":\"red\"}.")
                .Validate((_, json) => IsJson(json) ? null : "This is not JSON.");
            tab.Display(p => p.CreatedAt, "Created");
        });
    }

    protected override async Task SavingAsync(Product row, PanelContext context)
    {
        if (context.IsNew)
        {
            // A new product comes last on the website.
            row.CreatedAt = DateTime.UtcNow;
            row.Position = (await context.Get<ShopDbContext>().Products.MaxAsync(p => (int?)p.Position, context.Cancelled) ?? 0) + 1;
        }
    }

    private static bool IsJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(text);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    protected override Task DeletingAsync(IReadOnlyList<Product> rows, PanelContext context) =>
        rows.Any(p => p.Published)
            ? throw new PanelRefusedException("A published product can't be deleted.")
            : Task.CompletedTask;
}

/// <summary>What the action "Change price" asks for.</summary>
public sealed class PriceChange
{
    [Range(-90, 500), Display(Name = "Percent", Description = "-10 makes the products 10% cheaper.")]
    public int Percent { get; set; } = 10;

    [StringLength(200), DataType(DataType.MultilineText)]
    public string? Reason { get; set; }
}

/// <summary>No grid to describe: the list shows the fields of the entity. The form has one input.</summary>
/// <summary>The categories as a tree that the admin orders by dragging.</summary>
public sealed class CategoryResource : Resource<Category, ShopDbContext>
{
    protected override void Tree(Tree<Category> tree) => tree.Title(c => c.Name).MaxDepth(3);

    protected override void Form(Form<Category> form)
    {
        form.Text(c => c.Name).Unique();
        form.TreeParent(c => c.ParentId);
    }

    protected override void Show(Show<Category> show)
    {
        show.Title(c => c.Name);
        show.Field(c => c.Name);
        show.Many(c => c.Products, "Products", products =>
        {
            products.Column(p => p.Name).Sortable();
            products.Column(p => p.Price).Sortable().Format("N2").Prefix("$");
            products.PerPage(5);
        });
    }
}

public sealed class PriceResource : Resource<Price, ShopDbContext>
{
    protected override void Grid(Grid<Price> grid)
    {
        grid.Column(p => p.Product!.Name).Sortable().Searchable();
        grid.Column(p => p.Product!.Category!.Name).Sortable();
        grid.Column(p => p.Currency).Sortable();
        grid.Column(p => p.Amount).Sortable().Format("N2").Editable();
        grid.OrderBy(p => p.Product!.Name);
    }

    /// <summary>The key has two columns. They show on the edit page, but only the create page sets them.</summary>
    protected override void Form(Form<Price> form)
    {
        form.BelongsTo(p => p.Product, p => p.Name);
        form.Select(p => p.Currency).Options(("USD", "US dollar"), ("EUR", "Euro"), ("BDT", "Bangladeshi taka"));
        form.Decimal(p => p.Amount).Range(0, 1_000_000).Step(0.01m);
    }
}

/// <summary>A form with most kinds of inputs, in tabs.</summary>
public sealed class CampaignResource : Resource<Campaign, ShopDbContext>
{
    // An admin sees their own campaigns and those of the users below them. An administrator sees all.
    protected override Expression<Func<Campaign, object?>> Owner => c => c.OwnerId;

    protected override void Grid(Grid<Campaign> grid)
    {
        grid.Column(c => c.Name).Sortable().Searchable();
        grid.Column(c => c.Channel).Sortable();
        grid.Column(c => c.Active).Switch();
        grid.Column(c => c.StartsOn, "Starts").Sortable();
    }

    protected override void Form(Form<Campaign> form)
    {
        form.Tab("Message", tab =>
        {
            tab.Text(c => c.Name).Required().Placeholder("Summer sale");
            tab.Radio(c => c.Channel).Cards()
                .When(Channel.Email, email => email.Text(c => c.Subject).Required().Help("The subject line of the email."));
            tab.Textarea(c => c.Text).Rows(3);
            tab.Row(row =>
            {
                row.Color(c => c.Color).Width(2);
                row.Icon(c => c.Icon).Width(5);
                row.Rate(c => c.Rating).Width(5);
            });
            tab.Switch(c => c.Active);
        });
        form.Tab("Schedule", tab =>
        {
            tab.DateRange(c => c.StartsOn, c => c.EndsOn, "Runs");
            tab.Row(row =>
            {
                row.Time(c => c.SendAt, "Send at");
                row.Month(c => c.Month, "Report month");
            });
            tab.Rows(c => c.Stages, stage =>
            {
                stage.Text(s => s.Name).Required();
                stage.Number(s => s.Days).Range(0, 365);
            });
        });
        form.Tab("Audience", tab =>
        {
            tab.Listbox(c => c.Regions).Options(("dhaka", "Dhaka"), ("chattogram", "Chattogram"), ("khulna", "Khulna"), ("sylhet", "Sylhet"), ("rajshahi", "Rajshahi"));
            tab.Tags(c => c.Keywords).Options(("sale", "sale"), ("new", "new"), ("gift", "gift")).Help("Press Enter after each word.");
            tab.Embeds(c => c.Audience, audience =>
            {
                audience.Number(a => a.AgeFrom, "Age from");
                audience.Number(a => a.AgeTo, "Age to");
                audience.Text(a => a.City);
            });
            tab.Fieldset("Tracking", fieldset =>
            {
                fieldset.List(c => c.Links).Help("The pages that the message links to.");
                fieldset.KeyValue(c => c.Tracking, "Tracking codes");
            }).Collapsed();
            tab.Divider();
            tab.Html("<p class=\"text-body-secondary small mb-0\">The audience is checked again on the day the campaign starts.</p>");
        });
    }
}
