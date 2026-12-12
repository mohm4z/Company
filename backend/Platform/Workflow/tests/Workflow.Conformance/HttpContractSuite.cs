using System.Net;
using System.Text.Json;

namespace Workflow.Conformance;

public sealed class HttpContractSuite
{
    [ConformanceFact]
    public async Task The_service_advertises_the_work_and_operations_contract()
    {
        using var client = ConformanceTarget.FromEnvironment()!.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        using var response = await client.GetAsync("openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = body.RootElement.GetProperty("paths");
        foreach (var path in new[] { "/v1/cases/page", "/v1/tasks/page", "/v1/queues/page", "/v1/operations/status" })
            Assert.True(paths.GetProperty(path).TryGetProperty("get", out _), path);
    }

    [ConformanceFact]
    public async Task Work_and_operations_require_a_caller()
    {
        using var client = ConformanceTarget.FromEnvironment()!.CreateClient();
        client.DefaultRequestHeaders.Authorization = null;
        foreach (var path in new[] { "v1/cases/page", "v1/tasks/page", "v1/queues/page", "v1/operations/status" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }
}
