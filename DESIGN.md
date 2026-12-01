# Seat hold

An event opens 500 seats at the gate. One person, one seat. Holding a seat keeps it for five minutes. Confirming it keeps the seat. If the hold expires, the seat is free again.

## Pieces

`HoldService` in `SeatHold.Core` is the only place that decides hold, confirm, expiry, and one seat per person. It asks `IClock` for the time and `ISeatStore` for the database. `SeatHold.Api` is a thin HTTP edge over SQLite. Tests replace the clock and use a fresh database file, and they call the real store so the transaction is what gets checked.

```mermaid
sequenceDiagram
    participant Person
    participant Api
    participant HoldService
    participant Db as SQLite
    Person->>Api: POST /holds
    Api->>HoldService: Hold
    HoldService->>Db: BEGIN IMMEDIATE
    HoldService->>Db: release holds whose expires_at has passed
    HoldService->>Db: reject when this person already has a seat
    HoldService->>Db: claim the lowest free seat and insert the hold
    HoldService->>Db: COMMIT
    Person->>Api: POST /holds/id/confirm
    HoldService->>Db: confirm only while that hold is still held, unexpired, and owned by this person
```

## Data

One SQLite file.

- `seats`: numbers 1 through 500, state `Free`, `Held`, or `Confirmed`, and the current `hold_id`.
- `holds`: id, seat, person, state `Held`, `Confirmed`, or `Released`, `expires_at`, `confirmed_at`.
- A partial unique index lets a person have only one row in `Held` or `Confirmed`.
- A seat changes only while the `UPDATE` still sees `Free` (a new hold) or that same hold (a confirm). Two callers cannot both commit that change.

## What I was least sure about

Expiry runs inside the same write transaction that takes or confirms a seat, and inside the transaction that reads the counts. A hold with `expires_at <= now` is released before the next person can claim a seat, so a timer cannot race the claim. I would rather add a background sweeper and Postgres `SELECT … FOR UPDATE SKIP LOCKED` once the database is on another machine. On a laptop, `BEGIN IMMEDIATE` already makes writers line up, which is what keeps a seat from being sold twice.

## Ten times the crowd

About 5,000 seats and a much larger rush still has the same rule: one person, one seat, no seat twice. The single SQLite writer becomes the limit. I would put a queue at the gate and move the conditional update to Postgres row locks. .NET Aspire fits then, when a second process (the sweeper, or Postgres) needs a dashboard and telemetry. It does not earn a place while this is one API and one file.

## Senior note

Patterns kept: one service with a single job, `IClock` and `ISeatStore` so tests can move time, and a transaction script with a conditional update. Patterns left out: Clean Architecture layers, CQRS, MediatR, a generic repository, and event sourcing. They would add files around the one rule a reviewer has to follow.

Security: person ids are trimmed, required, and limited to 64 characters. SQL uses parameters. Hold ids are GUIDs. Confirm checks the person on the hold. Failures return a problem body with a stable `code` and no stack trace. There is no account system in the brief. In production, `personId` would be a signed-in identity and the host would terminate HTTPS.

Resiliency: hold and confirm each commit or roll back together. Confirming an already confirmed hold as the owner returns that seat again, so a retry is safe. Expired and unknown confirms do not create an owner. Retries and an outbox matter for a remote database. SQLite is local, so those retries are not here.

With more time I would add the gate queue and Postgres row locks above, and keep this API as the edge.
