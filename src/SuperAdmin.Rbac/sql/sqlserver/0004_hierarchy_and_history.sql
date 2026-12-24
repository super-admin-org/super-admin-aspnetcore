-- SuperAdmin.Rbac 0.6.0 upgrade for SQL Server: adds the user hierarchy and the change history to a database created by 0.5.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.6.0 or later.
-- Run: sqlcmd -i <file> (or SSMS)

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

