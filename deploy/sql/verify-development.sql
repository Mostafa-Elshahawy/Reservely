USE [ReservelyDB];
GO
EXECUTE AS USER = 'reservely_inventory';
CREATE TABLE inventory.PermissionProbe (Id int);
REVERT;
EXECUTE AS USER = 'reservely_backend';
CREATE TABLE reservation.PermissionProbe (Id int);
REVERT;
EXECUTE AS USER = 'reservely_auth';
CREATE TABLE auth.PermissionProbe (Id int);
BEGIN TRY
    EXEC(N'SELECT Id FROM inventory.PermissionProbe;');
    THROW 50006, 'Auth can read inventory.', 1;
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() <> 229 THROW;
END CATCH;
BEGIN TRY
    EXEC(N'SELECT Id FROM reservation.PermissionProbe;');
    THROW 50007, 'Auth can read reservations.', 1;
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() <> 229 THROW;
END CATCH;
IF HAS_PERMS_BY_NAME('inventory', 'SCHEMA', 'ALTER') = 1 OR
   HAS_PERMS_BY_NAME('reservation', 'SCHEMA', 'ALTER') = 1
    THROW 50004, 'Auth has backend access.', 1;
REVERT;
EXECUTE AS USER = 'reservely_backend';
BEGIN TRY
    EXEC(N'SELECT Id FROM auth.PermissionProbe;');
    THROW 50008, 'Backend can read Auth.', 1;
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() <> 229 THROW;
END CATCH;
IF HAS_PERMS_BY_NAME('auth', 'SCHEMA', 'ALTER') = 1
    THROW 50005, 'Backend has Auth access.', 1;
REVERT;
EXECUTE AS USER = 'reservely_inventory';
IF HAS_PERMS_BY_NAME('reservation.PermissionProbe', 'OBJECT', 'SELECT') = 1 OR
   HAS_PERMS_BY_NAME('auth.PermissionProbe', 'OBJECT', 'SELECT') = 1 OR
   HAS_PERMS_BY_NAME('reservation', 'SCHEMA', 'ALTER') = 1 OR
   HAS_PERMS_BY_NAME('auth', 'SCHEMA', 'ALTER') = 1
    THROW 50009, 'Inventory has cross-service access.', 1;
REVERT;
EXECUTE AS USER = 'reservely_backend';
BEGIN TRY
    EXEC(N'SELECT Id FROM inventory.PermissionProbe;');
    THROW 50010, 'Backend can read Inventory.', 1;
END TRY
BEGIN CATCH
    IF ERROR_NUMBER() <> 229 THROW;
END CATCH;
IF HAS_PERMS_BY_NAME('inventory', 'SCHEMA', 'ALTER') = 1
    THROW 50011, 'Backend has Inventory migration access.', 1;
REVERT;
EXECUTE AS USER = 'reservely_notification';
CREATE TABLE notification.PermissionProbe (Id int);
INSERT INTO notification.PermissionProbe VALUES (1);
UPDATE notification.PermissionProbe SET Id = 2 WHERE Id = 1;
REVERT;

-- Check effective permissions in both directions, including role membership.
DECLARE @principal sysname, @other sysname;
DECLARE schema_checks CURSOR LOCAL FAST_FORWARD FOR
    SELECT principal, other_schema FROM (VALUES
        ('reservely_auth', 'notification'),
        ('reservely_backend', 'notification'),
        ('reservely_inventory', 'notification'),
        ('reservely_notification', 'auth'),
        ('reservely_notification', 'reservation'),
        ('reservely_notification', 'inventory')
    ) AS pairs(principal, other_schema);
OPEN schema_checks;
FETCH NEXT FROM schema_checks INTO @principal, @other;
WHILE @@FETCH_STATUS = 0
BEGIN
    EXECUTE AS USER = @principal;
    IF HAS_PERMS_BY_NAME(@other, 'SCHEMA', 'ALTER') = 1 OR EXISTS (
        SELECT 1 FROM (VALUES ('SELECT'), ('INSERT'), ('UPDATE'), ('DELETE'), ('REFERENCES')) AS rights(permission_name)
        WHERE HAS_PERMS_BY_NAME(@other + '.PermissionProbe', 'OBJECT', permission_name) = 1
    )
        THROW 50013, 'Notification schema isolation failed.', 1;
    REVERT;
    FETCH NEXT FROM schema_checks INTO @principal, @other;
END;
CLOSE schema_checks;
DEALLOCATE schema_checks;
DROP TABLE inventory.PermissionProbe, reservation.PermissionProbe, auth.PermissionProbe, notification.PermissionProbe;
GO
