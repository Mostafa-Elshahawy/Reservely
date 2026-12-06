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

The repository-root [compose.yml](compose.yml) is the canonical local application stack. It currently runs SQL Server, the internal ASP.NET Core backend, the public YARP Gateway, and the Next.js frontend; future services will be added to this same file.

Create your ignored runtime environment file and replace both required placeholder values:

```powershell
Copy-Item .env.example .env
```

Then build and start the complete application from the repository root:

```powershell
docker compose up --build
```

Open:

- Frontend: `http://localhost:3000`
- Gateway API: `http://localhost:5000`
- Gateway liveness: `http://localhost:5000/health/live`
- Gateway readiness: `http://localhost:5000/health/ready`
- SQL Server: `localhost,1434`

The backend API has no host port in Compose; clients reach it only through the Gateway. After changing application code, run `docker compose up --build` again to rebuild the affected images. Use `docker compose logs --follow gateway backend frontend` to follow application logs and `docker compose down` to stop the stack. The `sql_data` volume preserves the database between runs; `docker compose down --volumes` also deletes that development data.

### Run the backend outside Compose

Tracked configuration intentionally contains no database password or JWT signing secret. To run the backend directly, set development values in .NET user-secrets:

```powershell
dotnet user-secrets set "ConnectionStrings:ReservelyDB" "replace-with-your-local-connection-string" --project Backend/Reservely.API
dotnet user-secrets set "Jwt:Secret" "replace-with-at-least-32-random-characters" --project Backend/Reservely.API
```

Any credential that was previously committed must be treated as compromised and rotated anywhere it was reused outside disposable local development.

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
