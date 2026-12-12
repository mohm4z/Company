using System.Collections.Concurrent;

namespace MockPartner;

/// <summary>How the mock answers every call (<c>PUT /admin/mode</c>), for resilience tests.</summary>
internal enum PartnerMode
{
    /// <summary>Answers by the test numbers.</summary>
    Normal,

    /// <summary>Every vendor call answers 503.</summary>
    All503,

    /// <summary>
    /// Every registry call waits <see cref="MockPartnerOptions.SlowDelay"/> first; a CRM upsert waits after it was applied
    /// (a vendor that commits but answers late).
    /// </summary>
    Slow,

    /// <summary>Every CRM upsert answers 422 (a permanent refusal).</summary>
    Reject,
}

/// <summary>The mock's memory: its mode, request counters (<c>GET /admin/stats</c>) and the CRM records.</summary>
internal sealed class MockPartnerState
{
    private readonly ConcurrentDictionary<string, long> _counters = new(StringComparer.Ordinal);

    public PartnerMode Mode { get; set; } = PartnerMode.Normal;

    public ConcurrentDictionary<string, CrmRecord> Customers { get; } = new(StringComparer.Ordinal);

    /// <summary>The CRM id answered per Idempotency-Key (a repeated key gets it without a second effect).</summary>
    public ConcurrentDictionary<string, string> CrmReplies { get; } = new(StringComparer.Ordinal);

    /// <summary>How often each Idempotency-Key was applied (always 1: the proof of "one effect per request id").</summary>
    public ConcurrentDictionary<string, int> CrmKeys { get; } = new(StringComparer.Ordinal);

    public void Count(string name) => _counters.AddOrUpdate(name, 1, (_, value) => value + 1);

    public IReadOnlyDictionary<string, long> Counters => new SortedDictionary<string, long>(_counters, StringComparer.Ordinal);

    public void Reset()
    {
        Mode = PartnerMode.Normal;
        _counters.Clear();
        Customers.Clear();
        CrmReplies.Clear();
        CrmKeys.Clear();
    }
}

/// <param name="Names">The name of every applied upsert in order (to check ordering per customer).</param>
internal sealed record CrmRecord(string CrmCustomerId, string Name, string Email, string? TaxNumber, int Upserts, IReadOnlyList<string> Names);
