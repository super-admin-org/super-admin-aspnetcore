-- SuperAdmin.Rbac 0.2.0 upgrade for MySQL: adds sa_users.Attributes to a database created by 0.1.x.
-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.
-- Run: mysql <database> < <file>

SET @sa_sql = IF((SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'sa_users' AND COLUMN_NAME = 'Attributes') = 0, 'ALTER TABLE `sa_users` ADD `Attributes` longtext NULL', 'DO 0');
PREPARE sa_stmt FROM @sa_sql;
EXECUTE sa_stmt;
DEALLOCATE PREPARE sa_stmt;

