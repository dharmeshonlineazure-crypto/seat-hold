namespace SeatHold.Api;

public sealed class SeatHoldOptions
{
    public const string SectionName = "SeatHold";

    public string DatabasePath { get; set; } = "seathold.db";

    public int SeatCount { get; set; } = 500;

    public int HoldMinutes { get; set; } = 5;
}
