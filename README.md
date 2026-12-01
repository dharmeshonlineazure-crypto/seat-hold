# Seat hold

An event opens 500 seats. One seat per person. A hold lasts five minutes unless that person confirms it.

```bash
dotnet test
dotnet run --project src/SeatHold.Api
```

The API listens on `http://localhost:5158`.

| Call | What it does |
| --- | --- |
| `POST /holds` `{ "personId": "ada" }` | Holds the lowest free seat for five minutes |
| `POST /holds/{id}/confirm` `{ "personId": "ada" }` | Confirms that hold. A second confirm by the same person returns the same seat |
| `GET /events/current` | Counts free, held, and confirmed seats |

Requires the .NET 10 SDK. The projects target `net10.0`. SQLite is a file named `seathold.db` next to the running app. See [DESIGN.md](DESIGN.md) for the pieces, the data, and the decision this solution is least sure about.
