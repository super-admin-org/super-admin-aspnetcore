# Changelog

All notable changes to `SuperAdmin.Rbac` and `SuperAdmin.Panel`. Both packages have the same version. Versions follow [SemVer](https://semver.org).

## 0.6.0

The features of the Laravel edition's 2.2.0 and 2.2.1: a user hierarchy, and a change history with rollback. Read **Upgrade** below before you deploy: the database changes.

### Added

- **User hierarchy**: every user has a parent. Permissions and list rows flow **up**, from a user to the users above them, and never down. Super administrator roles never flow up.
  - Roles have a **Level**. While the hierarchy is on, users who are not super administrators can't change a user above their own level, can't create or change a role at or above it, give only roles below it or roles they have, give only permissions they have, and place users only below themselves.
  - Super administrators find the switches and the tree above the list of **Users**: the hierarchy itself, **Inherit permissions**, **Inherit list rows** and **Limit users page**. Each user can have values of their own for the last three.
  - Defaults: `Hierarchy:Enabled`, `InheritPermissions`, `InheritRows`, `LimitUsers` and `TopUserId`. Command: `superadmin hierarchy`. A new database starts with the hierarchy on. An existing one keeps it off until you turn it on.
  - `SuperAdmin.Panel`: override `Owner` in a resource to name the property with the user a row belongs to. Lists, exports, forms, detail pages, trees, deletes and actions then reach only the rows of the admin and of the users below them. `PanelContext.Owned(...)` applies the same limit to your own queries.
- **Change history** (`/admin/auth/history`, for super administrators only): the values before and after of what admins create, change and delete, the links of a row such as the roles of a user, and the files they remove.
  - Roll back one change, or everything of the same request. The page asks before it overwrites a value that changed again later, and a rollback can be rolled back too.
  - The panel's own tables and the DbContexts of your resources are kept without configuration. Override `KeepsHistory` with `false` to leave a resource out, or name tables in `History:Except`. `IChangeHistory.Track(db)` keeps the changes of your own pages.
  - `History:Enabled = false` stops it. `superadmin history` shows how much is kept, and `superadmin history --prune 365` deletes what is older than 365 days.
  - `SuperAdmin.Panel`: files that a change removes wait in a private folder (`TrashFolder`, by default `App_Data/super-admin-trash`), so that a rollback brings them back. A file store of your own needs the new `IPanelFileStore.OpenAsync` for that.
- **Panel settings** and the command `superadmin manual` have a switch each for the manuals of the panel's own pages and of the application's pages. Defaults: `Manual:ShowPanel` and `Manual:ShowProject`.
- `superadmin redact-log` masks the secrets that older versions kept in the operation log. `--dry-run` only counts them.

### Changed

- **The manuals of the application's own pages are hidden by default**: those of `SuperAdmin.Panel` resources and pages, and those in `o.Manuals`. Set `Manual:ShowProject` to `true`, or run `superadmin manual --project show`, to show them again.
- The operation log masks secrets by name at any depth, in JSON texts and in pairs of a name and a value too, and in the query string. `OperationLog:RedactKeys` adds names, for the change history as well. The mask is `*****-filtered-out-*****`; it was `***`.
- `IPanelSettings` has a new member, `SaveHierarchyAsync`, and the management services have new constructor parameters. They are created by dependency injection, so only your own implementations and code that calls the constructors change.

### Upgrade

1. Database: a new table `sa_change_history`, the nullable columns `ParentId`, `InheritPermissions`, `InheritRows` and `LimitUsers` in `sa_users`, and the column `Level` in `sa_roles`.
   - `Database:Mode` `Auto` (without your own migrations) or `Create`: added at startup.
   - Your own EF Core migrations: add a migration (`dotnet ef migrations add SuperAdmin060 --context SuperAdminDbContext`).
   - SQL scripts: run `0004_hierarchy_and_history.sql`, or regenerate the script with `superadmin sql-script` and run it.
2. Run `superadmin menu` to add **Change history** to the menu.
3. Run `superadmin redact-log` once. It overwrites the secrets in the operation log for good. Old database backups still hold them, so change secrets that other people could have read.
4. The hierarchy is off, and all users are below the top user. To use it, set the **Level** of each role and the **Parent** of each user first, then turn it on above the list of users.
5. `App_Data/super-admin-trash` must be writable for the app, and the website must not serve it. ASP.NET Core serves only `wwwroot` unless you add folders. On a web farm, set `TrashFolder` to a shared folder.

### Known limits

- The history does not see `ExecuteUpdate`, `ExecuteDelete` and SQL, owned and complex types, and more than 1000 rows that the database deletes with another row. It is written just after the changes, not in the same transaction. The old values of a row that your code passes to `Update` without loading it are not known.
- Blazor: code in a circuit is kept only inside `IChangeHistory.Begin(...)`.
- A related table on a detail page (`show.Many`) shows every related row. Limit it with `context.Owned(...)` in its query.

## 0.5.0

### Added

- **New package `SuperAdmin.Panel`**: admin pages for your EF Core entities, on top of `SuperAdmin.Rbac`: lists, create and edit forms, detail pages, trees, and pages of widgets. Describe them in a class, register it with `AddSuperAdminPanel(...)`, and map it with `app.MapSuperAdminPanel()`.
  - Columns with fields of relationships, 25 ways to show and change a value, sorting, search, a total row, a column menu and a page size menu.
  - Filters in a panel, in the headings, as tabs or as a row of choices.
  - Drag the rows into an order with mouse, touch or arrow keys: `grid.Sortable(p => p.Position)`.
  - Change values in the list: text, number, date, menu, radio, checkboxes, switches. Data annotations and your own checks apply.
  - Buttons that run your code for a row, for the checked rows or for the list, with a form when you need input.
  - CSV and Excel export of all rows, the page or the checked rows.
  - Each operation has a URL of its own, so permissions decide who may delete, change, order, export or run an action. Buttons that an admin may not use do not show.
  - **Forms**: override `Form(Form<T> form)` and the resource gets `/admin/{slug}/create` and `/admin/{slug}/{id}/edit`, linked from the list.
    - 40 inputs: text, email, URL, phone, IP, colour, password (hashed, kept when left empty), icon, time zone, hidden, number, decimal, currency, stars, slider, year, month, date, date and time, time, date ranges, select, radio buttons, checkboxes, list box, switch, tags, list, key-value pairs, file, image, several files and images.
    - Relationships: `BelongsTo` (a menu of the related rows), `BelongsToMany` (checked rows of a many-to-many), `HasMany` (a table of child rows to add, change and remove), `Rows` and `Embeds` (objects kept as JSON or as owned types), and `Display` for values that only show.
    - Layout: tabs, rows with widths, fieldsets that open and close, lines and HTML. `When(value, ...)` shows inputs only for a value; inputs that do not show are not checked or saved.
    - Checks: required (from the property, or `Required()`), the type, ranges, choices, the column length, data annotations, `Unique()`, `Confirmed()` and your own `Validate(...)`. A form with a problem comes back with the values and a message below each input, and the tab with the problem opens.
    - Files are checked (extension list, size, the first bytes of a picture) and saved only when every value is fine. The default `LocalPanelFileStore` writes to `wwwroot/uploads`; register your own `IPanelFileStore` to keep them elsewhere. A file that the panel saved is deleted when the row no longer refers to it.
    - A concurrency token of the entity stops a save over someone else's change. The parts of the primary key can't change on the edit page.
    - The hooks `SavingAsync` and `SavedAsync` run for forms too; `PanelContext.IsNew` tells a new row.
    - The permissions follow the URLs: `GET` opens a form, `POST` saves it. The **New** and **Edit** buttons show only to admins who may open the pages.
  - **Detail pages**: every row has a read-only page at `/admin/{slug}/{id}`, linked from the list and the edit page. Without a `Show` method it shows the columns and the inputs. `Show(Show<T> show)` picks the fields, with the display options of list columns, and adds `One` (a related row in a panel), `Many` (a table of the rows that belong to the row, with its own pages and order), content of your own and buttons. Delete from the page goes back to the list.
  - **Trees**: `Tree(Tree<T> tree)` shows the rows as a tree in place of the list. Drag rows, or use the arrow keys, then **Save order**; the server refuses an order when rows were added or deleted meanwhile, or when it is deeper than `MaxDepth`. Delete removes the rows below a row too. `form.TreeParent(c => c.ParentId)` is a menu of the tree that leaves out the row, its rows and what would be too deep.
  - **Pages and widgets**: `panel.Page(...)` (a page of widgets), `panel.FormPage(...)` (a form that hands its values to your code and saves no row), `panel.Steps(...)` (a form in steps, its values signed and encrypted in the page), `panel.Dashboard(...)` (widgets on the home page) and `panel.Navbar(...)` (content in the top bar). Widgets: `Text`, `Html`, `Box`, `InfoBox`, `Table`, `Tabs`, `Alert`, `Callout`, `Carousel`, `Collapse`, `Row`, `Span`, `Stack` and `Partial`.
  - Works on SQL Server, PostgreSQL, MySQL, Oracle and SQLite. The tests of lists and forms pass on SQLite, PostgreSQL 17 and MySQL 9 (set `SA_TEST_POSTGRES` or `SA_TEST_MYSQL` to run them on your own server).
  - The tests of detail pages, trees and pages pass on the same databases.
  - **Code generator**: `dotnet run -- superadmin make-resource Product` writes `Admin/ProductResource.cs` from the EF Core model of your app: columns with sorting, search and filters, relationships, a detail page, a tree when the entity points to itself, and an edit form with the right input for each property. `make-form Import` writes a form page. Options: `--context`, `--namespace`, `--output`, `--print`, `--force`.
  - **Extensions**: `builder.Services.AddSuperAdminExtension(...)` adds pages, menu items, permissions, services, styles, scripts and manuals. Write your own with `IPanelExtension`. The page **Extensions** (`/admin/extensions`) and `superadmin extensions --import` add the menu items and permissions that the database lacks.
    - **Log viewer**: reads the files of Serilog, NLog, log4net, the console logger and the new `builder.Logging.AddSuperAdminFile()`. It puts equal errors together with their cause and the steps to fix them, finds entries, and downloads and deletes files. `Suggest(...)` adds advice of your own.
    - **Scheduling**: runs tasks on cron schedules inside the app and shows their last and next runs, output and errors. `superadmin schedule` lists or runs them.
    - **Helpers**, for development: a scaffold that writes an entity and its resource, a database terminal and a page that runs `superadmin` commands. The permission `ext.helpers` can do everything: install them in Development only.
  - See `samples/Sample.Panel`, https://super-admin.org/dotnet/lists, https://super-admin.org/dotnet/forms, https://super-admin.org/dotnet/detail-pages, https://super-admin.org/dotnet/trees and https://super-admin.org/dotnet/pages-and-widgets.
- **Templates**: a template is the look of the panel. Two are built in: **Bootstrap Classic** (`bootstrap-classic`, the look until now and the default) and **Tailwind Light** (`tailwind-light`: frosted cards on a soft gradient, a dark navy sidebar, rounded controls, in light and dark mode). Pick one with `UI:Template`, on the new **Templates** page (`/admin/auth/templates`, permission `auth.templates`) for every admin, or with `superadmin template <name>`. Add your own with `UI:Templates`: stylesheets and scripts on top of the pages, which may extend another template. A wrong template stops the app at startup with a message that names the problem. The `html` element has `data-sa-template` with the names of the template and the ones it extends.
- `ISuperAdminCommand`: register a command of your own, and `superadmin <name>` runs it.
- `UI:Scripts`: JavaScript files on every page of the panel, like `UI:Stylesheets`.
- `IServiceProvider.RunSuperAdminCommandAsync(...)` runs a command in a running app and captures its output, and `IServiceProvider.InitializeSuperAdminAsync()`. `PageManual.Docs` links a manual to its page on super-admin.org.
- **Panel settings** page (`/admin/auth/panel`, permission `auth.panel`): the name of the panel, two-factor sign-in (off, optional, required), what the operation log keeps (all, changes, off) and the user manual. A choice applies at once, on every instance, and wins over `appsettings.json`. A choice left on **Default** keeps the value of the configuration. Service: `IPanelSettings`. Event: `PanelSettingsChanged`.
- **User manual** under every built-in page, in English, Bangla or both: what the page is for, the pages to fill in first, and numbered steps that a button marks on the page. Hide it everywhere or per page in the Panel settings. Defaults: `Manual:Show` and `Manual:Language`.
  - Add manuals for your own pages, or replace a built-in one, with `o.Manuals["posts/{id}/edit"] = new PageManual { ... }`.
  - Blazor: `SuperAdminLayout` shows it; in your own layout use `<SuperAdminPageManual />`.
- **Menu page**: drag and drop to reorder and nest items (mouse, touch or arrow keys), and buttons to expand or collapse the tree. `MenuAdminService.ReorderAsync`.
- **Operation log**: **Export** downloads the entries of the current filter as CSV.
- **Commands**: `superadmin create-user`, `reset-password`, `menu` (adds the pages that the menu does not have), `permissions` (adds permissions for endpoints without one), `export-seed` and `import-seed` (move permissions, roles, menu and users to another database). `menu` and `permissions` have `--dry-run`.
- `RouteDiscoveryService.Suggest`: a permission name for an endpoint. `EndpointInfo.IsPage`.
- A footer with the version and a link to super-admin.org. Turn it off with `UI:ShowFooter = false`.
- `ISuperAdminDashboard` replaces the counts on the home page, and `ISuperAdminNavbar` adds content to the top bar, for apps that don't use `SuperAdmin.Panel`.

### Fixed

- **Users** and **Operation log**: the page links under the list always showed the first page.
- **Routes**: the page counted the built-in permission **All permissions** as cover for every endpoint, so it showed "0 uncovered" and never marked an endpoint **super admin only**. It may list uncovered endpoints now. Access did not change: they were always closed to users without a matching rule.

### Upgrade

- No database change.
- The permissions `auth.panel` and `auth.templates` are added at startup when `Seed:Enabled` is on. The menu items are not added to an existing menu: run `superadmin menu`, or add `/admin/auth/panel` and `/admin/auth/templates` on the **Menu** page.
- If your app has its own copy of `_AdminLayout.cshtml`, add `data-sa-template="@Templates.Attribute(settings.Template)"` to its `html` element and `<partial name="_TemplateScripts" />` after `superadmin.js` (see the package's layout), so templates with scripts work. It needs `@inject SuperAdminTemplates Templates`.
- The look does not change: the default template is `bootstrap-classic`.
- If your app has its own copy of `_AdminLayout.cshtml`, add `@await Component.InvokeAsync("SuperAdminManual")` under `@RenderBody()` to show the manuals.
- If your app has its own copy of `_AdminLayout.cshtml`, copy the two `@await Component.InvokeAsync("SuperAdminNavbar", ...)` calls of the package's layout into its top bar, for `panel.Navbar(...)`.
- `SuperAdmin.Panel` maps `GET /admin/{slug}/{id}` for detail pages. If your app has its own page with a parameter at that place, such as `/admin/products/{id}`, the two clash: move yours to another path and link it with `grid.ShowUrl(...)`. Pages at a fixed path, such as `/admin/products/summary`, still win.

### Changed

- `SuperAdminRequestClassifier.RequiresTwoFactorSetup` moved to `PanelSettings.RequiresTwoFactorSetup`, because the Panel settings can now require two-factor sign-in.
- `LoginService` and `TwoFactorService` have a new constructor parameter (`IPanelSettings`). They are created by dependency injection, so only code that calls the constructors itself changes.

## 0.4.0

### Added

- **Two-factor sign-in** with an authenticator app (TOTP, RFC 6238) and single-use recovery codes. New setting `Auth:TwoFactor`:
  - `Off` (default): not used, nothing changes.
  - `Optional`: each user can turn it on under **Settings > Two-factor sign-in** (QR code or key, then a first code; 10 recovery codes shown once).
  - `Required`: users without it are sent to the setup page right after the password and can open nothing else until it is set up.
- Sign-in asks for the code on `/admin/auth/two-factor` after the password. Wrong codes count towards the per-user lockout and the per-IP limit, and each code works only once.
- `Auth:TwoFactorIssuer`: the account name in the authenticator app (default: `Title`).
- **Reset two-factor** button on the user details page, and the command `superadmin reset-2fa --user <name>` for a lost phone. Both sign the user out everywhere.
- Users can create new recovery codes or turn two-factor sign-in off (both need the password).
- `TwoFactorService`, `LoginService.CompleteTwoFactorAsync`, `UserAdminService.ResetTwoFactorAsync`, `AccessSnapshot.TwoFactorEnabled`.
- Events: `UserChangeKind.TwoFactorEnabled`, `TwoFactorDisabled`, `TwoFactorReset`, `RecoveryCodesRegenerated`, and `SignInFailureReason.InvalidTwoFactorCode`.
- SQL scripts `sql/<provider>/0003_two_factor.sql`.
- **Menu switch**: each item on the **Menu** page has a switch that hides it, with everything inside it, from the menu of every user, super admins too. It saves at once. Before, this was only the **Active** field of the edit form, now called **Show in the menu**. It does not protect the page: whoever may open the URL still can.
- `MenuAdminService.SetActiveAsync`.
- Sample.Web turns on `Auth:TwoFactor = Optional`.

### Upgrade

- Three nullable columns in `sa_users`: `TwoFactorSecret`, `TwoFactorRecoveryCodes`, `TwoFactorLastStep`. They are needed even with `Auth:TwoFactor = Off`.
  - `Database:Mode` `Auto` (without your own migrations) or `Create`: added at startup.
  - Your own EF Core migrations: add a migration (`dotnet ef migrations add SuperAdmin040 --context SuperAdminDbContext`).
  - SQL scripts: run `0003_two_factor.sql`, or regenerate the script with `superadmin sql-script` and run it.
- With two-factor sign-in on, persist the ASP.NET Core Data Protection keys. The authenticator secrets are encrypted with them. If the keys are lost, users can sign in only with recovery codes until an administrator resets their two-factor sign-in.

### Changed

- `LoginService.SignInAsync` returns `LoginStatus.RequiresTwoFactor` for users with two-factor sign-in (when it is not `Off`). Code that calls it directly must handle that status.
- `LoginService` has a new constructor parameter (`TwoFactorService`). It is created by dependency injection, so only code that calls the constructor itself changes.
- Built-in page routes now write multi-word page names with hyphens (`/auth/two-factor`). Existing pages have one-word names, so their URLs do not change.
- `<form data-confirm>` now also works on a single submit button (`<button data-confirm="...">`).
- The operation log always masks the `TwoFactorCode` field.

## 0.3.0

### Added

- **.NET 9 support**: the package now ships a `net9.0` build (EF Core 9) next to `net10.0` (EF Core 10).
- **.NET 11 tested**: the `net10.0` build runs on .NET 11 with EF Core 10 or 11. The test suite, Sample.Web and the database tests (SQLite, SQL Server, PostgreSQL) run on .NET 9, 10 and 11, with EF Core 9, 10 and 11, and CI runs them on all three before publishing.

### Notes

- No separate `net11.0` build on purpose: it would force EF Core 11, and `MySql.EntityFrameworkCore` and `Oracle.EntityFrameworkCore` have no EF Core 11 release yet. With the `net10.0` build, .NET 11 apps choose EF Core 10 or 11 through their provider.
- .NET 9 reached end of Microsoft support on 10 November 2026. The `net9.0` build is for apps that cannot move yet.
- Sample.Web targets .NET 9, 10 and 11: run it with `dotnet run -f net10.0`.

## 0.2.3

### Fixed

- The Blazor `SuperAdminMenu` and `SuperAdminLayout` wrote absolute links (`http://host/admin/sync`) for menu items, logout, settings and the logo. They now write root-relative links (`/admin/sync`, or `/base/admin/sync` under a path base), the same as the Razor menu. Behind a proxy that terminates HTTPS, links no longer start with `http://` when the app does not read the forwarded headers.
- `UI:Stylesheets`: local entries (`~/...` or `/...`, also their `MapStaticAssets()` fingerprinted URLs) no longer need a login. With `Protection:Scope = All` the sign-in page could not load them before.

## 0.2.2

> **Breaking change in a patch version:** the Blazor `<SuperAdminMenu />` now renders the sidebar markup. Apps that reference `0.2.*` get it automatically. For the old list markup, set `Variant="SuperAdminMenuVariant.Plain"`, or pin `0.2.1`.


### Added

- **Blazor shell components**, so Blazor apps no longer copy the panel markup:
  - `SuperAdminLayout`: header, user menu (settings, logout with antiforgery token), sidebar with search and menu, page body. Same markup as `_AdminLayout.cshtml`. Use it as the layout or nest your own layout in it (`@layout SuperAdminLayout`).
  - `<SuperAdminHead />`: the theme CSS, `superadmin.css`, `UI:Stylesheets` and the colour-mode script for `<head>`. Fingerprinted paths with `MapStaticAssets()`.
  - `<SuperAdminScripts />`: the Bootstrap bundle and `superadmin.js` for `<body>`.
  - `SuperAdminAssets`: constants for the package's static file paths.
- `UI:Stylesheets`: extra CSS files loaded after the package CSS on the built-in pages, the sign-in page and `<SuperAdminHead />`.
- `UI:ColorMode` = `Light` (default), `Dark` or `Auto` (follows `prefers-color-scheme`), through Bootstrap's `data-bs-theme`.
- Colour variables in the theme: `--sa-accent`, `--sa-sidebar-bg`, `--sa-sidebar-text`, `--sa-main-bg`, `--sa-surface-bg` and more (README, "Theme and colours"). Each has a dark value. The old names (`--menu-bg`, `--main-bg`, ...) still work.
- `theme/`: the SCSS source of `styles.css` and its build (`npm run build`).

### Changed

- **Bootstrap 5.3.8** (was 5.1.3), CSS and JS. The theme settings are carried over, so the panel looks the same. New 5.3 classes such as `.text-bg-*` are available.
- **Breaking:** the Blazor `<SuperAdminMenu />` now renders the panel's sidebar markup (`ul#menu`, collapsible groups, `li.active`), styled by the package CSS. For the 0.2 markup (`sa-menu` classes, `NavLink`), set `Variant="SuperAdminMenuVariant.Plain"`.
- `superadmin.js` uses handlers delegated from `document`, so the sidebar toggle, menu search and confirmations keep working after Blazor re-renders.
- Header, cards, tables and the sign-in page use theme variables instead of fixed white backgrounds, so they follow dark mode.
- The theme CSS no longer contains rules for third-party widgets the panel does not use (choices.js, flatpickr, toastify, icon picker, dual list box, grid helpers). Font files that were never shipped (`.eot`, `.ttf`, `.svg`) are no longer referenced.

### Upgrading from 0.2.1 or earlier

1. Blazor apps that styled `.sa-menu` themselves: add `Variant="SuperAdminMenuVariant.Plain"` to `<SuperAdminMenu />`, or switch to `SuperAdminLayout`.
2. Blazor apps that copied the panel layout: replace the copied header and sidebar markup with `@layout SuperAdminLayout`, the hard-coded `_content/SuperAdmin.Rbac/...` links with `<SuperAdminHead />` and `<SuperAdminScripts />`, and drop local `.text-bg-*` CSS (now in Bootstrap 5.3).
3. Brand colours: move them to a stylesheet listed in `UI:Stylesheets` and use the `--sa-*` variables.

## 0.2.0

### Added

- **Blazor Server support** (`AddSuperAdminBlazor()`):
  - a revalidating `AuthenticationStateProvider`: deactivation, force logout and password changes also end open circuits (`Auth:RevalidationMinutes`, default 1);
  - `[HasUrlPermission]` / policy `SuperAdminDefaults.UrlPolicy` (`"sa:url"`): checks permission URL rules on every in-circuit navigation through `AuthorizeRouteView`. The handler accepts `HttpContext`, Blazor `RouteData`, `UrlResource` or a path string;
  - `<SaCan Permission="" Roles="" Url="">` and `<SuperAdminMenu />` components;
  - `ICurrentAdmin` reads the current user on each call inside a circuit.
- `Auth:SetDefaultScheme`: makes the `SuperAdmin` cookie the default scheme for `[Authorize]`, `AuthorizeView` and `HttpContext.User`.
- `Database:Mode` = `Auto` | `Create` | `Migrate` | `None`. Startup now fails fast when a plugin table or column is missing.
- SQL scripts for SQL Server, PostgreSQL, MySQL, Oracle and SQLite: `GenerateSuperAdminSqlScript()` and, in the package, `sql/<provider>/0001_init.sql` (install) and `0002_user_attributes.sql` (upgrade from 0.1.x). All are safe to run again, and the install script also adds columns of newer versions to existing tables. SQL Server scripts set `ANSI_NULLS` and `QUOTED_IDENTIFIER`.
- Tested on SQL Server (LocalDB), PostgreSQL 17, MySQL 9.1 (`MySql.EntityFrameworkCore`) and SQLite. Oracle (`Oracle.EntityFrameworkCore`, 23ai and 19c compatibility) is supported; its scripts and model are covered by checks, not yet by a live database run.
- `Protection:SkipUrlRulesForAssets` (default `true`): `MapStaticAssets()` files and Blazor framework requests (`/_framework/*`, `/_blazor`, `/_blazor/*`) need login but no URL rule. Before, `Protection:Scope = All` blocked `blazor.web.js` for users without a matching rule, so their circuit never started.
- Command line: `RunSuperAdminCommandAsync(args)` with `superadmin seed-admin` and `superadmin sql-script`.
- User import: `UserInput.PasswordHash` (ASP.NET Core Identity v2/v3 hashes), `UserInput.Id`, `UserInput.LockoutEnd`.
- Extra user fields: `sa_users.Attributes` (JSON), `UserInput.Attributes`, `SaUser.GetAttributes()`, `AccessSnapshot.Attributes`.
- Events: `ISuperAdminEvents` (`SignedIn`, `SignInFailed` with reason, `SignedOut`, `UserChanged`, `RoleChanged`, `PermissionChanged`, `MenuChanged`).
- `IOperationLogSink` for your own audit table, and `OperationLog:WriteToDatabase`.
- `UI:Enabled` and `UI:Pages` (`Account`, `Management`, `All`) to turn built-in pages off.
- `TimeProvider` is used for lockout, cookie expiry, rate limit, timestamps and log retention (replace it in tests).
- Source Link, sources embedded in the symbols (`.snupkg`) and deterministic CI builds.
- A Blazor Server sample (`samples/Sample.Blazor`).

### Changed

- The plugin uses `IDbContextFactory<SuperAdminDbContext>` and one short-lived context per operation, so services are safe in Blazor circuits. `SuperAdminDbContext` can still be injected as a scoped service.
- All `DateTime` values are read back as `DateTimeKind.Utc`.
- User and permission search is case-insensitive on every database (it was case-sensitive on PostgreSQL).
- Oracle: `sa_permission_routes.HttpMethods` is nullable (Oracle stores `''` as `NULL`), and strings without a maximum length are `NCLOB` instead of `NVARCHAR2(2000)`. Importing users with explicit ids moves the Oracle identity forward.
- **The generated admin password is no longer logged.** Without `Seed:AdminPassword`, `Development` prints a random password to the console; other environments create no admin user (use `superadmin seed-admin`).
- `Database:AutoMigrate` is obsolete; `false` still works and means `Mode = None`.

### Fixed

- The login page treated a revoked session (stale security stamp) as signed in, redirected to the dashboard and lost `returnUrl`. It now clears the stale cookie and shows the form.

### Upgrading from 0.1.x

1. Database: 0.2.0 adds the nullable column `sa_users.Attributes`.
   - `Mode` `Auto`/`Create` without migrations: added automatically at startup.
   - EF Core migrations: `dotnet ef migrations add SuperAdmin020 --context SuperAdminDbContext`.
   - SQL scripts: run `sql/<provider>/0002_user_attributes.sql` from the package, or regenerate and re-run `GenerateSuperAdminSqlScript()`. Until the column exists, `Mode = None` stops the app with "missing sa_users.Attributes".
2. **0.1.x wrote the generated admin password to the application log.** If you ran 0.1.x without `Seed:AdminPassword`, change that admin password and remove the line from stored logs.
3. Production: set `SuperAdmin:Seed:AdminPassword` (or run `superadmin seed-admin`) before the first start on an empty database.
4. If you construct the management services yourself (not through DI), pass the new constructor arguments.

## 0.1.0.1, 0.1.0

First releases. Both write a generated admin password to the log; use 0.2.0 or later. `0.1.0.1` is a four-part version; later releases use three-part SemVer.
