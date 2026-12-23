using Microsoft.EntityFrameworkCore;
using Sample.Blazor;
using Sample.Blazor.Components;
using SuperAdmin.Rbac;

var builder = WebApplication.CreateBuilder(args);

// 1. The plugin, its Blazor layer, and Blazor Server.
//    appsettings.json sets SuperAdmin:Auth:SetDefaultScheme = true, so the Blazor hub connection carries the admin user.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlite(builder.Configuration.GetConnectionString("SuperAdmin")),
    // Optional: a user manual for a page of the app. SuperAdminLayout shows it under the page.
    o => o.Manuals["reports"] = new PageManual
    {
        Title = "Reports",
        English = "The numbers of the shop.",
        Bangla = "দোকানের হিসাব।",
        Steps = { new ManualStep("#sidebar", "Open another page from the menu.", "মেনু থেকে অন্য পেজ খুলুন।") },
    });
builder.Services.AddSuperAdminBlazor();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseHttpsRedirection();

// 2. Order matters: authentication -> SuperAdmin guard -> authorization -> antiforgery.
app.UseAuthentication();
app.UseSuperAdmin();
app.UseAuthorization();
app.UseAntiforgery();

// 3. Static assets, the admin panel (login, users, roles, ...) and the Blazor app.
app.MapStaticAssets();
app.MapSuperAdmin();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapGet("/", () => Results.Redirect("/admin/app"));

// 4. "dotnet run -- superadmin menu" and the other commands run here and exit. After the Map calls, so they find your pages.
if (await app.RunSuperAdminCommandAsync(args))
{
    return;
}

// 5. Tables, default admin data, then demo data for this sample.
await app.InitializeSuperAdminAsync();
await DemoData.EnsureAsync(app.Services);

app.Run();
