# Reservely

Reservely is a flight booking app in English and Arabic. Travelers can search by city and date, compare fares, and book or cancel reservations. Admins manage flights, seat capacity, fares, and bookings.

## How it works

- **Search** uses Elasticsearch and Redis to find flights quickly. Booking rechecks the fare and available seats with Inventory before confirming.
- **Booking** goes through the YARP gateway to .NET 10 services. SQL Server stores flights, accounts, and reservations.
- **Notifications** use RabbitMQ to process confirmations and cancellations in the background. Email delivery is simulated and disabled by default.

## Run locally

You'll need Docker Compose, PowerShell, and OpenSSL.

1. Copy [.env.example](.env.example) to `.env` and follow the [setup guide](deploy/operations.md#run-the-complete-application-with-compose) to create keys and set passwords.
2. Complete [first-time Search setup](deploy/search/README.md#first-deployment). Start the stack from the repository root using the generated `search.env` path.

   ```powershell
   docker compose --env-file .env --env-file "<SEARCH_KEYS_DIR>/search.env" up -d
   ```

3. Open the [Next.js app](http://localhost:3000) and check [API readiness](http://localhost:5000/health/ready).

## Developer guides

[Architecture, monitoring and recovery](docs/architecture/README.md)

[Booking API](deploy/operations.md#booking-and-cancellation) · [First admin](deploy/operations.md#sessions-and-first-admin) · [Database migrations](deploy/operations.md#service-owned-database-schemas) · [RabbitMQ](deploy/rabbitmq/README.md) · [Notifications](deploy/notification/README.md) · [Frontend checks](deploy/operations.md#frontend-verification)
