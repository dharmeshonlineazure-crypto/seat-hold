# Seat hold

.NET 10 solution. One API, one SQLite file, 500 seats. One person, one seat. A hold lasts five minutes unless that person confirms it.

## Commands

- Test: `dotnet test`
- Run: `dotnet run --project src/SeatHold.Api`
- API: `http://localhost:5158`
- Counts: `GET /events/current`
- Hold: `POST /holds` with `{ "personId": "ada" }`
- Confirm: `POST /holds/{id}/confirm` with the same person id

## Layout

- `src/SeatHold.Core` owns hold, confirm, and expiry.
- `src/SeatHold.Api` is the HTTP edge and SQLite store.
- `tests/SeatHold.Tests` uses the real database and a fake clock.
- `DESIGN.md` is the design a reviewer should read first.

`seathold.db` is created on startup and is not source. Delete it for a fresh event of 500 free seats.
