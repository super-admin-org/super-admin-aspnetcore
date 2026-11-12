-- SuperAdmin.Rbac 0.2.0 upgrade for SQLite: adds sa_users.Attributes to a database created by 0.1.x.
-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.
-- Run: sqlite3 <database> < <file>

-- SQLite has no ADD COLUMN IF NOT EXISTS. Upgrading a database created by an older version?
-- Run the statements for the missing columns once (or use SuperAdmin:Database:Mode = Create):
-- ALTER TABLE "sa_users" ADD "Attributes" TEXT NULL;
