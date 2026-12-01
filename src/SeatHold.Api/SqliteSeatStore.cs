using System.Globalization;
using Microsoft.Data.Sqlite;
using SeatHold.Core;

namespace SeatHold.Api;

public sealed class SqliteSeatStore : ISeatStore
{
    private const int MaxAttempts = 5;
    private readonly string _connectionString;

    public SqliteSeatStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A database path is required.", nameof(databasePath));
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        };
        _connectionString = builder.ToString();
    }

    public async Task InitializeAsync(int seatCount, CancellationToken cancellationToken = default)
    {
        if (seatCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(seatCount), "Seat count must be at least 1.");
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using (var pragma = connection.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode = WAL;";
            await pragma.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var begin = connection.CreateCommand();
        begin.CommandText = "BEGIN IMMEDIATE;";
        await begin.ExecuteNonQueryAsync(cancellationToken);
        try
        {
            foreach (var statement in SchemaStatements)
            {
                await ExecuteAsync(connection, statement, cancellationToken);
            }

            await ExecuteAsync(connection, """
                INSERT INTO seats (seat_number, state, hold_id)
                WITH RECURSIVE seq(n) AS (
                    SELECT 1
                    UNION ALL
                    SELECT n + 1 FROM seq WHERE n < $seatCount
                )
                SELECT n, 'Free', NULL FROM seq
                WHERE NOT EXISTS (SELECT 1 FROM seats LIMIT 1);
                """, cancellationToken, ("$seatCount", seatCount));

            await ExecuteAsync(connection, "COMMIT;", cancellationToken);
        }
        catch
        {
            await RollbackQuietlyAsync(connection, cancellationToken);
            throw;
        }
    }

    public async Task<T> ExecuteAsync<T>(Func<ISeatSession, CancellationToken, Task<T>> action, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await OpenAsync(cancellationToken);
            try
            {
                await ExecuteAsync(connection, "BEGIN IMMEDIATE;", cancellationToken);
            }
            catch (SqliteException ex) when (IsBusy(ex) && attempt < MaxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), cancellationToken);
                continue;
            }

            try
            {
                var result = await action(new Session(connection), cancellationToken);
                await ExecuteAsync(connection, "COMMIT;", cancellationToken);
                return result;
            }
            catch (SqliteException ex) when (IsBusy(ex) && attempt < MaxAttempts)
            {
                await RollbackQuietlyAsync(connection, cancellationToken);
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), cancellationToken);
            }
            catch
            {
                await RollbackQuietlyAsync(connection, cancellationToken);
                throw;
            }
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExecuteAsync(connection, "PRAGMA busy_timeout = 5000;", cancellationToken);
        await ExecuteAsync(connection, "PRAGMA foreign_keys = ON;", cancellationToken);
        return connection;
    }

    private static readonly string[] SchemaStatements =
    [
        """
        CREATE TABLE IF NOT EXISTS seats (
            seat_number INTEGER PRIMARY KEY,
            state TEXT NOT NULL CHECK (state IN ('Free', 'Held', 'Confirmed')),
            hold_id TEXT NULL
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS holds (
            id TEXT PRIMARY KEY,
            seat_number INTEGER NOT NULL REFERENCES seats(seat_number),
            person_id TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('Held', 'Confirmed', 'Released')),
            expires_at TEXT NOT NULL,
            confirmed_at TEXT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS ix_seats_state ON seats(state, seat_number);",
        "CREATE INDEX IF NOT EXISTS ix_holds_person_state ON holds(person_id, state);",
        "CREATE INDEX IF NOT EXISTS ix_holds_expiry ON holds(state, expires_at);",
        """
        CREATE UNIQUE INDEX IF NOT EXISTS ux_holds_one_live_person
            ON holds(person_id)
            WHERE state IN ('Held', 'Confirmed');
        """
    ];

    private static bool IsBusy(SqliteException ex) => ex.SqliteErrorCode is 5 or 6;

    private static async Task RollbackQuietlyAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(connection, "ROLLBACK;", cancellationToken);
        }
        catch (SqliteException)
        {
        }
    }

    private static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string Format(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset Parse(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private sealed class Session(SqliteConnection connection) : ISeatSession
    {
        public Task ReleaseExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            var stamp = Format(now);
            return ReleaseExpiredCoreAsync(connection, stamp, cancellationToken);
        }

        private static async Task ReleaseExpiredCoreAsync(SqliteConnection connection, string stamp, CancellationToken cancellationToken)
        {
            await ExecuteAsync(connection, """
                UPDATE seats
                SET state = 'Free', hold_id = NULL
                WHERE state = 'Held'
                  AND hold_id IN (
                      SELECT id FROM holds
                      WHERE state = 'Held' AND expires_at <= $now
                  );
                """, cancellationToken, ("$now", stamp));
            await ExecuteAsync(connection, """
                UPDATE holds
                SET state = 'Released'
                WHERE state = 'Held' AND expires_at <= $now;
                """, cancellationToken, ("$now", stamp));
        }

        public async Task<bool> PersonHasActiveSeatAsync(string personId, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT 1
                FROM holds
                WHERE person_id = $person AND state IN ('Held', 'Confirmed')
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$person", personId);
            var found = await command.ExecuteScalarAsync(cancellationToken);
            return found is not null && found is not DBNull;
        }

        public async Task<int?> ClaimLowestFreeSeatAsync(Guid holdId, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE seats
                SET state = 'Held', hold_id = $holdId
                WHERE seat_number = (
                    SELECT seat_number
                    FROM seats
                    WHERE state = 'Free'
                    ORDER BY seat_number
                    LIMIT 1
                )
                AND state = 'Free'
                RETURNING seat_number;
                """;
            command.Parameters.AddWithValue("$holdId", holdId.ToString("D"));
            var seat = await command.ExecuteScalarAsync(cancellationToken);
            return seat switch
            {
                long number => (int)number,
                int number => number,
                _ => null
            };
        }

        public Task AddHoldAsync(Guid holdId, int seatNumber, string personId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
            ExecuteAsync(connection, """
                INSERT INTO holds (id, seat_number, person_id, state, expires_at, confirmed_at)
                VALUES ($id, $seat, $person, 'Held', $expires, NULL);
                """, cancellationToken,
                ("$id", holdId.ToString("D")),
                ("$seat", seatNumber),
                ("$person", personId),
                ("$expires", Format(expiresAt)));

        public async Task<HoldRecord?> FindHoldAsync(Guid holdId, CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT id, seat_number, person_id, state, expires_at, confirmed_at
                FROM holds
                WHERE id = $id;
                """;
            command.Parameters.AddWithValue("$id", holdId.ToString("D"));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            DateTimeOffset? confirmedAt = reader.IsDBNull(5) ? null : Parse(reader.GetString(5));
            return new HoldRecord(
                Guid.Parse(reader.GetString(0)),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                Parse(reader.GetString(4)),
                confirmedAt);
        }

        public async Task<bool> MarkConfirmedAsync(Guid holdId, int seatNumber, string personId, DateTimeOffset confirmedAt, CancellationToken cancellationToken)
        {
            var stamp = Format(confirmedAt);
            var holdChanges = await ExecuteAsync(connection, """
                UPDATE holds
                SET state = 'Confirmed', confirmed_at = $now
                WHERE id = $id
                  AND person_id = $person
                  AND state = 'Held'
                  AND expires_at > $now;
                """, cancellationToken,
                ("$now", stamp),
                ("$id", holdId.ToString("D")),
                ("$person", personId));

            if (holdChanges != 1)
            {
                return false;
            }

            var seatChanges = await ExecuteAsync(connection, """
                UPDATE seats
                SET state = 'Confirmed'
                WHERE seat_number = $seat AND hold_id = $id AND state = 'Held';
                """, cancellationToken,
                ("$seat", seatNumber),
                ("$id", holdId.ToString("D")));

            if (seatChanges != 1)
            {
                throw new InvalidOperationException("The hold was confirmed but the seat was no longer held.");
            }

            return true;
        }

        public async Task ReleaseHoldAsync(Guid holdId, int seatNumber, CancellationToken cancellationToken)
        {
            var id = holdId.ToString("D");
            await ExecuteAsync(connection, """
                UPDATE seats
                SET state = 'Free', hold_id = NULL
                WHERE seat_number = $seat AND hold_id = $id AND state = 'Held';
                """, cancellationToken, ("$seat", seatNumber), ("$id", id));
            await ExecuteAsync(connection, """
                UPDATE holds
                SET state = 'Released'
                WHERE id = $id AND state = 'Held';
                """, cancellationToken, ("$id", id));
        }

        public async Task<EventSummary> CountAsync(CancellationToken cancellationToken)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT state, COUNT(*) FROM seats GROUP BY state;";
            var free = 0;
            var held = 0;
            var confirmed = 0;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var count = reader.GetInt32(1);
                switch (reader.GetString(0))
                {
                    case "Free":
                        free = count;
                        break;
                    case "Held":
                        held = count;
                        break;
                    case "Confirmed":
                        confirmed = count;
                        break;
                }
            }

            return new EventSummary(free, held, confirmed, free + held + confirmed);
        }
    }
}
