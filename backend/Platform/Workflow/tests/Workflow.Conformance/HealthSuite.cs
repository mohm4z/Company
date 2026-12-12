using System.Net;
using System.Text.Json;

namespace Workflow.Conformance;

/// <summary>
/// The first suite of the kit: the deployment answers and is the Workflow service. The suites of the plan (contract
/// shape, definitions, idempotency, concurrency, rights, jobs, tasks, history) follow with the API they exercise.
/// </summary>
public class HealthSuite
{
    [ConformanceFact]
    public async Task Health_answers_ok_and_names_the_service()
    {
        using var client = ConformanceTarget.FromEnvironment()!.CreateClient();

        using var response = await client.GetAsync("health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("workflow", body.RootElement.GetProperty("service").GetString());
    }
}
