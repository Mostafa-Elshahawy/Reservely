# RabbitMQ operations

Inventory and Reservation capture events in SQL even when dispatch is off. Monitor queue growth whenever dispatch runs ahead of Search or Notification.

## Provision before enabling dispatch

1. For local development, copy the root environment example and replace every placeholder. Choose a distinct provisioning user and generate each RabbitMQ password independently with `openssl rand -hex 32`. Keep both dispatch switches false. The Compose broker uses a stable hostname and a named volume. Its initial administrator credentials take effect on empty storage only. Rotate an existing administrator through the broker before updating its secret. Preserve the volume.
2. The development provisioning job runs [provision.py](provision.py) after broker startup. It imports [definitions.json](definitions.json) using the management API and grants `inventory_publisher` and `reservation_publisher` write access only to `reservely.events` on `/reservely`. A failed job must be corrected before dispatch. An import does not remove stale bindings. No host ports are published and API startup does not wait for RabbitMQ.
3. In production, use a private replicated broker with a quorum of nodes. Import the same manifest as a dedicated provisioner. Set grants equivalent to the script. Neither publisher gets management, configure or read access. A direct exchange grants write access at exchange scope, so producers also validate routing keys against their persisted envelopes. Give future subscribers read access only to their own source queue. Keep quarantine access separate. Restrict the administrator to the provisioning environment.
4. Use a server certificate valid for the private DNS name and install the issuing CA in each client trust store. Disable cleartext listeners in production. Supply `Messaging__Uri` from each owner's secret store with scheme `amqps`, URI-encoded credentials, the private broker host and path `/%2Freservely`. The development Compose configuration uses cleartext on the private network. Never print connection strings, payloads or credentials.
5. Run the check below from PowerShell 7.2+ on the management network. Inject `RABBITMQ_DEFAULT_USER` and `RABBITMQ_DEFAULT_PASS` into this process only. Use the private HTTPS origin for production. On the Compose network use `http://rabbitmq:15672`. CI sets `MESSAGING_TEST_MANAGEMENT` and a unique raw `MESSAGING_TEST_VHOST` for both scripts.

```powershell
./deploy/rabbitmq/verify-topology.ps1 -Management https://broker.example.internal:15671 -Vhost /reservely
```

Supplying `NOTIFICATION_AMQP_PASSWORD` enables provisioning and verification of `notification_reader` independently of Search. Include it in the verifier environment to check the exact read expression for `notification.reservations.v1`, empty tags and denied configure/write grants. This excludes both Search queues and `notification.reservations.v1.dead`. Keep the Search credential pair together for Search grant verification. See the [Notification rollout](../notification/README.md) before consuming.

Require a successful exit. The check covers the two direct exchanges, six exclusive event destinations, two dead-letter routes, four durable quorum queues, effective limits and publisher grants. Treat any drift, expiry, alternate routing, missing target or operator override as a deployment failure. Repeat after broker changes and periodically through operations monitoring. Test the pause and restart procedure before enabling traffic.

## Rollout and rollback

Quiesce old writers and apply the additive owner migrations. Deploy both owners with dispatch disabled. Verify captured rows for controlled writes and enable normal writes only once all writers capture events. After provisioning, validation and alert checks, enable one owner at a time via `Messaging__DispatchEnabled=true`. The Compose equivalents are `INVENTORY_DISPATCH_ENABLED` and `RESERVATION_DISPATCH_ENABLED`. Roll all replicas of that owner. Verify confirmed sends and the corresponding queue increase. HTTP readiness remains independent of the broker.

To roll back delivery, switch dispatch off and preserve SQL journals and broker storage. A downgrade to writers without capture requires paused writes until reconciliation is agreed. Never purge pending rows, inbox markers, published history or dead letters. Establish a storage review schedule before going live. Keep the recorded Notification activation cutoff across restarts. Old messages must not automatically trigger live email.

## Capacity and alerts

The starting budget per queue is 100,000 ready messages or 536,870,912 bytes (512 MiB), whichever comes first. Estimate count from peak publish rate times maximum consumer delay, then multiply by measured average bytes for the byte budget. Include headroom for SQL catch-up, in-flight deliveries, replication and disk reserves. Review the manifest and corresponding validation together when resizing. Quorum queues reject new publishes on overflow. Allow for messages already in flight. No TTL applies. Source queues use delivery limit 10 and at-least-once dead-lettering. Dead queues disable the delivery limit to preserve messages during repeated recovery attempts.

Use a dedicated monitoring account on the private management API. Collect `messages_ready`, `message_bytes_ready`, `messages_unacknowledged`, dead queue depth and broker disk alarms. Alert on the larger of ready count / count budget and ready bytes / byte budget. Subscribe the service telemetry collector to the `Reservely.Messaging` meter for attempts, confirmation duration, returns, stale leases, duplicates, handler failures, pending rows and oldest age. Alert on any dead letter, unexpected returns, persistent retries, oldest due age over five minutes or SQL storage pressure. Continue checking SQL during pauses.

- **70%** — warn, check the subscriber delay, SQL backlog and disk headroom.
- **90%** — page and immediately disable dispatch on every replica of the affected owner, including when its dead queue is at risk. Roll that service. Capture continues. Wait at least 45 seconds after the last old worker exits. Check that live leases are zero and the sum of attempts stays constant across two samples.
- **Below 70%** — resume manually only with room for the accumulated SQL backlog or an active consumer. Watch both limits while pending rows drain.

Monitor `outbox.oldest.age` for all unpublished rows, including those in retry backoff. Alert above five minutes even if `outbox.due.oldest.age` is zero. The latter measures rows eligible for an immediate claim. Run this read-only query independently under each owner's permissions. For Reservation, substitute `[reservation].[ReservationOutboxMessages]`.

```sql
SELECT COUNT_BIG(*) AS Pending,
       COUNT_BIG(CASE WHEN NextAttemptUtc <= SYSUTCDATETIME()
            AND (LeaseUntilUtc IS NULL OR LeaseUntilUtc <= SYSUTCDATETIME()) THEN 1 END) AS Due,
       COUNT_BIG(CASE WHEN LeaseUntilUtc > SYSUTCDATETIME() THEN 1 END) AS LiveLeases,
       MIN(OccurredAtUtc) AS OldestPendingUtc,
       MIN(CASE WHEN NextAttemptUtc <= SYSUTCDATETIME()
            AND (LeaseUntilUtc IS NULL OR LeaseUntilUtc <= SYSUTCDATETIME()) THEN OccurredAtUtc END) AS OldestDueUtc,
       SUM(CONVERT(bigint, Attempts)) AS Attempts
FROM [inventory].[InventoryOutboxMessages]
WHERE PublishedUtc IS NULL;
```

## Manual redrive

Correct the handler or routing issue first. Check queue headroom and repeat topology verification. Use a dedicated operator identity with read access to the affected dead queue and write access to the events exchange. Take one delivery with manual acknowledgement. Verify the original metadata, event type, contract version, payload and message ID. Recover the canonical event route from the contract, checking it against the original death history. The dead-letter routing key is the source queue name.

Republish the unchanged bytes with original ID, correlation, type and matching metadata as persistent JSON to `reservely.events` with mandatory routing and publisher confirms. Acknowledge the dead copy individually only after a positive confirmation without a return. On failure or uncertainty close the channel without acknowledging and investigate. Record operator, reason, ID, route, time and outcome without payloads. Never schedule automatic redrive. Inbox deduplication protects against interruption after confirmation.
