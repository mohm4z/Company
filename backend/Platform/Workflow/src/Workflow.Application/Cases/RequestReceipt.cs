namespace Workflow.Application.Cases;

/// <summary>
/// The receipt of the HTTP request being served, when the caller sent an <c>Idempotency-Key</c>. It is written in the
/// save that applies the request, so a repeat of the request finds it whatever became of the first answer: the repeat
/// changes nothing and is answered with the case as it stands (docs/WORKFLOW-PLAN.md §6.1). The response the platform
/// keeps for a key is a shortcut in front of this, and may be missing.
/// </summary>
public sealed class RequestReceipt
{
    /// <summary>The key of the receipt: the caller, the method, the path and the caller's key, hashed. Null: no receipt.</summary>
    public string? Key { get; private set; }

    /// <summary>True once the store was asked whether the request was applied before; asked once for a request.</summary>
    internal bool Asked { get; set; }

    /// <summary>True when an earlier delivery of this request was applied: none of its commands runs again.</summary>
    internal bool Repeat { get; set; }

    /// <summary>The case the earlier delivery was applied to.</summary>
    internal Guid? RepeatCase { get; set; }

    /// <summary>True once the receipt is saved: a request that saves more than once writes it with the first save.</summary>
    internal bool Saved { get; set; }

    /// <summary>Names the receipt of the request; the first name stays.</summary>
    public void Use(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key ??= key;
    }
}
