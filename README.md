# Seat hold

An event opens 500 seats. One seat per person. A hold lasts five minutes unless that person confirms it.

```bash
dotnet test
dotnet run --project src/SeatHold.Api
```

The API listens on `http://localhost:5158`. Open [src/SeatHold.Api/SeatHold.Api.http](src/SeatHold.Api/SeatHold.Api.http) in Visual Studio and click **Send request** above one request at a time, in the numbered order. A confirm request reads the hold id from the hold request above it, so wait for that hold to return 201 before you send the confirm. Expiry, a full event, and many people at once stay in `dotnet test`, because those need a clock you can move or calls sent at the same time.

The first run creates `src/SeatHold.Api/seathold.db`. That file is this machine's seats, so it is not in git. Delete it when you want the event to open with 500 free seats again.

| Call | What it does |
| --- | --- |
| `POST /holds` `{ "personId": "ada" }` | Holds the lowest free seat for five minutes |
| `POST /holds/{id}/confirm` `{ "personId": "ada" }` | Confirms that hold. A second confirm by the same person returns the same seat |
| `GET /events/current` | Counts free, held, and confirmed seats |

Requires the .NET 10 SDK. The projects target `net10.0`. SQLite is a file named `seathold.db` next to the running app. See [DESIGN.md](DESIGN.md) for the pieces, the data, and the decision this solution is least sure about.
