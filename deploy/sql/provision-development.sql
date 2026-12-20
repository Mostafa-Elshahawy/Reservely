-- Run via provision-development.sh after SQL health. Only for disposable development.
:setvar AuthUser "reservely_auth"
:setvar InventoryUser "reservely_inventory"
:setvar ReservationUser "reservely_backend"
:setvar NotificationUser "reservely_notification"

USE master;
GO
IF DB_ID(N'ReservelyDB') IS NULL
    CREATE DATABASE [ReservelyDB];
GO
IF SUSER_ID(N'reservely_auth') IS NULL
    CREATE LOGIN [reservely_auth] WITH PASSWORD = '$(AUTH_DB_PASSWORD)';
IF SUSER_ID(N'reservely_inventory') IS NULL
    CREATE LOGIN [reservely_inventory] WITH PASSWORD = '$(INVENTORY_DB_PASSWORD)';
IF SUSER_ID(N'reservely_backend') IS NULL
    CREATE LOGIN [reservely_backend] WITH PASSWORD = '$(BACKEND_DB_PASSWORD)';
IF SUSER_ID(N'reservely_notification') IS NULL
    CREATE LOGIN [reservely_notification] WITH PASSWORD = '$(NOTIFICATION_DB_PASSWORD)';
GO
IF EXISTS (
    SELECT 1 FROM sys.sql_logins
    WHERE (name = N'reservely_auth' AND PWDCOMPARE(N'$(AUTH_DB_PASSWORD)', password_hash) = 0)
       OR (name = N'reservely_inventory' AND PWDCOMPARE(N'$(INVENTORY_DB_PASSWORD)', password_hash) = 0)
       OR (name = N'reservely_backend' AND PWDCOMPARE(N'$(BACKEND_DB_PASSWORD)', password_hash) = 0)
       OR (name = N'reservely_notification' AND PWDCOMPARE(N'$(NOTIFICATION_DB_PASSWORD)', password_hash) = 0)
)
    THROW 50003, 'Existing SQL login password differs. Rotate it explicitly before retrying.', 1;
GO
USE [ReservelyDB];
GO
IF USER_ID(N'reservely_auth') IS NULL
    CREATE USER [reservely_auth] FOR LOGIN [reservely_auth] WITH DEFAULT_SCHEMA = [auth];
IF USER_ID(N'reservely_inventory') IS NULL
    CREATE USER [reservely_inventory] FOR LOGIN [reservely_inventory] WITH DEFAULT_SCHEMA = [inventory];
IF USER_ID(N'reservely_backend') IS NULL
    CREATE USER [reservely_backend] FOR LOGIN [reservely_backend] WITH DEFAULT_SCHEMA = [reservation];
ELSE
    ALTER USER [reservely_backend] WITH DEFAULT_SCHEMA = [reservation];
IF USER_ID(N'reservely_notification') IS NULL
    CREATE USER [reservely_notification] FOR LOGIN [reservely_notification] WITH DEFAULT_SCHEMA = [notification];
ELSE
    ALTER USER [reservely_notification] WITH DEFAULT_SCHEMA = [notification];
GO
:r service-permissions.sql
GO
REVOKE SELECT, INSERT, UPDATE, DELETE, REFERENCES, ALTER ON SCHEMA::[inventory] FROM [reservely_backend];
GO
