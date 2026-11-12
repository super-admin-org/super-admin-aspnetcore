-- SuperAdmin.Rbac 0.2.0 upgrade for SQL Server: adds sa_users.Attributes to a database created by 0.1.x.
-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.
-- Run: sqlcmd -i <file> (or SSMS)

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

IF COL_LENGTH(N'[sa_users]', N'Attributes') IS NULL
BEGIN
ALTER TABLE [sa_users] ADD [Attributes] nvarchar(max) NULL;
END;
GO

