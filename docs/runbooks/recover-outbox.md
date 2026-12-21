# Recover pending outbox events

Use an operator with read access to the affected schema. Check whether dispatch is intentionally disabled. Record queue capacity, binding status, dependency health, deployment SHA and the UTC observation time.

```sql
SELECT 'inventory' AS owner, COUNT_BIG(*) AS pending, MIN(OccurredAtUtc) AS oldest,
       MAX(Attempts) AS peak_attempts, MAX(LeaseUntilUtc) AS latest_lease
FROM inventory.InventoryOutboxMessages WHERE PublishedUtc IS NULL
UNION ALL
SELECT 'reservation', COUNT_BIG(*), MIN(OccurredAtUtc), MAX(Attempts), MAX(LeaseUntilUtc)
FROM reservation.ReservationOutboxMessages WHERE PublishedUtc IS NULL;
```

1. Compare pending and due age. A scheduled retry or unexpired lease can explain a delay. Check database UTC and the owning dispatcher. A backlog with disabled dispatch is expected.
2. Verify the [broker topology and capacity](../../deploy/rabbitmq/README.md). Restore connectivity, grants and bindings before resuming the affected publisher. Stop if the destination or its dead-letter queue lacks headroom.
3. Allow the 45-second lease to expire and the dispatcher to reclaim due work. Never clear a lease by hand, mark events published manually or regenerate message IDs.
4. Repeat the query. Verify the oldest timestamp advances, returns stop and downstream effects appear once. If rejects grow, pause that publisher, restore the last compatible configuration and investigate [dead letters](replay-dead-letters.md). Preserve all journals.
