namespace SeatHold.Core;

public sealed class HoldService(ISeatStore store, TimeSpan holdFor, IClock clock)
{
    public const string HeldState = "Held";
    public const string ConfirmedState = "Confirmed";

    public Task<HoldOutcome> HoldAsync(string? personId, CancellationToken cancellationToken = default)
    {
        if (!PersonIdRules.TryNormalize(personId, out var person))
        {
            return Task.FromResult(HoldOutcome.Failure(HoldError.InvalidPerson));
        }

        var now = clock.UtcNow;
        var expiresAt = now.Add(holdFor);
        return store.ExecuteAsync(async (session, ct) =>
        {
            await session.ReleaseExpiredAsync(now, ct);
            if (await session.PersonHasActiveSeatAsync(person, ct))
            {
                return HoldOutcome.Failure(HoldError.AlreadySeated);
            }

            var holdId = Guid.NewGuid();
            var seatNumber = await session.ClaimLowestFreeSeatAsync(holdId, ct);
            if (seatNumber is null)
            {
                return HoldOutcome.Failure(HoldError.SoldOut);
            }

            await session.AddHoldAsync(holdId, seatNumber.Value, person, expiresAt, ct);
            return HoldOutcome.Success(new HoldTicket(holdId, seatNumber.Value, person, expiresAt, Confirmed: false));
        }, cancellationToken);
    }

    public Task<HoldOutcome> ConfirmAsync(Guid holdId, string? personId, CancellationToken cancellationToken = default)
    {
        if (!PersonIdRules.TryNormalize(personId, out var person))
        {
            return Task.FromResult(HoldOutcome.Failure(HoldError.InvalidPerson));
        }

        var now = clock.UtcNow;
        return store.ExecuteAsync(async (session, ct) =>
        {
            var hold = await session.FindHoldAsync(holdId, ct);
            if (hold is null)
            {
                return HoldOutcome.Failure(HoldError.NotFound);
            }

            if (!string.Equals(hold.PersonId, person, StringComparison.Ordinal))
            {
                return HoldOutcome.Failure(HoldError.NotOwner);
            }

            if (hold.State == ConfirmedState)
            {
                return HoldOutcome.Success(ToTicket(hold, confirmed: true));
            }

            if (hold.State != HeldState || hold.ExpiresAt <= now)
            {
                if (hold.State == HeldState)
                {
                    await session.ReleaseHoldAsync(hold.HoldId, hold.SeatNumber, ct);
                }

                return HoldOutcome.Failure(HoldError.Expired);
            }

            var confirmed = await session.MarkConfirmedAsync(hold.HoldId, hold.SeatNumber, person, now, ct);
            if (!confirmed)
            {
                var again = await session.FindHoldAsync(holdId, ct);
                if (again is { State: ConfirmedState } && string.Equals(again.PersonId, person, StringComparison.Ordinal))
                {
                    return HoldOutcome.Success(ToTicket(again, confirmed: true));
                }

                return HoldOutcome.Failure(HoldError.Expired);
            }

            return HoldOutcome.Success(new HoldTicket(hold.HoldId, hold.SeatNumber, person, hold.ExpiresAt, Confirmed: true));
        }, cancellationToken);
    }

    public Task<EventSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        return store.ExecuteAsync(async (session, ct) =>
        {
            await session.ReleaseExpiredAsync(now, ct);
            return await session.CountAsync(ct);
        }, cancellationToken);
    }

    private static HoldTicket ToTicket(HoldRecord hold, bool confirmed) =>
        new(hold.HoldId, hold.SeatNumber, hold.PersonId, hold.ExpiresAt, confirmed);
}
