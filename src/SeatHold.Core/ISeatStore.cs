namespace SeatHold.Core;

public interface ISeatSession
{
    Task ReleaseExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task<bool> PersonHasActiveSeatAsync(string personId, CancellationToken cancellationToken);

    Task<int?> ClaimLowestFreeSeatAsync(Guid holdId, CancellationToken cancellationToken);

    Task AddHoldAsync(Guid holdId, int seatNumber, string personId, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    Task<HoldRecord?> FindHoldAsync(Guid holdId, CancellationToken cancellationToken);

    Task<bool> MarkConfirmedAsync(Guid holdId, int seatNumber, string personId, DateTimeOffset confirmedAt, CancellationToken cancellationToken);

    Task ReleaseHoldAsync(Guid holdId, int seatNumber, CancellationToken cancellationToken);

    Task<EventSummary> CountAsync(CancellationToken cancellationToken);
}

public interface ISeatStore
{
    Task InitializeAsync(int seatCount, CancellationToken cancellationToken = default);

    Task<T> ExecuteAsync<T>(Func<ISeatSession, CancellationToken, Task<T>> action, CancellationToken cancellationToken = default);
}
