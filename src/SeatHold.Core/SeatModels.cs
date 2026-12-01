namespace SeatHold.Core;

public static class PersonIdRules
{
    public const int MaxLength = 64;

    public static bool TryNormalize(string? personId, out string normalized)
    {
        normalized = (personId ?? string.Empty).Trim();
        if (normalized.Length == 0 || normalized.Length > MaxLength)
        {
            normalized = string.Empty;
            return false;
        }

        return true;
    }
}

public enum HoldError
{
    None = 0,
    InvalidPerson,
    AlreadySeated,
    SoldOut,
    NotFound,
    NotOwner,
    Expired
}

public sealed record HoldTicket(
    Guid HoldId,
    int SeatNumber,
    string PersonId,
    DateTimeOffset ExpiresAt,
    bool Confirmed);

public sealed record HoldOutcome(HoldTicket? Ticket, HoldError Error)
{
    public bool IsSuccess => Error == HoldError.None && Ticket is not null;

    public static HoldOutcome Success(HoldTicket ticket) => new(ticket, HoldError.None);

    public static HoldOutcome Failure(HoldError error) => new(null, error);
}

public sealed record EventSummary(int Free, int Held, int Confirmed, int Total);

public sealed record HoldRecord(
    Guid HoldId,
    int SeatNumber,
    string PersonId,
    string State,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ConfirmedAt);
