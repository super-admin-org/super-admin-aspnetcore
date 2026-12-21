-- SuperAdmin.Rbac 0.4.0 upgrade for Oracle: adds the two-factor columns of sa_users to a database created by 0.3.x or older.
-- Safe to run again. Not needed after 0001_init.sql from 0.4.0 or later.
-- Run: SQL*Plus / SQLcl @<file> (or SQL Developer, Run Script)

BEGIN
  EXECUTE IMMEDIATE 'ALTER TABLE "sa_users" ADD "TwoFactorSecret" NVARCHAR2(500)';
EXCEPTION
  WHEN OTHERS THEN
    IF SQLCODE NOT IN (-955, -1408, -1430) THEN RAISE; END IF;
END;
/

BEGIN
  EXECUTE IMMEDIATE 'ALTER TABLE "sa_users" ADD "TwoFactorRecoveryCodes" NVARCHAR2(1000)';
EXCEPTION
  WHEN OTHERS THEN
    IF SQLCODE NOT IN (-955, -1408, -1430) THEN RAISE; END IF;
END;
/

BEGIN
  EXECUTE IMMEDIATE 'ALTER TABLE "sa_users" ADD "TwoFactorLastStep" NUMBER(19)';
EXCEPTION
  WHEN OTHERS THEN
    IF SQLCODE NOT IN (-955, -1408, -1430) THEN RAISE; END IF;
END;
/

