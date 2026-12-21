# Reservely service architecture

The English and Arabic Next.js app calls a single public YARP Gateway. Only the service that owns a schema writes to it. All four schemas share one SQL Server database.

```mermaid
flowchart LR
  UI[Next.js] --> GW[YARP]
  GW --> Auth
  GW --> Inventory
  GW --> Reservation
  GW --> Search[Search API replicas]
  Reservation -->|Private HTTP| Inventory
  subgraph SQL[SQL Server]
    A[(auth)]
    I[(inventory)]
    R[(reservation)]
    N[(notification)]
  end
  Auth --> A
  Inventory --> I
  Reservation --> R
  Notification --> N
  I -->|Inventory outbox| MQ[RabbitMQ]
  R -->|Reservation outbox| MQ
  MQ --> Projector[Single Search projector]
  MQ --> Notification[Simulated Notification]
  Projector --> ES[(Elasticsearch)]
  Projector -->|Invalidate| Cache[(Redis)]
  Search --> ES
  Search --> Cache
```

## Booking and recovery

```mermaid
sequenceDiagram
  participant U as Passenger
  participant G as YARP
  participant R as Reservation
  participant I as Inventory
  participant M as RabbitMQ
  participant N as Notification
  U->>G: POST reservation with idempotency key
  G->>R: Authenticated request
  R->>R: Store operation under user and key
  R->>I: Hold seats at expected price
  I->>I: Reserve capacity and persist availability event
  alt Confirmed
    R->>I: Confirm hold
    R->>R: Commit booking, result and outbox
    R-->>G: 201 with location
    G-->>U: Reservation created
    opt Dispatch and worker enabled
      R->>M: Publish original event until confirmed
      M->>N: Deliver reservation event
      N->>N: Record simulated outcome
      N-->>M: Acknowledge or reject
    end
  else Lost response or transient outage
    R-->>G: 202 with Retry-After
    G-->>U: Pending
    R->>I: Recover by reservation ID before retrying
  end
```

- Auth signs access tokens, rotates refresh sessions and publishes verification keys. The Gateway and protected APIs validate tokens. The user identity comes from the subject.
- Search results are eventually consistent. Redis loss permits an uncached search. Elasticsearch failure affects discovery. A fare preview reserves nothing.
- Inventory serializes capacity changes per flight and checks price and quantity. Expiry or release restores availability once. Reservation uses durable operations and fenced leases to recover partial work.
- The private Inventory client has a four-second attempt timeout inside a five-second client budget. The circuit can open at five observations with at least 50% transient failures in 30 seconds. After five seconds it allows a probe. The booking workflow owns retries. A business conflict stays a normal response.
- Delivery is at least once. The [event table](../../deploy/operations.md#reliable-events) lists routes and destinations. The Search projector checks revisions. Notification retains attempts and terminal outcomes through replay. Email is simulated.
- Scale Search reads using distinct trusted `Gateway__SearchReplicas__0` origins. YARP distributes requests round-robin, checks readiness every two seconds and removes a destination after two consecutive probe failures. Keep one projector and one rebuild owner. Gateway quotas apply per Gateway process. Keep one migration owner per schema during upgrades.

## Operations

[Monitoring and lab deployment](../../deploy/observability/README.md) · [Load scenarios](../../load-tests/Reservely.LoadTests/README.md) · [Evidence and recovery drills](evidence.md)

[Reindex Search](../runbooks/reindex-search.md) · [Recover the outbox](../runbooks/recover-outbox.md) · [Replay dead letters](../runbooks/replay-dead-letters.md) · [Rotate signing keys](../runbooks/rotate-signing-keys.md)
