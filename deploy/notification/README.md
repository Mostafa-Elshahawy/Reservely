# Notification rollout

Stage 8 simulates email. A logged acceptance means the simulation succeeded. No passenger receives mail. The worker has no public port or Gateway route.

## Prepare storage and access

1. Keep `NOTIFICATION_ENABLED=false` and leave Reservation dispatch unchanged. In the ignored development environment file, set distinct `NOTIFICATION_DB_PASSWORD` and `NOTIFICATION_AMQP_PASSWORD` values following [.env.example](../../.env.example). Both provisioners require their respective secrets even when the optional `notification` profile is off.
2. Run the development SQL and broker provisioners. On a disposable database run [verify-development.sql](../sql/verify-development.sql) as administrator with SQLCMD failure handling enabled. It creates temporary probe tables to check owner access and isolation in both directions. Follow [broker verification](../rabbitmq/README.md) with the Notification password supplied. Require read access only to `notification.reservations.v1` and no management tags, configure, publish, Search or dead-letter access.
3. Run the worker image once with argument `--migrate` and check for exit code zero. The process reads `ConnectionStrings__ReservelyDB`, updates the shared database under `notification` and exits without consuming. Normal startup checks the four tables and never applies migrations. In development use `docker compose --profile notification run --rm notification --migrate` after building the image.

Outside development, use distinct secrets from private storage, encrypted SQL with certificate validation and an AMQPS `Messaging__Uri`. Use a dedicated migration account as `NotificationUser` in [service-permissions.sql](../sql/service-permissions.sql). Only that job needs create-table and schema modification rights. Grant the separate runtime account only `SELECT, INSERT, UPDATE` on `SCHEMA::[notification]`. Verify effective grants under each identity before rollout. Never give the worker administrator or publisher credentials.

## Activate consumption

Check the oldest pending Reservation outbox entry, pending count, ready and unacknowledged deliveries, dead letters and free disk. Allow for SQL catch-up. Each quorum queue rejects new publishes at 100,000 ready messages or 512 MiB, whichever comes first. Follow the [capacity thresholds](../rabbitmq/README.md) and investigate any dead letters. The source delivery limit of ten is independent of sender retries.

Record one UTC instant ending in Z in the release record and set `NOTIFICATION_ACTIVATION_UTC` to it on every replica. Keep the same value across restarts and upgrades. Earlier event occurrence times are permanently suppressed, even for late outbox publications. Events exactly at the cutoff are eligible.

Set `NOTIFICATION_ENABLED=true` and start the `notification` profile. Outside Compose use `Notification__Enabled` and `Notification__ActivationUtc`. Confirm one consumer per replica with prefetch one. Monitor acknowledgements, simulated accepts, suppression, retries, uncertainty and latency on `Reservely.Notification`. Enabling Reservation dispatch is a separate rollout decision. Leave it off during this procedure.

## Stop and recover

Send SIGTERM and allow the 40-second Compose grace period for shutdown. Unsettled deliveries return to RabbitMQ. To roll back, stop all replicas, disable consumption and preserve the cutoff, SQL history, queues and volumes. Continue monitoring backlog and disk. Resume with a compatible image only after restoring dependencies and verifying grants.

For a dead letter, have an authorized operator inspect the original ID in `notification.reservations.v1.dead`, correlate receipts, deliveries and attempts, and review the reason code and any sender receipt privately. Never log payloads or secrets. Treat uncertain outcomes as potentially accepted unless definitive evidence resolves them. Require separate recovery approval before any manual replay. Never purge, automatically redrive, clear terminal state or reset the four-call budget. Replay retains the original ID and bytes and cannot reopen a terminal delivery.

## CI verification

The Notification job runs seven serial cases with disposable loopback SQL Server and RabbitMQ. It provisions and checks grants, migrates the schemas and starts in-process workers with a scripted sender. Only the test harness uses the Reservation publisher and provisioning identity to publish and inspect quarantine. Workers retain their restricted reader credentials.

Local runs discover and skip these cases. The job requires exactly one passing result per case, including recovery from SQL loss, both crash windows and a confirmed booking whose notification fails. A passing run covers simulated delivery only. It leaves live email and Reservation dispatch disabled.
