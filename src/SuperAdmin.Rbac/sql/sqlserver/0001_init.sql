-- SuperAdmin.Rbac schema for SQL Server (table prefix sa_, default schema). Safe to run again.
-- Also adds columns of newer versions to tables created by an older version.
-- Run: sqlcmd -i <file> (or SSMS)
-- For another prefix or schema use: dotnet run -- superadmin sql-script --output init.sql

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF OBJECT_ID(N'[sa_change_history]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_change_history] (
    [Id] bigint NOT NULL IDENTITY,
    [Batch] nvarchar(36) NOT NULL,
    [UserId] int NULL,
    [UserName] nvarchar(190) NULL,
    [Ip] nvarchar(45) NULL,
    [Path] nvarchar(500) NULL,
    [Action] nvarchar(20) NOT NULL,
    [SubjectType] nvarchar(190) NOT NULL,
    [SubjectId] nvarchar(190) NOT NULL,
    [Relation] nvarchar(190) NULL,
    [OldValues] nvarchar(max) NULL,
    [NewValues] nvarchar(max) NULL,
    [RollbackOf] bigint NULL,
    [RolledBackAt] datetime2 NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_change_history] PRIMARY KEY ([Id])
);
END;
GO

IF OBJECT_ID(N'[sa_operation_logs]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_operation_logs] (
    [Id] bigint NOT NULL IDENTITY,
    [UserId] int NULL,
    [UserName] nvarchar(190) NULL,
    [Method] nvarchar(10) NOT NULL,
    [Path] nvarchar(500) NOT NULL,
    [QueryString] nvarchar(1000) NULL,
    [Ip] nvarchar(45) NULL,
    [UserAgent] nvarchar(500) NULL,
    [Input] nvarchar(max) NULL,
    [StatusCode] int NOT NULL,
    [DurationMs] int NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_operation_logs] PRIMARY KEY ([Id])
);
END;
GO

IF OBJECT_ID(N'[sa_permissions]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_permissions] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(100) NOT NULL,
    [Slug] nvarchar(150) NOT NULL,
    [GroupName] nvarchar(100) NULL,
    [Description] nvarchar(500) NULL,
    [IsSystem] bit NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_permissions] PRIMARY KEY ([Id])
);
END;
GO

IF OBJECT_ID(N'[sa_roles]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_roles] (
    [Id] int NOT NULL IDENTITY,
    [Name] nvarchar(100) NOT NULL,
    [Slug] nvarchar(100) NOT NULL,
    [Description] nvarchar(500) NULL,
    [IsSuperAdmin] bit NOT NULL,
    [IsSystem] bit NOT NULL,
    [Level] int NOT NULL DEFAULT 0,
    [ConcurrencyStamp] nvarchar(64) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_roles] PRIMARY KEY ([Id])
);
END;
GO

IF OBJECT_ID(N'[sa_settings]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_settings] (
    [Key] nvarchar(100) NOT NULL,
    [Value] nvarchar(max) NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_settings] PRIMARY KEY ([Key])
);
END;
GO

IF OBJECT_ID(N'[sa_users]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_users] (
    [Id] int NOT NULL IDENTITY,
    [UserName] nvarchar(190) NOT NULL,
    [NormalizedUserName] nvarchar(190) NOT NULL,
    [Email] nvarchar(256) NULL,
    [DisplayName] nvarchar(100) NOT NULL,
    [PasswordHash] nvarchar(256) NOT NULL,
    [AvatarUrl] nvarchar(500) NULL,
    [IsActive] bit NOT NULL,
    [MustChangePassword] bit NOT NULL,
    [SecurityStamp] nvarchar(64) NOT NULL,
    [AccessFailedCount] int NOT NULL,
    [LockoutEnd] datetime2 NULL,
    [LastLoginAt] datetime2 NULL,
    [LastLoginIp] nvarchar(45) NULL,
    [ConcurrencyStamp] nvarchar(64) NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    [Attributes] nvarchar(max) NULL,
    [TwoFactorSecret] nvarchar(500) NULL,
    [TwoFactorRecoveryCodes] nvarchar(1000) NULL,
    [TwoFactorLastStep] bigint NULL,
    [ParentId] int NULL,
    [InheritPermissions] bit NULL,
    [InheritRows] bit NULL,
    [LimitUsers] bit NULL,
    CONSTRAINT [PK_sa_users] PRIMARY KEY ([Id])
);
END;
GO

IF OBJECT_ID(N'[sa_menus]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_menus] (
    [Id] int NOT NULL IDENTITY,
    [ParentId] int NULL,
    [SortOrder] int NOT NULL,
    [Title] nvarchar(100) NOT NULL,
    [Icon] nvarchar(100) NOT NULL,
    [Url] nvarchar(500) NULL,
    [Target] nvarchar(20) NOT NULL,
    [PermissionId] int NULL,
    [CheckUrlAccess] bit NOT NULL,
    [IsActive] bit NOT NULL,
    [CreatedAt] datetime2 NOT NULL,
    [UpdatedAt] datetime2 NOT NULL,
    CONSTRAINT [PK_sa_menus] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_sa_menus_sa_menus_ParentId] FOREIGN KEY ([ParentId]) REFERENCES [sa_menus] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_sa_menus_sa_permissions_PermissionId] FOREIGN KEY ([PermissionId]) REFERENCES [sa_permissions] ([Id]) ON DELETE SET NULL
);
END;
GO

IF OBJECT_ID(N'[sa_permission_routes]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_permission_routes] (
    [Id] int NOT NULL IDENTITY,
    [PermissionId] int NOT NULL,
    [HttpMethods] nvarchar(100) NOT NULL,
    [PathPattern] nvarchar(500) NOT NULL,
    [SortOrder] int NOT NULL,
    CONSTRAINT [PK_sa_permission_routes] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_sa_permission_routes_sa_permissions_PermissionId] FOREIGN KEY ([PermissionId]) REFERENCES [sa_permissions] ([Id]) ON DELETE CASCADE
);
END;
GO

IF OBJECT_ID(N'[sa_role_permissions]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_role_permissions] (
    [RoleId] int NOT NULL,
    [PermissionId] int NOT NULL,
    CONSTRAINT [PK_sa_role_permissions] PRIMARY KEY ([RoleId], [PermissionId]),
    CONSTRAINT [FK_sa_role_permissions_sa_permissions_PermissionId] FOREIGN KEY ([PermissionId]) REFERENCES [sa_permissions] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_sa_role_permissions_sa_roles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [sa_roles] ([Id]) ON DELETE CASCADE
);
END;
GO

IF OBJECT_ID(N'[sa_user_permissions]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_user_permissions] (
    [UserId] int NOT NULL,
    [PermissionId] int NOT NULL,
    CONSTRAINT [PK_sa_user_permissions] PRIMARY KEY ([UserId], [PermissionId]),
    CONSTRAINT [FK_sa_user_permissions_sa_permissions_PermissionId] FOREIGN KEY ([PermissionId]) REFERENCES [sa_permissions] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_sa_user_permissions_sa_users_UserId] FOREIGN KEY ([UserId]) REFERENCES [sa_users] ([Id]) ON DELETE CASCADE
);
END;
GO

IF OBJECT_ID(N'[sa_user_roles]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_user_roles] (
    [UserId] int NOT NULL,
    [RoleId] int NOT NULL,
    CONSTRAINT [PK_sa_user_roles] PRIMARY KEY ([UserId], [RoleId]),
    CONSTRAINT [FK_sa_user_roles_sa_roles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [sa_roles] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_sa_user_roles_sa_users_UserId] FOREIGN KEY ([UserId]) REFERENCES [sa_users] ([Id]) ON DELETE CASCADE
);
END;
GO

IF OBJECT_ID(N'[sa_role_menus]', N'U') IS NULL
BEGIN
CREATE TABLE [sa_role_menus] (
    [RoleId] int NOT NULL,
    [MenuId] int NOT NULL,
    CONSTRAINT [PK_sa_role_menus] PRIMARY KEY ([RoleId], [MenuId]),
    CONSTRAINT [FK_sa_role_menus_sa_menus_MenuId] FOREIGN KEY ([MenuId]) REFERENCES [sa_menus] ([Id]) ON DELETE CASCADE,
    CONSTRAINT [FK_sa_role_menus_sa_roles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [sa_roles] ([Id]) ON DELETE CASCADE
);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_change_history_Batch' AND object_id = OBJECT_ID(N'[sa_change_history]'))
BEGIN
CREATE INDEX [IX_sa_change_history_Batch] ON [sa_change_history] ([Batch]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_change_history_CreatedAt' AND object_id = OBJECT_ID(N'[sa_change_history]'))
BEGIN
CREATE INDEX [IX_sa_change_history_CreatedAt] ON [sa_change_history] ([CreatedAt]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_change_history_SubjectType_SubjectId' AND object_id = OBJECT_ID(N'[sa_change_history]'))
BEGIN
CREATE INDEX [IX_sa_change_history_SubjectType_SubjectId] ON [sa_change_history] ([SubjectType], [SubjectId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_menus_ParentId_SortOrder' AND object_id = OBJECT_ID(N'[sa_menus]'))
BEGIN
CREATE INDEX [IX_sa_menus_ParentId_SortOrder] ON [sa_menus] ([ParentId], [SortOrder]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_menus_PermissionId' AND object_id = OBJECT_ID(N'[sa_menus]'))
BEGIN
CREATE INDEX [IX_sa_menus_PermissionId] ON [sa_menus] ([PermissionId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_operation_logs_CreatedAt' AND object_id = OBJECT_ID(N'[sa_operation_logs]'))
BEGIN
CREATE INDEX [IX_sa_operation_logs_CreatedAt] ON [sa_operation_logs] ([CreatedAt]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_operation_logs_UserId_CreatedAt' AND object_id = OBJECT_ID(N'[sa_operation_logs]'))
BEGIN
CREATE INDEX [IX_sa_operation_logs_UserId_CreatedAt] ON [sa_operation_logs] ([UserId], [CreatedAt]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_permission_routes_PermissionId' AND object_id = OBJECT_ID(N'[sa_permission_routes]'))
BEGIN
CREATE INDEX [IX_sa_permission_routes_PermissionId] ON [sa_permission_routes] ([PermissionId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_permissions_Slug' AND object_id = OBJECT_ID(N'[sa_permissions]'))
BEGIN
CREATE UNIQUE INDEX [IX_sa_permissions_Slug] ON [sa_permissions] ([Slug]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_role_menus_MenuId' AND object_id = OBJECT_ID(N'[sa_role_menus]'))
BEGIN
CREATE INDEX [IX_sa_role_menus_MenuId] ON [sa_role_menus] ([MenuId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_role_permissions_PermissionId' AND object_id = OBJECT_ID(N'[sa_role_permissions]'))
BEGIN
CREATE INDEX [IX_sa_role_permissions_PermissionId] ON [sa_role_permissions] ([PermissionId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_roles_Name' AND object_id = OBJECT_ID(N'[sa_roles]'))
BEGIN
CREATE UNIQUE INDEX [IX_sa_roles_Name] ON [sa_roles] ([Name]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_roles_Slug' AND object_id = OBJECT_ID(N'[sa_roles]'))
BEGIN
CREATE UNIQUE INDEX [IX_sa_roles_Slug] ON [sa_roles] ([Slug]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_user_permissions_PermissionId' AND object_id = OBJECT_ID(N'[sa_user_permissions]'))
BEGIN
CREATE INDEX [IX_sa_user_permissions_PermissionId] ON [sa_user_permissions] ([PermissionId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_user_roles_RoleId' AND object_id = OBJECT_ID(N'[sa_user_roles]'))
BEGIN
CREATE INDEX [IX_sa_user_roles_RoleId] ON [sa_user_roles] ([RoleId]);
END;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_sa_users_NormalizedUserName' AND object_id = OBJECT_ID(N'[sa_users]'))
BEGIN
CREATE UNIQUE INDEX [IX_sa_users_NormalizedUserName] ON [sa_users] ([NormalizedUserName]);
END;
GO

IF COL_LENGTH(N'[sa_users]', N'Attributes') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [Attributes] nvarchar(max) NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'TwoFactorSecret') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [TwoFactorSecret] nvarchar(500) NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'TwoFactorRecoveryCodes') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [TwoFactorRecoveryCodes] nvarchar(1000) NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'TwoFactorLastStep') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [TwoFactorLastStep] bigint NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'ParentId') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [ParentId] int NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'InheritPermissions') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [InheritPermissions] bit NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'InheritRows') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [InheritRows] bit NULL;
END;
GO

IF COL_LENGTH(N'[sa_users]', N'LimitUsers') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [LimitUsers] bit NULL;
END;
GO

IF COL_LENGTH(N'[sa_roles]', N'Level') IS NULL
BEGIN
ALTER TABLE [sa_roles] ADD [Level] int NOT NULL DEFAULT 0;
END;
GO

