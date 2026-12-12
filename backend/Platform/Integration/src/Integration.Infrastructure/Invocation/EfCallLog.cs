using Integration.Application.Features.Invoke;
using Integration.Domain.Calls;
using Integration.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.Infrastructure.Invocation;

/// <summary>Writes a calls-log row in its own scope and DbContext (never inside a request's unit of work).</summary>
internal sealed class EfCallLog(IServiceScopeFactory scopes) : ICallLog
{
    public async Task WriteAsync(Call call, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        db.Calls.Add(call);
        await db.SaveChangesAsync(cancellationToken);
    }
}
