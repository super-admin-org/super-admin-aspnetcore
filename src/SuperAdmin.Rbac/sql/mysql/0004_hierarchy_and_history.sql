-- SuperAdmin.Rbac 0.6.0 upgrade for MySQL: adds the user hierarchy and the change history to a database created by 0.5.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.6.0 or later.
-- Run: mysql <database> < <file>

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

