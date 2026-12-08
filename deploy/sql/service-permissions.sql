:setvar AuthUser "reservely_auth"
:setvar InventoryUser "reservely_inventory"
:setvar ReservationUser "reservely_reservation"

SET NOCOUNT ON;

IF USER_ID(N'$(AuthUser)') IS NULL
    THROW 50000, 'Auth database user must already exist.', 1;
IF USER_ID(N'$(InventoryUser)') IS NULL
    THROW 50001, 'Inventory database user must already exist.', 1;
IF USER_ID(N'$(ReservationUser)') IS NULL
    THROW 50002, 'Reservation database user must already exist.', 1;

GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[auth] TO [$(AuthUser)];
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[inventory] TO [$(InventoryUser)];
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[reservation] TO [$(ReservationUser)];
