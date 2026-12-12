namespace Workflow.TestSupport;

/// <summary>
/// The clock of a test: it shows the instant the test gave it and moves only when the test moves it, so "now" is the
/// same in every run. Timers are not part of it: something that waits on this clock waits in real time.
/// </summary>
public sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    // Read by the code under test while the test moves it, on any thread.
    private long _utcTicks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => new(Volatile.Read(ref _utcTicks), TimeSpan.Zero);

    /// <summary>Moves the clock forward. To go back, which a clock that is corrected may do, use <see cref="SetUtcNow"/>.</summary>
    public void Advance(TimeSpan by)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(by, TimeSpan.Zero);
        Interlocked.Add(ref _utcTicks, by.Ticks);
    }

    /// <summary>Puts the clock at an instant, earlier or later than the one it shows.</summary>
    public void SetUtcNow(DateTimeOffset instant) => Volatile.Write(ref _utcTicks, instant.UtcTicks);
}
