-- SQLCMD variables AuthUser, InventoryUser, ReservationUser and NotificationUser must identify existing users.
SET NOCOUNT ON;

IF SCHEMA_ID(N'auth') IS NULL
    EXEC(N'CREATE SCHEMA [auth] AUTHORIZATION [dbo];');
IF SCHEMA_ID(N'inventory') IS NULL
    EXEC(N'CREATE SCHEMA [inventory] AUTHORIZATION [dbo];');
IF SCHEMA_ID(N'reservation') IS NULL
    EXEC(N'CREATE SCHEMA [reservation] AUTHORIZATION [dbo];');
IF SCHEMA_ID(N'notification') IS NULL
    EXEC(N'CREATE SCHEMA [notification] AUTHORIZATION [dbo];');

IF USER_ID(N'$(AuthUser)') IS NULL
    THROW 50000, 'Auth database user must already exist.', 1;
IF USER_ID(N'$(InventoryUser)') IS NULL
    THROW 50001, 'Inventory database user must already exist.', 1;
IF USER_ID(N'$(ReservationUser)') IS NULL
    THROW 50002, 'Reservation database user must already exist.', 1;
IF USER_ID(N'$(NotificationUser)') IS NULL
    THROW 50012, 'Notification database user must already exist.', 1;

IF (SELECT COUNT(DISTINCT principal_id) FROM (VALUES
    (USER_ID(N'$(AuthUser)')),
    (USER_ID(N'$(InventoryUser)')),
    (USER_ID(N'$(ReservationUser)')),
    (USER_ID(N'$(NotificationUser)'))
) AS owners(principal_id)) <> 4
    THROW 50014, 'Each service requires a distinct database user.', 1;

GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON SCHEMA::[auth] TO [$(AuthUser)];
GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON SCHEMA::[inventory] TO [$(InventoryUser)];
GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON SCHEMA::[reservation] TO [$(ReservationUser)];
GRANT SELECT, INSERT, UPDATE, DELETE, REFERENCES ON SCHEMA::[notification] TO [$(NotificationUser)];

GRANT CREATE TABLE TO [$(AuthUser)];
GRANT CREATE TABLE TO [$(InventoryUser)];
GRANT CREATE TABLE TO [$(ReservationUser)];
GRANT CREATE TABLE TO [$(NotificationUser)];

GRANT ALTER ON SCHEMA::[auth] TO [$(AuthUser)];
GRANT ALTER ON SCHEMA::[inventory] TO [$(InventoryUser)];
GRANT ALTER ON SCHEMA::[reservation] TO [$(ReservationUser)];
GRANT ALTER ON SCHEMA::[notification] TO [$(NotificationUser)];
