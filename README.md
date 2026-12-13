# Reservely

A flight reservation system for online booking and managing flight and reservation details.

**Built with:**

- .NET 10
- YARP
- Next.js  
- SQL Server  
- Docker  

## Features

- Seamless flight reservation process: select seats, destination, and travel dates
- Admin dashboard for creating, updating, and deleting flights
- Monitor and manage client reservations in real-time
- Full control over:
  - Flight schedules
  - Airports
  - Seat configurations
  - Travel classes with dynamic pricing options

## Running the application

### Run the complete application with Compose

The [development stack](compose.yml) runs SQL Server, a one-shot database provisioner, Auth, the flight and reservation backend, YARP and Next.js. Only YARP publishes an API port. If upgrading an existing environment, follow the cutover steps below first.

Copy the environment file and generate a fresh RSA pair with OpenSSL in a private directory outside the repository. Use a new directory for each environment.

```powershell
Copy-Item .env.example .env
$keys = Join-Path $HOME "reservely-dev-keys"
New-Item -ItemType Directory -Path $keys -ErrorAction Stop
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out "$keys/dev-1.pem"
openssl pkey -in "$keys/dev-1.pem" -pubout -out "$keys/dev-1.pub"
```

In the ignored `.env`, set `AUTH_KEYS_DIR` to the absolute directory path. Grant the Auth container's unprivileged account read access to the mounted files. Keep the directory private and store only the active private key and published public keys there. Set distinct strong passwords for SQL administration, Auth and the backend. The development provisioner accepts service passwords of 16 to 128 characters using letters, digits and `!_.-`. Use mixed case, digits and symbols. Existing logins keep their passwords. Coordinate password changes with the SQL administrator.

```powershell
docker compose up --build
```

Open the frontend at `http://localhost:3000`. YARP serves the API at `http://localhost:5000`, including `/health/live`, `/health/ready`, `/.well-known/openid-configuration` and `/.well-known/jwks.json`. SQL Server listens on `localhost,1434`. The `sql_data` volume preserves development data. Auth and the backend wait for successful provisioning. Gateway readiness checks both hosts and its validation keys.

### Sessions and first Admin

Use the same site for the browser and Gateway, HTTPS outside localhost, and set `FRONTEND_ORIGIN` to the exact browser origin. Send `X-Reservely-Request: 1` and include credentials on session POSTs under `/api/auth`. Keep access tokens in memory. Refresh rotates the secure HttpOnly cookie for a fixed ten-day family. Reusing a consumed cookie, including through a retry or a race between tabs, invalidates that family. Sign in again if renewal fails. Logout and role changes invalidate refresh sessions. Existing access tokens can remain valid for ten minutes plus 30 seconds of skew.

Register the intended first administrator through `POST /api/auth/register`. A trusted operator should verify the account ID and email independently, then run this once in `ReservelyDB` with Auth write permissions. Substitute the verified GUID. Have the operator confirm one role row was inserted and sign in again. Use `POST /api/users/assignRole` or `DELETE /api/users/unassignRole` for subsequent changes.

```sql
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @id nvarchar(450) = N'<verified user ID>';
INSERT INTO auth.AspNetUserRoles (UserId, RoleId)
SELECT u.Id, r.Id FROM auth.AspNetUsers AS u CROSS JOIN auth.AspNetRoles AS r
WHERE u.Id = @id AND r.NormalizedName = N'ADMIN';
IF @@ROWCOUNT <> 1 THROW 50010, 'Check the user ID and seeded roles.', 1;
UPDATE auth.RefreshFamilies SET RevokedAt = SYSUTCDATETIME()
WHERE UserId = @id AND RevokedAt IS NULL;
COMMIT;
```

### Service settings, key rotation and cutover

For direct development runs use the environment variable names in [Compose](compose.yml). Set Auth's `ConnectionStrings__Auth`, `Cors__AllowedOrigins__0`, key paths and key IDs. Set the backend's `ConnectionStrings__ReservelyDB`. Use local SQL addresses and the matching service logins. Bind Auth to `http://localhost:5186`, backend to `http://localhost:5185` and Gateway to `http://localhost:5000`. Set `Jwt__Issuer` to the public Gateway origin without a trailing slash and `Jwt__Audience` to `Reservely` on all three hosts. Set `Jwt__AuthBaseAddress` on both consumers to the internal Auth origin. Never give consumers a private key.

1. For rotation, publish the next public key with a unique `Jwt__PublicKeys__1__Kid` and matching `Jwt__PublicKeys__1__Path` on all Auth replicas. Confirm discovery and allow at least five minutes for successful consumer cache refreshes.
2. Switch `Jwt__ActiveKid` and `Jwt__PrivateKeyPath` together on all signers. Keep the old public key for at least ten minutes and 30 seconds after the last old signature. Consumers reject unknown keys and stop accepting cached keys after 15 minutes without a successful refresh.
3. For the initial cutover, stop old session writers and snapshot the shared database. Start Auth independently and verify its internal readiness and discovery before enabling traffic. Its migration removes plaintext refresh tokens and preserves accounts. Switch the backend, Gateway and frontend together. Everyone must sign in again.
4. To roll back, stop the new writers, restore the snapshot and matching prior releases together, invalidate restored sessions and sign in again. Never run both generations of session writers concurrently.

### Service-owned database schemas

Auth applies migrations and seeds missing roles in `auth`. The backend applies migrations in `inventory` and `reservation` and seeds airports. All three schemas have separate migration histories in one database. The [development job](deploy/sql/provision-development.sql) uses SQL administration credentials only during provisioning. It grants `reservely_auth` access to Auth and `reservely_backend` access to Inventory and Reservation.

Generate a new owner migration from the repository root with the matching .NET 10 EF tool:

```powershell
$env:RESERVELY_DESIGN_TIME_CONNECTION_STRING = "replace-with-the-explicit-target-connection-string"
dotnet ef migrations add <MigrationName> --project Backend/Services/Auth/Reservely.Auth.Infrastructure --startup-project Backend/Services/Auth/Reservely.Auth.Infrastructure --context AuthDbContext --output-dir Migrations
dotnet ef migrations add <MigrationName> --project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --startup-project Backend/Reservely.API --context InventoryDbContext --output-dir Migrations
dotnet ef migrations add <MigrationName> --project Backend/Services/Reservation/Reservely.Reservation.Infrastructure --startup-project Backend/Reservely.API --context ReservationDbContext --output-dir Migrations
```

The design-time factories intentionally fail unless this variable is set; they never silently select a fallback database. For controlled deployments, apply each chain to that explicit connection or allow application startup to apply them:

```powershell
dotnet ef database update --project Backend/Services/Auth/Reservely.Auth.Infrastructure --startup-project Backend/Services/Auth/Reservely.Auth.Infrastructure --context AuthDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
dotnet ef database update --project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --startup-project Backend/Reservely.API --context InventoryDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
dotnet ef database update --project Backend/Services/Reservation/Reservely.Reservation.Infrastructure --startup-project Backend/Reservely.API --context ReservationDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
```

For deployments outside Compose, run the SQLCMD-compatible [service permissions script](deploy/sql/service-permissions.sql) as a privileged provisioning identity before owner migrations. It creates the fixed owner schemas when absent, accepts pre-created database-user names through `AuthUser`, `InventoryUser`, and `ReservationUser`, grants each user DML plus table-migration rights only for its owner schema, and contains no login or credential creation.

AutoMapper 15 and later requires a license key. This portfolio project may use the free Community license only while its owner meets AutoMapper's published eligibility rules. Obtain a valid key and expose it as `AUTOMAPPER_LICENSE_KEY` in the root `.env` or your shell; never commit it. Any deployment that is not Community-eligible must obtain a commercial license or replace AutoMapper with explicit mapping before release.

## Frontend verification

Use Node.js 24 and pnpm 10, then run the complete frontend gate from the repository root:

```powershell
pnpm --dir frontend install --frozen-lockfile &&
pnpm --dir frontend typecheck &&
pnpm --dir frontend lint &&
pnpm --dir frontend test &&
pnpm --dir frontend build &&
pnpm --dir frontend audit:prod
```

## Secret-scanning scope

CI runs a redacted Gitleaks scan against the checked-out current repository content for every pull request and push to `main`. It intentionally does not rescan or rewrite untouched Git history, and `.gitleaks.toml` excludes generated build, dependency, test-result, and local agent artifacts only.

Any value that was previously committed and reused outside disposable local development must still be rotated in its external system and confirmed separately; a green current-content scan cannot revoke an exposed credential.
