using Microsoft.Extensions.Options;

namespace SeatHold.Api;

public sealed class SeatSchemaHostedService(SqliteSeatStore store, IOptions<SeatHoldOptions> options) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) =>
        store.InitializeAsync(options.Value.SeatCount, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
