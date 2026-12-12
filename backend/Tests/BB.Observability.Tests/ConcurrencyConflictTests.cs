using System.Net;
using System.Text.Json;
using BB.Domain.Errors;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.TestHost;
using Serilog.Events;

namespace BB.Observability.Tests;

/// <summary>
/// Round-2 B-01: a save that lost a race (EF's concurrency token) or hit a unique index another request filled first is a
/// 409 with the same body as the use cases' own conflicts (SYS-PLT-0002, SYS-PLT-0008), not a 500 with an error id.
/// </summary>
public sealed class ConcurrencyConflictTests
{
    [Fact]
    public async Task A_lost_concurrent_save_answers_409_with_the_concurrency_code()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().PutAsync("/lost-race", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("Conflict", problem.GetProperty("title").GetString());
        Assert.Equal(PlatformErrorCodes.Concurrency.Conflict.Code, problem.GetProperty("codes")[0].GetString());
        Assert.StartsWith("Someone else changed this record", problem.GetProperty("errors").GetProperty("")[0].GetString(), StringComparison.Ordinal);
        Assert.False(problem.TryGetProperty("errorId", out _));
        Assert.DoesNotContain(sink.Events, e => e.Level >= LogEventLevel.Error);
    }

    [Fact]
    public async Task A_unique_violation_answers_409_without_the_database_message()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink);

        var response = await app.GetTestClient().PostAsync("/duplicate", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(PlatformErrorCodes.Record.Duplicate.Code, JsonDocument.Parse(body).RootElement.GetProperty("codes")[0].GetString());
        Assert.DoesNotContain("ORA-00001", body, StringComparison.Ordinal);
        Assert.DoesNotContain(sink.Events, e => e.Level >= LogEventLevel.Error);
    }
}
