-- SuperAdmin.Rbac 0.4.0 upgrade for SQL Server: adds the two-factor columns of sa_users to a database created by 0.3.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.
-- Run: sqlcmd -i <file> (or SSMS)

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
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

