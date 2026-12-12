using BB.Messaging.Outbox;
using Integration.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Integration.IntegrationTests.Live;

/// <summary>
/// Before a live run deletes its own topics: the shared INTEGRATION outbox sends rows in id order and stops at the first
/// one it cannot send (BB.Messaging keeps the per-key order), so a row still waiting for a deleted topic would block
/// every later row of every run and of the compose stack ("Local: Unknown topic", phase I7). Wait a little for this
/// run's rows to go out, then mark what is left as processed.
/// </summary>
internal static class LiveOutbox
{
    public const string LeftoverNote = "Live test run ended before this was sent; its topic is deleted.";

    public static async Task SettleAsync(IServiceProvider services, IReadOnlyCollection<string> topics, TimeSpan? wait = null)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IntegrationDbContext>();
        var deadline = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(15));
        while (DateTime.UtcNow < deadline && await Pending(db, topics).AnyAsync())
        {
            await Task.Delay(250);
        }

        var now = DateTime.UtcNow;
        await Pending(db, topics).ExecuteUpdateAsync(set => set
            .SetProperty(m => m.ProcessedAtUtc, now)
            .SetProperty(m => m.LastError, LeftoverNote));
    }

    private static IQueryable<OutboxMessage> Pending(IntegrationDbContext db, IReadOnlyCollection<string> topics) =>
        db.Set<OutboxMessage>().Where(m => m.ProcessedAtUtc == null && topics.Contains(m.Topic));
}
