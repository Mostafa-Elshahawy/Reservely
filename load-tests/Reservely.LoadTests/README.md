# Disposable Gateway workloads

Use Node 24 from the repository root. Run `node --test load-tests/Reservely.LoadTests/run.test.mjs` for network-free checks. The driver uses built-in Node APIs and emits one JSON report. Do not use a shared or production database.

## Setup

1. Use the [isolated overlay](../../deploy/observability/README.md) with freshly seeded airport IDs 1 and 2, a working Search projection and verified Inventory dispatch. Verify the loopback Gateway points exclusively at the disposable stack. Keep other writers idle.
2. Obtain short-lived synthetic tokens separately through Auth. Supply `LAB_ADMIN_TOKEN` for seeding with Inventory write access and `LAB_USER_TOKEN` for passenger writes through the operator's secure environment. Do not store them in the report or repository. Use a fresh token for longer test sessions.
3. In PowerShell choose the local target and explicitly enable disposable writes. Seed a new flight for each write workload. The fixture creates a scheduled economy flight seven days ahead at 125 per seat.

```powershell
$runner = 'load-tests/Reservely.LoadTests/run.mjs'
$env:RESERVELY_LOAD_TARGET = 'http://127.0.0.1:5000'
$env:RESERVELY_LOAD_WRITES = 'disposable'
$normal = node $runner seed 40 | ConvertFrom-Json
$hot = node $runner seed 3 | ConvertFrom-Json
```

## Run

Wait for the flights to appear in Search. Run each command separately. Allow the Gateway quota to reset between scenarios. The default is 60 public searches per minute per client address. A throttled run is invalid. For a larger isolated test, record any temporary change to `Gateway__PublicSearchPermitLimit` and restore it afterward.

```powershell
node $runner browse $normal.flightId 40 4
node $runner cached $normal.flightId 40 4
node $runner mixed $normal.flightId 40 4
node $runner hot $hot.flightId 20 8
```

The final arguments are operation count and concurrency, limited to 10,000 and 64. Browse varies passenger counts and sorting. Cached repeats a warm query. Mixed books one seat every fifth operation. Hot directs every operation to one flight. Each new booking uses a fresh key. Pending responses reuse that key and body up to twice. Latency includes pending waits. Throughput counts logical operations per second.

A nonzero exit means the result needs investigation. Stop on errors, reconcile pending operations and check the database before interpreting results. Only explicit sold-out conflicts are expected. For independent oversell evidence, reconcile confirmed seats in SQL against the original cabin capacity. See [measurement requirements](../../docs/architecture/evidence.md).

Afterward clear the token and write environment variables and retire the disposable data using the operator's normal process. The runner performs no automatic cleanup.
