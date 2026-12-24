# SuperAdmin.Panel

Admin pages for your EF Core entities, on top of [SuperAdmin.Rbac](https://www.nuget.org/packages/SuperAdmin.Rbac), which brings the sign-in, users, roles, permissions and menu.

- **Lists**: sorting, search, filters, tabs, drag-and-drop order, changing values in the list, actions, totals, and CSV and Excel export.
- **Forms** to create and edit rows: 40 inputs, relationships, child rows, tabs, inputs that show for a value, files, and checks with a message below each input.
- **Detail pages** for each row, with related rows, tables of the rows that belong to it, and content of your own.
- **Trees** that admins order by dragging, such as categories.
- **Change history**: the values before and after of every change in a resource, its relationships and files, with rollback.
- **Row owners**: an admin works with their own rows and those of the users below them.
- **Pages of your own**: widgets (boxes, info boxes, tables, tabs, alerts and more), form pages that save no row, forms in steps, your own dashboard and content in the top bar.

## Install

```bash
dotnet add package SuperAdmin.Panel
```

It needs .NET 9 or later, and an EF Core provider for your database.

## Use

Describe the list of an entity:

```csharp
using SuperAdmin.Panel;

public sealed class ProductResource : Resource<Product, ShopDbContext>
{
    protected override void Grid(Grid<Product> grid)
    {
        grid.Column(p => p.Id).Sortable();
        grid.Column(p => p.Name).Sortable().Searchable().Editable();
        grid.Column(p => p.Category!.Name);
        grid.Column(p => p.Price).Sortable().Format("N2").TotalRow();
        grid.Column(p => p.Published).Switch();

        grid.Sortable(p => p.Position);   // drag the rows into an order

        grid.Filter(filter =>
        {
            filter.Between(p => p.Price);
            filter.Tab("live", "Live", products => products.Where(p => p.Published));
        });
    }
}
```

Describe its form in the same class. The list gets **New** and **Edit** buttons:

```csharp
    protected override void Form(Form<Product> form)
    {
        form.Text(p => p.Name).Required();
        form.Text(p => p.Sku).Unique();
        form.BelongsTo(p => p.Category, c => c.Name);
        form.Currency(p => p.Price).Range(0, 100000);
        form.Image(p => p.Photo).Directory("products");
        form.Switch(p => p.Published).When(true, more => more.Date(p => p.ReleasedOn));
    }
```

Register it in `Program.cs`, after `AddSuperAdmin`:

```csharp
builder.Services.AddDbContext<ShopDbContext>(db => db.UseSqlServer(connectionString));
builder.Services.AddSuperAdmin(builder.Configuration.GetSection("SuperAdmin"), db => db.UseSqlServer(connectionString));
builder.Services.AddSuperAdminPanel(panel => panel.Resource<ProductResource>("products", "Products"));

// ...

app.UseStaticFiles();   // serves the uploaded files from wwwroot/uploads
app.MapSuperAdmin();
app.MapSuperAdminPanel();
```

The list is at `/admin/products`, and the detail page of a row at `/admin/products/{id}`. Without a `Grid` method the list shows the fields of the entity; a `Show` method describes the detail page, and a `Tree` method shows the rows as a tree.

Pages that are no list go next to the resources:

```csharp
using SuperAdmin.Panel.Widgets;

builder.Services.AddSuperAdminPanel(panel => panel
    .Resource<ProductResource>("products", "Products")
    .Page("reports", "Reports", async context => new Row
    {
        new InfoBox { Title = "Products", Value = await context.Get<ShopDbContext>().Products.CountAsync(), Icon = "icon-box" },
    })
    .Dashboard(async context => new InfoBox { Title = "Orders today", Value = await context.Get<ShopDbContext>().Orders.CountAsync() }));
```

Or let the panel write the class from your EF Core model. Add `if (await app.RunSuperAdminCommandAsync(args)) return;` after `app.MapSuperAdminPanel()`, then:

```bash
dotnet run -- superadmin make-resource Product          # writes Admin/ProductResource.cs: list, filters, detail page, form
dotnet run -- superadmin make-resource Category --print # prints it instead
dotnet run -- superadmin make-form ImportPrices         # a form page that hands its values to your code
```

The command prints the line to add to `AddSuperAdminPanel`. Options: `--context`, `--namespace`, `--output`, `--force`.

Add it to the menu, and add a permission for each of its buttons:

```bash
dotnet run -- superadmin menu
dotnet run -- superadmin permissions
```

## Row owners and change history

```csharp
    // While the user hierarchy is on: only the rows of the admin and of the users below them. Administrators see all.
    protected override Expression<Func<Order, object?>> Owner => o => o.SellerId;

    // Leaves this resource out of the change history.
    protected override bool KeepsHistory => false;
```

In your own queries, `context.Owned(db.Orders, o => o.SellerId)` applies the same limit. Files that a change removes wait in `App_Data/super-admin-trash` (`panel.TrashFolder`), so that a rollback brings them back. See [User hierarchy](https://super-admin.org/dotnet/user-hierarchy) and [Change history](https://super-admin.org/dotnet/change-history).

## Extensions

```csharp
using SuperAdmin.Panel.Extensions;

builder.Logging.AddSuperAdminFile();                                 // logs/app-2026-12-23.log
builder.Services.AddSuperAdminExtension(new LogViewer());            // errors of the log, with the steps to fix them
builder.Services.AddSuperAdminExtension(new Scheduling()             // tasks on a schedule
    .Task("Delete old carts", "0 3 * * *", Carts.DeleteOldAsync));
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSuperAdminExtension(new Helpers());          // scaffold, database terminal, commands
}
```

`dotnet run -- superadmin extensions --import` adds their menu items and permissions. The helpers run any SQL and any command, so install them in Development only. Write your own extension with `IPanelExtension`: see [super-admin.org/dotnet/extensions](https://super-admin.org/dotnet/extensions).

## Permissions

Each operation has a URL of its own, and the URL rules of SuperAdmin.Rbac decide who may use it:

| URL | Operation |
|---|---|
| `GET /admin/products` | Open the list |
| `GET /admin/products/export` | Export |
| `POST /admin/products/inline` | Change a value in the list |
| `POST /admin/products/order` | Save the order of the rows |
| `POST /admin/products/delete` | Delete rows |
| `POST /admin/products/actions/{key}` | Run an action |
| `GET /admin/products/create` | Open the form for a new row |
| `POST /admin/products/create` | Save a new row |
| `GET /admin/products/{id}/edit` | Open the form of a row |
| `POST /admin/products/{id}/edit` | Save a change |

A button shows only to admins who may use it, and the server checks each request again.

## Documentation

- [Resources](https://super-admin.org/dotnet/resources): set up, permissions, hooks
- [Lists](https://super-admin.org/dotnet/lists): every column, filter and action
- [Forms](https://super-admin.org/dotnet/forms): every input, relationship, layout and check
- [Sample shop](https://github.com/super-admin-org/super-admin-aspnetcore/tree/main/samples/Sample.Panel)

MIT licence.
