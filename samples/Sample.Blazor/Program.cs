using Microsoft.EntityFrameworkCore;
using Sample.Blazor;
using Sample.Blazor.Components;

var builder = WebApplication.CreateBuilder(args);

// 1. The plugin, its Blazor layer, and Blazor Server.
//    appsettings.json sets SuperAdmin:Auth:SetDefaultScheme = true, so the Blazor hub connection carries the admin user.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlite(builder.Configuration.GetConnectionString("SuperAdmin")));
builder.Services.AddSuperAdminBlazor();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();

// "dotnet run -- superadmin seed-admin" / "dotnet run -- superadmin sql-script" run here and exit.
if (await app.RunSuperAdminCommandAsync(args))
{
    return;
}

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

// 4. Tables, default admin data, then demo data for this sample.
await app.InitializeSuperAdminAsync();
await DemoData.EnsureAsync(app.Services);

app.Run();
