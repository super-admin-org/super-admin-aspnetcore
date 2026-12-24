-- SuperAdmin.Rbac 0.6.0 upgrade for SQLite: adds the user hierarchy and the change history to a database created by 0.5.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.6.0 or later.
-- Run: sqlite3 <database> < <file>

CREATE TABLE IF NOT EXISTS "sa_change_history" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_sa_change_history" PRIMARY KEY AUTOINCREMENT,
    "Batch" TEXT NOT NULL,
    "UserId" INTEGER NULL,
    "UserName" TEXT NULL,
    "Ip" TEXT NULL,
    "Path" TEXT NULL,
    "Action" TEXT NOT NULL,
    "SubjectType" TEXT NOT NULL,
    "SubjectId" TEXT NOT NULL,
    "Relation" TEXT NULL,
    "OldValues" TEXT NULL,
    "NewValues" TEXT NULL,
    "RollbackOf" INTEGER NULL,
    "RolledBackAt" TEXT NULL,
    "CreatedAt" TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS "IX_sa_change_history_Batch" ON "sa_change_history" ("Batch");

CREATE INDEX IF NOT EXISTS "IX_sa_change_history_CreatedAt" ON "sa_change_history" ("CreatedAt");

CREATE INDEX IF NOT EXISTS "IX_sa_change_history_SubjectType_SubjectId" ON "sa_change_history" ("SubjectType", "SubjectId");

-- SQLite has no ADD COLUMN IF NOT EXISTS. Upgrading a database created by an older version?
-- Run the statements for the missing columns once (or use SuperAdmin:Database:Mode = Create):
-- ALTER TABLE "sa_users" ADD "ParentId" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "InheritPermissions" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "InheritRows" INTEGER NULL;
-- ALTER TABLE "sa_users" ADD "LimitUsers" INTEGER NULL;
-- ALTER TABLE "sa_roles" ADD "Level" INTEGER NOT NULL DEFAULT 0;
