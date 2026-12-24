-- SuperAdmin.Rbac schema for MySQL (table prefix sa_, default schema). Safe to run again.
-- Also adds columns of newer versions to tables created by an older version.
-- Run: mysql <database> < <file>
-- For another prefix or schema use: dotnet run -- superadmin sql-script --output init.sql

CREATE TABLE IF NOT EXISTS `sa_change_history` (
    `Id` bigint NOT NULL AUTO_INCREMENT,
    `Batch` varchar(36) NOT NULL,
    `UserId` int NULL,
    `UserName` varchar(190) NULL,
    `Ip` varchar(45) NULL,
    `Path` varchar(500) NULL,
    `Action` varchar(20) NOT NULL,
    `SubjectType` varchar(190) NOT NULL,
    `SubjectId` varchar(190) NOT NULL,
    `Relation` varchar(190) NULL,
    `OldValues` longtext NULL,
    `NewValues` longtext NULL,
    `RollbackOf` bigint NULL,
    `RolledBackAt` datetime(6) NULL,
    `CreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`)
);


CREATE TABLE IF NOT EXISTS `sa_operation_logs` (
    `Id` bigint NOT NULL AUTO_INCREMENT,
    `UserId` int NULL,
    `UserName` varchar(190) NULL,
    `Method` varchar(10) NOT NULL,
    `Path` varchar(500) NOT NULL,
    `QueryString` varchar(1000) NULL,
    `Ip` varchar(45) NULL,
    `UserAgent` varchar(500) NULL,
    `Input` longtext NULL,
    `StatusCode` int NOT NULL,
    `DurationMs` int NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`)
);


CREATE TABLE IF NOT EXISTS `sa_permissions` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Name` varchar(100) NOT NULL,
    `Slug` varchar(150) NOT NULL,
    `GroupName` varchar(100) NULL,
    `Description` varchar(500) NULL,
    `IsSystem` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`)
);


CREATE TABLE IF NOT EXISTS `sa_roles` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `Name` varchar(100) NOT NULL,
    `Slug` varchar(100) NOT NULL,
    `Description` varchar(500) NULL,
    `IsSuperAdmin` tinyint(1) NOT NULL,
    `IsSystem` tinyint(1) NOT NULL,
    `Level` int NOT NULL DEFAULT 0,
    `ConcurrencyStamp` varchar(64) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`)
);


CREATE TABLE IF NOT EXISTS `sa_settings` (
    `Key` varchar(100) NOT NULL,
    `Value` longtext NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Key`)
);


CREATE TABLE IF NOT EXISTS `sa_users` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `UserName` varchar(190) NOT NULL,
    `NormalizedUserName` varchar(190) NOT NULL,
    `Email` varchar(256) NULL,
    `DisplayName` varchar(100) NOT NULL,
    `PasswordHash` varchar(256) NOT NULL,
    `AvatarUrl` varchar(500) NULL,
    `IsActive` tinyint(1) NOT NULL,
    `MustChangePassword` tinyint(1) NOT NULL,
    `SecurityStamp` varchar(64) NOT NULL,
    `AccessFailedCount` int NOT NULL,
    `LockoutEnd` datetime(6) NULL,
    `LastLoginAt` datetime(6) NULL,
    `LastLoginIp` varchar(45) NULL,
    `ConcurrencyStamp` varchar(64) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    `Attributes` longtext NULL,
    `TwoFactorSecret` varchar(500) NULL,
    `TwoFactorRecoveryCodes` varchar(1000) NULL,
    `TwoFactorLastStep` bigint NULL,
    `ParentId` int NULL,
    `InheritPermissions` tinyint(1) NULL,
    `InheritRows` tinyint(1) NULL,
    `LimitUsers` tinyint(1) NULL,
    PRIMARY KEY (`Id`)
);


CREATE TABLE IF NOT EXISTS `sa_menus` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `ParentId` int NULL,
    `SortOrder` int NOT NULL,
    `Title` varchar(100) NOT NULL,
    `Icon` varchar(100) NOT NULL,
    `Url` varchar(500) NULL,
    `Target` varchar(20) NOT NULL,
    `PermissionId` int NULL,
    `CheckUrlAccess` tinyint(1) NOT NULL,
    `IsActive` tinyint(1) NOT NULL,
    `CreatedAt` datetime(6) NOT NULL,
    `UpdatedAt` datetime(6) NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_sa_menus_sa_menus_ParentId` FOREIGN KEY (`ParentId`) REFERENCES `sa_menus` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_sa_menus_sa_permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `sa_permissions` (`Id`) ON DELETE SET NULL
);


CREATE TABLE IF NOT EXISTS `sa_permission_routes` (
    `Id` int NOT NULL AUTO_INCREMENT,
    `PermissionId` int NOT NULL,
    `HttpMethods` varchar(100) NOT NULL,
    `PathPattern` varchar(500) NOT NULL,
    `SortOrder` int NOT NULL,
    PRIMARY KEY (`Id`),
    CONSTRAINT `FK_sa_permission_routes_sa_permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `sa_permissions` (`Id`) ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS `sa_role_permissions` (
    `RoleId` int NOT NULL,
    `PermissionId` int NOT NULL,
    PRIMARY KEY (`RoleId`, `PermissionId`),
    CONSTRAINT `FK_sa_role_permissions_sa_permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `sa_permissions` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_sa_role_permissions_sa_roles_RoleId` FOREIGN KEY (`RoleId`) REFERENCES `sa_roles` (`Id`) ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS `sa_user_permissions` (
    `UserId` int NOT NULL,
    `PermissionId` int NOT NULL,
    PRIMARY KEY (`UserId`, `PermissionId`),
    CONSTRAINT `FK_sa_user_permissions_sa_permissions_PermissionId` FOREIGN KEY (`PermissionId`) REFERENCES `sa_permissions` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_sa_user_permissions_sa_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `sa_users` (`Id`) ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS `sa_user_roles` (
    `UserId` int NOT NULL,
    `RoleId` int NOT NULL,
    PRIMARY KEY (`UserId`, `RoleId`),
    CONSTRAINT `FK_sa_user_roles_sa_roles_RoleId` FOREIGN KEY (`RoleId`) REFERENCES `sa_roles` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_sa_user_roles_sa_users_UserId` FOREIGN KEY (`UserId`) REFERENCES `sa_users` (`Id`) ON DELETE CASCADE
);


CREATE TABLE IF NOT EXISTS `sa_role_menus` (
    `RoleId` int NOT NULL,
    `MenuId` int NOT NULL,
    PRIMARY KEY (`RoleId`, `MenuId`),
    CONSTRAINT `FK_sa_role_menus_sa_menus_MenuId` FOREIGN KEY (`MenuId`) REFERENCES `sa_menus` (`Id`) ON DELETE CASCADE,
    CONSTRAINT `FK_sa_role_menus_sa_roles_RoleId` FOREIGN KEY (`RoleId`) REFERENCES `sa_roles` (`Id`) ON DELETE CASCADE
);


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_change_history' AND INDEX_NAME = 'IX_sa_change_history_Batch') = 0, 'CREATE INDEX `IX_sa_change_history_Batch` ON `sa_change_history` (`Batch`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_change_history' AND INDEX_NAME = 'IX_sa_change_history_CreatedAt') = 0, 'CREATE INDEX `IX_sa_change_history_CreatedAt` ON `sa_change_history` (`CreatedAt`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_change_history' AND INDEX_NAME = 'IX_sa_change_history_SubjectType_SubjectId') = 0, 'CREATE INDEX `IX_sa_change_history_SubjectType_SubjectId` ON `sa_change_history` (`SubjectType`, `SubjectId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_menus' AND INDEX_NAME = 'IX_sa_menus_ParentId_SortOrder') = 0, 'CREATE INDEX `IX_sa_menus_ParentId_SortOrder` ON `sa_menus` (`ParentId`, `SortOrder`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_menus' AND INDEX_NAME = 'IX_sa_menus_PermissionId') = 0, 'CREATE INDEX `IX_sa_menus_PermissionId` ON `sa_menus` (`PermissionId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_operation_logs' AND INDEX_NAME = 'IX_sa_operation_logs_CreatedAt') = 0, 'CREATE INDEX `IX_sa_operation_logs_CreatedAt` ON `sa_operation_logs` (`CreatedAt`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_operation_logs' AND INDEX_NAME = 'IX_sa_operation_logs_UserId_CreatedAt') = 0, 'CREATE INDEX `IX_sa_operation_logs_UserId_CreatedAt` ON `sa_operation_logs` (`UserId`, `CreatedAt`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_permission_routes' AND INDEX_NAME = 'IX_sa_permission_routes_PermissionId') = 0, 'CREATE INDEX `IX_sa_permission_routes_PermissionId` ON `sa_permission_routes` (`PermissionId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_permissions' AND INDEX_NAME = 'IX_sa_permissions_Slug') = 0, 'CREATE UNIQUE INDEX `IX_sa_permissions_Slug` ON `sa_permissions` (`Slug`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_role_menus' AND INDEX_NAME = 'IX_sa_role_menus_MenuId') = 0, 'CREATE INDEX `IX_sa_role_menus_MenuId` ON `sa_role_menus` (`MenuId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_role_permissions' AND INDEX_NAME = 'IX_sa_role_permissions_PermissionId') = 0, 'CREATE INDEX `IX_sa_role_permissions_PermissionId` ON `sa_role_permissions` (`PermissionId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_roles' AND INDEX_NAME = 'IX_sa_roles_Name') = 0, 'CREATE UNIQUE INDEX `IX_sa_roles_Name` ON `sa_roles` (`Name`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_roles' AND INDEX_NAME = 'IX_sa_roles_Slug') = 0, 'CREATE UNIQUE INDEX `IX_sa_roles_Slug` ON `sa_roles` (`Slug`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_user_permissions' AND INDEX_NAME = 'IX_sa_user_permissions_PermissionId') = 0, 'CREATE INDEX `IX_sa_user_permissions_PermissionId` ON `sa_user_permissions` (`PermissionId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_user_roles' AND INDEX_NAME = 'IX_sa_user_roles_RoleId') = 0, 'CREATE INDEX `IX_sa_user_roles_RoleId` ON `sa_user_roles` (`RoleId`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND INDEX_NAME = 'IX_sa_users_NormalizedUserName') = 0, 'CREATE UNIQUE INDEX `IX_sa_users_NormalizedUserName` ON `sa_users` (`NormalizedUserName`)', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;


SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'Attributes') = 0, 'ALTER TABLE `sa_users` ADD `Attributes` longtext NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'TwoFactorSecret') = 0, 'ALTER TABLE `sa_users` ADD `TwoFactorSecret` varchar(500) NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'TwoFactorRecoveryCodes') = 0, 'ALTER TABLE `sa_users` ADD `TwoFactorRecoveryCodes` varchar(1000) NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'TwoFactorLastStep') = 0, 'ALTER TABLE `sa_users` ADD `TwoFactorLastStep` bigint NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'ParentId') = 0, 'ALTER TABLE `sa_users` ADD `ParentId` int NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'InheritPermissions') = 0, 'ALTER TABLE `sa_users` ADD `InheritPermissions` tinyint(1) NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'InheritRows') = 0, 'ALTER TABLE `sa_users` ADD `InheritRows` tinyint(1) NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'LimitUsers') = 0, 'ALTER TABLE `sa_users` ADD `LimitUsers` tinyint(1) NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_roles' AND COLUMN_NAME = 'Level') = 0, 'ALTER TABLE `sa_roles` ADD `Level` int NOT NULL DEFAULT 0', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

