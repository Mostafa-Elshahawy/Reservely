# Private Search operations

The development stack uses Elasticsearch 9.6.0, Redis 8.12.2 and StackExchange.Redis 3.5.0.
Only YARP calls http://search:8080. The API reads the alias and concrete flight indices.
One projector writes physical indices and holds the ownership document. Rebuild alone
can manage flight indices and aliases, count quarantine messages and call Inventory.
Redis is disposable. Preserve the Elasticsearch volume. No Search role needs SQL.

## First deployment

Use the [release and rebuild checklist](rebuild.md) for migration queries, dispatch
checks, evidence, coordinated cutover and rollback. Keep Reservation dispatch unchanged.

1. Replace the placeholders in the private root .env. Generate independent random
   hex passwords. Set SEARCH_KEYS_DIR to an empty absolute directory outside the
   checkout accessible only to the operator. Keep dispatch disabled during provisioning.
2. Start Elasticsearch and Redis privately. Run the maintenance service provision-search
   once as a one-off. It authenticates as elastic, creates the coordination index
   and writes three scoped API keys to search.env inside SEARCH_KEYS_DIR with a
   restrictive umask. Restrict the host directory ACL too. Load .env first and that
   file second using Compose's repeated --env-file option for subsequent operations.
   Never print the rendered environment or run an untargeted maintenance profile.
3. Run provision-rabbitmq and verify topology with deploy/rabbitmq/verify-topology.ps1
   using the operator account, management origin and both Search password variables.
   Confirm all four Inventory bindings and the separate read-only grants on
   search.flights.v1 and search.flights.v1.dead. Use management credentials only
   in provisioning and monitoring jobs. Record queue depths, oldest message age,
   dead letters and publish failures. Check each quorum queue against its
   100,000-message and 512 MiB limits. Overflow rejects publishes. Include the
   unconsumed Notification queue in capacity checks. Keep Reservation dispatch unchanged.
4. Apply and verify Inventory messaging migrations. Start private Inventory with
   monitored dispatch after verifying the topology. The API stays unready before bootstrap.
   Stop the projector everywhere, wait for in-flight work and verify zero consumers.
   Inspect and resolve unexpected dead letters before continuing. Freeze quarantine
   handling throughout the run. Never purge or redrive during rebuild.
5. Run only search-rebuild once with the per-run override Search__PreflightVerified=true
   after the checks above. Require exit zero, inspect the active alias, readiness,
   delivery failures and lag. Resume one search-projector and verify catch-up.
   Start the read API and check readiness and sample routes before switching
   Gateway, Inventory and the client together.

## CI and production

Disposable Linux CI can run sh deploy/search/provision.sh with Python 3, ELASTIC_PASSWORD,
SEARCH_ELASTIC_ORIGIN and SEARCH_KEY_FILE set to a fresh protected path under the runner
temporary directory. Use the same image pins. Load the file with tracing disabled.
Inject only the corresponding SEARCH_API_KEY, SEARCH_PROJECTOR_KEY or SEARCH_REBUILD_KEY
as Search__ElasticApiKey in each host. Never upload the file. Pass SEARCH_AMQP_PASSWORD
and SEARCH_QUARANTINE_PASSWORD to both broker provisioning and verification.
Omit both for isolated Stage 6 jobs.

When using scoped Redis ACLs, restrict cache keys to `search:v1:*` and allow
`GET`, `SET`, `SETEX` and `PSETEX` alongside connection setup. The disposable CI job
temporarily revokes those four data commands from its own user to exercise
cache failure and recovery. It also applies a read block to a freshly built
flight index. Never point these tests at a shared deployment.

The supplied Compose configuration is development only. In production use private
networks and trusted certificates for Elasticsearch HTTPS and node transport, Redis
with ssl=true, AMQPS, broker management HTTPS, Inventory HTTPS and the gateway link.
Set Production on every host and replace development listeners and health probes.
Select SEARCH_REPLICAS for cluster capacity. Supply secrets through deployment secret
storage. Before the 90-day key expiry, provision into a fresh directory, roll each
role to its replacement, verify access, then invalidate the prior key IDs in
Elasticsearch. Revoke partial batches on failure. Rotate broker users through the
provisioner and reconnect consumers. Rotate Redis and Inventory secrets with their
clients. Changing ELASTIC_PASSWORD alone does not reset an existing cluster password.

## Recovery

After interruption inspect the alias and outstanding cluster tasks. If ownership
remains, prevent restarts and confirm the previous process is fenced and any alias
swap has settled. Inspect reservely-search-coordination/_doc/owner and remove only
that exact document with its sequence number and primary term as an operator.
Resume on the confirmed alias and restart unfinished builds with a fresh generation.
Retain the previous index for at least 24 hours. Reconcile missed revisions and
validate before rollback. Never switch to stale or partially verified data.
