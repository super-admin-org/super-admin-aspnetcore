-- SuperAdmin.Rbac 0.4.0 upgrade for SQLite: adds the two-factor columns of sa_users to a database created by 0.3.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.
-- Run: sqlite3 <database> < <file>

-- SQLite has no ADD COLUMN IF NOT EXISTS. Upgrading a database created by an older version?
-- Run the statements for the missing columns once (or use SuperAdmin:Database:Mode = Create):
-- ALTER TABLE "sa_users" ADD "TwoFactorSecret" TEXT NULL;
-- ALTER TABLE "sa_users" ADD "TwoFactorRecoveryCodes" TEXT NULL;
-- ALTER TABLE "sa_users" ADD "TwoFactorLastStep" INTEGER NULL;
