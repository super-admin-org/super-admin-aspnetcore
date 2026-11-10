using Microsoft.EntityFrameworkCore;
using Sample.Web;

var builder = WebApplication.CreateBuilder(args);

// 1. Register the plugin: options from appsettings "SuperAdmin", database provider of your choice.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlite(builder.Configuration.GetConnectionString("SuperAdmin")));

builder.Services.AddControllersWithViews();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

// 2. Order matters: authentication -> SuperAdmin guard -> authorization.
app.UseAuthentication();
app.UseSuperAdmin();
app.UseAuthorization();

// 3. Map the admin panel (/admin/...) and your own endpoints.
app.MapSuperAdmin();
app.MapControllers();
app.MapGet("/", () => Results.Content(
    "<h1>Public home</h1><p>This page is not protected. Open <a href=\"/admin\">/admin</a>.</p>", "text/html"));

// Minimal API protected by URL rules + a permission slug.
app.MapPost("/admin/api/posts/{id:int}/feature", (int id) => Results.Ok(new { id, featured = true }))
   .RequirePermission("posts.publish");

// 4. Create tables + seed admin user/role/permissions/menu, then demo data for this sample.
await app.InitializeSuperAdminAsync();
await DemoData.EnsureAsync(app.Services);

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program
{
}
