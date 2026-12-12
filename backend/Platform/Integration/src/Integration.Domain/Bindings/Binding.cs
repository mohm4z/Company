using BB.Domain;

namespace Integration.Domain.Bindings;

/// <summary>
/// Which connection serves a capability now (docs/plans/INTEGRATION-PLAN.md D4, §10 <c>INT_BINDINGS</c>). One per capability;
/// operators switch it to another connection whose connector implements the capability, or disable it.
/// </summary>
public sealed class Binding : AggregateRoot<string>, IVersioned
{
    private Binding(string capabilityId, string connectionId, bool enabled, DateTime nowUtc, string changedBy)
        : base(capabilityId)
    {
        ConnectionId = connectionId;
        Enabled = enabled;
        CreatedAtUtc = nowUtc;
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
    }

    public string CapabilityId => Id;

    public string ConnectionId { get; private set; }

    public bool Enabled { get; private set; }

    public long Version { get; private set; } = 1;

    public DateTime CreatedAtUtc { get; private init; }

    public DateTime ChangedAtUtc { get; private set; }

    public string ChangedBy { get; private set; }

    /// <summary>The caller checked that the capability exists and the connection's connector implements it.</summary>
    public static Binding Create(string capabilityId, string connectionId, bool enabled, DateTime nowUtc, string changedBy) =>
        new(capabilityId, connectionId, enabled, nowUtc, changedBy);

    /// <summary>Points the capability to <paramref name="connectionId"/>; false when nothing changes.</summary>
    public bool Change(string connectionId, bool enabled, DateTime nowUtc, string changedBy)
    {
        if (ConnectionId == connectionId && Enabled == enabled)
        {
            return false;
        }

        ConnectionId = connectionId;
        Enabled = enabled;
        ChangedAtUtc = nowUtc;
        ChangedBy = changedBy;
        Version++;
        return true;
    }

#pragma warning disable CS8618 // Used by EF Core only.
    private Binding()
        : base(default!)
    {
    }
#pragma warning restore CS8618
}
