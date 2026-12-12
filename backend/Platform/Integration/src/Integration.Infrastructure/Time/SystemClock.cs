using Integration.Application.Abstractions;

namespace Integration.Infrastructure.Time;

internal sealed class SystemClock(TimeProvider time) : IClock
{
    public DateTime UtcNow => time.GetUtcNow().UtcDateTime;
}
