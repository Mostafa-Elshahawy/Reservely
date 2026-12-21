# Performance and recovery evidence

**Status** — No operator workload or outage measurements have been collected for this version. CI verifies functional contracts. Latency and availability objectives remain unset.

## Measurement record

Use the [load runner](../../load-tests/Reservely.LoadTests/README.md) in an isolated operator-managed environment. For every run record the tested commit, UTC interval, client and host CPU/RAM, dependency image versions, replica counts, seed flight and capacity, cache state, rate limit, concurrency and number of operations. Save a sanitized report and matching dashboard window. Separate warm-up and measured runs.

| Scenario | Evidence to retain | Validity check |
| --- | --- | --- |
| Browse | Search p50/p95/p99, operations/s, errors and cache bypasses | Valid projected route and no rate limiting |
| Cached | Same measurements plus hits divided by hits and misses | Same query and warm page throughout |
| Mixed | Separate search and booking percentiles, recovery attempts, SQL load and pending age | Confirmed bookings reconcile with Inventory |
| Hot flight | Initial seats, unique confirmations, sold-out conflicts, final seats and oversells | Zero oversells and no unexplained capacity loss |

Capture database CPU, lock waits and batch rate over the same interval using the operator's SQL monitoring tools. Capture outbox lag with the [read-only query](../runbooks/recover-outbox.md). Record a missing signal as unavailable. A missing sample cannot establish a zero value.

Repeat at least three times at each selected concurrency. Compare like-for-like runs. Report expected sold-out results separately from unexpected errors, timeouts, throttling and unresolved operations. Set initial latency objectives from repeatable percentiles under a stated workload. Set availability objectives only after a defined observation window with counts of eligible requests and successful outcomes. Reject any run with an oversell.

## Controlled recovery drills

Use disposable data and a single operator-controlled fault at a time. Record baseline, interruption time, symptoms, restoration time, first healthy response and time until backlog recovery. Stop on unexpected writes, insufficient queue space or missing recovery access.

| Operator action | Required observation after recovery |
| --- | --- |
| Interrupt Redis | Search bypasses cache and resumes caching after invalidation recovery |
| Interrupt Elasticsearch | Search becomes unavailable while existing booking routes remain usable. Both replicas recover |
| Interrupt RabbitMQ with dispatch enabled | Committed outbox events accumulate, then drain without duplicate effects |
| Exercise a terminal simulated notification | Original message reaches the dead-letter queue. Replay retains the terminal outcome |
| Interrupt Inventory during booking | No unconfirmed reservation is reported as created. Retry the same key and reconcile one hold |
| Stop Reservation after a hold | Restart recovery, check pending operations and reconcile exactly one final booking or released capacity |

Restore the baseline after each drill. Retain only aggregate counts, versions and timings. Never attach raw requests, credentials or passenger records.
