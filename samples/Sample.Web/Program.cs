using Microsoft.EntityFrameworkCore;
using Sample.Web;
using SuperAdmin.Rbac;

var builder = WebApplication.CreateBuilder(args);

// 1. Register the plugin: options from appsettings "SuperAdmin", database provider of your choice.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlite(builder.Configuration.GetConnectionString("SuperAdmin")),
    o =>
    {
        // Optional: user manuals for your own pages, shown under each page like the panel's own.
        o.Manuals["posts"] = new PageManual
        {
            Title = "Posts",
            English = "Every post of the website. Visitors see the published ones.",
            Bangla = "ওয়েবসাইটের সব পোস্ট। ভিজিটররা শুধু প্রকাশিত পোস্টগুলো দেখেন।",
            Steps =
            {
                new ManualStep("[data-manual='edit']", "Press Edit to change a post.", "পোস্ট বদলাতে Edit চাপুন।"),
                new ManualStep("[data-manual='publish']", "Press Publish to show a draft on the website.", "খসড়া পোস্ট ওয়েবসাইটে দেখাতে Publish চাপুন।"),
            },
        };
        o.Manuals["posts/{id}/edit"] = new PageManual
        {
            Title = "Edit a post",
            English = "Change the title of a post.",
            Bangla = "পোস্টের শিরোনাম বদলান।",
            Steps =
            {
                new ManualStep("#title", "Type the title.", "শিরোনাম লিখুন।"),
                new ManualStep("[data-manual='save']", "Press Save.", "Save চাপুন।"),
            },
            Needs = { new ManualNeed("posts", "Choose the post in the list.", "তালিকা থেকে পোস্টটি বেছে নিন।") },
        };
    });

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

// 4. Optional: "dotnet run -- superadmin menu" and the other commands. After the Map calls, so they find your pages.
if (await app.RunSuperAdminCommandAsync(args))
{
    return;
}

// 5. Create tables + seed admin user/role/permissions/menu, then demo data for this sample.
await app.InitializeSuperAdminAsync();
await DemoData.EnsureAsync(app.Services);

app.Run();

/// <summary>Exposed for integration tests (WebApplicationFactory).</summary>
public partial class Program
{
}
