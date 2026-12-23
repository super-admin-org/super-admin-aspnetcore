using Microsoft.EntityFrameworkCore;
using Sample.Panel;
using SuperAdmin.Panel.Extensions;

var builder = WebApplication.CreateBuilder(args);

// 1. Your own database, as in any application.
builder.Services.AddDbContext<ShopDbContext>(db => db.UseSqlite(builder.Configuration.GetConnectionString("Shop")));

// 2. The admin panel: sign-in, users, roles, permissions and menu.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlite(builder.Configuration.GetConnectionString("SuperAdmin")));

// 3. Admin pages for your entities.
builder.Services.AddSuperAdminPanel(panel => panel
    .Resource<ProductResource>("products", "Products")
    .Resource<CategoryResource>("categories", "Categories")
    .Resource<PriceResource>("prices", "Prices")
    .Resource<CampaignResource>("campaigns", "Campaigns")

    // 4. Pages that are no list: a report, a form page, a form in steps, the home page and the top bar.
    .Page("reports", "Reports", ShopPages.ReportsAsync)
    .FormPage("announce", "Announcement", ShopPages.Announcement)
    .Steps("invite", "Invite a customer", ShopPages.Invite)
    .Dashboard(ShopPages.DashboardAsync)
    .Navbar(ShopPages.NavbarAsync));

// 5. Extensions: add-ons with pages of their own. "dotnet run -- superadmin extensions --import" adds them to the menu.
builder.Logging.AddSuperAdminFile(); // writes logs/app-2026-12-23.log, which the log viewer reads
builder.Services.AddSuperAdminExtension(new LogViewer());
builder.Services.AddSuperAdminExtension(new Scheduling()
    .Task("Count the stock", "0 * * * *", ShopTasks.CountStockAsync)
    .Task("Find empty shelves", "30 8 * * mon-fri", ShopTasks.FindEmptyShelvesAsync)
    .AllowRun());
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSuperAdminExtension(new Helpers()); // runs any SQL and any command, so only for developers
}

var app = builder.Build();

app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseSuperAdmin();
app.UseAuthorization();

app.MapSuperAdmin();
app.MapSuperAdminPanel();
app.MapGet("/", () => Results.Redirect("/admin"));

// "dotnet run -- superadmin menu" adds the lists to the menu, and "superadmin permissions" a permission for each of their buttons.
if (await app.RunSuperAdminCommandAsync(args))
{
    return;
}

await app.InitializeSuperAdminAsync();
await DemoData.EnsureAsync(app.Services);

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program
{
}
