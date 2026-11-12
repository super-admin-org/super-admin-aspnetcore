-- SuperAdmin.Rbac 0.2.0 upgrade for PostgreSQL: adds sa_users.Attributes to a database created by 0.1.x.
-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.
-- Run: psql -f <file>

ALTER TABLE sa_users ADD COLUMN IF NOT EXISTS "Attributes" text;

