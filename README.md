# SuperAdmin.Rbac

Role-based **authentication**, **URL-based permissions** and a **role-aware sidebar menu** for ASP.NET Core.
Everything is managed at runtime from a built-in admin panel: users, roles, permissions, URL rules and the menu.
No code change and no redeploy are needed to change who can do what.

It is a port of the auth, role, permission and menu system of the Laravel [super-admin](https://github.com/super-admin-org/super-admin) package. It keeps the same look and URLs (`/admin/auth/users`, `/admin/auth/roles`, ...), and fixes the weaknesses of the original. See [Security](#12-security).

| Feature | Details |
|---|---|
| Login | Cookie scheme `SuperAdmin`, remember me, per-user lockout, per-IP rate limit, forced password change, POST-only logout |
| URL permissions | Every request under `/admin` (or the whole app) is checked against permission **URL rules** (`GET,POST /admin/posts/{id}/edit`) |
| Roles | Assign permissions to roles, roles to users, plus direct user permissions. Super-admin roles bypass checks |
| Menu | Database menu tree. Each user sees only items whose URL they may open (plus optional role/permission restrictions) |
| User hierarchy | Every user has a parent. Permissions and rows flow up, never down. Roles have levels, so nobody grants more than they have |
| Change history | The values before and after of every change in the panel, and rollback of one change or a whole request. Secrets are never kept |
| Admin panel | Users, user access view, roles, permissions, URL tester, menu editor with drag and drop, route discovery, operation log with CSV export, panel settings, and a user manual under every page (English, Bangla) |
| Code API | `[HasPermission]`, `[AllowRoles]`, `[DenyRoles]`, `[SkipUrlPermission]`, `[HasUrlPermission]`, Minimal API helpers, `ICurrentAdmin`, `<sa-can>` tag helper |
| Blazor Server | `AddSuperAdminBlazor()`: revalidating auth state, URL checks on in-circuit navigation, `<SaCan>`, `<SuperAdminMenu />`, and the panel shell (`SuperAdminLayout`, `<SuperAdminHead />`, `<SuperAdminScripts />`) |
| Audit and hooks | Operation log of write requests with secret redaction and retention, `ISuperAdminEvents`, custom `IOperationLogSink` |
| Database | SQL Server, PostgreSQL, MySQL, Oracle, SQLite (any EF Core relational provider), configurable table prefix and schema, create/migrate/script modes, install and upgrade SQL scripts |

This repository has a second package, **[SuperAdmin.Panel](src/SuperAdmin.Panel/README.md)**: admin pages for your EF Core entities, with lists that sort, search, filter, drag rows into order, change values, run actions and export, forms to create and edit rows, detail pages, trees ordered by dragging, and pages of widgets, form pages and forms in steps. It also has [extensions](https://super-admin.org/dotnet/extensions): a log viewer that explains errors, scheduled tasks and developer tools. Its documentation starts at [super-admin.org/dotnet/resources](https://super-admin.org/dotnet/resources).

---

## Contents

1. [Requirements](#1-requirements)
2. [Install](#2-install)
3. [Quick start](#3-quick-start)
4. [How access works](#4-how-access-works)
5. [Protect your own pages (no code)](#5-protect-your-own-pages-no-code)
6. [Use it from code](#6-use-it-from-code)
7. [Blazor Server](#7-blazor-server)
8. [URL pattern syntax](#8-url-pattern-syntax)
9. [Configuration reference](#9-configuration-reference)
10. [Database and migrations](#10-database-and-migrations)
11. [Customize the UI](#11-customize-the-ui)
12. [Security](#12-security)
13. [Build and publish the package](#13-build-and-publish-the-package)
14. [Limitations](#14-limitations)

Upgrading from 0.1.x? See [CHANGELOG.md](CHANGELOG.md).

---

## 1. Requirements

- An ASP.NET Core app (MVC, Razor Pages, Minimal APIs or Blazor Server / Interactive Server) on one of these:

  | .NET | EF Core | Package build used | Status |
  |---|---|---|---|
  | .NET 11 | 10 or 11 | `net10.0` | Supported, tested |
  | .NET 10 (LTS) | 10 | `net10.0` | Supported, tested |
  | .NET 9 | 9 | `net9.0` | Tested. .NET 9 itself is out of Microsoft support since 10 November 2026 |

  .NET 8 and older, and .NET Framework, are not supported.
- An EF Core relational provider package for your database whose major version matches your EF Core, for example `Microsoft.EntityFrameworkCore.SqlServer`. See [10.1 Supported databases](#101-supported-databases).

## 2. Install

From a NuGet feed (nuget.org, GitHub Packages, Azure Artifacts or a local folder, see [section 13](#13-build-and-publish-the-package)):

```bash
dotnet add package SuperAdmin.Rbac --version 0.4.0
dotnet add package Microsoft.EntityFrameworkCore.SqlServer   # or .Sqlite, Npgsql.EntityFrameworkCore.PostgreSQL, ...
```

From a local `.nupkg` file without a server:

```bash
# put SuperAdmin.Rbac.0.6.0.nupkg in a folder, for example C:\nuget-local
dotnet nuget add source C:\nuget-local --name local
dotnet add package SuperAdmin.Rbac --version 0.4.0 --source local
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

1. Set the first admin password with user-secrets or an environment variable (never in appsettings):

   ```bash
   dotnet user-secrets set "SuperAdmin:Seed:AdminPassword" "a-long-password"
   ```

   Run the app. On the first start it creates the user `admin` with that password.
   Without a password, in `Development` only, a random password is printed **to the console** (never to the log).
   In other environments no admin user is created. Create one with `dotnet <your app>.dll superadmin seed-admin` (see [10.5](#105-command-line)).
2. Open `/admin`. You are redirected to `/admin/auth/login`.

   ![Login page](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/login.png)

3. Sign in. You must change the generated password first.

   ![Change password page](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/change-password.png)

4. You land on the dashboard. The sidebar shows **Admin → Users, Roles, Permissions, Menu, Routes, Operation log**.

   ![Dashboard of a super administrator](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/dashboard.png)

### 3.4 Try the sample

```bash
cd samples/Sample.Web
dotnet run -f net10.0               # also runs on net9.0 and net11.0
# open https://localhost:7191/admin
# admin  / Admin#12345   (super administrator, development only)
# editor / Editor#12345  (Editor role: sees only Dashboard and Content > Posts)
# Settings > Two-factor sign-in: try it with an authenticator app (Auth:TwoFactor = Optional here)

cd samples/Sample.Panel           # a shop with lists and forms of products, categories, prices and campaigns (SuperAdmin.Panel)
dotnet run -f net10.0
# open https://localhost:7193/admin/products
# admin / Admin#12345

cd samples/Sample.Blazor          # the same with a Blazor Server app, see section 7
dotnet run
# open https://localhost:7192/admin/app
# analyst / Analyst#12345 (Analyst role: App home and Reports, not Orders)
```

Signed in as `editor`, the sidebar shows only the items the Editor role may open:

![Dashboard of the editor user](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/editor-dashboard.png)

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

![Access denied page](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/denied.png)

To check what one user can open and see, go to **Users** and click the user name. The access view lists the roles, every effective permission with its source, and the visible menu:

![User access view](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/user-access.png)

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

   ![Routes page](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/routes.png)

   You can also go to **Permissions → New** and enter the rules yourself:

   | Slug | Name | URL rules |
   |---|---|---|
   | `posts.list` | List posts | `GET /admin/posts` |
   | `posts.edit` | Edit posts | `GET,POST /admin/posts/{id}/edit` |
   | `posts.delete` | Delete posts | `POST /admin/posts/{id}/delete` |

   ![Permission form with URL rules](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/permission-edit.png)

   The **Permissions** list shows every slug with its URL rules:

   ![Permissions list](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/permissions.png)

2. **Roles → New**: create `Editor` and tick `posts.list` and `posts.edit`.

   ![Role form](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/role-edit.png)

3. **Users → New**: create a user with the `Editor` role.

   ![New user form](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/user-new.png)

4. **Menu → New item**: title `Posts`, URL `/admin/posts`, icon `icon-newspaper`. Or click the menu icon on the **Routes** page.

   ![New menu item form](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/menu-edit.png)

   The **Menu** page shows the whole tree. Use the arrows to reorder items, and the switch to hide an item, with everything inside it, from the menu of every user, super admins too. Hiding does not protect the page: that is what permissions are for.

   ![Menu tree](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/menu.png)

The editor now sees **Posts** in the sidebar and can list and edit posts. A delete request returns 403. Other users do not see the menu item at all.

![Posts page inside the admin shell, seen by the editor](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/posts.png)

To render your page inside the admin shell (header + role-aware sidebar), use the admin layout:

```cshtml
@* Views/_ViewStart.cshtml (or per view) *@
@{ Layout = SuperAdmin.Rbac.SuperAdminDefaults.Layout; }
```

```cshtml
@* Views/_ViewImports.cshtml *@
@addTagHelper *, SuperAdmin.Rbac
```

Set `ViewData["Title"]` and optionally `ViewData["Description"]` in your view. The CSS classes `sa-card`, `sa-table-wrap` and `sa-table`, Bootstrap 5.3 and Font Awesome (`icon-*` classes) are available.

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

The services create one short-lived `DbContext` per call (through `IDbContextFactory<SuperAdminDbContext>`), so they are safe to call concurrently, for example from several Blazor components of one circuit.

### 6.7 Import users from another system

`UserInput` accepts an existing ASP.NET Core Identity password hash (`PasswordHasher` v2 or v3, the format of `AspNetUsers.PasswordHash`), the old user id, an existing lockout and extra fields. Users keep their passwords:

```csharp
foreach (var old in legacyUsers)
{
    await users.CreateAsync(AccessSnapshot.System, new UserInput
    {
        Id = old.Id,                        // optional: keep the id (identity insert is handled on SQL Server and PostgreSQL)
        UserName = old.UserName,
        DisplayName = old.FullName,
        Email = old.Email,
        PasswordHash = old.PasswordHash,    // instead of Password, never both
        LockoutEnd = old.LockoutEnd,        // UTC
        MustChangePassword = old.MustChangePassword,
        Attributes = new() { ["mobile"] = old.Mobile, ["employeeId"] = old.EmployeeId },
        RoleIds = { editorRoleId },
    });
}
```

### 6.8 Extra user fields

`sa_users.Attributes` stores host-defined fields (mobile, employee id, ...) as a JSON object of strings. Set them with `UserInput.Attributes`, read them with `SaUser.GetAttributes()` or from the cached snapshot:

```csharp
var me = await admin.GetAsync();
var mobile = me?.Attributes.GetValueOrDefault("mobile");
```

### 6.9 Events and your own audit table

Implement only the methods you need and register the class. Several handlers may be registered. They run after the change is saved; an exception is logged and does not undo the change.

```csharp
public sealed class AuditEvents(MyDbContext db) : ISuperAdminEvents
{
    public async Task SignInFailedAsync(SignInFailedEvent e, CancellationToken ct)
    {
        db.AdminAuditLog.Add(new() { Action = "login-failed", UserName = e.UserName, Detail = e.Reason.ToString(), Ip = e.Ip, At = e.At });
        await db.SaveChangesAsync(ct);
    }

    public async Task UserChangedAsync(UserChangedEvent e, CancellationToken ct) { /* Created, Updated, Deleted, PasswordChanged, ... */ }
}

builder.Services.AddScoped<ISuperAdminEvents, AuditEvents>();
```

Events: `SignedIn`, `SignInFailed` (with the reason: unknown user, wrong password, locked out, inactive, rate limited), `SignedOut`, `UserChanged`, `RoleChanged`, `PermissionChanged`, `MenuChanged`, `PanelSettingsChanged`. Each carries the acting user (`Actor`) and the time.

The operation log (write requests with redacted input) can go to your table too. Sinks are additive; turn off the built-in table with `OperationLog:WriteToDatabase = false`:

```csharp
public sealed class AuditSink(MyDbContext db) : IOperationLogSink
{
    public async Task WriteAsync(IReadOnlyList<SaOperationLog> entries, CancellationToken ct)
    {
        db.AdminAuditLog.AddRange(entries.Select(e => new AdminAuditLog { Action = e.Method + " " + e.Path, UserName = e.UserName, Detail = e.Input, At = e.CreatedAt }));
        await db.SaveChangesAsync(ct);
    }
}

builder.Services.AddScoped<IOperationLogSink, AuditSink>();
```

## 7. Blazor Server

The URL guard is middleware, so it sees HTTP requests only. In Blazor Server (and Interactive Server render mode) a navigation inside the circuit sends no request. The Blazor layer closes that gap.

```csharp
builder.Services.AddSuperAdmin(builder.Configuration.GetSection("SuperAdmin"), db => db.UseSqlServer(cs));
builder.Services.AddSuperAdminBlazor();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
...
app.UseAuthentication();
app.UseSuperAdmin();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapSuperAdmin();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
```

```json
"SuperAdmin": { "Auth": { "SetDefaultScheme": true } }
```

`SetDefaultScheme` makes the `SuperAdmin` cookie the default scheme, so the Blazor hub connection, `[Authorize]`, `AuthorizeView` and `HttpContext.User` all see the admin user. Leave it off if your app signs users in with its own default scheme.

What `AddSuperAdminBlazor()` gives you:

| Piece | What it does |
|---|---|
| Revalidating `AuthenticationStateProvider` | Every `Auth:RevalidationMinutes` (default 1) the circuit re-checks that the user is active and the security stamp matches. Deactivate, force logout and password change end open circuits. |
| `[HasUrlPermission]` | Checks the permission URL rules for the page. `AuthorizeRouteView` runs it on **every in-circuit navigation**. Same as `[Authorize(Policy = SuperAdminDefaults.UrlPolicy)]`. Also works on MVC, Razor Pages and Minimal API endpoints. |
| `<SaCan>` | Razor component version of `<sa-can>`. |
| `<SuperAdminMenu />` | The role-aware menu tree as a component. Renders the panel's sidebar markup; `Variant="SuperAdminMenuVariant.Plain"` gives a plain list (`sa-menu` classes) and `ItemTemplate` your own link markup. |
| `SuperAdminLayout` | The panel shell (header, user menu with logout, sidebar with search and menu). Same markup as the Razor Pages layout. |
| `<SuperAdminHead />`, `<SuperAdminScripts />` | The panel's CSS, `UI:Stylesheets` and colour-mode script for `<head>`; Bootstrap and `superadmin.js` for `<body>`. |
| Circuit-aware `ICurrentAdmin` | Reads the current (revalidated) user on every call instead of keeping a snapshot for the whole circuit. |

Use `AuthorizeRouteView` in `Routes.razor` and put the attribute on each page:

```razor
@* Routes.razor *@
<Router AppAssembly="typeof(Program).Assembly">
    <Found Context="routeData">
        <AuthorizeRouteView RouteData="routeData" DefaultLayout="typeof(Layout.MainLayout)">
            <NotAuthorized>Access denied.</NotAuthorized>
        </AuthorizeRouteView>
    </Found>
</Router>
```

```razor
@* Pages/Reports.razor *@
@page "/admin/reports"
@attribute [HasUrlPermission]

<SaCan Permission="reports.export">
    <ChildContent><button>Export CSV</button></ChildContent>
    <Denied>You may read reports but not export them.</Denied>
</SaCan>
<SaCan Url="/admin/orders"><a href="admin/orders">Orders</a></SaCan>
```

Give Blazor pages the same shell as the admin panel. `App.razor` loads the package files:

```razor
@* App.razor *@
<head>
    <base href="/" />
    <SuperAdminHead />                     @* theme CSS, UI:Stylesheets, colour mode *@
    <HeadOutlet @rendermode="InteractiveServer" />
</head>
<body>
    <Routes @rendermode="InteractiveServer" />
    <SuperAdminScripts />                  @* Bootstrap bundle + superadmin.js *@
    <script src="@Assets["_framework/blazor.web.js"]"></script>
</body>
```

Then use `SuperAdminLayout` as the layout, either directly (`DefaultLayout="typeof(SuperAdminLayout)"`) or under your own layout:

```razor
@* Layout/MainLayout.razor *@
@inherits LayoutComponentBase
@layout SuperAdminLayout

<ErrorBoundary>@Body</ErrorBoundary>
```

The sidebar menu, its search box, the collapse toggle and the user menu work in the circuit: `superadmin.js` uses delegated handlers, so Blazor re-renders do not break them. The active menu item follows in-circuit navigation. To build your own shell instead, use `<SuperAdminMenu />` alone (sidebar markup) or `<SuperAdminMenu Variant="SuperAdminMenuVariant.Plain" />` (a plain list to style yourself).

When the whole app is protected (`Protection:Scope = All`), the Blazor script (`/_framework/*`), the hub (`/_blazor`, `/_blazor/*`) and `MapStaticAssets()` files need a signed-in user but **no URL rule**, so every admin user gets a working circuit. The pages themselves stay protected by `[HasUrlPermission]`. Turn this off with `Protection:SkipUrlRulesForAssets = false`, or make the paths public with `Protection:AnonymousPaths`.

Add `@using SuperAdmin.Rbac.Blazor` and `@using SuperAdmin.Rbac.Authorization` to `_Imports.razor`. The [Blazor sample](samples/Sample.Blazor) runs all of this (`analyst` / `Analyst#12345`):

![Blazor page with the filtered menu and SaCan](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/blazor-reports.png)

![In-circuit navigation to a page without permission](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/blazor-denied.png)

> Blazor WebAssembly runs in the browser, so it cannot be trusted with authorization. Protect its server APIs with the URL guard and `[HasPermission]`.

## 8. URL pattern syntax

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

![URL tester](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/url-tester.png)

## 9. Configuration reference

All keys live under the `SuperAdmin` section. You can also set them in code: `AddSuperAdmin(config, db => ..., o => o.RoutePrefix = "backoffice")`.

| Key | Default | Description |
|---|---|---|
| `RoutePrefix` | `admin` | URL prefix of the panel |
| `Title`, `Logo`, `LogoMini`, `LoginBackgroundImage` | | Branding (logo values are HTML from config). The [Panel settings](#panel-settings) can replace `Title` |
| `Manual:Show` | `true` | The user manual under each page. The Panel settings can replace this and the language |
| `Manual:Language` | `English` | `English`, `Bangla` or `Both` |
| `Manual:ShowPanel` / `ShowProject` | `true` / `false` | The manuals of the panel's own pages, and of the application's pages |
| `Hierarchy:Enabled` | `false` | The [user hierarchy](#user-hierarchy). A new database starts with it on. The switches on the **Users** page win over these keys |
| `Hierarchy:InheritPermissions` / `InheritRows` / `LimitUsers` | `true` | What the hierarchy does. Each user can have values of their own |
| `Hierarchy:TopUserId` | `1` | The user at the top of the tree |
| `History:Enabled` | `true` | `false` keeps no new changes in the [change history](#change-history) |
| `History:Except` | `[]` | Tables or entity classes whose changes are not kept |
| `Protection:Scope` | `Prefix` | `Prefix` protects `Protection:Paths` (default: the prefix). `All` protects the whole app |
| `Protection:Paths` | `[]` → `/admin` | Path prefixes to protect when `Scope = Prefix` |
| `Protection:AnonymousPaths` | `[]` | Extra public patterns. Login, denied and `/_content/*` are always public |
| `Protection:ApiPaths` | `[]` → `/admin/api/*` | Patterns that get 401/403 instead of redirects |
| `Protection:SkipUrlRulesForAssets` | `true` | `MapStaticAssets()` files and Blazor framework requests (`/_framework/*`, `/_blazor`) need login but no URL rule |
| `Auth:CookieName` | `.SuperAdmin.Auth` | |
| `Auth:CookieSecurePolicy` | `SameAsRequest` | Set `Always` in production |
| `Auth:ExpireMinutes` / `SlidingExpiration` | `60` / `true` | Session lifetime |
| `Auth:AllowRememberMe` / `RememberMeDays` | `true` / `14` | |
| `Auth:MaxFailedAttempts` / `LockoutMinutes` | `5` / `15` | Per-user lockout. Wrong two-factor codes count too |
| `Auth:TwoFactor` | `Off` | `Off`, `Optional` or `Required`: sign-in with an authenticator app code. See [Two-factor sign-in](#two-factor-sign-in) |
| `Auth:TwoFactorIssuer` | `Title` | Account name shown in the authenticator app |
| `Auth:LoginPermitLimit` / `LoginWindowSeconds` | `10` / `60` | Per-IP login rate limit (0 disables) |
| `Auth:PasswordMinLength` / `PasswordMaxLength` | `8` / `128` | |
| `Auth:SetDefaultScheme` | `false` | Make the `SuperAdmin` cookie the default authentication scheme (Blazor, `[Authorize]`, `HttpContext.User`) |
| `Auth:RevalidationMinutes` | `1` | Blazor Server: how often open circuits re-check the user |
| `Database:TablePrefix` | `sa_` | |
| `Database:Schema` | null | For example `admin` on SQL Server or PostgreSQL (on Oracle and MySQL the schema is the user/database) |
| `Database:Mode` | `Auto` | `Auto`, `Create`, `Migrate` or `None`. See [10.2](#102-modes) |
| `Database:AutoMigrate` | `true` | Obsolete. `false` is the same as `Mode = None` |
| `Cache:VersionCheckSeconds` | `5` | Web farm only: how often other instances notice changes. `0` = single instance |
| `Cache:UserSnapshotMinutes` | `10` | Sliding cache lifetime per user |
| `OperationLog:Enabled` | `true` | |
| `OperationLog:Methods` | `[]` → POST, PUT, PATCH, DELETE | |
| `OperationLog:Except` | `[]` | Patterns never logged (the log page itself is always excluded) |
| `OperationLog:RedactKeys` | `[]` | Extra names to mask, in the change history too. `password`, `secret`, `token`, `api_key`, `private_key`, `recovery_code`, `authorization` and the two-factor code are always masked |
| `OperationLog:MaxBodyBytes` / `RetentionDays` | `65536` / `90` | |
| `OperationLog:WriteToDatabase` | `true` | `false` when only your `IOperationLogSink` should receive entries |
| `Seed:Enabled` | `true` | Seeds only what is missing (idempotent) |
| `Seed:AdminUserName` / `AdminPassword` | `admin` / null | Null: random password on the console in `Development`, no admin user elsewhere. Never logged |
| `Seed:ForcePasswordChange` | `true` | |
| `UI:Enabled` | `true` | `false` removes every built-in page. Guard, cookie and services keep working |
| `UI:Pages` | `All` | `Account` (login, logout, denied, profile, password), `Management` (dashboard, users, roles, ...) or `All` |
| `UI:Stylesheets` | `[]` | Extra CSS files loaded after the package CSS on every panel page (built-in pages, sign-in page, `<SuperAdminHead />`). `~/`, `/` or absolute URLs. Local entries are public, so the sign-in page can load them under `Scope = All`. See [Theme and colours](#theme-and-colours) |
| `UI:Scripts` | `[]` | Extra JavaScript files loaded at the end of every panel page, the sign-in page included, and by `<SuperAdminScripts />`. The same addresses as `UI:Stylesheets`, and local entries are public too |
| `UI:Template` | `bootstrap-classic` | The look of the panel: `bootstrap-classic`, `tailwind-light` or a name from `UI:Templates`. The **Templates** page wins over it |
| `UI:Templates` | `[]` | Templates of your own: `Name`, `Label`, `Stylesheets`, `Scripts`, `Extends`, `Swatches` |
| `UI:ColorMode` | `Light` | `Light`, `Dark` or `Auto` (follows the browser) |
| `UI:ShowFooter` | `true` | Footer with the package version and a link to super-admin.org |

### Panel settings

Administrators change some of these values on **Admin > Panel settings** (`/admin/auth/panel`): the name of the panel, two-factor sign-in, what the operation log keeps, and the user manual. A choice made there wins over the configuration, on every instance. A choice left on **Default** keeps the configured value. In code, read `IPanelSettings` for the values that apply:

```csharp
PanelSettings settings = await panelSettings.GetAsync();   // settings.Title, settings.TwoFactor, ...
```

## 10. Database and migrations

Tables (with the default prefix): `sa_users`, `sa_roles`, `sa_permissions`, `sa_permission_routes`, `sa_menus`, `sa_user_roles`, `sa_role_permissions`, `sa_user_permissions`, `sa_role_menus`, `sa_operation_logs`, `sa_change_history`, `sa_settings`.

All `DateTime` values are stored and read as UTC (`DateTimeKind.Utc`), so `ToLocalTime()` gives the right local time.

The plugin has its own `SuperAdminDbContext` and connection string. Its tables can live in your app database or in a separate one, even on another database server.

### 10.1 Supported databases

Install the provider for your database (EF Core 9 on .NET 9; EF Core 10 or 11 on .NET 10 and 11) and pass it to `AddSuperAdmin`:

| Database | Provider package | `AddSuperAdmin(..., db => ...)` | Tested |
|---|---|---|---|
| SQL Server, Azure SQL, LocalDB | `Microsoft.EntityFrameworkCore.SqlServer` | `db.UseSqlServer(cs)` | Yes (LocalDB, EF Core 9, 10, 11) |
| PostgreSQL | `Npgsql.EntityFrameworkCore.PostgreSQL` | `db.UseNpgsql(cs)` | Yes (17, EF Core 9, 10, 11) |
| MySQL | `MySql.EntityFrameworkCore` (Oracle's provider) | `db.UseMySQL(cs)` | Yes (9.1, EF Core 9 and 10) |
| Oracle 23ai | `Oracle.EntityFrameworkCore` | `db.UseOracle(cs)` | Script and model checks only |
| Oracle 19c / 21c | `Oracle.EntityFrameworkCore` | `db.UseOracle(cs, o => o.UseOracleSQLCompatibility(OracleSQLCompatibility.DatabaseVersion19))` | Script and model checks only |
| SQLite | `Microsoft.EntityFrameworkCore.Sqlite` | `db.UseSqlite(cs)` | Yes (EF Core 9, 10, 11) |
| MongoDB | - | Not supported | - |

"Yes" means the provider test suite (`tests/.../ProviderTests.cs`: create, seed, users, roles, permissions, menus, import with explicit ids, UTC dates, log purge, install/re-run/upgrade scripts) passes against a real server. Run it against your own server with `SA_TEST_SQLSERVER`, `SA_TEST_POSTGRES`, `SA_TEST_MYSQL` or `SA_TEST_ORACLE` set to a connection string. The same variables run the list and form tests of `SuperAdmin.Panel` (`tests/SuperAdmin.Panel.Tests`) against PostgreSQL and MySQL. They make two new databases for each run and delete them at the end, so the user needs the right to create databases.

Notes:

- **EF Core 11**: `MySql.EntityFrameworkCore` and `Oracle.EntityFrameworkCore` have no EF Core 11 release yet. On .NET 11 with MySQL or Oracle, stay on EF Core 10 (their 10.x packages); the package works with both.
- **MySQL / MariaDB**: `Pomelo.EntityFrameworkCore.MySql` has no EF Core 10 release yet (latest 9.0.0), so use `MySql.EntityFrameworkCore`. On .NET 9, Pomelo 9.0.0 should also work (not tested). For the SQL scripts through ADO.NET, add `Allow User Variables=True` to the connection string. MariaDB is not tested.
- **Oracle**: `''` is `NULL` in Oracle, so the "any method" column `sa_permission_routes.HttpMethods` is nullable there. JSON attributes, logged input and settings are `NCLOB`. The shipped `sql/oracle` scripts use `BOOLEAN` (23ai); for 19c/21c set the compatibility option above and generate the script with `superadmin sql-script`.
- **MongoDB**: the plugin needs a relational database (joins, integer identities, transactions). If your app data is in MongoDB, keep the plugin tables in a small relational database, for example SQLite or PostgreSQL. Only the admin users, roles and permissions live there.

### 10.2 Modes

`InitializeSuperAdminAsync()` handles the schema according to `Database:Mode`, then **checks every plugin table and column and stops the app with a clear error if one is missing**, instead of failing on the first request.

| Mode | What it does |
|---|---|
| `Auto` (default) | Apply your EF Core migrations if the app has them, otherwise like `Create` |
| `Create` | Create the plugin tables if none exist, and add tables and columns introduced by newer package versions. Works in a database that already has your tables |
| `Migrate` | Apply your EF Core migrations only |
| `None` | Touch nothing, only check. For teams that create schemas with reviewed SQL scripts |

### 10.3 EF Core migrations

Keep the migrations in your app:

```csharp
builder.Services.AddSuperAdmin(builder.Configuration.GetSection("SuperAdmin"),
    db => db.UseSqlServer(cs, sql => sql.MigrationsAssembly(typeof(Program).Assembly.GetName().Name)));
```

```bash
dotnet add package Microsoft.EntityFrameworkCore.Design
dotnet ef migrations add SuperAdminInit --context SuperAdminDbContext --output-dir Data/SuperAdminMigrations
dotnet ef migrations add SuperAdminVNext --context SuperAdminDbContext --output-dir Data/SuperAdminMigrations   # after package upgrades
```

When migrations exist, `InitializeSuperAdminAsync()` applies them. Use `Mode = None` to apply them yourself, for example with `dotnet ef database update --context SuperAdminDbContext` in CI/CD.

### 10.4 SQL scripts (no EF migrations)

The package contains ready scripts for the default prefix `sa_` and the default schema, in its `sql` folder (`~/.nuget/packages/superadmin.rbac/<version>/sql/`):

Each of the folders `sqlserver`, `postgresql`, `mysql`, `oracle` and `sqlite` has:

| File | What it does |
|---|---|
| `0001_init.sql` | Creates all tables and indexes, and adds columns of newer versions to existing tables |
| `0002_user_attributes.sql` | Upgrade from 0.1.x: adds `sa_users.Attributes` |
| `0003_two_factor.sql` | Upgrade from 0.3.x or older: adds the two-factor columns of `sa_users` |
| `0004_hierarchy_and_history.sql` | Upgrade from 0.5.x or older: adds the user hierarchy and the change history |

Every script is **safe to run again**: SQL Server wraps each statement in an existence check (and sets `ANSI_NULLS` / `QUOTED_IDENTIFIER`), PostgreSQL and SQLite use `IF NOT EXISTS`, MySQL checks `information_schema`, and Oracle ignores "already exists" errors (ORA-00955, ORA-01408, ORA-01430). SQLite has no `ADD COLUMN IF NOT EXISTS`, so its upgrade statements are comments you run once.

For another prefix, schema or Oracle 19c, generate the script from your configuration (no database connection is opened):

```csharp
var sql = app.GenerateSuperAdminSqlScript();   // or IServiceProvider.GenerateSuperAdminSqlScript()
```

The generated script always contains the upgrade statements too, so after a package upgrade you can regenerate and re-run it. Run the script with your usual tooling, then set `Database:Mode` to `None`. With `Mode = None` the app stops at startup and lists any missing table or column.

### 10.5 Command line

Add one line to `Program.cs`, after your `Map...` calls so that the commands find your pages:

```csharp
app.MapSuperAdmin();
app.MapControllers();
if (await app.RunSuperAdminCommandAsync(args)) return;
```

```bash
dotnet run -- superadmin sql-script --output superadmin.sql      # the create script for this configuration
dotnet MyApp.dll superadmin seed-admin --user admin               # create the schema (per Mode) and an admin user
dotnet MyApp.dll superadmin create-user --user jane --name "Jane Doe" --roles editor --must-change
dotnet MyApp.dll superadmin reset-password --user jane            # set a new password, unlock the user, end their sessions
dotnet MyApp.dll superadmin reset-2fa --user admin                # turn two-factor sign-in off for a user who lost the phone
dotnet MyApp.dll superadmin menu --dry-run                        # list the pages that the menu does not have; without --dry-run it adds them
dotnet MyApp.dll superadmin permissions --dry-run                 # the same for endpoints that no permission covers
dotnet MyApp.dll superadmin export-seed --output panel.json       # permissions, roles and menu as JSON; --users adds the users
dotnet MyApp.dll superadmin import-seed --file panel.json         # add what this database does not have yet
dotnet MyApp.dll superadmin template tailwind-light             # the look for every admin; no name lists them, --reset goes back to UI:Template
dotnet MyApp.dll superadmin hierarchy --enable                    # the switches of the user hierarchy; no option shows them
dotnet MyApp.dll superadmin history --prune 365                   # delete changes older than 365 days; without --prune it shows how many there are
dotnet MyApp.dll superadmin manual --project show                 # which user manuals show, and their language
dotnet MyApp.dll superadmin redact-log --dry-run                  # secrets that older versions kept in the operation log; without --dry-run it masks them
```

`import-seed` never changes a row that exists. A file made with `--users` holds password hashes: keep it out of source control.

`seed-admin`, `create-user` and `reset-password` read the password from the `SUPERADMIN_ADMIN_PASSWORD` environment variable or asks for it without echoing it. The password is never written to the log.

## 11. Customize the UI

The panel is a Razor Class Library. Any file can be overridden by a file with the same path in your app:

| To change | Create in your app |
|---|---|
| Layout (header, sidebar) | `Areas/SuperAdmin/Pages/Shared/_AdminLayout.cshtml` |
| Sidebar menu markup | `Views/Shared/Components/SuperAdminMenu/Default.cshtml` (model: `SuperAdmin.Rbac.Menu.MenuViewModel`) |
| Login page | `Areas/SuperAdmin/Pages/Auth/Login.cshtml` (keep `@model SuperAdmin.Rbac.UI.Pages.Auth.LoginModel`) |
| Dashboard | `Areas/SuperAdmin/Pages/Index.cshtml` (keep `@model SuperAdmin.Rbac.UI.Pages.IndexModel`) |

To use only the login, the guard and the services with your own management screens, turn pages off:

```json
"SuperAdmin": { "UI": { "Pages": "Account" } }      // login, logout, denied, profile, password change
"SuperAdmin": { "UI": { "Enabled": false } }        // no built-in pages at all
```

Static files are served from `/_content/SuperAdmin.Rbac/` (`super-admin/css/styles.css`, `superadmin.css`, `superadmin.js`, `color-mode.js`, Bootstrap 5.3 and Font Awesome 5, using `icon-*` class names). The paths are also constants on `SuperAdminAssets`.

### Templates

A template is the look of the panel: stylesheets and scripts over the same pages. Two are built in, **Bootstrap Classic** (`bootstrap-classic`, the default) and **Tailwind Light** (`tailwind-light`). Pick one in `appsettings.json`, or for every admin on **Admin > Templates** (`/admin/auth/templates`):

```json
"SuperAdmin": { "UI": { "Template": "tailwind-light" } }
```

Add your own. It may extend another template, whose files load first:

```json
"SuperAdmin": {
  "UI": {
    "Templates": [
      {
        "Name": "brand",
        "Label": "Our brand",
        "Extends": "tailwind-light",
        "Stylesheets": [ "~/css/brand.css" ],
        "Swatches": { "Sidebar": "#3b0764", "Header": "#ffffff", "Background": "#faf5ff", "Primary": "#9333ea" }
      }
    ]
  }
}
```

The `html` element has `data-sa-template="brand tailwind-light"`, so a stylesheet can aim at one template. A template with a wrong name, colour or `Extends` stops the app at startup with a message.

### User manuals

Every built-in page has a manual under its content. Give your own pages one, or replace a built-in one by using its key (`auth/users`, `dashboard`):

```csharp
builder.Services.AddSuperAdmin(config, db => db.UseSqlServer(...), o =>
{
    o.Manuals["posts/{id}/edit"] = new PageManual
    {
        Title = "Edit a post",
        English = "Write a post. Visitors see it once it is published.",
        Bangla = "পোস্ট লিখুন। প্রকাশ করলে ভিজিটররা দেখতে পাবেন।",         // optional: empty shows the English text
        Steps =
        {
            new ManualStep("#title", "Type the title.", "শিরোনাম লিখুন।"),   // a CSS selector of the field
            new ManualStep("#status", "Choose Published."),
        },
        Needs = { new ManualNeed("categories", "A post belongs to a category.") },
    };
});
```

The button **Show the steps on the page** puts the number of each step at its selector. A step whose selector is not on the page is left out.

The manuals of your own pages are hidden by default. Show them with `Manual:ShowProject = true`, on the **Panel settings** page, or with `superadmin manual --project show`.

### Theme and colours

The panel uses Bootstrap 5.3 with the super-admin theme. Its colours are CSS variables, so your app can apply its brand without replacing the package views. Put the variables in a stylesheet and list it in `UI:Stylesheets`. It then loads on the sign-in page, the built-in pages and Blazor pages with `<SuperAdminHead />`:

```json
"SuperAdmin": { "UI": { "Stylesheets": [ "~/css/admin-brand.css" ], "ColorMode": "Auto" } }
```

```css
/* wwwroot/css/admin-brand.css */
:root {
    --sa-accent: #e11d48;          /* primary buttons, checkboxes, pagination, active menu bar */
    --sa-sidebar-bg: #1f2937;      /* sidebar, logo area, user menu header */
}
```

| Variable | Default (light) | Used for |
|---|---|---|
| `--sa-accent` | `#3a96ff` | `.btn-primary`, `.btn-outline-primary`, checked checkboxes, pagination, pills, active menu bar |
| `--sa-sidebar-bg` / `--sa-sidebar-active-bg` / `--sa-sidebar-darker-bg` | `#263544` / `#212d3a` / `#1c2631` | Sidebar, logo area and its hover |
| `--sa-sidebar-text` / `--sa-sidebar-text-hover` / `--sa-sidebar-link-active` | `#a7a7be` / `#fff` / `#72afd2` | Menu links |
| `--sa-sidebar-border` | `#424d5a` | Line next to sub-menus |
| `--sa-main-bg` | `#ecf0f5` | Page background |
| `--sa-surface-bg` | body background | Cards, tables, header |
| `--sa-hover-bg` | `#f8f8f8` | Header item hover |
| `--sa-text-color` | `#515151` | Table text |
| `--sa-table-border-color`, `--sa-input-border-color`, `--sa-check-border-color` | | Table, input and checkbox borders |
| `--sa-menu-width` / `--sa-menu-closed-width` | `280px` / `55px` | Sidebar width, open and collapsed |

`UI:ColorMode = Dark` or `Auto` switches Bootstrap's `data-bs-theme`, and every `--sa-*` variable has a dark value. To change a colour in dark mode only, use `[data-bs-theme=dark] { --sa-main-bg: #111; }`.

Other Bootstrap colours (`.btn-success`, `.text-bg-warning`, ...) are compiled in. The theme is built from `theme/` in the repository (`npm install && npm run build`); edit `theme/_settings.scss` there for deeper changes.

> If you run with an environment other than `Development` straight from the build output (not published), call `builder.WebHost.UseStaticWebAssets();` so that `/_content/...` files are found. Published apps do not need this.

## 12. Security

What the plugin does for you:

- **Default deny** inside the protected scope. Endpoints without a matching rule are reachable only by super admins. The guard runs for every request, even on endpoints that carry their own `[Authorize]`.
- **Login protection**: per-IP rate limit plus per-user lockout. Unknown users and wrong passwords get the same message and similar timing. `returnUrl` must be local. Logout is POST with an antiforgery token. Optional [two-factor sign-in](#two-factor-sign-in) with an authenticator app.
- **Sessions**: HttpOnly cookie with no permissions inside. Password change, deactivation and "force logout" rotate the user's security stamp. Old sessions end on the next request, and open Blazor circuits at the next revalidation.
- **Seeding**: the first admin password is never written to the log (log files and aggregators keep it forever).
- **Server-side safety rules** (not only hidden buttons):
  - you cannot delete or deactivate yourself;
  - the last active super admin cannot be removed;
  - only super admins can change super-admin users or roles, or grant the super-admin flag;
  - non-super-admins can grant only permissions they hold themselves (no privilege escalation);
  - only super admins (or holders of `*`) can create or change permissions and their URL rules;
  - system roles and permissions cannot be deleted.
- **Menu URLs** accept only app paths or `http(s)` URLs, so `javascript:` links are rejected. Sidebar search uses the already filtered menu.
- **Operation log and change history** mask secrets by name at any depth in form values, JSON and query strings. Add names with `OperationLog:RedactKeys`.
- **User hierarchy** (when on): users who are not super administrators change only the users below them, and give only roles below their level and permissions they have.

  ![Operation log](https://raw.githubusercontent.com/super-admin-org/super-admin-aspnetcore/main/docs/images/operation-log.png)

Production checklist:

- [ ] `Auth:CookieSecurePolicy = Always` and HTTPS only.
- [ ] Admin password from user-secrets, environment or a vault. Never commit it.
- [ ] Behind a proxy: configure `ForwardedHeaders` so the rate limit and the log see the real client IP.
- [ ] Web farm: share the ASP.NET Core Data Protection keys (otherwise cookies are invalid across instances) and keep `Cache:VersionCheckSeconds` > 0.
- [ ] Review **Routes** for endpoints marked *super admin only* that should be granted, and for public ones that should not be.
- [ ] Consider `Auth:TwoFactor = Required`, and with two-factor sign-in on, persist the Data Protection keys (see below).

### User hierarchy

Each user has a parent. What a user may do, and the rows they own, also count for the users above them, never for those below. Super administrator roles never flow up.

On an existing database it is off. Set the **Level** of each role and the **Parent** of each user, then turn it on under **Hierarchy settings** above the list of users, or with `superadmin hierarchy --enable`. In a `SuperAdmin.Panel` resource, name the owner of a row to limit its pages to the rows an admin may see:

```csharp
protected override Expression<Func<Order, object?>> Owner => o => o.SellerId;   // int or long, the id of the user
```

More: [super-admin.org/dotnet/user-hierarchy](https://super-admin.org/dotnet/user-hierarchy).

### Change history

**Change history** (`/admin/auth/history`, super administrators only) shows who changed what, with the values before and after, and rolls a change or a whole request back. The tables of the panel and the resources of `SuperAdmin.Panel` are kept without code. For a page of your own, track its DbContext:

```csharp
app.MapPost("/admin/orders/{id}/close", async (int id, ShopDbContext db, IChangeHistory history) =>
{
    history.Track(db);
    (await db.Orders.FindAsync(id))!.Status = "closed";
    await db.SaveChangesAsync();
});
```

To roll those changes back too, name the DbContext at startup: `app.Services.GetRequiredService<IChangeHistory>().AddContext(typeof(ShopDbContext))`. What it does not see is in [Limitations](#14-limitations). More: [super-admin.org/dotnet/change-history](https://super-admin.org/dotnet/change-history).

### Two-factor sign-in

Turn it on with one setting:

```json
"SuperAdmin": { "Auth": { "TwoFactor": "Optional" } }
```

| `Auth:TwoFactor` | Effect |
|---|---|
| `Off` (default) | Not used. No setup page, and sign-in asks only for the password, also for users who set it up earlier. |
| `Optional` | Each user can turn it on under **Settings > Two-factor sign-in**. Users who did are asked for a code after the password. |
| `Required` | Every user needs it. A user without it is sent to the setup page right after the password (and after a forced password change) and can open nothing else until it is set up. |

How it works:

- **Setup**: the user scans a QR code with an authenticator app (Google Authenticator, Microsoft Authenticator, 1Password, Bitwarden, ...) or types the key, then enters the first code. They get 10 recovery codes, shown once.
- **Sign-in**: after the password the user enters the 6-digit code, or a recovery code, on `/admin/auth/two-factor`. The password alone gives only a 5-minute cookie for that page. The guard never accepts it as a session.
- **Lost phone**: the user signs in with a recovery code (each works once). Or an administrator clicks **Reset two-factor** on the user's details page (**Users**, then the user). If no administrator can sign in, run `superadmin reset-2fa --user <name>` ([10.5](#105-command-line)). A reset signs the user out everywhere.
- **Settings page**: with the password, a user can create new recovery codes or turn two-factor sign-in off. In `Required` mode, turning it off means setting it up again right away, for example on a new phone.

Security details:

- Codes are TOTP (RFC 6238: HMAC-SHA1, 6 digits, 30 seconds). One step of clock drift is accepted each way, and each code works only once.
- Wrong codes count towards the same lockout as wrong passwords (`Auth:MaxFailedAttempts`). The right password does not reset that count, so knowing the password does not allow unlimited guesses. Code attempts also use the per-IP rate limit.
- The authenticator secret is encrypted with ASP.NET Core Data Protection. Recovery codes are stored as SHA-256 hashes.
- Turning it on or off, or a reset, rotates the security stamp, so other sessions end. When `Auth:TwoFactor` changes from `Off` to `Optional` or `Required`, sessions that users with two-factor sign-in started without a code end too.
- `Optional` and `Required` need the account pages (`UI:Pages` with `Account`). The app does not start otherwise.

> **Persist the Data Protection keys in production** (`builder.Services.AddDataProtection().PersistKeysToFileSystem(...)`, or to a database, blob storage or key vault, shared by all instances). If the keys are lost, authenticator codes stop working. Users can still sign in with a recovery code, or an administrator resets their two-factor sign-in.

0.4.0 adds three nullable columns to `sa_users`, whatever the setting. `Database:Mode` `Auto` (without your own migrations) and `Create` add them at startup. With your own EF Core migrations, add a migration ([10.3](#103-ef-core-migrations)). With SQL scripts, run `0003_two_factor.sql` or regenerate the script ([10.4](#104-sql-scripts-no-ef-migrations)).

## 13. Build and publish the package

```bash
dotnet test                                                     # unit + integration tests
dotnet pack src/SuperAdmin.Rbac/SuperAdmin.Rbac.csproj -c Release -o artifacts
dotnet pack src/SuperAdmin.Panel/SuperAdmin.Panel.csproj -c Release -o artifacts
# -> artifacts/SuperAdmin.Rbac.0.6.0.nupkg and artifacts/SuperAdmin.Panel.0.6.0.nupkg  (+ .snupkg symbols with Source Link)
```

Releases to nuget.org run from GitHub Actions with Trusted Publishing (no stored API key). Push a SemVer tag. Both packages get the version of the tag:

```bash
git tag v0.2.1
git push origin v0.2.1
```

Use three-part [SemVer](https://semver.org) versions (`0.2.1`, `1.0.0-beta.1`). The workflow refuses other tags. A published version cannot be deleted or reused, only unlisted.

Manual publishing to other feeds:

```bash
# nuget.org (public). Create an API key at https://www.nuget.org/account/apikeys
dotnet nuget push artifacts/SuperAdmin.Rbac.0.6.0.nupkg --api-key <KEY> --source https://api.nuget.org/v3/index.json

# GitHub Packages (private to your org)
dotnet nuget push artifacts/SuperAdmin.Rbac.0.6.0.nupkg --api-key <GITHUB_PAT> --source https://nuget.pkg.github.com/<OWNER>/index.json

# Azure Artifacts
dotnet nuget push artifacts/SuperAdmin.Rbac.0.6.0.nupkg --api-key az --source https://pkgs.dev.azure.com/<ORG>/_packaging/<FEED>/nuget/v3/index.json

# Shared folder / file server (no server needed)
copy artifacts\SuperAdmin.Rbac.0.6.0.nupkg \\fileserver\nuget\
```

> The package ID `SuperAdmin.Rbac` must be free on nuget.org before the first push. If it is taken, change `<PackageId>` (for example `YourCompany.SuperAdmin.Rbac`).

## 14. Limitations

- Blazor WebAssembly: authorization must stay on the server. Protect its APIs; see [Blazor Server](#7-blazor-server) for interactive server apps.
- Relational databases only (see [10.1](#101-supported-databases)); MongoDB is not supported.
- Users are stored in the plugin's own `sa_users` table. ASP.NET Core Identity integration is not included, but Identity password hashes can be imported ([6.7](#67-import-users-from-another-system)).
- No OpenID Connect or JWT yet. Two-factor sign-in supports authenticator apps (TOTP) and recovery codes, not SMS, email codes or passkeys.
- Change history: `ExecuteUpdate`, `ExecuteDelete` and SQL, owned and complex types, and code in a Blazor circuit outside of `IChangeHistory.Begin(...)` are not kept. It is written just after the changes, not in the same transaction.
- English UI only. The user manuals are also in Bangla.

## License

MIT. The admin theme CSS comes from the MIT-licensed super-admin project and includes Bootstrap 5.3 (MIT) and Font Awesome Free (fonts: SIL OFL 1.1; see `wwwroot/fontawesome/LICENSE.txt`).
