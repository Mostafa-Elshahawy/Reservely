# Reservely

A flight reservation system for online booking and managing flight and reservation details.

**Built with:**

- .NET 10
- YARP
- RabbitMQ
- Elasticsearch 9.6.0 and Redis 8.12.2 (StackExchange.Redis 3.5.0)
- Next.js  
- SQL Server  
- Docker  

## Passenger flight search

Select departure and arrival cities on the English or Arabic site. Each city covers all its airports in the selected country. YARP exposes anonymous GET requests to `/api/search/cities?q=ca&lang=en` and `/api/search/flights?from={id}&to={id}&date={yyyy-MM-dd}&passengers=2`. Use IDs from suggestions and UTC dates. The flight query accepts 1–9 passengers, cabin, price bounds, sort and paging. These routes replace `/api/flight/searchAvailability`.

Search reads Elasticsearch and caches flight pages in Redis for at most 30 seconds. Fare selection only previews the total. Reservation checks the current price and seats with Inventory at booking. See [private Search setup](deploy/search/README.md) and the [rebuild and release checklist](deploy/search/rebuild.md) before switching routes.

The Search CI job uses disposable Elasticsearch, Redis and RabbitMQ. Local runs skip the eight infrastructure cases. CI runs them explicitly and requires a passing result for each. The frontend job also runs Chromium with Playwright 1.66.0.

## Reliable events

Inventory and Reservation record events in their own SQL schemas in the same transaction as each business change. Private HTTP still handles synchronous booking commands. See [RabbitMQ setup and recovery](deploy/rabbitmq/README.md) before enabling dispatch.

**Stage 6 upgrade.** Back up the database, pause old writers and apply the two additive ReliableMessaging migrations. Existing flights start at revision zero. Existing completed reservations do not produce historical events. Deploy both owners with capture enabled and dispatch disabled. Replace the new broker settings in the ignored environment file before starting the development stack. For Stage 7, verify private queues, grants and capacity before enabling Inventory dispatch. Leave Reservation dispatch unchanged. Notification consumption defaults off. Monitor pending events and inbox storage.

| Producer | Facts | Durable destination |
|---|---|---|
| Inventory | FlightPublishedV1, FlightUpdatedV1, FlightStatusChangedV1, InventoryChangedV1 | `search.flights.v1` |
| Reservation | ReservationConfirmedV1, ReservationCancelledV1 | `notification.reservations.v1` |

**Stage 8 Notification.** The private worker simulates confirmation and cancellation email through redacted logs. Replace both Notification password placeholders before development provisioning, even with the worker profile off. Follow the [Notification runbook](deploy/notification/README.md) for migration, grants, the activation cutoff and rollback. Reservation dispatch remains independent and defaults off.

Delivery is at least once. Retries preserve the original bytes and message ID. SQL consumers commit their effect and inbox key together before acknowledgement. Search uses revision checks in Elasticsearch. A private flight export with `includeDeleted=true` includes revisioned tombstones for index rebuilds.

Local tests use controlled transports and SQLite. The Messaging CI job uses isolated SQL Server and RabbitMQ instances to verify outage recovery, duplicate deliveries, lease takeover, routing failures, backpressure, dead letters and manual redrive.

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

The [development stack](compose.yml) runs SQL Server, provisioners, Auth, Flight & Inventory, Reservation, Search, RabbitMQ, Elasticsearch, Redis, YARP and Next.js. Only YARP publishes an API port. If upgrading an existing environment, follow the cutover steps below first.

Copy the environment file and generate a fresh RSA pair with OpenSSL in a private directory outside the repository. Use a new directory for each environment.

```powershell
Copy-Item .env.example .env
$keys = Join-Path $HOME "reservely-dev-keys"
New-Item -ItemType Directory -Path $keys -ErrorAction Stop
openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:3072 -out "$keys/dev-1.pem"
openssl pkey -in "$keys/dev-1.pem" -pubout -out "$keys/dev-1.pub"
```

In the ignored `.env`, set `AUTH_KEYS_DIR` to the absolute directory path. Grant the Auth container's unprivileged account read access to the mounted files. Keep the directory private and store only the active private key and published public keys there. Set distinct strong passwords for SQL administration, Auth, Inventory, Reservation and Notification. The development provisioner accepts service passwords of 16 to 128 characters using letters, digits and `!_.-`. Use mixed case, digits and symbols. Existing logins keep their passwords. Coordinate password changes with the SQL administrator.

Set `INVENTORY_DB_PASSWORD` and generate two independent credentials with `openssl rand -base64 32` (run twice). Set `INVENTORY_RESERVATION_KEY` and `INVENTORY_EXPORT_KEY` in the ignored environment file. Keep these keys server-side. Use private TLS connections outside isolated development.

**Stage 5 upgrades preserve the Stage 4 database.** Back up the shared database, pause writes, drain requests and stop the legacy API and worker before starting Reservation. Keep the existing reservation login, migrations and Inventory key. Switch YARP and Next.js together. Refresh older clients, check readiness and verify replay with the original account and key before reopening traffic. Only the six new routes below are available.

For rollback, pause writes, drain work with Stage 5 and stop Reservation. Check the same database with `SELECT COUNT(*) FROM reservation.BookingOperations WHERE Status = 0`. Restart the old API, Gateway and client together only if that count is zero. If the query fails or pending work remains, leave the old writer off and resolve the operations with Stage 5. Never run both generations together or overwrite accepted bookings with a stale backup. Pre-Stage 4 databases still require the earlier schema split before upgrading.

Complete [Search provisioning and bootstrap](deploy/search/README.md#first-deployment) before bringing up the full development stack. Load the ignored root environment file and then the generated private Search key file for subsequent Compose operations.

Open the frontend at `http://localhost:3000`. YARP serves the API at `http://localhost:5000`, including `/health/live`, `/health/ready`, `/.well-known/openid-configuration` and `/.well-known/jwks.json`. SQL Server listens on `localhost,1434`. The `sql_data` volume preserves development data. Auth, Inventory and Reservation wait for successful provisioning. Gateway readiness checks all three hosts and its validation keys.

### Booking and cancellation

Flight routes keep their `/api/flight` prefix. Administrators supply cabin totals and fares. Inventory computes availability from allocations and ignores supplied available counts. Removing allocated capacity or changing schedules with active holds returns 409.

Use the signed-in user's bearer token and a new UUID `Idempotency-Key` per action. Reuse the same key, authenticated account and exact body on retry.

- GET `/api/reservations` and GET `/api/reservations/{id}` return only the authenticated user's bookings. Ownership comes from the validated subject. Other users' bookings return 404.
- GET `/api/admin/reservations` and GET `/api/admin/reservations/{id}` require Admin. Owner routes require User even for an administrator.
- POST `/api/reservations` with `{"flightId":1,"numberOfSeats":2,"flightClassType":0,"expectedPrice":125.50}`. Class values 0, 1 and 2 mean economy, business and first class. The price is per seat. Confirmation returns 201 with the reservation Location.
- PATCH `/api/reservations/{id}/cancel` with no body returns 204 on completion. Booking closes four hours before departure and cancellation closes 24 hours before departure.
- On 202, wait for Retry-After and resubmit the same operation. Reservation also resumes pending work after a restart. On network errors or 503 retain the same key. A 409 may indicate sold_out, price_changed, cutoff, expired or key_conflict. Review availability and fare before making a new booking.

Inventory holds last five minutes by default and are confirmed immediately. Configure `Holds__Minutes` and `Holds__ScanSeconds` (default 30). Internal calls use `X-Inventory-Key`. Only the reservation credential can call `/internal/inventory/holds` and its lookup, confirmation and release routes. Only the export credential can read `GET /internal/flights/export?pageSize=100` (maximum 500). Pass the returned nextCursor as cursor until null. Paging excludes later IDs and does not freeze edits. YARP exposes neither internal endpoint.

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

Outside Development and Testing, use HTTPS origins for all Gateway upstreams and for Reservation connections to Auth and Inventory. Redirects are disabled on private Inventory requests.

For direct development runs use the environment variable names in [Compose](compose.yml). Set Auth's `ConnectionStrings__Auth`, `Cors__AllowedOrigins__0`, key paths and key IDs. Set Reservation's `ConnectionStrings__ReservelyDB`. Use local SQL addresses and the matching service logins. For Inventory set `ConnectionStrings__Inventory`, `Internal__ReservationKey` and `Internal__ExportKey`. Set Reservation's `Inventory__ReservationKey` to the first key. Point `Inventory__BaseAddress` on Reservation and `Gateway__InventoryBaseAddress` on YARP at the Inventory host. Set `Gateway__ReservationBaseAddress` on YARP to the Reservation origin. Bind Inventory to `http://localhost:5187`, Auth to `http://localhost:5186`, Reservation to `http://localhost:5185` and Gateway to `http://localhost:5000`. Set `Jwt__Issuer` to the public Gateway origin without a trailing slash and `Jwt__Audience` to `Reservely` on all four hosts. Set `Jwt__AuthBaseAddress` on all three consumers to the internal Auth origin. Never give consumers a private key.

1. For rotation, publish the next public key with a unique `Jwt__PublicKeys__1__Kid` and matching `Jwt__PublicKeys__1__Path` on all Auth replicas. Confirm discovery and allow at least five minutes for successful consumer cache refreshes.
2. Switch `Jwt__ActiveKid` and `Jwt__PrivateKeyPath` together on all signers. Keep the old public key for at least ten minutes and 30 seconds after the last old signature. Consumers reject unknown keys and stop accepting cached keys after 15 minutes without a successful refresh.
3. For the earlier Auth-only migration on a pre-Stage 4 release, stop old session writers and snapshot the shared database. Start Auth independently and verify its internal readiness and discovery before enabling traffic. Its migration removes plaintext refresh tokens and preserves accounts. Switch Reservation, Gateway and frontend together. Everyone must sign in again.
4. To roll back, stop the new writers, restore the snapshot and matching prior releases together, invalidate restored sessions and sign in again. Never run both generations of session writers concurrently.

### Service-owned database schemas

Auth applies migrations and seeds missing roles in `auth`. Inventory migrates `inventory` and seeds airports. Reservation migrates `reservation`. Notification migrates `notification` only with `--migrate`. All four schemas have separate migration histories in one database. The [development job](deploy/sql/provision-development.sql) uses SQL administration credentials only during provisioning. It grants `reservely_auth` access to Auth, `reservely_inventory` access to Inventory, `reservely_backend` access to Reservation and `reservely_notification` access to Notification.

Generate a new owner migration from the repository root with the matching .NET 10 EF tool:

```powershell
$env:RESERVELY_DESIGN_TIME_CONNECTION_STRING = "replace-with-the-explicit-target-connection-string"
dotnet ef migrations add <MigrationName> --project Backend/Services/Auth/Reservely.Auth.Infrastructure --startup-project Backend/Services/Auth/Reservely.Auth.Infrastructure --context AuthDbContext --output-dir Migrations
dotnet ef migrations add <MigrationName> --project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --startup-project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --context InventoryDbContext --output-dir Migrations
dotnet ef migrations add <MigrationName> --project Backend/Services/Reservation/Reservely.Reservation.Infrastructure --startup-project Backend/Services/Reservation/Reservely.Reservation.Api --context ReservationDbContext --output-dir Migrations
```

The design-time factories intentionally fail unless this variable is set; they never silently select a fallback database. For controlled deployments, apply each chain to that explicit connection or allow application startup to apply them:

```powershell
dotnet ef database update --project Backend/Services/Auth/Reservely.Auth.Infrastructure --startup-project Backend/Services/Auth/Reservely.Auth.Infrastructure --context AuthDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
dotnet ef database update --project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --startup-project Backend/Services/Inventory/Reservely.Inventory.Infrastructure --context InventoryDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
dotnet ef database update --project Backend/Services/Reservation/Reservely.Reservation.Infrastructure --startup-project Backend/Services/Reservation/Reservely.Reservation.Api --context ReservationDbContext --connection $env:RESERVELY_DESIGN_TIME_CONNECTION_STRING
```

For deployments outside Compose, run the SQLCMD-compatible [service permissions script](deploy/sql/service-permissions.sql) as a privileged provisioning identity before owner migrations. It creates the fixed owner schemas when absent, accepts pre-created database-user names through `AuthUser`, `InventoryUser`, `ReservationUser` and `NotificationUser` (the Notification migrator), grants each user DML plus table-migration rights only for its owner schema, and contains no login or credential creation.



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
