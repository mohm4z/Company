using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Authorization.Client.Enforcement;
using Web.Bff.Errors;
using Yarp.ReverseProxy;

namespace Web.Bff.Jobs;

/// <summary>
/// <c>GET /api/jobs/overview</c> (docs/plans/BACKGROUND-JOBS-PLAN.md §9, D15): one call for the Jobs landing page. For every
/// worker of <c>Jobs:Workers</c> that the user may read (this gateway's permission copy), the worker's
/// <c>GET /jobs/{service}/summary</c>, all at once, each with the user's own access token and its own timeout. A worker
/// that is down, slow or broken is <c>unavailable</c> in the list, never a 5xx for the whole page. The frontend also
/// learns from it which services have jobs.
/// </summary>
public static class JobsOverviewEndpoints
{
    public const string Path = "/api/jobs/overview";
    public const string HttpClientName = "jobs-overview";

    public static IServiceCollection AddJobsOverview(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(JobsOverviewOptions.SectionName);
        (section.Get<JobsOverviewOptions>() ?? new JobsOverviewOptions()).Validate(configuration);
        services.Configure<JobsOverviewOptions>(section);

        // The timeout is per worker call (a linked token), not on the client.
        services.AddHttpClient(HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
            });
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<JobsOverviewService>();
        return services;
    }

    public static IEndpointRouteBuilder MapJobsOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path, GetOverview)
            .RequireAuthorization()
            .WithName("GetJobsOverview")
            .WithTags("Jobs");
        return app;
    }

    private static async Task<Results<Ok<IReadOnlyList<JobsOverviewItem>>, ProblemHttpResult>> GetOverview(
        HttpContext http, JobsOverviewService overview, IPermissionChecker permissions, CancellationToken cancellationToken)
    {
        // Without the permission copy the gateway cannot tell which services to show (the same answer as /bff/auth/me).
        if (!permissions.IsReady)
        {
            return BffProblems.Of(BffErrorCodes.Permissions.Loading);
        }

        var items = await overview.GetAsync(http.User, http.Request.Headers.Authorization.ToString(), cancellationToken);
        http.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(items);
    }
}

/// <summary>Queries the workers for <see cref="JobsOverviewEndpoints"/>.</summary>
internal sealed partial class JobsOverviewService(
    IHttpClientFactory clients,
    IProxyStateLookup proxy,
    IPermissionChecker permissions,
    IOptionsMonitor<JobsOverviewOptions> options,
    TimeProvider time,
    ILogger<JobsOverviewService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<JobsOverviewItem>> GetAsync(
        ClaimsPrincipal user, string authorization, CancellationToken cancellationToken)
    {
        var settings = options.CurrentValue;
        var visible = settings.Workers.Where(worker => permissions.HasAny(user, worker.ReadPermissions)).ToList();
        if (visible.Count == 0)
        {
            return [];
        }

        // Only a bearer token is passed on (the same header the proxy copies to the worker on /api/jobs/<service>/...).
        var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization : null;
        var client = clients.CreateClient(JobsOverviewEndpoints.HttpClientName);
        return await Task.WhenAll(visible.Select(worker => QueryAsync(client, worker, token, settings.OverviewTimeout, cancellationToken)));
    }

    private async Task<JobsOverviewItem> QueryAsync(
        HttpClient client, JobsWorkerOptions worker, string? token, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var destination = Destination(worker.Cluster);
        if (destination is null)
        {
            NoDestination(logger, worker.Service, worker.Cluster);
            return Item(worker, JobsOverviewStatus.Unavailable);
        }

        // The worker's own deadline runs on the injected clock (tests move it by hand), linked to the browser's request.
        var started = time.GetTimestamp();
        using var timer = new CancellationTokenSource(timeout, time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(destination, $"jobs/{Uri.EscapeDataString(worker.Service)}/summary"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (token is not null)
            {
                request.Headers.TryAddWithoutValidation("Authorization", token);
            }

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                WorkerRefused(logger, worker.Service, status);
                return Item(worker, JobsOverviewStatus.Forbidden);
            }

            if (!response.IsSuccessStatusCode)
            {
                WorkerFailed(logger, null, worker.Service, worker.Cluster, destination.ToString(), $"HTTP {status}", Elapsed(started));
                return Item(worker, JobsOverviewStatus.Unavailable);
            }

            var summary = await response.Content.ReadFromJsonAsync<JobsSummary>(Json, deadline.Token);
            if (summary is null)
            {
                WorkerFailed(logger, null, worker.Service, worker.Cluster, destination.ToString(), "empty summary", Elapsed(started));
                return Item(worker, JobsOverviewStatus.Unavailable);
            }

            var elapsed = Elapsed(started);
            if (elapsed > timeout.TotalMilliseconds / 2)
            {
                WorkerSlow(logger, worker.Service, worker.Cluster, elapsed, (long)timeout.TotalMilliseconds);
            }

            return new JobsOverviewItem(worker.Service, worker.Name, worker.NameAr, JobsOverviewStatus.Ok, summary);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser went away: nothing to report.
            throw;
        }
        catch (OperationCanceledException)
        {
            WorkerTimedOut(logger, worker.Service, worker.Cluster, destination.ToString(), (long)timeout.TotalMilliseconds);
            return Item(worker, JobsOverviewStatus.Unavailable);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException)
        {
            WorkerFailed(logger, ex, worker.Service, worker.Cluster, destination.ToString(), ex.GetType().Name, Elapsed(started));
            return Item(worker, JobsOverviewStatus.Unavailable);
        }
    }

    /// <summary>A live destination of the worker's YARP cluster: the same addresses (and health) the proxy routes use.</summary>
    private Uri? Destination(string clusterId)
    {
        if (!proxy.TryGetCluster(clusterId, out var cluster))
        {
            return null;
        }

        var available = cluster.DestinationsState?.AvailableDestinations;
        if (available is not { Count: > 0 })
        {
            return null;
        }

        var address = available[available.Count == 1 ? 0 : Random.Shared.Next(available.Count)].Model.Config.Address;
        return Uri.TryCreate(address.EndsWith('/') ? address : address + "/", UriKind.Absolute, out var uri) ? uri : null;
    }

    private static JobsOverviewItem Item(JobsWorkerOptions worker, string status) =>
        new(worker.Service, worker.Name, worker.NameAr, status, null);

    private long Elapsed(long started) => (long)time.GetElapsedTime(started).TotalMilliseconds;

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning,
        Message = "Jobs overview: worker {JobsService} did not answer within {TimeoutMs} ms (cluster {Cluster}, destination {Destination})")]
    private static partial void WorkerTimedOut(ILogger logger, string jobsService, string cluster, string destination, long timeoutMs);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "Jobs overview: worker {JobsService} failed ({Reason}) after {ElapsedMs} ms (cluster {Cluster}, destination {Destination})")]
    private static partial void WorkerFailed(
        ILogger logger, Exception? exception, string jobsService, string cluster, string destination, string reason, long elapsedMs);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning,
        Message = "Jobs overview: worker {JobsService} answered slowly, {ElapsedMs} ms of {TimeoutMs} ms (cluster {Cluster})")]
    private static partial void WorkerSlow(ILogger logger, string jobsService, string cluster, long elapsedMs, long timeoutMs);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning,
        Message = "Jobs overview: worker {JobsService} has no available destination in cluster {Cluster}")]
    private static partial void NoDestination(ILogger logger, string jobsService, string cluster);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information,
        Message = "Jobs overview: worker {JobsService} refused the user's token with {StatusCode}")]
    private static partial void WorkerRefused(ILogger logger, string jobsService, int statusCode);
}
