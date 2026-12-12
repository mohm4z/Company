using BB.Application.Messaging;
using BB.Messaging.Inbox;
using BB.Messaging.Outbox;
using BB.Messaging.Retention;
using BB.Messaging.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace BB.Messaging.Tests;

/// <summary>
/// docs/plans/BACKGROUND-JOBS-PLAN.md D17: <see cref="IMessagePurge"/> deletes published outbox rows and old inbox rows, one
/// batch per call, oldest first, and never an outbox row that is still waiting to be published.
/// </summary>
public sealed class MessagePurgeTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Cutoff = Now.AddDays(-7);

    private readonly TestServices _services = new(services => services.AddMessagePurge<TestDbContext>());

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task Published_outbox_rows_older_than_the_cutoff_go_in_batches_and_the_rest_stays()
    {
        await _services.AddAsync([.. MessagePurgeData.Outbox()]);

        await using var scope = _services.Provider.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<IMessagePurge>();
        Assert.IsType<EfMessagePurge<TestDbContext>>(purge);

        Assert.Equal(2, await purge.DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None));
        Assert.Equal(2, await purge.DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None));
        Assert.Equal(1, await purge.DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None));
        Assert.Equal(0, await purge.DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None));

        Assert.Equal(MessagePurgeData.OutboxKept, (await _services.OutboxAsync()).Select(m => m.MessageKey).Order().ToList());
    }

    [Fact]
    public async Task Batches_take_the_oldest_rows_first()
    {
        await _services.AddAsync([.. MessagePurgeData.Outbox()]);

        await using var scope = _services.Provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IMessagePurge>().DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None);

        var left = (await _services.OutboxAsync()).Select(m => m.MessageKey).ToList();
        Assert.DoesNotContain("old-1", left);
        Assert.DoesNotContain("old-2", left);
        Assert.Contains("old-3", left);
    }

    [Fact]
    public async Task Inbox_rows_handled_before_the_cutoff_go_in_batches_and_the_rest_stays()
    {
        await using (var seed = _services.Provider.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<TestDbContext>();
            db.Set<InboxMessage>().AddRange(MessagePurgeData.Inbox());
            await db.SaveChangesAsync();
        }

        await using var scope = _services.Provider.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<IMessagePurge>();
        Assert.Equal(3, await purge.DeleteHandledInboxAsync(Cutoff, 3, CancellationToken.None));
        Assert.Equal(1, await purge.DeleteHandledInboxAsync(Cutoff, 3, CancellationToken.None));

        var left = await scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<InboxMessage>().AsNoTracking().ToListAsync();
        Assert.Equal(MessagePurgeData.InboxKept, left.Select(m => m.EventType).Order().ToList());
    }

    [Fact]
    public async Task A_context_without_an_inbox_deletes_nothing_from_it()
    {
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<OutboxOnlyDbContext>().UseSqlite(connection).Options;
        await using var db = new OutboxOnlyDbContext(options);
        await db.Database.EnsureCreatedAsync();

        var purge = new EfMessagePurge<OutboxOnlyDbContext>(db);

        Assert.Equal(0, await purge.DeleteHandledInboxAsync(Cutoff, 10, CancellationToken.None));
        Assert.Equal(0, await purge.DeleteProcessedOutboxAsync(Cutoff, 10, CancellationToken.None));
    }

    [Fact]
    public async Task A_batch_size_below_one_is_refused()
    {
        await using var scope = _services.Provider.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<IMessagePurge>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => purge.DeleteProcessedOutboxAsync(Cutoff, 0, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => purge.DeleteHandledInboxAsync(Cutoff, 0, CancellationToken.None));
    }

    private sealed class OutboxOnlyDbContext(DbContextOptions<OutboxOnlyDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }
}

/// <summary>The rows of the purge tests, the same on SQLite and Oracle.</summary>
internal static class MessagePurgeData
{
    private static readonly DateTime Now = new(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc);

    /// <summary>Kept: published after the cutoff, and never published (however old).</summary>
    public static readonly List<string> OutboxKept = ["new-1", "new-2", "pending-1", "pending-2"];

    public static readonly List<string> InboxKept = ["new"];

    /// <summary>5 published before the cutoff (old-1 the oldest), 2 after, 2 old but never published.</summary>
    public static IEnumerable<OutboxMessage> Outbox()
    {
        for (var i = 1; i <= 5; i++)
        {
            var message = OutboxMessage.Create("t", $"old-{i}", "E", "{}", Now.AddDays(-30), null);
            message.MarkPublished(Now.AddDays(-20).AddMinutes(i));
            yield return message;
        }

        for (var i = 1; i <= 2; i++)
        {
            var message = OutboxMessage.Create("t", $"new-{i}", "E", "{}", Now.AddDays(-2), null);
            message.MarkPublished(Now.AddDays(-1));
            yield return message;
        }

        for (var i = 1; i <= 2; i++)
        {
            var message = OutboxMessage.Create("t", $"pending-{i}", "E", "{}", Now.AddDays(-40), null);
            message.MarkFailed("broker down");
            yield return message;
        }
    }

    /// <summary>4 handled before the cutoff, 1 after (the event type says which).</summary>
    public static IEnumerable<InboxMessage> Inbox() =>
    [
        .. Enumerable.Range(1, 4).Select(i => new InboxMessage(Guid.NewGuid(), "t", "old", Now.AddDays(-10).AddMinutes(i))),
        new InboxMessage(Guid.NewGuid(), "t", "new", Now.AddDays(-1)),
    ];
}

/// <summary>The outbox and the inbox under test-only table and index names, in the connection user's schema.</summary>
public sealed class OraclePurgeDbContext(DbContextOptions<OraclePurgeDbContext> options) : DbContext(options)
{
    public const string OutboxTable = "TEST_PURGE_OUTBOX";
    public const string InboxTable = "TEST_PURGE_INBOX";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InboxMessageConfiguration());
        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable(OutboxTable);
            b.HasKey(m => m.Id).HasName("PK_" + OutboxTable);
            b.HasIndex(m => m.MessageId).IsUnique().HasDatabaseName("UX_" + OutboxTable);
            b.HasIndex(m => new { m.ProcessedAtUtc, m.Id }).HasDatabaseName("IX_" + OutboxTable);
        });
        modelBuilder.Entity<InboxMessage>(b =>
        {
            b.ToTable(InboxTable);
            b.HasKey(m => m.MessageId).HasName("PK_" + InboxTable);
        });
    }
}

/// <summary>The same purge on Oracle: the batched <c>DELETE</c> EF generates for <c>Take</c> must run there.</summary>
public sealed class MessagePurgeOracleTests : IAsyncLifetime
{
    private static readonly DateTime Cutoff = new DateTime(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc).AddDays(-7);
    private ServiceProvider? _provider;

    private ServiceProvider Provider => _provider!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(OracleFactAttribute.Variable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        var services = new ServiceCollection();
        services.AddDbContext<OraclePurgeDbContext>(o => o.UseOracle(connectionString));
        services.AddMessagePurge<OraclePurgeDbContext>();
        _provider = services.BuildServiceProvider();

        await DropTablesAsync();
        await using var scope = Provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OraclePurgeDbContext>().GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_provider is null)
        {
            return;
        }

        await DropTablesAsync();
        await _provider.DisposeAsync();
    }

    [OracleFact]
    public async Task Old_published_outbox_rows_and_old_inbox_rows_are_deleted_in_batches_on_Oracle()
    {
        await using (var seed = Provider.CreateAsyncScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<OraclePurgeDbContext>();
            db.Set<OutboxMessage>().AddRange(MessagePurgeData.Outbox());
            db.Set<InboxMessage>().AddRange(MessagePurgeData.Inbox());
            await db.SaveChangesAsync();
        }

        await using var scope = Provider.CreateAsyncScope();
        var purge = scope.ServiceProvider.GetRequiredService<IMessagePurge>();
        var outboxBatches = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            outboxBatches.Add(await purge.DeleteProcessedOutboxAsync(Cutoff, 2, CancellationToken.None));
        }

        var inboxBatches = new List<int>();
        for (var i = 0; i < 2; i++)
        {
            inboxBatches.Add(await purge.DeleteHandledInboxAsync(Cutoff, 3, CancellationToken.None));
        }

        Assert.Equal([2, 2, 1, 0], outboxBatches);
        Assert.Equal([3, 1], inboxBatches);

        var db2 = scope.ServiceProvider.GetRequiredService<OraclePurgeDbContext>();
        var outbox = await db2.Set<OutboxMessage>().AsNoTracking().Select(m => m.MessageKey).ToListAsync();
        var inbox = await db2.Set<InboxMessage>().AsNoTracking().Select(m => m.EventType).ToListAsync();
        Assert.Equal(MessagePurgeData.OutboxKept, outbox.Order().ToList());
        Assert.Equal(MessagePurgeData.InboxKept, inbox);
    }

    private async Task DropTablesAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OraclePurgeDbContext>();
        foreach (var table in new[] { OraclePurgeDbContext.OutboxTable, OraclePurgeDbContext.InboxTable })
        {
            // Constant test table names, not input.
            var drop = $"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {table} PURGE'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
            await db.Database.ExecuteSqlRawAsync(drop);
        }
    }
}
