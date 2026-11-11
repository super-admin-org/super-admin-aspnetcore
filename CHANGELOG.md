# Changelog

All notable changes to `SuperAdmin.Rbac`. Versions follow [SemVer](https://semver.org).

## 0.2.0

### Added

- **Blazor Server support** (`AddSuperAdminBlazor()`):
  - a revalidating `AuthenticationStateProvider`: deactivation, force logout and password changes also end open circuits (`Auth:RevalidationMinutes`, default 1);
  - `[HasUrlPermission]` / policy `SuperAdminDefaults.UrlPolicy` (`"sa:url"`): checks permission URL rules on every in-circuit navigation through `AuthorizeRouteView`. The handler accepts `HttpContext`, Blazor `RouteData`, `UrlResource` or a path string;
  - `<SaCan Permission="" Roles="" Url="">` and `<SuperAdminMenu />` components;
  - `ICurrentAdmin` reads the current user on each call inside a circuit.
- `Auth:SetDefaultScheme`: makes the `SuperAdmin` cookie the default scheme for `[Authorize]`, `AuthorizeView` and `HttpContext.User`.
- `Database:Mode` = `Auto` | `Create` | `Migrate` | `None`. Startup now fails fast when a plugin table or column is missing.
- SQL scripts: `GenerateSuperAdminSqlScript()` (idempotent for SQL Server, PostgreSQL and SQLite) and `sql/sqlserver/0001_init.sql` in the package.
- Command line: `RunSuperAdminCommandAsync(args)` with `superadmin seed-admin` and `superadmin sql-script`.
- User import: `UserInput.PasswordHash` (ASP.NET Core Identity v2/v3 hashes), `UserInput.Id`, `UserInput.LockoutEnd`.
- Extra user fields: `sa_users.Attributes` (JSON), `UserInput.Attributes`, `SaUser.GetAttributes()`, `AccessSnapshot.Attributes`.
- Events: `ISuperAdminEvents` (`SignedIn`, `SignInFailed` with reason, `SignedOut`, `UserChanged`, `RoleChanged`, `PermissionChanged`, `MenuChanged`).
- `IOperationLogSink` for your own audit table, and `OperationLog:WriteToDatabase`.
- `UI:Enabled` and `UI:Pages` (`Account`, `Management`, `All`) to turn built-in pages off.
- `TimeProvider` is used for lockout, cookie expiry, rate limit, timestamps and log retention (replace it in tests).
- Source Link and deterministic CI builds.
- A Blazor Server sample (`samples/Sample.Blazor`).

### Changed

- The plugin uses `IDbContextFactory<SuperAdminDbContext>` and one short-lived context per operation, so services are safe in Blazor circuits. `SuperAdminDbContext` can still be injected as a scoped service.
- All `DateTime` values are read back as `DateTimeKind.Utc`.
- **The generated admin password is no longer logged.** Without `Seed:AdminPassword`, `Development` prints a random password to the console; other environments create no admin user (use `superadmin seed-admin`).
- `Database:AutoMigrate` is obsolete; `false` still works and means `Mode = None`.

### Fixed

- The login page treated a revoked session (stale security stamp) as signed in, redirected to the dashboard and lost `returnUrl`. It now clears the stale cookie and shows the form.

### Upgrading from 0.1.x

1. Database: 0.2.0 adds the nullable column `sa_users.Attributes`.
   - `Mode` `Auto`/`Create` without migrations: added automatically at startup.
   - EF Core migrations: `dotnet ef migrations add SuperAdmin020 --context SuperAdminDbContext`.
   - SQL scripts: `ALTER TABLE sa_users ADD Attributes nvarchar(max) NULL;` (SQL Server; adapt to your database).
2. Production: set `SuperAdmin:Seed:AdminPassword` (or run `superadmin seed-admin`) before the first start on an empty database.
3. If you construct the management services yourself (not through DI), pass the new constructor arguments.

## 0.1.0.1, 0.1.0

First releases. `0.1.0.1` is a four-part version; later releases use three-part SemVer.
