using Hangfire.Storage;

namespace Hangfire.Oracle.Core.Exceptions;

/// <summary>
/// Thrown when a distributed lock could not be acquired within the timeout.
/// </summary>
/// <remarks>
/// Fork change (see README.md): derives from Hangfire's <see cref="DistributedLockTimeoutException"/>. Hangfire's
/// delayed and recurring schedulers and its expiration logic catch that type to skip a cycle quietly while another
/// server holds the lock; upstream's plain <see cref="Exception"/> made them fail and back off instead.
/// </remarks>
public sealed class DistributedLockAcquisitionException : DistributedLockTimeoutException
{
    /// <summary>Gets the resource that could not be locked.</summary>
    public string ResourceName { get; }

    /// <summary>Gets how long the caller waited.</summary>
    public TimeSpan Timeout { get; }

    /// <summary>Creates the exception for a resource and the time waited.</summary>
    public DistributedLockAcquisitionException(string resourceName, TimeSpan timeout)
        : base(resourceName)
    {
        ResourceName = resourceName;
        Timeout = timeout;
    }
}
