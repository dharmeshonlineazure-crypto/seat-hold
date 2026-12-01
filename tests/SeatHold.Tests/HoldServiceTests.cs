using Microsoft.Data.Sqlite;
using SeatHold.Api;
using SeatHold.Core;

namespace SeatHold.Tests;

public sealed class HoldServiceTests
{
    [Fact]
    public async Task Hold_then_confirm_reserves_one_seat()
    {
        await using var lab = await SeatLab.OpenAsync(4);

        var held = await lab.Service.HoldAsync("Ada");
        var confirmed = await lab.Service.ConfirmAsync(held.Ticket!.HoldId, "Ada");
        var summary = await lab.Service.GetSummaryAsync();

        Assert.True(held.IsSuccess);
        Assert.Equal(1, held.Ticket.SeatNumber);
        Assert.False(held.Ticket.Confirmed);
        Assert.Equal(lab.Clock.UtcNow.AddMinutes(5), held.Ticket.ExpiresAt);
        Assert.True(confirmed.IsSuccess);
        Assert.True(confirmed.Ticket!.Confirmed);
        Assert.Equal(1, confirmed.Ticket.SeatNumber);
        Assert.Equal(3, summary.Free);
        Assert.Equal(0, summary.Held);
        Assert.Equal(1, summary.Confirmed);
        Assert.Equal(4, summary.Total);
    }

    [Fact]
    public async Task Second_hold_by_the_same_person_is_rejected()
    {
        await using var lab = await SeatLab.OpenAsync(3);

        var first = await lab.Service.HoldAsync("Ada");
        var second = await lab.Service.HoldAsync(" Ada ");

        Assert.True(first.IsSuccess);
        Assert.Equal(HoldError.AlreadySeated, second.Error);
        Assert.Equal(1, (await lab.Service.GetSummaryAsync()).Held);
    }

    [Fact]
    public async Task Hold_fails_when_every_seat_is_confirmed()
    {
        await using var lab = await SeatLab.OpenAsync(1);

        var held = await lab.Service.HoldAsync("Ada");
        Assert.True((await lab.Service.ConfirmAsync(held.Ticket!.HoldId, "Ada")).IsSuccess);

        var next = await lab.Service.HoldAsync("Bea");

        Assert.Equal(HoldError.SoldOut, next.Error);
        Assert.Equal(1, (await lab.Service.GetSummaryAsync()).Confirmed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_person_id_is_rejected(string? personId)
    {
        await using var lab = await SeatLab.OpenAsync(2);

        var held = await lab.Service.HoldAsync(personId);
        var confirmed = await lab.Service.ConfirmAsync(Guid.NewGuid(), personId);

        Assert.Equal(HoldError.InvalidPerson, held.Error);
        Assert.Equal(HoldError.InvalidPerson, confirmed.Error);
        Assert.Equal(2, (await lab.Service.GetSummaryAsync()).Free);
    }

    [Fact]
    public async Task Person_id_longer_than_64_characters_is_rejected()
    {
        await using var lab = await SeatLab.OpenAsync(1);

        var held = await lab.Service.HoldAsync(new string('a', 65));

        Assert.Equal(HoldError.InvalidPerson, held.Error);
    }

    [Fact]
    public async Task Quoted_person_id_is_stored_as_data()
    {
        await using var lab = await SeatLab.OpenAsync(1);
        var personId = "x' OR '1'='1";

        var held = await lab.Service.HoldAsync(personId);

        Assert.True(held.IsSuccess);
        Assert.Equal(personId, held.Ticket!.PersonId);
    }

    [Fact]
    public async Task Unknown_hold_and_other_persons_confirm_do_not_take_the_seat()
    {
        await using var lab = await SeatLab.OpenAsync(2);
        var held = await lab.Service.HoldAsync("Ada");

        var missing = await lab.Service.ConfirmAsync(Guid.NewGuid(), "Ada");
        var stolen = await lab.Service.ConfirmAsync(held.Ticket!.HoldId, "Bea");
        var summary = await lab.Service.GetSummaryAsync();

        Assert.Equal(HoldError.NotFound, missing.Error);
        Assert.Equal(HoldError.NotOwner, stolen.Error);
        Assert.Equal(1, summary.Held);
        Assert.Equal(0, summary.Confirmed);
    }

    [Fact]
    public async Task Confirm_succeeds_one_tick_before_expiry_and_fails_one_tick_after()
    {
        await using var before = await SeatLab.OpenAsync(1);
        var early = await before.Service.HoldAsync("Ada");
        before.Clock.UtcNow = early.Ticket!.ExpiresAt.AddTicks(-1);
        var confirmed = await before.Service.ConfirmAsync(early.Ticket.HoldId, "Ada");

        await using var after = await SeatLab.OpenAsync(1);
        var late = await after.Service.HoldAsync("Ada");
        after.Clock.UtcNow = late.Ticket!.ExpiresAt;
        var expired = await after.Service.ConfirmAsync(late.Ticket.HoldId, "Ada");
        var summary = await after.Service.GetSummaryAsync();

        Assert.True(confirmed.IsSuccess);
        Assert.Equal(HoldError.Expired, expired.Error);
        Assert.Equal(1, summary.Free);
        Assert.Equal(0, summary.Held);
    }

    [Fact]
    public async Task Expired_hold_frees_the_seat_for_the_next_person()
    {
        await using var lab = await SeatLab.OpenAsync(1);
        var first = await lab.Service.HoldAsync("Ada");
        lab.Clock.UtcNow = first.Ticket!.ExpiresAt.AddSeconds(1);

        var second = await lab.Service.HoldAsync("Bea");
        var third = await lab.Service.HoldAsync("Bea");

        Assert.True(second.IsSuccess);
        Assert.Equal(1, second.Ticket!.SeatNumber);
        Assert.Equal(HoldError.AlreadySeated, third.Error);
        Assert.Equal(1, (await lab.Service.GetSummaryAsync()).Held);
    }

    [Fact]
    public async Task Confirming_twice_keeps_a_single_owner()
    {
        await using var lab = await SeatLab.OpenAsync(2);
        var held = await lab.Service.HoldAsync("Ada");

        var first = await lab.Service.ConfirmAsync(held.Ticket!.HoldId, "Ada");
        var second = await lab.Service.ConfirmAsync(held.Ticket.HoldId, "Ada");
        var summary = await lab.Service.GetSummaryAsync();

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Ticket!.SeatNumber, second.Ticket!.SeatNumber);
        Assert.Equal(1, summary.Confirmed);
        Assert.Equal(1, summary.Free);
    }

    [Fact]
    public async Task Many_people_at_once_get_distinct_seats_and_nobody_gets_two()
    {
        const int seats = 12;
        const int people = 30;
        await using var lab = await SeatLab.OpenAsync(seats);
        var results = new System.Collections.Concurrent.ConcurrentBag<HoldOutcome>();

        await Parallel.ForEachAsync(
            Enumerable.Range(1, people),
            new ParallelOptions { MaxDegreeOfParallelism = 12 },
            async (number, cancellationToken) =>
            {
                results.Add(await lab.Service.HoldAsync("person-" + number, cancellationToken));
            });

        var taken = results.Where(result => result.IsSuccess).Select(result => result.Ticket!.SeatNumber).ToArray();
        var failures = results.Where(result => !result.IsSuccess).ToArray();

        Assert.Equal(seats, taken.Length);
        Assert.Equal(taken.Length, taken.Distinct().Count());
        Assert.All(failures, failure => Assert.Equal(HoldError.SoldOut, failure.Error));
        var summary = await lab.Service.GetSummaryAsync();
        Assert.Equal(seats, summary.Held);
        Assert.Equal(0, summary.Confirmed);
        Assert.Equal(seats, summary.Total);
    }

    [Fact]
    public async Task Two_confirms_at_once_leave_one_owner()
    {
        await using var lab = await SeatLab.OpenAsync(1);
        var held = await lab.Service.HoldAsync("Ada");

        var outcomes = await Task.WhenAll(
            lab.Service.ConfirmAsync(held.Ticket!.HoldId, "Ada"),
            lab.Service.ConfirmAsync(held.Ticket.HoldId, "Ada"));
        var summary = await lab.Service.GetSummaryAsync();

        Assert.All(outcomes, outcome => Assert.True(outcome.IsSuccess));
        Assert.Equal(1, summary.Confirmed);
        Assert.Equal(0, summary.Held);
    }

    [Fact]
    public async Task A_fresh_event_opens_500_free_seats()
    {
        await using var lab = await SeatLab.OpenAsync(500);
        var summary = await lab.Service.GetSummaryAsync();

        Assert.Equal(500, summary.Total);
        Assert.Equal(500, summary.Free);
    }
}

internal sealed class SeatLab : IAsyncDisposable
{
    private readonly string _path;
    private SeatLab(string path, HoldService service, FakeClock clock)
    {
        _path = path;
        Service = service;
        Clock = clock;
    }

    public HoldService Service { get; }

    public FakeClock Clock { get; }

    public static async Task<SeatLab> OpenAsync(int seats)
    {
        var path = Path.Combine(Path.GetTempPath(), "seathold-" + Guid.NewGuid().ToString("N") + ".db");
        var clock = new FakeClock();
        var store = new SqliteSeatStore(path);
        await store.InitializeAsync(seats);
        return new SeatLab(path, new HoldService(store, TimeSpan.FromMinutes(5), clock), clock);
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var candidate = _path + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }

        return ValueTask.CompletedTask;
    }
}
