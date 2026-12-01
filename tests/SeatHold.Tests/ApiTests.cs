using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using SeatHold.Api;

namespace SeatHold.Tests;

public sealed class ApiTests : IClassFixture<SeatApiFactory>
{
    private readonly SeatApiFactory _factory;

    public ApiTests(SeatApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Hold_and_confirm_through_http()
    {
        using var client = _factory.CreateClient();
        var personId = "ada-" + Guid.NewGuid().ToString("N");

        var holdResponse = await client.PostAsJsonAsync("/holds", new { personId });
        var held = await holdResponse.Content.ReadFromJsonAsync<HoldResponse>();
        var confirmResponse = await client.PostAsJsonAsync($"/holds/{held!.HoldId}/confirm", new { personId });
        var confirmed = await confirmResponse.Content.ReadFromJsonAsync<HoldResponse>();
        var summary = await client.GetFromJsonAsync<SeatHold.Core.EventSummary>("/events/current");

        Assert.Equal(HttpStatusCode.Created, holdResponse.StatusCode);
        Assert.EndsWith($"/holds/{held.HoldId}", holdResponse.Headers.Location?.OriginalString);
        Assert.False(held.Confirmed);
        Assert.Equal(HttpStatusCode.OK, confirmResponse.StatusCode);
        Assert.True(confirmed!.Confirmed);
        Assert.Equal(held.SeatNumber, confirmed.SeatNumber);
        Assert.Equal(1, summary!.Confirmed);
    }

    [Fact]
    public async Task Blank_person_returns_invalid_person()
    {
        using var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/holds", new { personId = " " });
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_person", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Confirming_someone_elses_hold_returns_not_owner()
    {
        using var client = _factory.CreateClient();
        var owner = "owner-" + Guid.NewGuid().ToString("N");
        var held = await (await client.PostAsJsonAsync("/holds", new { personId = owner })).Content.ReadFromJsonAsync<HoldResponse>();

        var response = await client.PostAsJsonAsync($"/holds/{held!.HoldId}/confirm", new { personId = "other-" + Guid.NewGuid().ToString("N") });
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("not_owner", document.RootElement.GetProperty("code").GetString());
    }
}

public sealed class SeatApiFactory : WebApplicationFactory<Program>, IAsyncDisposable
{
    public string DatabasePath { get; } = Path.Combine(Path.GetTempPath(), "seathold-api-" + Guid.NewGuid().ToString("N") + ".db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("SeatHold:DatabasePath", DatabasePath);
        builder.UseSetting("SeatHold:SeatCount", "8");
        builder.UseSetting("SeatHold:HoldMinutes", "5");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        var builder = new SqliteConnectionStringBuilder { DataSource = DatabasePath };
        await using (var connection = new SqliteConnection(builder.ToString()))
        {
            if (File.Exists(DatabasePath))
            {
                await connection.OpenAsync();
                SqliteConnection.ClearPool(connection);
            }
        }

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var candidate = DatabasePath + suffix;
            if (File.Exists(candidate))
            {
                File.Delete(candidate);
            }
        }
    }
}
