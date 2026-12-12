using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BB.Jobs.History;
using BB.Jobs.Management;
using Hangfire;
using Microsoft.Extensions.DependencyInjection;

namespace BB.Jobs.Tests.Support;

/// <summary>Calls of the management API and looks into Hangfire, for the Oracle tests of PR 9 review round 3.</summary>
internal static class JobsApiCalls
{
    public const string Base = "/jobs/test";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<HttpResponseMessage> SendAsync(JobsApiTestHost host, HttpMethod method, string url, Guid user, object? body = null)
    {
        using var request = JobsApiTestHost.Request(
            method, url, user, body is null ? null : JsonContent.Create(body, options: Json), method == HttpMethod.Post ? Guid.NewGuid().ToString() : null);
        return await host.Client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> PostAsync(JobsApiTestHost host, string url, Guid user) => SendAsync(host, HttpMethod.Post, url, user, new { });

    public static async Task<T> GetAsync<T>(JobsApiTestHost host, string url, Guid user)
    {
        var response = await SendAsync(host, HttpMethod.Get, url, user);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>(Json))!;
    }

    public static async Task<JobRunAcceptedDto> StartAsync(JobsApiTestHost host, string definitionId, Guid user, object input, DateTimeOffset? runAtUtc = null)
    {
        var response = await SendAsync(host, HttpMethod.Post, $"{Base}/definitions/{definitionId}/runs", user, new { input, runAtUtc });
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, $"Run {definitionId}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<JobRunAcceptedDto>(Json))!;
    }

    public static Task<JobsSummaryDto> SummaryAsync(JobsApiTestHost host, Guid user) => GetAsync<JobsSummaryDto>(host, $"{Base}/summary", user);

    public static Task<JobRunDetailsDto> RunDetailsAsync(JobsApiTestHost host, string runId, Guid user) => GetAsync<JobRunDetailsDto>(host, $"{Base}/runs/{runId}", user);

    /// <summary>Hangfire's committed state of a job (null: no such job).</summary>
    public static string? HangfireState(IServiceProvider services, string runId)
    {
        using var connection = services.GetRequiredService<JobStorage>().GetConnection();
        return connection.GetJobData(runId)?.State;
    }

    public static IReadOnlyCollection<string> RecurringIds(IServiceProvider services)
    {
        using var connection = services.GetRequiredService<JobStorage>().GetConnection();
        return connection.GetAllItemsFromSet("recurring-jobs");
    }

    public static IReadOnlyCollection<string> RepairSet(IServiceProvider services)
    {
        using var connection = services.GetRequiredService<JobStorage>().GetConnection();
        return connection.GetAllItemsFromSet(JobHistoryReconciler.RepairSet);
    }
}

/// <summary>The system clock moved by <see cref="Offset"/> (timers still run on real time); Hangfire keeps the real clock.</summary>
public sealed class ShiftedTimeProvider : TimeProvider
{
    public TimeSpan Offset { get; set; }

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
}
