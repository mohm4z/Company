using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;
using Web.Bff.Jobs;
using Web.Bff.Tests.Support;

namespace Web.Bff.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md §9 (phase J6): <c>GET /api/jobs/overview</c> lists the workers the user may read, each
/// with its own summary or <c>unavailable</c> / <c>forbidden</c>; one slow or broken worker never breaks the others or
/// the page. Workers are <see cref="FakeWorker"/> services (one Kestrel app, one cluster per service) or a closed port.
/// The gateway's clock is a <see cref="ManualClock"/>: a worker's timeout falls only when a test moves the clock, never
/// because the machine is busy, and a worker that hangs waits for its cancellation, not for a delay near the timeout.
/// </summary>
public sealed class JobsOverviewTests : IAsyncLifetime
{
    private const string Token = "Bearer user-token";
    private const string AllView = "Sales.Jobs.View,Inventory.Jobs.View,Payments.Jobs.View,Hr.Jobs.View";

    private readonly CapturingSink _sink = new();
    private readonly ManualClock _clock = new();
    private FakeWorker _worker = null!;

    public async Task InitializeAsync() => _worker = await FakeWorker.StartAsync();

    public async Task DisposeAsync() => await _worker.DisposeAsync();

    private IReadOnlyList<LogEvent> WorkerWarnings =>
        _sink.Events.Where(e => e.Level == LogEventLevel.Warning && CapturingSink.Scalar(e, "JobsService") is not null).ToList();

    [Fact]
    public async Task One_worker_down_and_one_too_slow_still_return_the_others_in_configuration_order()
    {
        _worker.Summaries["inventory"] = async context =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            return Results.Ok();
        };
        await using var gateway = await StartAsync(
            TimeSpan.FromSeconds(3),
            ("sales", _worker.Address), ("inventory", _worker.Address), ("payments", FakeWorker.ClosedAddress()), ("hr", _worker.Address));

        var overview = GetOverview(gateway, AllView);
        // Sales and hr have answered and payments' connection was refused: only inventory still waits for its deadline.
        await WaitUntilAsync(
            () => _clock.TimersCreated == 4 && _clock.PendingTimers == 1 && _worker.Seen.Any(seen => seen.Path == "/jobs/inventory/summary"),
            "only inventory is still waiting");
        _clock.Advance(TimeSpan.FromSeconds(3));
        var (status, items) = await overview.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(new[] { "sales", "inventory", "payments", "hr" }, items.Select(i => i.GetProperty("service").GetString()));
        Assert.Equal(new[] { "ok", "unavailable", "unavailable", "ok" }, items.Select(i => i.GetProperty("status").GetString()));

        var sales = items[0];
        Assert.Equal("Sales", sales.GetProperty("name").GetString());
        Assert.Equal("Sales (ar)", sales.GetProperty("nameAr").GetString());
        var summary = sales.GetProperty("summary");
        Assert.Equal("sales", summary.GetProperty("service").GetString());
        Assert.Equal(1, summary.GetProperty("running").GetInt32());
        Assert.Equal(2, summary.GetProperty("queued").GetInt32());
        Assert.Equal(3, summary.GetProperty("scheduled").GetInt32());
        Assert.Equal(4, summary.GetProperty("failed").GetInt32());
        Assert.Equal(50, summary.GetProperty("succeededLast24Hours").GetInt32());
        Assert.Equal(6, summary.GetProperty("failedLast24Hours").GetInt32());
        Assert.Equal(2, summary.GetProperty("servers").GetInt32());
        Assert.Equal("2026-12-10T10:00:00Z", summary.GetProperty("observedAtUtc").GetString());
        Assert.Equal(JsonValueKind.Null, items[1].GetProperty("summary").ValueKind);
        Assert.Equal(JsonValueKind.Null, items[2].GetProperty("summary").ValueKind);

        // One Warning each for the slow and the stopped worker, never an Error, never a 5xx.
        Assert.Equal(new[] { "inventory", "payments" }, WorkerWarnings.Select(e => CapturingSink.Scalar(e, "JobsService")).Order());
        var timedOut = Assert.Single(WorkerWarnings, e => CapturingSink.Scalar(e, "JobsService") == "inventory");
        Assert.Equal("3000", CapturingSink.Scalar(timedOut, "TimeoutMs"));
        // The refused connection (on Windows after its retries), well before the deadline fell.
        var down = Assert.Single(WorkerWarnings, e => CapturingSink.Scalar(e, "JobsService") == "payments");
        Assert.IsType<HttpRequestException>(down.Exception);
        Assert.DoesNotContain(_sink.Events, e => e.Level >= LogEventLevel.Error);
    }

    [Fact]
    public async Task A_worker_that_answers_after_half_the_timeout_is_ok_with_a_slow_warning()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _worker.Summaries["sales"] = async context =>
        {
            await answer.Task.WaitAsync(context.RequestAborted);
            return Results.Ok(FakeWorker.Summary("sales"));
        };
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), ("sales", _worker.Address));

        var overview = GetOverview(gateway, AllView);
        await WaitUntilAsync(() => _worker.Seen.Count == 1, "sales has the request");
        _clock.Advance(TimeSpan.FromSeconds(2));
        answer.SetResult();
        var (_, items) = await overview.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal("ok", Assert.Single(items).GetProperty("status").GetString());
        var slow = Assert.Single(WorkerWarnings);
        Assert.Equal("sales", CapturingSink.Scalar(slow, "JobsService"));
        Assert.Equal("2000", CapturingSink.Scalar(slow, "ElapsedMs"));
        Assert.Equal("3000", CapturingSink.Scalar(slow, "TimeoutMs"));
    }

    [Fact]
    public async Task A_user_without_view_gets_an_empty_list_and_no_worker_is_called()
    {
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), ("sales", _worker.Address), ("inventory", _worker.Address));

        var (status, items) = await GetOverview(gateway, permissions: "Sales.Customers.View");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(items);
        Assert.Empty(_worker.Seen);
    }

    [Fact]
    public async Task Only_the_services_the_user_may_read_are_listed_and_manage_alone_is_enough()
    {
        await using var gateway = await StartAsync(
            TimeSpan.FromSeconds(3), ("sales", _worker.Address), ("inventory", _worker.Address), ("payments", _worker.Address));

        var (_, items) = await GetOverview(gateway, permissions: "Sales.Jobs.View,Payments.Jobs.Manage");

        Assert.Equal(new[] { "sales", "payments" }, items.Select(i => i.GetProperty("service").GetString()));
        Assert.Equal(new[] { "/jobs/payments/summary", "/jobs/sales/summary" }, _worker.Seen.Select(s => s.Path).Order());
        // Each call carries the user's own token.
        Assert.All(_worker.Seen, seen => Assert.Equal(Token, seen.Authorization));
    }

    [Fact]
    public async Task A_worker_that_answers_401_or_403_is_forbidden_without_a_warning()
    {
        _worker.Summaries["sales"] = _ => Task.FromResult(Results.Unauthorized());
        _worker.Summaries["inventory"] = _ => Task.FromResult(Results.StatusCode(StatusCodes.Status403Forbidden));
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), ("sales", _worker.Address), ("inventory", _worker.Address));

        var (status, items) = await GetOverview(gateway, AllView);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.All(items, item =>
        {
            Assert.Equal("forbidden", item.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, item.GetProperty("summary").ValueKind);
        });
        Assert.Empty(WorkerWarnings);
    }

    [Fact]
    public async Task A_worker_error_or_a_broken_answer_is_unavailable_with_a_warning()
    {
        _worker.Summaries["sales"] = _ => Task.FromResult(Results.Problem(statusCode: 500));
        _worker.Summaries["inventory"] = _ => Task.FromResult(Results.Text("<html>not json</html>", "application/json"));
        _worker.Summaries["payments"] = _ => Task.FromResult(Results.NotFound());
        await using var gateway = await StartAsync(
            TimeSpan.FromSeconds(3), ("sales", _worker.Address), ("inventory", _worker.Address), ("payments", _worker.Address));

        var (status, items) = await GetOverview(gateway, AllView);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.All(items, item => Assert.Equal("unavailable", item.GetProperty("status").GetString()));
        Assert.Equal(3, WorkerWarnings.Count);
        Assert.Contains(WorkerWarnings, e => CapturingSink.Scalar(e, "Reason") == "HTTP 500");
        Assert.Contains(WorkerWarnings, e => CapturingSink.Scalar(e, "Reason") == "HTTP 404");
        Assert.Contains(WorkerWarnings, e => e.Exception is JsonException);
    }

    [Fact]
    public async Task Workers_are_called_concurrently()
    {
        var arrived = 0;
        var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var service in new[] { "sales", "inventory", "payments", "hr" })
        {
            _worker.Summaries[service] = async context =>
            {
                if (Interlocked.Increment(ref arrived) == 4) allArrived.TrySetResult();
                await allArrived.Task.WaitAsync(context.RequestAborted);
                return Results.Ok(FakeWorker.Summary(service));
            };
        }

        await using var gateway = await StartAsync(
            TimeSpan.FromSeconds(10),
            ("sales", _worker.Address), ("inventory", _worker.Address), ("payments", _worker.Address), ("hr", _worker.Address));
        var (_, items) = await GetOverview(gateway, AllView).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.All(items, item => Assert.Equal("ok", item.GetProperty("status").GetString()));
        Assert.Equal(4, arrived);
    }

    [Fact]
    public async Task Every_hanging_worker_is_cut_at_the_timeout_together()
    {
        var aborted = 0;
        foreach (var service in new[] { "sales", "inventory", "payments" })
        {
            _worker.Summaries[service] = async context =>
            {
                using var registration = context.RequestAborted.Register(() => Interlocked.Increment(ref aborted));
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
                return Results.Ok();
            };
        }

        await using var gateway = await StartAsync(
            TimeSpan.FromSeconds(3), ("sales", _worker.Address), ("inventory", _worker.Address), ("payments", _worker.Address));

        var overview = GetOverview(gateway, AllView);
        await WaitUntilAsync(() => _worker.Seen.Count == 3 && _clock.PendingTimers == 3, "every worker has its request");
        // A millisecond before the timeout no call is cut; the one step to the timeout cuts all three: each call has its
        // own deadline, all started together, not one after another.
        _clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromMilliseconds(1));
        Assert.Equal(3, _clock.PendingTimers);
        Assert.False(overview.IsCompleted);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0, _clock.PendingTimers);
        var (status, items) = await overview.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.All(items, item => Assert.Equal("unavailable", item.GetProperty("status").GetString()));
        // The workers see their calls end: the gateway gave up on them, it did not just stop waiting.
        await WaitUntilAsync(() => Volatile.Read(ref aborted) == 3, "every worker saw its call cut");
        Assert.All(WorkerWarnings, e => Assert.Equal("3000", CapturingSink.Scalar(e, "TimeoutMs")));
        Assert.Equal(3, WorkerWarnings.Count);
    }

    [Fact]
    public async Task Without_a_token_the_overview_is_401()
    {
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), ("sales", _worker.Address));

        using var response = await gateway.GetTestClient().GetAsync(JobsOverviewEndpoints.Path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_worker.Seen);
    }

    [Fact]
    public async Task Until_the_permission_copy_is_read_the_overview_is_503()
    {
        var permissions = new HeaderPermissions { IsReady = false };
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), [("sales", _worker.Address)], permissions);

        var (status, _) = await GetOverview(gateway, AllView, expectList: false);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Empty(_worker.Seen);
    }

    [Fact]
    public async Task The_answer_is_not_cached()
    {
        await using var gateway = await StartAsync(TimeSpan.FromSeconds(3), ("sales", _worker.Address));
        using var request = Request(AllView);

        using var response = await gateway.GetTestClient().SendAsync(request);

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("Jobs:Workers:0:Cluster", "missing-cluster", "must name a cluster")]
    [InlineData("Jobs:Workers:0:Service", "Sales", "lowercase service name")]
    [InlineData("Jobs:Workers:1:Service", "sales", "listed twice")]
    [InlineData("Jobs:Workers:0:NameAr", "", "NameAr are required")]
    [InlineData("Jobs:OverviewTimeout", "00:00:00", "OverviewTimeout")]
    public void A_broken_workers_section_stops_the_start(string key, string value, string message)
    {
        var settings = Settings(TimeSpan.FromSeconds(3), [("sales", _worker.Address), ("inventory", _worker.Address)]);
        settings[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var error = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddJobsOverview(configuration));

        Assert.Contains(message, error.Message);
    }

    private Task<WebApplication> StartAsync(TimeSpan timeout, params (string Service, string Address)[] workers) =>
        StartAsync(timeout, workers, permissions: null);

    private Task<WebApplication> StartAsync(TimeSpan timeout, (string Service, string Address)[] workers, HeaderPermissions? permissions) =>
        JobsGateway.StartAsync(_sink, Settings(timeout, workers), useBffSettings: false, permissions, _clock);

    /// <summary>Waits for something the gateway or the worker does on its own; the wall-clock limit only stops a hang.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, $"Timed out waiting until {what}.");
            await Task.Delay(10);
        }
    }

    /// <summary>One cluster <c>&lt;service&gt;-worker</c> and one <c>Jobs:Workers</c> entry per service.</summary>
    private static Dictionary<string, string?> Settings(TimeSpan timeout, (string Service, string Address)[] workers)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Jobs:OverviewTimeout"] = timeout.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
        };
        for (var i = 0; i < workers.Length; i++)
        {
            var (service, address) = workers[i];
            var pascal = char.ToUpperInvariant(service[0]) + service[1..];
            settings[$"ReverseProxy:Clusters:{service}-worker:Destinations:primary:Address"] = address;
            settings[$"Jobs:Workers:{i}:Service"] = service;
            settings[$"Jobs:Workers:{i}:Cluster"] = $"{service}-worker";
            settings[$"Jobs:Workers:{i}:ViewPermission"] = $"{pascal}.Jobs.View";
            settings[$"Jobs:Workers:{i}:ManagePermission"] = $"{pascal}.Jobs.Manage";
            settings[$"Jobs:Workers:{i}:Name"] = pascal;
            settings[$"Jobs:Workers:{i}:NameAr"] = $"{pascal} (ar)";
        }

        return settings;
    }

    private static HttpRequestMessage Request(string permissions)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, JobsOverviewEndpoints.Path);
        request.Headers.Add("Authorization", Token);
        request.Headers.Add(TestUser.PermissionsHeader, permissions);
        return request;
    }

    private static async Task<(HttpStatusCode Status, IReadOnlyList<JsonElement> Items)> GetOverview(
        WebApplication gateway, string permissions, bool expectList = true)
    {
        using var request = Request(permissions);
        using var response = await gateway.GetTestClient().SendAsync(request);
        if (!expectList)
        {
            return (response.StatusCode, []);
        }

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (response.StatusCode, [.. body.EnumerateArray()]);
    }
}
