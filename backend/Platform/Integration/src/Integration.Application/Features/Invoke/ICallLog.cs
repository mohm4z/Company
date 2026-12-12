using Integration.Domain.Calls;

namespace Integration.Application.Features.Invoke;

/// <summary>Writes one calls-log row (<c>INT_CALLS</c>) in its own unit of work, outside any caller's transaction.</summary>
public interface ICallLog
{
    Task WriteAsync(Call call, CancellationToken cancellationToken);
}
