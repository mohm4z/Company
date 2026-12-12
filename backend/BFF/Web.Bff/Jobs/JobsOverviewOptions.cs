using System.Text.RegularExpressions;

namespace Web.Bff.Jobs;

/// <summary>
/// The <c>Jobs</c> configuration section (docs/plans/BACKGROUND-JOBS-PLAN.md §9): the job workers behind the gateway, for
/// <c>GET /api/jobs/overview</c>. Each worker is also reachable through its own YARP routes
/// (<c>/api/jobs/&lt;service&gt;/...</c>); the overview calls the same cluster.
/// </summary>
public sealed partial class JobsOverviewOptions
{
    public const string SectionName = "Jobs";

    /// <summary>One entry per service with a <c>&lt;Service&gt;.Worker</c>, in the order the overview lists them.</summary>
    public List<JobsWorkerOptions> Workers { get; set; } = [];

    /// <summary>How long the overview waits for one worker's summary (default 3 s); a slower worker is <c>unavailable</c>.</summary>
    public TimeSpan OverviewTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Fails the start on a broken entry: every field set, the service name a lowercase slug (it is a URL segment) and
    /// unique, and the cluster one of the <c>ReverseProxy:Clusters</c>.
    /// </summary>
    internal void Validate(IConfiguration configuration)
    {
        if (OverviewTimeout <= TimeSpan.Zero || OverviewTimeout > TimeSpan.FromSeconds(30))
        {
            throw new InvalidOperationException($"{SectionName}:OverviewTimeout must be between 0 and 30 seconds.");
        }

        var services = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Workers.Count; i++)
        {
            var worker = Workers[i];
            var at = $"{SectionName}:Workers:{i}";
            if (string.IsNullOrWhiteSpace(worker.Service) || !ServiceName().IsMatch(worker.Service))
            {
                throw new InvalidOperationException($"{at}:Service must be a lowercase service name such as 'sales'.");
            }

            if (!services.Add(worker.Service))
            {
                throw new InvalidOperationException($"{at}:Service '{worker.Service}' is listed twice.");
            }

            if (string.IsNullOrWhiteSpace(worker.Cluster)
                || !configuration.GetSection($"ReverseProxy:Clusters:{worker.Cluster}").Exists())
            {
                throw new InvalidOperationException($"{at}:Cluster must name a cluster of the ReverseProxy:Clusters section.");
            }

            if (string.IsNullOrWhiteSpace(worker.ViewPermission)
                || string.IsNullOrWhiteSpace(worker.Name)
                || string.IsNullOrWhiteSpace(worker.NameAr))
            {
                throw new InvalidOperationException($"{at}: ViewPermission, Name and NameAr are required.");
            }
        }
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*$")]
    private static partial Regex ServiceName();
}

public sealed class JobsWorkerOptions
{
    /// <summary>The service name in the worker's routes (<c>/jobs/{service}/...</c>), e.g. <c>sales</c>.</summary>
    public string Service { get; set; } = string.Empty;

    /// <summary>The YARP cluster of the worker (<c>ReverseProxy:Clusters</c>), e.g. <c>sales-worker</c>.</summary>
    public string Cluster { get; set; } = string.Empty;

    /// <summary>The permission that lets a user read the service's jobs, e.g. <c>Sales.Jobs.View</c>.</summary>
    public string ViewPermission { get; set; } = string.Empty;

    /// <summary>
    /// Optional: the permission to manage them (<c>Sales.Jobs.Manage</c>). The worker answers its GETs for View
    /// <b>or</b> Manage, so a user with only Manage sees the service too.
    /// </summary>
    public string? ManagePermission { get; set; }

    /// <summary>Display name in English.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Display name in Arabic.</summary>
    public string NameAr { get; set; } = string.Empty;

    internal IEnumerable<string> ReadPermissions =>
        string.IsNullOrWhiteSpace(ManagePermission) ? [ViewPermission] : [ViewPermission, ManagePermission];
}
