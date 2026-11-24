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
