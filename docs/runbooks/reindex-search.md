# Reindex Search

1. Record deployment SHA, active alias, current index, projector position, oldest pending Inventory event and both Search queue depths. Verify [private grants and provisioning](../../deploy/search/README.md). Reserve enough capacity for a second index and the incoming backlog.
2. Follow the [release checklist](../../deploy/search/rebuild.md). Pause projection on every instance, prove zero consumers and prevent simultaneous rebuild or quarantine handling. Stop on unexpected dead letters, insufficient headroom or an uncertain owner.
3. Run the scoped rebuild once with the verified preflight override. Keep dispatch and tombstone handling consistent with the checklist. Do not force an alias swap after a partial export.
4. Check completion, alias, index metadata, a known route and projector catch-up. Confirm both API replicas are ready and cache invalidation works.
5. On interruption, preserve both indices and the queue. Follow the checklist's ownership recovery procedure. Restore traffic only after the serving index includes intervening changes. A blind alias rollback can lose updates.
