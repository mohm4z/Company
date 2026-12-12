using System.Text.Json;
using BB.Application.Realtime;
using BB.Messaging;
using BB.Messaging.Outbox;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Notification.Contracts;
using Notification.Contracts.Events;

namespace Platform.Notification.Client.Tests;

/// <summary>
/// docs/plans/CACHING-REALTIME-PLAN.md §6, decision D5: <see cref="IRealtimeNotifier"/> writes the change to the service's own
/// outbox, so it is committed with the change and rolled back with it. SQLite in memory stands in for Oracle.
/// </summary>
public sealed class RealtimeOutboxNotifierTests : IAsyncDisposable
{
    private const string Topic = "inventory.warehouses";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _provider;

    public RealtimeOutboxNotifierTests()
    {
        _connection.Open();
        _provider = Services().BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<ShopContext>().Database.EnsureCreated();
    }

    [Fact]
    public async Task The_change_is_an_outbox_row_committed_with_the_entity()
    {
        var id = Guid.NewGuid();
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.Shelves.Add(new Shelf { Id = id });
            scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>().Changed(Topic, "Warehouse", id.ToString(), RealtimeKind.Created);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        var row = Assert.Single(await OutboxAsync());
        Assert.Equal(RealtimeTopics.Changes, row.Topic);
        Assert.Equal($"{Topic}/{id}", row.MessageKey);
        Assert.Equal(nameof(RealtimeChange), row.EventType);
        var change = JsonSerializer.Deserialize<RealtimeChange>(row.Payload, MessageHeaders.JsonOptions)!;
        Assert.Equal(Topic, change.Topic);
        Assert.Equal("Warehouse", change.EntityType);
        Assert.Equal(id.ToString(), change.EntityId);
        Assert.Equal(RealtimeKind.Created, change.Kind);
        Assert.Null(change.UserId);
        Assert.True(DateTimeOffset.UtcNow - change.OccurredAt < TimeSpan.FromMinutes(1));
        Assert.Equal(1, await ShelvesAsync());
    }

    [Fact]
    public async Task A_rolled_back_change_leaves_no_outbox_row()
    {
        await using (var scope = _provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShopContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            db.Shelves.Add(new Shelf { Id = Guid.NewGuid() });
            scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>().Changed(Topic, "Warehouse", "1", RealtimeKind.Updated);
            await db.SaveChangesAsync();
            await transaction.RollbackAsync();
        }

        Assert.Empty(await OutboxAsync());
        Assert.Equal(0, await ShelvesAsync());
    }

    [Fact]
    public async Task Nothing_is_written_until_the_unit_of_work_saves()
    {
        await using (var scope = _provider.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>().Changed(Topic, "Warehouse", "1", RealtimeKind.Deleted);
        }

        Assert.Empty(await OutboxAsync());
    }

    [Fact]
    public async Task A_whole_topic_change_is_keyed_by_the_topic_and_a_user_change_carries_the_user()
    {
        var userId = Guid.NewGuid();
        await using (var scope = _provider.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();
            notifier.Changed(Topic, "Warehouse", entityId: null, RealtimeKind.Changed);
            notifier.Changed(Topic, "Warehouse", "7", RealtimeKind.Updated, userId);
            await scope.ServiceProvider.GetRequiredService<ShopContext>().SaveChangesAsync();
        }

        var rows = await OutboxAsync();
        Assert.Equal([Topic, $"{Topic}/7"], rows.Select(r => r.MessageKey));
        Assert.Null(JsonSerializer.Deserialize<RealtimeChange>(rows[0].Payload, MessageHeaders.JsonOptions)!.EntityId);
        Assert.Equal(userId, JsonSerializer.Deserialize<RealtimeChange>(rows[1].Payload, MessageHeaders.JsonOptions)!.UserId);
    }

    [Fact]
    public async Task An_undeclared_topic_or_an_unknown_kind_throws()
    {
        await using var scope = _provider.CreateAsyncScope();
        var notifier = scope.ServiceProvider.GetRequiredService<IRealtimeNotifier>();

        Assert.Throws<InvalidOperationException>(() => notifier.Changed("inventory.items", "Item", "1", RealtimeKind.Created));
        Assert.Throws<ArgumentException>(() => notifier.Changed(Topic, "Warehouse", "1", "Renamed"));
        Assert.Throws<ArgumentException>(() => notifier.Changed(Topic, " ", "1", RealtimeKind.Created));
    }

    [Fact]
    public void Registration_adds_the_manifest_publisher_and_refuses_a_second_call_or_no_topic()
    {
        var services = Services();

        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Name == "RealtimeTopicManifestPublisher");
        Assert.Throws<InvalidOperationException>(() => services.AddPlatformRealtime(Configuration(), "sales", topics => topics.Topic("sales.warehouses", "Sales.Customers.View")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformRealtime(Configuration(), "sales", _ => { }));
    }

    private ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ShopContext>(options => options.UseSqlite(_connection));
        services.AddKafkaMessaging(Configuration());
        services.AddKafkaOutbox<ShopContext>();
        services.AddPlatformRealtime(Configuration(), "inventory", topics => topics.Topic(Topic, "Inventory.Warehouses.View"));
        return services;
    }

    private static IConfiguration Configuration() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Kafka:BootstrapServers"] = "localhost:1" }).Build();

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Set<OutboxMessage>().AsNoTracking().OrderBy(m => m.Id).ToListAsync();
    }

    private async Task<int> ShelvesAsync()
    {
        await using var scope = _provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ShopContext>().Shelves.CountAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    public sealed class Shelf
    {
        public Guid Id { get; set; }
    }

    public sealed class ShopContext(DbContextOptions<ShopContext> options) : DbContext(options)
    {
        public DbSet<Shelf> Shelves => Set<Shelf>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
    }
}
