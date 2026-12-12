using BB.Messaging.Outbox;
using BB.Messaging.Tests.Support;
using Confluent.Kafka;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BB.Messaging.Tests;

/// <summary>Round-2 A-01: the outbox lock row, on SQLite (the shape) and on Oracle (the real FOR UPDATE NOWAIT).</summary>
public sealed class OutboxLockTests : IAsyncLifetime
{
    private readonly TestServices _services = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _services.DisposeAsync();

    [Fact]
    public async Task The_lock_row_is_seeded_and_a_round_records_who_sent()
    {
        await _services.AddAsync(OutboxMessage.Create("t", "k", "E", "{}", DateTime.UtcNow, null));
        var (producer, _) = FakeProducer.Create();

        var sent = await Publisher(_services.ScopeFactory, producer).RunRoundAsync(CancellationToken.None);

        Assert.Equal(1, sent);
        await using var scope = _services.Provider.CreateAsyncScope();
        var row = await scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<OutboxLock>().AsNoTracking().SingleAsync();
        Assert.Equal(OutboxLock.SingletonId, row.Id);
        Assert.Equal(Environment.MachineName, row.LockedBy);
        Assert.NotNull(row.LockedAtUtc);
    }

    [Fact]
    public async Task Oversize_parks_only_its_key_until_the_operator_releases_the_original_record()
    {
        var now = DateTime.UtcNow;
        var oversized = OutboxMessage.Create("t", "a", "E", new string('é', 80), now, null);
        await _services.AddAsync(oversized);
        await _services.AddAsync(OutboxMessage.Create("t", "a", "E", "{}", now, null));
        await _services.AddAsync(OutboxMessage.Create("t", "b", "E", "{}", now, null));
        var (producer, _) = FakeProducer.Create();
        var limit = new KafkaOptions { BootstrapServers = "localhost:9092", OutboxMaxEnvelopeBytes = 150 };
        var round = Publisher<TestDbContext>(_services.ScopeFactory, producer, limit);
        Assert.Equal(1, await round.RunRoundAsync(default));
        Assert.Equal(0, await round.RunRoundAsync(default));
        await using var scope = _services.Provider.CreateAsyncScope();
        var rows = scope.ServiceProvider.GetRequiredService<TestDbContext>().Set<OutboxMessage>();
        Assert.Equal(OutboxMessage.OversizeDisposition, (await rows.AsNoTracking().SingleAsync(row => row.Id == oversized.Id)).LastError);
        Assert.Equal(2, await rows.CountAsync(row => row.ProcessedAtUtc == null));
        limit.OutboxMaxEnvelopeBytes = 1000;
        Assert.Equal(1, await rows.Where(row => row.MessageId == oversized.MessageId && row.LastError == OutboxMessage.OversizeDisposition)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastError, (string?)null)));
        Assert.Equal(2, await round.RunRoundAsync(default));
    }

    internal static OutboxPublisher<TContext> Publisher<TContext>(IServiceScopeFactory scopes, IProducer<string, string> producer, KafkaOptions? options = null)
        where TContext : DbContext => new(
        scopes,
        new KafkaProducer(producer),
        new OutboxSignal(),
        Options.Create(options ?? new KafkaOptions { BootstrapServers = "localhost:9092", OutboxBatchSize = 50 }),
        TimeProvider.System,
        NullLogger<OutboxPublisher<TContext>>.Instance);

    internal static OutboxPublisher<TestDbContext> Publisher(IServiceScopeFactory scopes, IProducer<string, string> producer) =>
        Publisher<TestDbContext>(scopes, producer);
}

/// <summary>A <see cref="FactAttribute"/> that runs only when <c>COMPANY_ORACLE_TEST_CONNECTION</c> names a scratch Oracle user.</summary>
public sealed class OracleFactAttribute : FactAttribute
{
    public const string Variable = "COMPANY_ORACLE_TEST_CONNECTION";

    public OracleFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to an Oracle connection string to run the Oracle outbox-lock tests.";
        }
    }
}

/// <summary>The outbox tables under test-only names, in the connection user's schema, created and dropped by the test.</summary>
public sealed class OracleOutboxDbContext(DbContextOptions<OracleOutboxDbContext> options) : DbContext(options)
{
    public const string MessagesTable = "TEST_OUTBOX_MESSAGES";
    public const string LockTable = "TEST_OUTBOX_LOCK";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxLockConfiguration());
        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable(MessagesTable);
            b.HasKey(m => m.Id).HasName("PK_" + MessagesTable);
            b.HasIndex(m => m.MessageId).HasDatabaseName("UX_" + MessagesTable);
            b.HasIndex(m => new { m.ProcessedAtUtc, m.Id }).HasDatabaseName("IX_" + MessagesTable);
        });
        modelBuilder.Entity<OutboxLock>(b =>
        {
            b.ToTable(LockTable);
            b.HasKey(l => l.Id).HasName("PK_" + LockTable);
        });
    }
}

public sealed class OutboxLockOracleTests : IAsyncLifetime
{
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
        services.AddDbContext<OracleOutboxDbContext>(o => o.UseOracle(connectionString));
        _provider = services.BuildServiceProvider();

        await DropTablesAsync();
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OracleOutboxDbContext>();
        // Creates the tables and seeds the lock row (HasData).
        await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync();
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
    public async Task A_second_transaction_does_not_get_the_lock_until_the_first_ends()
    {
        await using var first = Provider.CreateAsyncScope();
        await using var second = Provider.CreateAsyncScope();
        var a = first.ServiceProvider.GetRequiredService<OracleOutboxDbContext>();
        var b = second.ServiceProvider.GetRequiredService<OracleOutboxDbContext>();

        await using var txA = await a.Database.BeginTransactionAsync();
        Assert.True(await OutboxPublishLock.TryAcquireAsync(a, txA, "pod-a", DateTime.UtcNow, default));

        await using (var txB = await b.Database.BeginTransactionAsync())
        {
            Assert.False(await OutboxPublishLock.TryAcquireAsync(b, txB, "pod-b", DateTime.UtcNow, default));
        }

        await txA.CommitAsync();

        await using var txB2 = await b.Database.BeginTransactionAsync();
        Assert.True(await OutboxPublishLock.TryAcquireAsync(b, txB2, "pod-b", DateTime.UtcNow, default));
        await txB2.CommitAsync();
    }

    [OracleFact]
    public async Task Two_publishers_running_at_once_send_every_row_exactly_once()
    {
        await using (var scope = Provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OracleOutboxDbContext>();
            db.Set<OutboxMessage>().AddRange(Enumerable.Range(1, 120).Select(i =>
                OutboxMessage.Create("t", $"k{i % 3}", "E", $"{{\"n\":{i}}}", DateTime.UtcNow, null)));
            await db.SaveChangesAsync();
        }

        var (producerA, fakeA) = FakeProducer.Create();
        var (producerB, fakeB) = FakeProducer.Create();
        fakeA.Delay = fakeB.Delay = TimeSpan.FromMilliseconds(5);
        var scopes = Provider.GetRequiredService<IServiceScopeFactory>();
        var publisherA = OutboxLockTests.Publisher<OracleOutboxDbContext>(scopes, producerA);
        var publisherB = OutboxLockTests.Publisher<OracleOutboxDbContext>(scopes, producerB);

        var busy = 0;
        for (var round = 0; round < 20 && fakeA.Sent.Count + fakeB.Sent.Count < 120; round++)
        {
            var results = await Task.WhenAll(publisherA.RunRoundAsync(default), publisherB.RunRoundAsync(default));
            busy += results.Count(r => r == OutboxPublisher<OracleOutboxDbContext>.LockBusy);
        }

        var payloads = fakeA.Sent.Concat(fakeB.Sent).Select(s => s.Message.Value).ToList();
        Assert.Equal(120, payloads.Count);
        Assert.Equal(120, payloads.Distinct().Count());
        // Both started every round together: whenever one held the lock, the other skipped.
        Assert.True(busy > 0, "the two publishers never met the lock");
        await using var check = Provider.CreateAsyncScope();
        Assert.Equal(0, await check.ServiceProvider.GetRequiredService<OracleOutboxDbContext>().Set<OutboxMessage>().CountAsync(m => m.ProcessedAtUtc == null));
    }

    private async Task DropTablesAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OracleOutboxDbContext>();
        foreach (var table in new[] { OracleOutboxDbContext.MessagesTable, OracleOutboxDbContext.LockTable })
        {
            // Constant test table names, not input.
            var drop = $"BEGIN EXECUTE IMMEDIATE 'DROP TABLE {table} PURGE'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;";
            await db.Database.ExecuteSqlRawAsync(drop);
        }
    }
}
