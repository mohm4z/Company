using Integration.Contracts;

namespace Integration.Application.Features.AsyncRequests;

/// <summary>
/// The async path (docs/plans/INTEGRATION-PLAN.md §8), section <c>Integration:Async</c>. The topics are settings so tests can
/// use their own; production keeps the defaults.
/// </summary>
public sealed class IntegrationAsyncOptions
{
    public const string SectionName = "Integration:Async";

    public string RequestsTopic { get; set; } = Topics.Requests;

    /// <summary>The results topic of a caller service: <c>{0}</c> = <see cref="Topics.ServiceOf"/> of the caller.</summary>
    public string ResultsTopicFormat { get; set; } = "integration.results.{0}.v1";

    /// <summary>How often the retry pump looks for due rows when nothing woke it.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Rows one pump pass leases at most.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Attempts run at the same time by one pod.</summary>
    public int Parallelism { get; set; } = 8;

    /// <summary>A pod owns a leased row this long beyond the attempt's timeout; a killed pod's row is retried after it (§15: 2 min).</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>How often a <c>Paused</c> request checks whether its connection and binding are on again.</summary>
    public TimeSpan PausedRecheck { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>± share of random jitter on every back-off delay.</summary>
    public double Jitter { get; set; } = 0.2;

    public string ResultsTopicFor(string caller) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, ResultsTopicFormat, Topics.ServiceOf(caller));
}
