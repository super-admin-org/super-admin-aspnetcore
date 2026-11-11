# SuperAdmin.Rbac

Role-based **authentication**, **URL-based permissions** and a **role-aware sidebar menu** for ASP.NET Core.
Everything is managed at runtime from a built-in admin panel: users, roles, permissions, URL rules and the menu.
No code change and no redeploy are needed to change who can do what.

It is a port of the auth, role, permission and menu system of the Laravel [super-admin](https://github.com/super-admin-org/super-admin) package. It keeps the same look and URLs (`/admin/auth/users`, `/admin/auth/roles`, ...), and fixes the weaknesses of the original. See [Security](#security).

| Feature | Details |
|---|---|
| Login | Cookie scheme `SuperAdmin`, remember me, per-user lockout, per-IP rate limit, forced password change, POST-only logout |
| URL permissions | Every request under `/admin` (or the whole app) is checked against permission **URL rules** (`GET,POST /admin/posts/{id}/edit`) |
| Roles | Assign permissions to roles, roles to users, plus direct user permissions. Super-admin roles bypass checks |
| Menu | Database menu tree. Each user sees only items whose URL they may open (plus optional role/permission restrictions) |
| Admin panel | Users, user access view, roles, permissions, URL tester, menu editor, route discovery, operation log |
| Code API | `[HasPermission]`, `[AllowRoles]`, `[DenyRoles]`, `[SkipUrlPermission]`, Minimal API helpers, `ICurrentAdmin`, `<sa-can>` tag helper |
| Audit | Operation log of write requests with secret redaction and retention |
| Database | Any EF Core relational provider (SQL Server, PostgreSQL, MySQL, SQLite...), configurable table prefix and schema |

---

## Contents

1. [Requirements](#1-requirements)
2. [Install](#2-install)
3. [Quick start](#3-quick-start)
4. [How access works](#4-how-access-works)
5. [Protect your own pages (no code)](#5-protect-your-own-pages-no-code)
6. [Use it from code](#6-use-it-from-code)
7. [URL pattern syntax](#7-url-pattern-syntax)
8. [Configuration reference](#8-configuration-reference)
9. [Database and migrations](#9-database-and-migrations)
10. [Customize the UI](#10-customize-the-ui)
11. [Security](#11-security)
12. [Build and publish the package](#12-build-and-publish-the-package)
13. [Limitations](#13-limitations)

---

## 1. Requirements

- .NET 10 (LTS) SDK and an ASP.NET Core app (MVC, Razor Pages or Minimal APIs).
- An EF Core relational provider package for your database, for example `Microsoft.EntityFrameworkCore.SqlServer`.

## 2. Install

From a NuGet feed (nuget.org, GitHub Packages, Azure Artifacts or a local folder, see [section 12](#12-build-and-publish-the-package)):

```bash
dotnet add package SuperAdmin.Rbac --version 0.1.0
dotnet add package Microsoft.EntityFrameworkCore.SqlServer   # or .Sqlite, Npgsql.EntityFrameworkCore.PostgreSQL, ...
```

From a local `.nupkg` file without a server:

```bash
# put SuperAdmin.Rbac.0.1.0.nupkg in a folder, for example C:\nuget-local
dotnet nuget add source C:\nuget-local --name local
dotnet add package SuperAdmin.Rbac --version 0.1.0 --source local
```

## 3. Quick start

### 3.1 `Program.cs`

```csharp
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// 1. Register: options from appsettings "SuperAdmin" + your EF Core provider.
builder.Services.AddSuperAdmin(
    builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlServer(builder.Configuration.GetConnectionString("SuperAdmin")));

builder.Services.AddControllersWithViews();   // your own app, as usual

var app = builder.Build();

app.UseStaticFiles();
app.UseRouting();

// 2. Order matters: authentication -> SuperAdmin guard -> authorization.
app.UseAuthentication();
app.UseSuperAdmin();
app.UseAuthorization();

// 3. Map the admin panel and your endpoints.
app.MapSuperAdmin();
app.MapControllers();

// 4. Create tables (or apply migrations) and seed the admin user, role, permissions and menu.
await app.InitializeSuperAdminAsync();

app.Run();
```

### 3.2 `appsettings.json`

```json
{
  "ConnectionStrings": {
    "SuperAdmin": "Server=.;Database=MyApp;Trusted_Connection=True;TrustServerCertificate=True"
  },
  "SuperAdmin": {
    "RoutePrefix": "admin",
    "Title": "My Admin",
    "Auth": { "CookieSecurePolicy": "Always" },
    "Seed": { "AdminUserName": "admin" }
  }
}
```

The plugin tables can live in the same database as your app tables. They all start with `sa_`.

### 3.3 First login

1. Run the app. On the first start the log shows one warning:
   `SuperAdmin: created admin user 'admin' with generated password '...'`.
   To choose the password yourself, set `SuperAdmin:Seed:AdminPassword` (use user-secrets or an environment variable, not appsettings).
2. Open `/admin`. You are redirected to `/admin/auth/login`.

   ![Login page](docs/images/login.png)

3. Sign in. You must change the generated password first.

   ![Change password page](docs/images/change-password.png)

4. You land on the dashboard. The sidebar shows **Admin → Users, Roles, Permissions, Menu, Routes, Operation log**.

   ![Dashboard of a super administrator](docs/images/dashboard.png)

### 3.4 Try the sample

```bash
cd samples/Sample.Web
dotnet run
# open https://localhost:7191/admin
# admin  / Admin#12345   (super administrator, development only)
# editor / Editor#12345  (Editor role: sees only Dashboard and Content > Posts)
```

Signed in as `editor`, the sidebar shows only the items the Editor role may open:

![Dashboard of the editor user](docs/images/editor-dashboard.png)

## 4. How access works

```
Request ──► in protected scope? ──no──► your endpoint (not touched)
                 │yes
                 ▼
        anonymous path / [AllowAnonymous]? ──yes──► endpoint
                 │no
                 ▼
        signed in (SuperAdmin cookie)? ──no──► 302 /admin/auth/login  (API: 401)
                 │yes
                 ▼
        user active + security stamp valid? ──no──► sign out, 302 login
                 │yes
                 ▼
        must change password? ──yes──► 302 /admin/auth/setting/password
                 │no
                 ▼
        [SkipUrlPermission]? ──yes──► endpoint
                 │no
                 ▼
        super admin, or a held permission has a rule matching METHOD + path?
                 ├─yes──► endpoint ([HasPermission] etc. are checked on top)
                 └─no───► 302 /admin/auth/denied  (API: 403)
```

| Concept | Meaning |
|---|---|
| **User** | Admin panel account. Has roles and optional direct permissions |
| **Role** | Named group of permissions (`editor`). A role with **Super administrator** bypasses every check |
| **Permission** | A slug (`posts.edit`) with 0..n **URL rules**. A user's permissions = direct permissions + permissions of all roles. `*` grants everything |
| **URL rule** | HTTP methods (empty = any) + path pattern. The URL guard allows a request if any rule of any held permission matches |
| **Menu item** | Title, icon, URL, parent. **Visible only if the user may GET its URL** (switchable per item), plus optional "require permission" and "restrict to roles". Groups without visible children are hidden |

Changes made in the panel apply on the **next request**. Permissions are not stored in the cookie. They are cached per user and the cache is cleared on every change.

A signed-in user who opens a URL without a matching rule sees the denied page (here the editor opens `/admin/auth/users`):

![Access denied page](docs/images/denied.png)

To check what one user can open and see, go to **Users** and click the user name. The access view lists the roles, every effective permission with its source, and the visible menu:

![User access view](docs/images/user-access.png)

## 5. Protect your own pages (no code)

Say you add a normal MVC controller:

```csharp
[Route("admin/posts")]
public class PostsController : Controller
{
    [HttpGet("")]                 public IActionResult Index() => View();
    [HttpGet("{id:int}/edit")]    public IActionResult Edit(int id) => View();
    [HttpPost("{id:int}/edit")]   public IActionResult Edit(int id, PostForm form) => ...;
    [HttpPost("{id:int}/delete")] public IActionResult Delete(int id) => ...;
}
```

Because it lives under `/admin`, it is **already protected**. Only super admins can open it until you grant access. In the panel:

1. **Admin → Routes**. Your endpoints are listed and marked *super admin only*. Click the key icon next to an endpoint to create a permission pre-filled with its URL rule. The **Covered by** column shows which permissions already grant each endpoint.

   ![Routes page](docs/images/routes.png)

   You can also go to **Permissions → New** and enter the rules yourself:

   | Slug | Name | URL rules |
   |---|---|---|
   | `posts.list` | List posts | `GET /admin/posts` |
   | `posts.edit` | Edit posts | `GET,POST /admin/posts/{id}/edit` |
   | `posts.delete` | Delete posts | `POST /admin/posts/{id}/delete` |

   ![Permission form with URL rules](docs/images/permission-edit.png)

   The **Permissions** list shows every slug with its URL rules:

   ![Permissions list](docs/images/permissions.png)

2. **Roles → New**: create `Editor` and tick `posts.list` and `posts.edit`.

   ![Role form](docs/images/role-edit.png)

3. **Users → New**: create a user with the `Editor` role.

   ![New user form](docs/images/user-new.png)

4. **Menu → New item**: title `Posts`, URL `/admin/posts`, icon `icon-newspaper`. Or click the menu icon on the **Routes** page.

   ![New menu item form](docs/images/menu-edit.png)

   The **Menu** page shows the whole tree. Use the arrows to reorder items:

   ![Menu tree](docs/images/menu.png)

The editor now sees **Posts** in the sidebar and can list and edit posts. A delete request returns 403. Other users do not see the menu item at all.

![Posts page inside the admin shell, seen by the editor](docs/images/posts.png)

To render your page inside the admin shell (header + role-aware sidebar), use the admin layout:

```cshtml
@* Views/_ViewStart.cshtml (or per view) *@
@{ Layout = SuperAdmin.Rbac.SuperAdminDefaults.Layout; }
```

```cshtml
@* Views/_ViewImports.cshtml *@
@addTagHelper *, SuperAdmin.Rbac
```

Set `ViewData["Title"]` and optionally `ViewData["Description"]` in your view. The CSS classes `sa-card`, `sa-table-wrap` and `sa-table`, and Bootstrap 5, are available.

## 6. Use it from code

### 6.1 Attributes (MVC, Razor Pages)

```csharp
using SuperAdmin.Rbac.Authorization;

[HasPermission("posts.publish")]          // user must hold the slug (on top of the URL rule)
public IActionResult Publish(int id) { ... }

[AllowRoles("editor", "author")]          // member of at least one role (super admins pass)
public class DraftsController : Controller { ... }

[DenyRoles("guest")]                      // members of these roles are refused
public IActionResult Export() { ... }

[SkipUrlPermission]                       // any signed-in admin user, no URL rule needed
public IActionResult Help() { ... }

[AllowAnonymous]                          // public even inside /admin
public IActionResult Status() { ... }
```

These attributes need `app.UseAuthorization()`.

### 6.2 Minimal APIs

```csharp
app.MapPost("/admin/api/posts/{id:int}/publish", Publish).RequirePermission("posts.publish");
app.MapGet("/admin/api/reports", Reports).AllowRoles("manager");
app.MapGet("/admin/api/ping", () => "pong").SkipUrlPermission();
```

Paths matching `/admin/api/*` get `401` / `403` status codes instead of redirects.

### 6.3 `ICurrentAdmin` (any service, controller or view)

```csharp
public class PostsController(ICurrentAdmin admin) : Controller
{
    public async Task<IActionResult> Index()
    {
        var me = await admin.GetAsync();                          // AccessSnapshot? (id, name, roles, permissions)
        var canDelete  = await admin.CanAsync("posts.delete");
        var canReports = await admin.CanAccessUrlAsync("/admin/reports");
        var isEditor   = await admin.IsInRoleAsync("editor");
        ...
    }
}
```

### 6.4 Tag helpers (Razor)

```cshtml
<sa-can permission="posts.delete"> <button>Delete</button> </sa-can>
<sa-can roles="editor,author"> ... </sa-can>
<sa-can url="/admin/posts/@id/delete" method="POST"> ... </sa-can>
<sa-can permission="posts.publish" not="true"> You cannot publish. </sa-can>

<a href="/admin/reports" sa-hide-if-denied>Reports</a>   @* removed if the user may not GET it *@
```

### 6.5 Menu anywhere

```cshtml
@await Component.InvokeAsync("SuperAdminMenu")     @* the sidebar <ul>, filtered for the user *@
```

```csharp
var tree = await menuService.GetVisibleTreeAsync(snapshot);   // IMenuService, for custom rendering
```

For a SPA: `GET /admin/api/me` returns the user, roles and permission slugs. `GET /admin/api/me/menu` returns the visible menu tree as JSON.

### 6.6 Manage data from code (seeding, imports, jobs)

The panel uses public services. Each method takes the acting user, so the same safety rules apply. Use `AccessSnapshot.System` for trusted code:

```csharp
using var scope = app.Services.CreateScope();
var permissions = scope.ServiceProvider.GetRequiredService<PermissionAdminService>();
var roles       = scope.ServiceProvider.GetRequiredService<RoleAdminService>();
var users       = scope.ServiceProvider.GetRequiredService<UserAdminService>();
var menu        = scope.ServiceProvider.GetRequiredService<MenuAdminService>();
var system      = AccessSnapshot.System;

var list = await permissions.CreateAsync(system, new PermissionInput
{
    Name = "List posts", Slug = "posts.list", GroupName = "Posts",
    Routes = { new RouteInput { Methods = "GET", Pattern = "/admin/posts" } },
});
var editor = await roles.CreateAsync(system, new RoleInput { Name = "Editor", Slug = "editor", PermissionIds = { list.Id } });
await users.CreateAsync(system, new UserInput { UserName = "jane", DisplayName = "Jane", Password = "S3cure#pass", RoleIds = { editor.Id } });
await menu.CreateAsync(system, new MenuInput { Title = "Posts", Icon = "icon-newspaper", Url = "/admin/posts" });
```

If you write to the `sa_` tables directly, call `IRbacCache.InvalidateAsync()` afterwards.

## 7. URL pattern syntax

Patterns are app-relative paths. Matching is case-insensitive and ignores trailing slashes.

| Pattern | Matches | Does not match |
|---|---|---|
| `/admin/posts` | `/admin/posts`, `/admin/posts/` | `/admin/posts/1` |
| `/admin/posts/{id}` | `/admin/posts/7` | `/admin/posts/7/edit` |
| `/admin/posts/{id}/edit` | `/admin/posts/7/edit` | `/admin/posts/edit` |
| `/admin/posts/*` | `/admin/posts/7`, `/admin/posts/7/edit` | `/admin/posts` |
| `*` | everything | - |

In the panel, write one rule per line: `[METHODS] /path`.

```
GET /admin/posts
GET,POST /admin/posts/{id}/edit
/admin/reports/*                 <- any method
GET,POST:/admin/legacy           <- Laravel style also accepted
```

- To grant a whole area, use two rules: `/admin/posts` and `/admin/posts/*`.
- Avoid `/admin/posts*` (no slash). It also matches `/admin/postsecret`.
- `HEAD` requests match `GET` rules.
- Use **Permissions → URL tester** to see which rules match a request and whether a given user is allowed.

![URL tester](docs/images/url-tester.png)

## 8. Configuration reference

All keys live under the `SuperAdmin` section. You can also set them in code: `AddSuperAdmin(config, db => ..., o => o.RoutePrefix = "backoffice")`.

| Key | Default | Description |
|---|---|---|
| `RoutePrefix` | `admin` | URL prefix of the panel |
| `Title`, `Logo`, `LogoMini`, `LoginBackgroundImage` | | Branding (logo values are HTML from config) |
| `Protection:Scope` | `Prefix` | `Prefix` protects `Protection:Paths` (default: the prefix). `All` protects the whole app |
| `Protection:Paths` | `[]` → `/admin` | Path prefixes to protect when `Scope = Prefix` |
| `Protection:AnonymousPaths` | `[]` | Extra public patterns. Login, denied and `/_content/*` are always public |
| `Protection:ApiPaths` | `[]` → `/admin/api/*` | Patterns that get 401/403 instead of redirects |
| `Auth:CookieName` | `.SuperAdmin.Auth` | |
| `Auth:CookieSecurePolicy` | `SameAsRequest` | Set `Always` in production |
| `Auth:ExpireMinutes` / `SlidingExpiration` | `60` / `true` | Session lifetime |
| `Auth:AllowRememberMe` / `RememberMeDays` | `true` / `14` | |
| `Auth:MaxFailedAttempts` / `LockoutMinutes` | `5` / `15` | Per-user lockout |
| `Auth:LoginPermitLimit` / `LoginWindowSeconds` | `10` / `60` | Per-IP login rate limit (0 disables) |
| `Auth:PasswordMinLength` / `PasswordMaxLength` | `8` / `128` | |
| `Database:TablePrefix` | `sa_` | |
| `Database:Schema` | null | For example `admin` on SQL Server or PostgreSQL |
| `Database:AutoMigrate` | `true` | `InitializeSuperAdminAsync` applies your migrations, or creates missing tables |
| `Cache:VersionCheckSeconds` | `5` | Web farm only: how often other instances notice changes. `0` = single instance |
| `Cache:UserSnapshotMinutes` | `10` | Sliding cache lifetime per user |
| `OperationLog:Enabled` | `true` | |
| `OperationLog:Methods` | `[]` → POST, PUT, PATCH, DELETE | |
| `OperationLog:Except` | `[]` | Patterns never logged (the log page itself is always excluded) |
| `OperationLog:RedactKeys` | `[]` | Extra keys to mask. `password`, `secret`, `token`, `apikey` and `authorization` are always masked |
| `OperationLog:MaxBodyBytes` / `RetentionDays` | `65536` / `90` | |
| `Seed:Enabled` | `true` | Seeds only what is missing (idempotent) |
| `Seed:AdminUserName` / `AdminPassword` | `admin` / null | Null = random password, logged once |
| `Seed:ForcePasswordChange` | `true` | |

## 9. Database and migrations

Tables (with the default prefix): `sa_users`, `sa_roles`, `sa_permissions`, `sa_permission_routes`, `sa_menus`, `sa_user_roles`, `sa_role_permissions`, `sa_user_permissions`, `sa_role_menus`, `sa_operation_logs`, `sa_settings`.

**Option A: automatic (default, good for getting started).** `InitializeSuperAdminAsync()` creates the plugin tables if they are missing. It works in an empty database and in a database that already has your tables. It does not change tables that already exist.

**Option B: EF Core migrations (recommended for production).** Keep the migrations in your app:

```csharp
builder.Services.AddSuperAdmin(builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlServer(cs, sql => sql.MigrationsAssembly(typeof(Program).Assembly.GetName().Name)));
```

```bash
dotnet add package Microsoft.EntityFrameworkCore.Design
dotnet ef migrations add SuperAdminInit --context SuperAdminDbContext --output-dir Data/SuperAdminMigrations
dotnet ef migrations add SuperAdminVNext --context SuperAdminDbContext --output-dir Data/SuperAdminMigrations   # after package upgrades
```

When migrations exist, `InitializeSuperAdminAsync()` applies them. Set `Database:AutoMigrate=false` to apply them yourself, for example with `dotnet ef database update --context SuperAdminDbContext` in CI/CD.

## 10. Customize the UI

The panel is a Razor Class Library. Any file can be overridden by a file with the same path in your app:

| To change | Create in your app |
|---|---|
| Layout (header, sidebar) | `Areas/SuperAdmin/Pages/Shared/_AdminLayout.cshtml` |
| Sidebar menu markup | `Views/Shared/Components/SuperAdminMenu/Default.cshtml` (model: `SuperAdmin.Rbac.Menu.MenuViewModel`) |
| Login page | `Areas/SuperAdmin/Pages/Auth/Login.cshtml` (keep `@model SuperAdmin.Rbac.UI.Pages.Auth.LoginModel`) |
| Dashboard | `Areas/SuperAdmin/Pages/Index.cshtml` (keep `@model SuperAdmin.Rbac.UI.Pages.IndexModel`) |

Static files are served from `/_content/SuperAdmin.Rbac/` (`super-admin/css/styles.css`, `superadmin.css`, `superadmin.js`, Bootstrap 5 and Font Awesome 5, using `icon-*` class names).

> If you run with an environment other than `Development` straight from the build output (not published), call `builder.WebHost.UseStaticWebAssets();` so that `/_content/...` files are found. Published apps do not need this.

## 11. Security

What the plugin does for you:

- **Default deny** inside the protected scope. Endpoints without a matching rule are reachable only by super admins. The guard runs for every request, even on endpoints that carry their own `[Authorize]`.
- **Login protection**: per-IP rate limit plus per-user lockout. Unknown users and wrong passwords get the same message and similar timing. `returnUrl` must be local. Logout is POST with an antiforgery token.
- **Sessions**: HttpOnly cookie with no permissions inside. Password change, deactivation and "force logout" rotate the user's security stamp. Old sessions end on the next request.
- **Server-side safety rules** (not only hidden buttons):
  - you cannot delete or deactivate yourself;
  - the last active super admin cannot be removed;
  - only super admins can change super-admin users or roles, or grant the super-admin flag;
  - non-super-admins can grant only permissions they hold themselves (no privilege escalation);
  - only super admins (or holders of `*`) can create or change permissions and their URL rules;
  - system roles and permissions cannot be deleted.
- **Menu URLs** accept only app paths or `http(s)` URLs, so `javascript:` links are rejected. Sidebar search uses the already filtered menu.
- **Operation log** masks secrets recursively in form and JSON bodies.

  ![Operation log](docs/images/operation-log.png)

Production checklist:

- [ ] `Auth:CookieSecurePolicy = Always` and HTTPS only.
- [ ] Admin password from user-secrets, environment or a vault. Never commit it.
- [ ] Behind a proxy: configure `ForwardedHeaders` so the rate limit and the log see the real client IP.
- [ ] Web farm: share the ASP.NET Core Data Protection keys (otherwise cookies are invalid across instances) and keep `Cache:VersionCheckSeconds` > 0.
- [ ] Review **Routes** for endpoints marked *super admin only* that should be granted, and for public ones that should not be.

## 12. Build and publish the package

```bash
cd aspnetcore
dotnet test                                                     # unit + integration tests
dotnet pack src/SuperAdmin.Rbac/SuperAdmin.Rbac.csproj -c Release -o artifacts
# -> artifacts/SuperAdmin.Rbac.0.1.0.nupkg  (+ .snupkg symbols)
```

Change the version in `src/SuperAdmin.Rbac/SuperAdmin.Rbac.csproj` (`<Version>`), or pass `-p:Version=0.2.0`.

Publish to one of:

```bash
# nuget.org (public). Create an API key at https://www.nuget.org/account/apikeys
dotnet nuget push artifacts/SuperAdmin.Rbac.0.1.0.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json

# GitHub Packages (private to your org)
dotnet nuget push artifacts/SuperAdmin.Rbac.0.1.0.nupkg --api-key <GITHUB_PAT> --source https://nuget.pkg.github.com/<OWNER>/index.json

# Azure Artifacts
dotnet nuget push artifacts/SuperAdmin.Rbac.0.1.0.nupkg --api-key az --source https://pkgs.dev.azure.com/<ORG>/_packaging/<FEED>/nuget/v3/index.json

# Shared folder / file server (no server needed)
copy artifacts\SuperAdmin.Rbac.0.1.0.nupkg \\fileserver\nuget\
```

> The package ID `SuperAdmin.Rbac` must be free on nuget.org before the first push. If it is taken, change `<PackageId>` (for example `YourCompany.SuperAdmin.Rbac`).

## 13. Limitations

- Blazor: the URL guard sees HTTP requests only. In-circuit navigation in Blazor Server/WASM does not create a request. Use `ICurrentAdmin` / `[HasPermission]` in components.
- Users are stored in the plugin's own `sa_users` table. ASP.NET Core Identity integration is not included.
- No two-factor login, OpenID Connect or JWT yet.
- Menu ordering uses up/down buttons (no drag and drop yet).
- English UI only.

## License

MIT. The admin theme CSS comes from the MIT-licensed super-admin project and includes Bootstrap 5 (MIT) and Font Awesome Free (fonts: SIL OFL 1.1; see `wwwroot/fontawesome/LICENSE.txt`).
