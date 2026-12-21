# Replay one dead letter

Use a scoped operator account. Record the queue, reason, time, message ID and handler version without payloads. Confirm the original failure is fixed, capacity is available and the consumer understands the version.

1. Follow [manual redrive](../../deploy/rabbitmq/README.md#manual-redrive) to inspect one delivery with manual acknowledgement. Validate original death history and the canonical route. Stop on inconsistent metadata or identity.
2. For Notification, check the [durable outcome](../../deploy/notification/README.md) first. Preserve terminal rejection, uncertainty and the original four-attempt budget. A replay cannot authorize another send. For Search, coordinate with rebuild ownership.
3. Republish identical bytes with original properties and message ID using mandatory routing and confirms. Acknowledge the dead copy only after a positive confirmation without a return.
4. Verify one downstream effect or a documented duplicate. On uncertainty, close the channel without acknowledging, pause replay and reconcile the inbox. Stop on repeated dead lettering. Never purge a queue to clear an alert.
