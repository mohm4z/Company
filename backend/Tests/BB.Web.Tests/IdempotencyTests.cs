using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using BB.Application.Idempotency;
using BB.Domain.Errors;
using BB.Infrastructure.Idempotency;
using BB.Web.Idempotency;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BB.Web.Tests;

public sealed class IdempotencyDbContext(DbContextOptions<IdempotencyDbContext> options) : DbContext(options)
{
    public DbSet<Thing> Entries => Set<Thing>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new IdempotencyRecordConfiguration());
        modelBuilder.Entity<Thing>().HasKey(entry => entry.Id);
    }
}

public sealed record ThingRequest(string Name);

public sealed record Thing(int Id, string Name);

/// <summary>Counts what the endpoints really did, so a replay can be told from a second create.</summary>
public sealed class Things
{
    private int _created;

    public int Created => _created;

    public int Next() => Interlocked.Increment(ref _created);

    /// <summary>When set, /slow waits for it: a request that is "still running".</summary>
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Round-3 B-03: <c>Idempotency-Key</c> through the real endpoint filter and the EF store (SQLite).</summary>
public sealed class IdempotencyTests : IAsyncLifetime
{
    // One in-memory database per test, kept alive by _connection; every DbContext opens its own connection to it, as
    // on Oracle, so concurrent requests (and the store's occasional cleanup) never share one connection.
    private readonly string _database = $"Data Source=file:idempotency-{Guid.NewGuid():N}?mode=memory&cache=shared";
    private readonly SqliteConnection _connection;

    public IdempotencyTests() => _connection = new SqliteConnection(_database);
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 10, 8, 0, 0, TimeSpan.Zero));
    private WebApplication? _app;
    private HttpClient? _client;

    private HttpClient Client => _client!;

    private Things Things => _app!.Services.GetRequiredService<Things>();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<IdempotencyDbContext>(o => o.UseSqlite(_database));
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddIdempotencyStore<IdempotencyDbContext>(builder.Configuration);
        builder.Services.AddSingleton<Things>();
        builder.Services.AddProblemDetails();

        _app = builder.Build();
        // The signed-in user, from a test header (the key is scoped to the user).
        _app.Use((context, next) =>
        {
            var user = context.Request.Headers["X-Test-User"].ToString();
            context.User = new ClaimsPrincipal(new ClaimsIdentity(user.Length > 0 ? [new Claim("sub", user)] : [], "test"));
            return next(context);
        });
        _app.MapPost("/things", (ThingRequest request, Things things) =>
        {
            var id = things.Next();
            return TypedResults.Created($"/things/{id}", new Thing(id, request.Name));
        }).WithIdempotency();
        _app.MapPost("/atomic", async Task<IResult> (ThingRequest request, IdempotencyDbContext db, Things calls) =>
        {
            db.Entries.Add(new Thing(calls.Next(), request.Name));
            await db.SaveChangesAsync();
            if (request.Name == "interrupt" && calls.Created == 1)
            {
                throw new InvalidOperationException("Interrupted after the business save.");
            }

            return TypedResults.Text(new string('z', 70000));
        }).WithIdempotency(required: false, atomic: true);
        _app.MapPost("/required", (ThingRequest request, Things things) =>
        {
            var id = things.Next();
            return TypedResults.Created($"/things/{id}", new Thing(id, request.Name));
        }).WithIdempotency(required: true);
        _app.MapPost("/things/{group:int}", (int group, ThingRequest request, Things things) =>
            TypedResults.Ok(new Thing(things.Next(), $"{group}:{request.Name}"))).WithIdempotency();
        _app.MapPost("/invalid", (ThingRequest request, Things things) =>
        {
            things.Next();
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Too short."] });
        }).WithIdempotency();
        _app.MapPost("/broken", IResult (ThingRequest request, Things things) =>
        {
            things.Next();
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }).WithIdempotency();
        _app.MapPost("/throws", Thing (ThingRequest request, Things things) =>
        {
            things.Next();
            throw new InvalidOperationException("boom");
        }).WithIdempotency();
        _app.MapPost("/slow", async (ThingRequest request, Things things) =>
        {
            await things.Gate.Task;
            return TypedResults.Ok(new Thing(things.Next(), request.Name));
        }).WithIdempotency();

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IdempotencyDbContext>().Database.EnsureCreatedAsync();
        }

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Atomic_replay_survives_a_failed_save_boundary_and_keeps_a_large_body()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Post("/atomic", "interrupt", key: "retry"));
        var response = await Post("/atomic", "interrupt", key: "retry");
        var replay = await Post("/atomic", "interrupt", key: "retry");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(70000, (await response.Content.ReadAsStringAsync()).Length);
        Assert.Equal(await response.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.True(replay.Headers.Contains(IdempotencyEndpointExtensions.ReplayedHeaderName));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post("/atomic", "different", key: "retry")).StatusCode);
        await using var scope = _app!.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<IdempotencyDbContext>().Entries.CountAsync());
    }

    [Fact]
    public async Task The_same_key_twice_creates_once_and_answers_the_same()
    {
        var first = await Post("/things", "Pump", key: "k-1");
        var second = await Post("/things", "Pump", key: "k-1");

        Assert.Equal(1, Things.Created);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(first.Content.Headers.ContentType, second.Content.Headers.ContentType);
        Assert.False(first.Headers.Contains(IdempotencyEndpointExtensions.ReplayedHeaderName));
        Assert.Equal("true", second.Headers.GetValues(IdempotencyEndpointExtensions.ReplayedHeaderName).Single());
    }

    [Fact]
    public async Task Without_a_key_every_request_runs()
    {
        await Post("/things", "Pump");
        await Post("/things", "Pump");

        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task A_required_key_refuses_requests_without_one()
    {
        var without = await Post("/required", "Pump");
        Assert.Equal(HttpStatusCode.BadRequest, without.StatusCode);
        Assert.Equal([PlatformErrorCodes.Idempotency.KeyRequired.Code], await CodesAsync(without));
        Assert.Equal(0, Things.Created);

        var first = await Post("/required", "Pump", key: "k-req");
        var second = await Post("/required", "Pump", key: "k-req");
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal("true", second.Headers.GetValues(IdempotencyEndpointExtensions.ReplayedHeaderName).Single());
        Assert.Equal(1, Things.Created);
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_refused()
    {
        await Post("/things", "Pump", key: "k-2");
        var other = await Post("/things", "Valve", key: "k-2");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, other.StatusCode);
        Assert.Equal([PlatformErrorCodes.Idempotency.KeyReused.Code], await CodesAsync(other));
        Assert.Equal(1, Things.Created);
    }

    [Fact]
    public async Task The_same_key_on_another_route_value_is_refused()
    {
        await Post("/things/1", "Pump", key: "k-3");
        var other = await Post("/things/2", "Pump", key: "k-3");

        // Another path is another scope: it runs (the path is part of the key).
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task Two_users_never_share_a_key()
    {
        await Post("/things", "Pump", key: "k-4", user: "alice");
        var bob = await Post("/things", "Pump", key: "k-4", user: "bob");

        Assert.Equal(HttpStatusCode.Created, bob.StatusCode);
        Assert.False(bob.Headers.Contains(IdempotencyEndpointExtensions.ReplayedHeaderName));
        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task A_client_error_is_kept_and_answered_again()
    {
        var first = await Post("/invalid", "P", key: "k-5");
        var second = await Post("/invalid", "P", key: "k-5");

        Assert.Equal(HttpStatusCode.BadRequest, first.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Equal(1, Things.Created);
    }

    [Fact]
    public async Task A_server_error_is_not_kept_so_the_retry_runs()
    {
        await Post("/broken", "Pump", key: "k-6");
        var retry = await Post("/broken", "Pump", key: "k-6");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, retry.StatusCode);
        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task An_exception_releases_the_key()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Post("/throws", "Pump", key: "k-7"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Post("/throws", "Pump", key: "k-7"));

        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task A_key_whose_request_still_runs_gets_409()
    {
        var running = Post("/slow", "Pump", key: "k-8");
        await WaitForClaimAsync();

        var second = await Post("/slow", "Pump", key: "k-8");
        Things.Gate.SetResult();
        var first = await running;

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, Things.Created);

        // A stable code and a delay: a client keeps its key for this answer and sends the request again after it
        // (unlike an endpoint's own 409, which is final).
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
        Assert.Equal([PlatformErrorCodes.Idempotency.InProgress.Code], await CodesAsync(second));
        Assert.Equal(TimeSpan.FromSeconds(PlatformProblems.IdempotencyRetryAfterSeconds), second.Headers.RetryAfter?.Delta);

        // The same key after the first finished: its response, not a second run.
        var replay = await Post("/slow", "Pump", key: "k-8");
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", replay.Headers.GetValues(IdempotencyEndpointExtensions.ReplayedHeaderName).Single());
        Assert.Equal(1, Things.Created);
    }

    private static async Task<string[]> CodesAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. document.RootElement.GetProperty("codes").EnumerateArray().Select(c => c.GetString()!)];
    }

    [Fact]
    public async Task A_key_runs_again_after_it_expires()
    {
        await Post("/things", "Pump", key: "k-9");
        _time.Advance(TimeSpan.FromHours(24) + TimeSpan.FromSeconds(1));
        var later = await Post("/things", "Pump", key: "k-9");

        Assert.False(later.Headers.Contains(IdempotencyEndpointExtensions.ReplayedHeaderName));
        Assert.Equal(2, Things.Created);
    }

    [Fact]
    public async Task An_abandoned_claim_can_be_taken_again()
    {
        var store = _app!.Services.GetRequiredService<IIdempotencyStore>();
        Assert.Equal(IdempotencyClaimStatus.Claimed, (await store.ClaimAsync("hash", "fp", default)).Status);
        Assert.Equal(IdempotencyClaimStatus.InProgress, (await store.ClaimAsync("hash", "fp", default)).Status);

        _time.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(IdempotencyClaimStatus.Claimed, (await store.ClaimAsync("hash", "fp", default)).Status);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789")]
    [InlineData("ключ")]
    public async Task An_invalid_key_is_refused(string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/things") { Content = JsonContent.Create(new ThingRequest("Pump")) };
        request.Headers.TryAddWithoutValidation(IdempotencyEndpointExtensions.HeaderName, key);

        var response = await Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal([PlatformErrorCodes.Idempotency.KeyInvalid.Code], await CodesAsync(response));
        Assert.Equal(0, Things.Created);
    }

    private async Task<HttpResponseMessage> Post(string path, string name, string? key = null, string user = "alice")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(new ThingRequest(name)) };
        request.Headers.Add("X-Test-User", user);
        if (key is not null)
        {
            request.Headers.Add(IdempotencyEndpointExtensions.HeaderName, key);
        }

        return await Client.SendAsync(request);
    }

    private async Task WaitForClaimAsync()
    {
        for (var i = 0; i < 100; i++)
        {
            await using var scope = _app!.Services.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<IdempotencyDbContext>().Set<IdempotencyRecord>().AnyAsync())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("The first request never claimed its key.");
    }
}

/// <summary>A clock the test moves.</summary>
public sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
