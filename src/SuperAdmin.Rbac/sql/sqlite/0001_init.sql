-- SuperAdmin.Rbac schema for SQLite (table prefix sa_, default schema). Safe to run again.
-- Also adds columns of newer versions to tables created by an older version.
-- Run: sqlite3 <database> < <file>
-- For another prefix or schema use: dotnet run -- superadmin sql-script --output init.sql

CREATE TABLE IF NOT EXISTS "sa_change_history" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_change_history" PRIMARY KEY AUTOINCREMENT,
    "Batch" TEXT NOT NULL,
    "UserId" INTEGER NULL,
    "UserName" TEXT NULL,
    "Ip" TEXT NULL,
    "Path" TEXT NULL,
    "Action" TEXT NOT NULL,
    "SubjectType" TEXT NOT NULL,
    "SubjectId" TEXT NOT NULL,
    "Relation" TEXT NULL,
    "OldValues" TEXT NULL,
    "NewValues" TEXT NULL,
    "RollbackOf" INTEGER NULL,
    "RolledBackAt" TEXT NULL,
    "CreatedAt" TEXT NOT NULL
);


CREATE TABLE IF NOT EXISTS "sa_operation_logs" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_operation_logs" PRIMARY KEY AUTOINCREMENT,
    "UserId" INTEGER NULL,
    "UserName" TEXT NULL,
    "Method" TEXT NOT NULL,
    "Path" TEXT NOT NULL,
    "QueryString" TEXT NULL,
    "Ip" TEXT NULL,
    "UserAgent" TEXT NULL,
    "Input" TEXT NULL,
    "StatusCode" INTEGER NOT NULL,
    "DurationMs" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL
);


CREATE TABLE IF NOT EXISTS "sa_permissions" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_permissions" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Slug" TEXT NOT NULL,
    "GroupName" TEXT NULL,
    "Description" TEXT NULL,
    "IsSystem" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);


CREATE TABLE IF NOT EXISTS "sa_roles" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_roles" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Slug" TEXT NOT NULL,
    "Description" TEXT NULL,
    "IsSuperAdmin" INTEGER NOT NULL,
    "IsSystem" INTEGER NOT NULL,
    "Level" INTEGER NOT NULL DEFAULT 0,
    "ConcurrencyStamp" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);


CREATE TABLE IF NOT EXISTS "sa_settings" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_sa_settings" PRIMARY KEY,
    "Value" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL
);


CREATE TABLE IF NOT EXISTS "sa_users" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_users" PRIMARY KEY AUTOINCREMENT,
    "UserName" TEXT NOT NULL,
    "NormalizedUserName" TEXT NOT NULL,
    "Email" TEXT NULL,
    "DisplayName" TEXT NOT NULL,
    "PasswordHash" TEXT NOT NULL,
    "AvatarUrl" TEXT NULL,
    "IsActive" INTEGER NOT NULL,
    "MustChangePassword" INTEGER NOT NULL,
    "SecurityStamp" TEXT NOT NULL,
    "AccessFailedCount" INTEGER NOT NULL,
    "LockoutEnd" TEXT NULL,
    "LastLoginAt" TEXT NULL,
    "LastLoginIp" TEXT NULL,
    "ConcurrencyStamp" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    "Attributes" TEXT NULL,
    "TwoFactorSecret" TEXT NULL,
    "TwoFactorRecoveryCodes" TEXT NULL,
    "TwoFactorLastStep" INTEGER NULL,
    "ParentId" INTEGER NULL,
    "InheritPermissions" INTEGER NULL,
    "InheritRows" INTEGER NULL,
    "LimitUsers" INTEGER NULL
);


CREATE TABLE IF NOT EXISTS "sa_menus" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_menus" PRIMARY KEY AUTOINCREMENT,
    "ParentId" INTEGER NULL,
    "SortOrder" INTEGER NOT NULL,
    "Title" TEXT NOT NULL,
    "Icon" TEXT NOT NULL,
    "Url" TEXT NULL,
    "Target" TEXT NOT NULL,
    "PermissionId" INTEGER NULL,
    "CheckUrlAccess" INTEGER NOT NULL,
    "IsActive" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "UpdatedAt" TEXT NOT NULL,
    CONSTRAINT "FK_sa_menus_sa_menus_ParentId" FOREIGN KEY ("ParentId") REFERENCES "sa_menus" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_sa_menus_sa_permissions_PermissionId" FOREIGN KEY ("PermissionId") REFERENCES "sa_permissions" ("Id") ON DELETE SET NULL
);


CREATE TABLE IF NOT EXISTS "sa_permission_routes" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_permission_routes" PRIMARY KEY AUTOINCREMENT,
    "PermissionId" INTEGER NOT NULL,
    "HttpMethods" TEXT NOT NULL,
    "PathPattern" TEXT NOT NULL,
    "SortOrder" INTEGER NOT NULL,
    CONSTRAINT "FK_sa_permission_routes_sa_permissions_PermissionId" FOREIGN KEY ("PermissionId") REFERENCES "sa_permissions" ("Id") ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS "sa_role_permissions" (
    "RoleId" INTEGER NOT NULL,
    "PermissionId" INTEGER NOT NULL,
    CONSTRAINT "PK_sa_role_permissions" PRIMARY KEY ("RoleId", "PermissionId"),
    CONSTRAINT "FK_sa_role_permissions_sa_permissions_PermissionId" FOREIGN KEY ("PermissionId") REFERENCES "sa_permissions" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_sa_role_permissions_sa_roles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "sa_roles" ("Id") ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS "sa_user_permissions" (
    "UserId" INTEGER NOT NULL,
    "PermissionId" INTEGER NOT NULL,
    CONSTRAINT "PK_sa_user_permissions" PRIMARY KEY ("UserId", "PermissionId"),
    CONSTRAINT "FK_sa_user_permissions_sa_permissions_PermissionId" FOREIGN KEY ("PermissionId") REFERENCES "sa_permissions" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_sa_user_permissions_sa_users_UserId" FOREIGN KEY ("UserId") REFERENCES "sa_users" ("Id") ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS "sa_user_roles" (
    "UserId" INTEGER NOT NULL,
    "RoleId" INTEGER NOT NULL,
    CONSTRAINT "PK_sa_user_roles" PRIMARY KEY ("UserId", "RoleId"),
    CONSTRAINT "FK_sa_user_roles_sa_roles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "sa_roles" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_sa_user_roles_sa_users_UserId" FOREIGN KEY ("UserId") REFERENCES "sa_users" ("Id") ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS "sa_role_menus" (
    "RoleId" INTEGER NOT NULL,
    "MenuId" INTEGER NOT NULL,
    CONSTRAINT "PK_sa_role_menus" PRIMARY KEY ("RoleId", "MenuId"),
    CONSTRAINT "FK_sa_role_menus_sa_menus_MenuId" FOREIGN KEY ("MenuId") REFERENCES "sa_menus" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_sa_role_menus_sa_roles_RoleId" FOREIGN KEY ("RoleId") REFERENCES "sa_roles" ("Id") ON DELETE CASCADE
);


CREATE INDEX IF NOT EXISTS "IX_sa_change_history_Batch" ON "sa_change_history" ("Batch");


CREATE INDEX IF NOT EXISTS "IX_sa_change_history_CreatedAt" ON "sa_change_history" ("CreatedAt");


CREATE INDEX IF NOT EXISTS "IX_sa_change_history_SubjectType_SubjectId" ON "sa_change_history" ("SubjectType", "SubjectId");


CREATE INDEX IF NOT EXISTS "IX_sa_menus_ParentId_SortOrder" ON "sa_menus" ("ParentId", "SortOrder");


CREATE INDEX IF NOT EXISTS "IX_sa_menus_PermissionId" ON "sa_menus" ("PermissionId");


CREATE INDEX IF NOT EXISTS "IX_sa_operation_logs_CreatedAt" ON "sa_operation_logs" ("CreatedAt");


CREATE INDEX IF NOT EXISTS "IX_sa_operation_logs_UserId_CreatedAt" ON "sa_operation_logs" ("UserId", "CreatedAt");


CREATE INDEX IF NOT EXISTS "IX_sa_permission_routes_PermissionId" ON "sa_permission_routes" ("PermissionId");


CREATE UNIQUE INDEX IF NOT EXISTS "IX_sa_permissions_Slug" ON "sa_permissions" ("Slug");


CREATE INDEX IF NOT EXISTS "IX_sa_role_menus_MenuId" ON "sa_role_menus" ("MenuId");


CREATE INDEX IF NOT EXISTS "IX_sa_role_permissions_PermissionId" ON "sa_role_permissions" ("PermissionId");


CREATE UNIQUE INDEX IF NOT EXISTS "IX_sa_roles_Name" ON "sa_roles" ("Name");


CREATE UNIQUE INDEX IF NOT EXISTS "IX_sa_roles_Slug" ON "sa_roles" ("Slug");


CREATE INDEX IF NOT EXISTS "IX_sa_user_permissions_PermissionId" ON "sa_user_permissions" ("PermissionId");


CREATE INDEX IF NOT EXISTS "IX_sa_user_roles_RoleId" ON "sa_user_roles" ("RoleId");


CREATE UNIQUE INDEX IF NOT EXISTS "IX_sa_users_NormalizedUserName" ON "sa_users" ("NormalizedUserName");


-- SQLite has no ADD COLUMN IF NOT EXISTS. Upgrading a database created by an older version?
-- Run the statements for the missing columns once (or use SuperAdmin:Database:Mode = Create):
-- ALTER TABLE "sa_users" ADD "Attributes" TEXT NULL;
-- ALTER TABLE "sa_users" ADD "TwoFactorSecret" TEXT NULL;
-- ALTER TABLE "sa_users" ADD "TwoFactorRecoveryCodes" TEXT NULL;
-- ALTER TABLE "sa_users" ADD "TwoFactorLastStep" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "ParentId" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "InheritPermissions" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "InheritRows" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "LimitUsers" INTEGER NULL;
-- ALTER TABLE "sa_roles" ADD "Level" INTEGER NOT NULL DEFAULT 0;
