# Rotate Auth signing keys

For routine rotation, use a fresh unique key ID and private key stored outside source control. Restrict private key access to Auth signers. Inventory all Auth replicas and token consumers, check UTC synchronization and retain the previous signer for rollback.

1. Publish the new public key beside the current one on every Auth replica using the [key settings](../../deploy/operations.md#service-settings-key-rotation-and-cutover). Verify discovery and the JWKS through the Gateway. Confirm the old key still validates.
2. Wait at least five minutes for successful refresh across consumers. Stop on an unhealthy consumer or an unexpected key set.
3. Switch the active ID and matching private path together. Verify a newly issued synthetic token and an unexpired previous token against protected routes. Monitor readiness and authentication failures.
4. If verification fails, restore the previous signer while retaining both public keys. For a compromised key use incident response instead of restoring it.
5. Retain each retired public key for at least ten minutes and 30 seconds after its last signature. Remove it only after checking validation across replicas. Record IDs, times and results without credentials or tokens.
