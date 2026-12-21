-- SuperAdmin.Rbac 0.4.0 upgrade for MySQL: adds the two-factor columns of sa_users to a database created by 0.3.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.
-- Run: mysql <database> < <file>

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

