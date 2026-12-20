# Flight search release and rebuild checklist

Record the release SHA, operator, start time, existing index, queue counters and final index. Keep credentials, request headers and passenger queries out of the record. Only the operator uses management access. Follow [private provisioning](README.md) for role keys, network isolation and rotation.

## Preflight

1. Verify the Inventory migration in the shared SQL Server database before dispatch. Existing flights may start at revision zero. Require the migration row, a non-null bigint revision, both messaging tables and a healthy private export.

   ```sql
   SELECT MigrationId FROM inventory.__EFMigrationsHistory
   WHERE MigrationId = '20261214105151_ReliableMessaging';
   SELECT DATA_TYPE, IS_NULLABLE FROM INFORMATION_SCHEMA.COLUMNS
   WHERE TABLE_SCHEMA = 'inventory' AND TABLE_NAME = 'Flights' AND COLUMN_NAME = 'Revision';
   SELECT OBJECT_ID('inventory.InventoryInboxMessages', 'U') AS Inbox,
          OBJECT_ID('inventory.InventoryOutboxMessages', 'U') AS Outbox;
   SELECT COUNT_BIG(*) AS Pending, MIN(OccurredAtUtc) AS OldestUtc,
          MAX(Attempts) AS PeakAttempts
   FROM inventory.InventoryOutboxMessages WHERE PublishedUtc IS NULL;
   ```

2. Run `deploy/rabbitmq/verify-topology.ps1` with both Search reader settings. Verify the four bindings from `reservely.events` to `search.flights.v1` for `inventory.flight.published.v1`, `inventory.flight.updated.v1`, `inventory.flight.status-changed.v1` and `inventory.seats.changed.v1`. Only `search_reader` consumes the source for Search. Only the rebuild job receives the separate `search_quarantine` reader for passive checks on `search.flights.v1.dead`. Neither can publish, configure or manage the broker.
3. Check current messages and bytes plus projected arrivals during downtime against **both** queue limits of 100,000 messages and 512 MiB. Include dead letters, the unconsumed Notification queue, free disk and outbox growth during rejected publishes. Resolve unexplained dead letters and capacity risk first. Freeze quarantine handling through the rebuild.
4. For the initial release, enable Inventory dispatch under operator supervision after migration and topology verification. Leave Reservation dispatch unchanged. Verify publisher confirms and queue arrivals, monitor attempts and pending age with the last query above. Stop on missing routes or persistent failures. Keep Stage 6 public routes available until coordinated cutover.

## Build and verify

1. Disable automatic projector restarts everywhere. Stop and drain the projector. Verify zero consumers and zero unacknowledged deliveries, no active rebuild and no unresolved owner. Preserve ready messages. Record the current target of `GET /_alias/reservely-flights` and the quarantine count. The first build has no alias and readiness must fail.
2. With the private environment files loaded, run only the maintenance service `search-rebuild` once with a per-run override of `Search__PreflightVerified=true`. Leave the default false. Size `Search__Replicas` for the deployment. Keep the authenticated Inventory endpoint private. The job reads `/internal/flights/export?includeDeleted=true&pageSize=100` to cursor exhaustion and projects incoming events to both generations while the old one serves reads.
3. Require exit zero and a single alias target matching the activation log. Check `GET /reservely-flights/_doc/_projection` for an initialized UTC timestamp. Reconcile active and deleted totals separately, excluding the control document. Compare sample revisions, seat counts and fares against the export, accounting for concurrent updates. Verify unchanged quarantine depth and no unexplained delivery failures. Never activate a partially verified candidate.
4. Resume one projector on the confirmed alias, watch the backlog drain and verify the API's private `/health/ready`. Retain the previous physical index for at least 24 hours. Release Gateway, Inventory and the localized client together only after evidence below passes.

## Required evidence

- Save passing results on the exact candidate SHA for all eight live cases, the Inventory concurrency checks, Stage 6 messaging recovery and the Chromium suite. Show that a concurrent update remains visible across the alias change and that a replay cannot resurrect a deleted flight.
- Repeat a validated request within 30 seconds and record a rise in `cache.hits`. Track `cache.misses`, `cache.bypasses`, `cache.failures`, `search.duration`, `search.unavailable`, `projection.age`, `projection.lag`, conflicts, broker depth and oldest pending event separately. Verify no SQL or export traffic from the read API using dependency traces and database auditing.
- Verify English and Arabic city aliases, RTL selection, multiple airports, price and cabin filtering, pagination and the four-hour cutoff. Confirm a fare preview creates no hold. Demonstrate 409 `price_changed` and `sold_out` with no extra confirmed reservation.
- In disposable CI verify degraded Redis reads and namespace recovery, 503 on unavailable index even with a warm cache, pending broker deliveries during failure and successful replay after recovery. Do not inject failures into production.

## Recovery and rollback

**Interrupted build.** Check the actual alias and pending cluster tasks first. If the swap outcome is uncertain, fence all old writers and follow the [ownership recovery procedure](README.md#recovery) before restarting anything. Resume one projector on the confirmed healthy alias. With no alias, keep reads unready. Retry an incomplete build with a fresh generation. Never purge queues or redrive quarantine as part of rebuilding.

**Index rollback.** Prefer a new verified rebuild. To reuse a retained generation, fence writers and quiesce Inventory changes, drain dispatch and projection, then stop the projector. Reconcile every ID, revision, normalized payload and tombstone with a fresh full export and all intervening changes. Require matching totals, refreshed metadata and successful sample queries. Rotate its Redis namespace or wait beyond the maximum page lifetime after fencing reads and fills. If verification fails, keep the current alias. Otherwise remove the current binding and add the verified binding in a single acknowledged `POST /_aliases` request. Confirm one target and readiness, resume the projector, then reopen writes and verify catch-up.

**Release rollback.** Restore Stage 6 Inventory first. Verify its legacy `/api/flight/searchAvailability` endpoint internally before restoring the previous Gateway and client together. Preserve the additive schema, outbox, queues and index data. Monitor pending events and queue limits throughout. Leave Reservation dispatch and Stage 8 delivery unchanged.
