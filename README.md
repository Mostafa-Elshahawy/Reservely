# Reservely

A flight reservation system for online booking and managing flight and reservation details.

**Built with:**

- .NET 10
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

## Local backend configuration

Tracked configuration intentionally contains no database password or JWT signing secret. From the repository root, set development values in .NET user-secrets:

```powershell
dotnet user-secrets set "ConnectionStrings:ReservelyDB" "replace-with-your-local-connection-string" --project Backend/Reservely.API
dotnet user-secrets set "Jwt:Secret" "replace-with-at-least-32-random-characters" --project Backend/Reservely.API
```

For the optional Compose setup, copy `Backend/Reservely.API/.env.example` to `Backend/Reservely.API/.env` and replace every placeholder locally. `MSSQL_SA_PASSWORD` is required by the Compose file; `.env` is ignored by Git.

Any credential that was previously committed must be treated as compromised and rotated anywhere it was reused outside disposable local development.

AutoMapper 15 and later requires a license key. This portfolio project may use the free Community license only while its owner meets AutoMapper's published eligibility rules. Obtain a valid key and expose it as `AUTOMAPPER_LICENSE_KEY`; never commit it. Any deployment that is not Community-eligible must obtain a commercial license or replace AutoMapper with explicit mapping before release.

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
