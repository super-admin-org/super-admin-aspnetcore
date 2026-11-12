-- SuperAdmin.Rbac 0.2.0 upgrade for Oracle: adds sa_users.Attributes to a database created by 0.1.x.
-- Safe to run again. Not needed after 0001_init.sql from 0.2.0 or later.
-- Run: SQL*Plus / SQLcl @<file> (or SQL Developer, Run Script)

BEGIN
  EXECUTE IMMEDIATE 'ALTER TABLE "sa_users" ADD "Attributes" NCLOB';
EXCEPTION
  WHEN OTHERS THEN
    IF SQLCODE NOT IN (-955, -1408, -1430) THEN RAISE; END IF;
END;
/

