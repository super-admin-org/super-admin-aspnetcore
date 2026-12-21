-- SuperAdmin.Rbac 0.4.0 upgrade for PostgreSQL: adds the two-factor columns of sa_users to a database created by 0.3.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.
-- Run: psql -f <file>

ALTER TABLE sa_users ADD COLUMN IF NOT EXISTS "TwoFactorSecret" character varying(500);

ALTER TABLE sa_users ADD COLUMN IF NOT EXISTS "TwoFactorRecoveryCodes" character varying(1000);

ALTER TABLE sa_users ADD COLUMN IF NOT EXISTS "TwoFactorLastStep" bigint;

