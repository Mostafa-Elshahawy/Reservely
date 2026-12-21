# Service telemetry

## Optional local monitoring lab

Use [deploy/compose.yaml](../compose.yaml) as an overlay on the [root stack](../../compose.yml) with a current Compose release supporting `!reset` and `!override`. This is an isolated development lab. Use disposable data and review the local retention settings before enabling it.

1. Complete [Search bootstrap](../search/README.md#first-deployment) and build the primary Search image first. The second read replica reuses `reservely-search:local`. Leave the original projector as the only writer.
2. Set a fresh `GRAFANA_ADMIN_PASSWORD` in the private operator environment. Keep the generated Search key file outside the repository. The operator can validate and start the overlay from the repository root.

   ```powershell
   docker compose --env-file .env --env-file "<SEARCH_KEYS_DIR>/search.env" -f compose.yml -f deploy/compose.yaml config --quiet
   docker compose --env-file .env --env-file "<SEARCH_KEYS_DIR>/search.env" -f compose.yml -f deploy/compose.yaml up -d --build
   ```

3. Check Gateway readiness on port 5000. Open [Grafana](http://127.0.0.1:3100) and select **Reservely operations**. Query Tempo in Explore using a trace ID. Verify both Prometheus scrape targets, both Search instances and the expected service labels. Allow at least two collection intervals before checking rates.
4. The overlay binds the frontend, Gateway and Grafana to loopback, removes SQL host publishing and sends telemetry over the private signals network. Auth runs in Development in this overlay. Prometheus and Tempo use local volumes with 24-hour retention targets. Grafana retains its own administration state. No external destination is configured.
5. For rollback, stop lab traffic, preserve evidence, stop the overlay and restore the root deployment without the overlay. Keep named volumes intact. Do not restart old database writers during a schema change.

This overlay does not provide production TLS or a secrets manager. Outside the lab use trusted HTTPS origins, operator-managed credentials, private networking, explicit schema migration ownership and approved retention.

## Enable export

Export is off by default. To use an existing private OTLP/HTTP collector, set `TELEMETRY_ENDPOINT` in the ignored Compose environment file to its HTTPS origin, for example `https://collector.example.test:4318`. For a standalone host use `Telemetry__Endpoint`. Omit the path, credentials, query and fragment. Ensure every host trusts the collector certificate. Only Development and Testing hosts accept HTTP. The Compose Auth host requires HTTPS.

Restart the selected hosts after configuration changes. Clear the setting and restart to disable export. An invalid origin fails startup. An unreachable collector can lose telemetry while booking continues.

| Signal | Destination | Limits |
| --- | --- | --- |
| Traces | `/v1/traces` | Up to 1,024 queued spans, batches of 128, five-second flush interval |
| Metrics | `/v1/metrics` | 15-second interval, 256 attribute combinations per stream |

Both exporters send protobuf with a two-second HTTP timeout and redirects disabled. No log exporter is registered. Restrict collector access and set retention before enabling export.

## Check the signals

Group by `service.name` and `deployment.environment.name`. Each process has a distinct `service.instance.id`. Search distinguishes `reservely.search.api`, `reservely.search.projector` and `reservely.search.rebuild`. The Notification worker registers telemetry only when enabled and processing deliveries.

Check HTTP client and server durations, cache hits and misses, projection lag, outbox age and notification outcomes. HTTP labels omit URLs, query strings, headers and host names. Metric exemplars are disabled. Traces with links or unreviewed events are discarded, so use metrics alongside sampled traces when investigating errors.

## Follow a booking

Use the W3C trace ID to follow an HTTP request through YARP, Reservation and Inventory. The Gateway keeps the validated `X-Correlation-ID` separate from the trace and removes incoming `baggage` and `Correlation-Context` before forwarding.

Each outbox saves the current activity ID in the event's `traceParent`. The .NET activity source `Reservely.Messaging` emits three kinds of spans.

| Span | What to check |
| --- | --- |
| `rabbitmq send` | Each publish attempt records `reservely.publish.outcome`. Only `Confirmed` indicates a broker confirmation. |
| `rabbitmq process` | A validated delivery records the inbox decision in `reservely.delivery.decision`. A `retry` event marks an inbox retry. Check `reservely.notification.outcome` for the worker's durable result. |
| `rabbitmq settle` | A child of the processing span covers the channel acknowledgement or rejection call. An error means the call failed and redelivery may occur. |

Send and process spans use the saved parent when available. They appear as siblings because the envelope stays identical across retries. A mismatched header is rejected before a consumer span can inherit its context.

An `Ack` decision precedes the channel call. Check `inbox.acknowledged` and `inbox.dead_letters` for completed calls and `inbox.settlement.failures` for errors. The client cannot prove the broker received an acknowledgement after a connection loss. Verify actual queue state separately.

A notification outcome of `Simulated` means the simulator accepted the message. A replay can produce `Duplicate` without another send. No passenger email is sent.

The [Gateway telemetry tests](../../Backend/Tests/Reservely.Gateway.IntegrationTests/TelemetryTests.cs) use a temporary loopback receiver that returns 503. They check exported data for synthetic private values and replay a booking to verify the seat count.
