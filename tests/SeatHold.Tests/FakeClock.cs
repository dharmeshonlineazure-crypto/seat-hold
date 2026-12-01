using SeatHold.Core;

namespace SeatHold.Tests;

public sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 6, 1, 10, 0, 0, TimeSpan.Zero);
}
