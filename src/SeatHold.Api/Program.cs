using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;
using SeatHold.Api;
using SeatHold.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.Configure<SeatHoldOptions>(builder.Configuration.GetSection(SeatHoldOptions.SectionName));
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<SeatHoldOptions>>().Value;
    if (options.SeatCount < 1 || options.HoldMinutes < 1)
    {
        throw new InvalidOperationException("SeatHold:SeatCount and SeatHold:HoldMinutes must be at least 1.");
    }

    var configuredPath = string.IsNullOrWhiteSpace(options.DatabasePath) ? "seathold.db" : options.DatabasePath;
    var databasePath = Path.IsPathRooted(configuredPath)
        ? configuredPath
        : Path.Combine(builder.Environment.ContentRootPath, configuredPath);
    return new SqliteSeatStore(databasePath);
});
builder.Services.AddSingleton<ISeatStore>(sp => sp.GetRequiredService<SqliteSeatStore>());
builder.Services.AddSingleton(sp =>
{
    var options = sp.GetRequiredService<IOptions<SeatHoldOptions>>().Value;
    return new HoldService(
        sp.GetRequiredService<ISeatStore>(),
        TimeSpan.FromMinutes(options.HoldMinutes),
        sp.GetRequiredService<IClock>());
});
builder.Services.AddHostedService<SeatSchemaHostedService>();

var app = builder.Build();
app.UseExceptionHandler(handler =>
{
    handler.Run(async context =>
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("SeatHold");
        logger.LogError(feature?.Error, "Unhandled seat-hold failure.");
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            title = "The hold could not be completed.",
            status = StatusCodes.Status500InternalServerError,
            code = "unexpected"
        });
    });
});

app.MapPost("/holds", async (HoldRequest request, HoldService holds, CancellationToken cancellationToken) =>
{
    var outcome = await holds.HoldAsync(request.PersonId, cancellationToken);
    return ToResult(outcome, created: true);
});

app.MapPost("/holds/{holdId:guid}/confirm", async (Guid holdId, ConfirmRequest request, HoldService holds, CancellationToken cancellationToken) =>
{
    var outcome = await holds.ConfirmAsync(holdId, request.PersonId, cancellationToken);
    return ToResult(outcome, created: false);
});

app.MapGet("/events/current", async (HoldService holds, CancellationToken cancellationToken) =>
    Results.Ok(await holds.GetSummaryAsync(cancellationToken)));

app.Run();

static IResult ToResult(HoldOutcome outcome, bool created)
{
    if (outcome.IsSuccess)
    {
        var ticket = outcome.Ticket!;
        var body = new HoldResponse(ticket.HoldId, ticket.SeatNumber, ticket.PersonId, ticket.ExpiresAt, ticket.Confirmed);
        return created ? Results.Created($"/holds/{ticket.HoldId}", body) : Results.Ok(body);
    }

    return outcome.Error switch
    {
        HoldError.InvalidPerson => Problem(StatusCodes.Status400BadRequest, "invalid_person", "Person id is required and must be 64 characters or fewer."),
        HoldError.AlreadySeated => Problem(StatusCodes.Status409Conflict, "already_seated", "This person already holds or owns a seat."),
        HoldError.SoldOut => Problem(StatusCodes.Status409Conflict, "sold_out", "No seats are free."),
        HoldError.NotFound => Problem(StatusCodes.Status404NotFound, "not_found", "That hold does not exist."),
        HoldError.NotOwner => Problem(StatusCodes.Status409Conflict, "not_owner", "This hold belongs to someone else."),
        HoldError.Expired => Problem(StatusCodes.Status409Conflict, "expired", "This hold has expired."),
        _ => Problem(StatusCodes.Status500InternalServerError, "unexpected", "The hold could not be completed.")
    };
}

static IResult Problem(int status, string code, string title) =>
    Results.Problem(
        title: title,
        statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });

public sealed record HoldRequest(string? PersonId);

public sealed record ConfirmRequest(string? PersonId);

public sealed record HoldResponse(Guid HoldId, int SeatNumber, string PersonId, DateTimeOffset ExpiresAt, bool Confirmed);

public partial class Program;
