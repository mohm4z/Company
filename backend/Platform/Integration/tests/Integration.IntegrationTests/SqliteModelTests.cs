using System.Text.RegularExpressions;
using Integration.Domain.Bindings;
using Integration.Domain.Calls;
using Integration.Domain.Calls.Enums;
using Integration.Domain.Connections;
using Integration.Domain.Secrets;
using Integration.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Integration.IntegrationTests;

/// <summary>
/// The real <see cref="IntegrationDbContext"/> mapping on an in-memory SQLite database (docs/plans/INTEGRATION-PLAN.md §10). SQLite
/// has no <c>IS JSON</c>, so those check constraints are left out of the create script; tables, columns, keys and indexes
/// are as mapped. The Oracle run is the migration itself (<c>--migrate</c>, and Development start-up).
/// </summary>
public sealed class SqliteModelTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public SqliteModelTests()
    {
        _connection.Open();
        using var db = Db();
        var script = Regex.Replace(db.Database.GenerateCreateScript(), @"CONSTRAINT ""CK_[A-Z_]+_JSON"" CHECK \(""[A-Z_]+"" IS JSON\),?", string.Empty);
        db.Database.ExecuteSqlRaw(Regex.Replace(script, @",\s*\)", "\n)"));
    }

    public void Dispose() => _connection.Dispose();

    private IntegrationDbContext Db() => new(new DbContextOptionsBuilder<IntegrationDbContext>().UseSqlite(_connection).Options);

    [Fact]
    public async Task A_connection_with_policies_secret_and_binding_round_trips()
    {
        await using (var db = Db())
        {
            var connection = Connection.Create("mockpartner", "mockpartner", "Mock partner", """{"baseUrl":"http://localhost:5099"}""", true, Now, "u").Value;
            connection.SetPolicy("party-verification.verify", PolicyValues.Default with { TimeoutMs = 4_000, Ordered = false }, Now, "u");
            db.Connections.Add(connection);
            db.Secrets.Add(ConnectionSecret.Create("mockpartner", "ApiKey", new EncryptedValue([1, 2, 3], new byte[12], "k1"), Now, "u"));
            db.Bindings.Add(Binding.Create("party-verification", "mockpartner", true, Now, "u"));
            db.Calls.Add(Call.Record(Guid.NewGuid(), CallDirection.Test, "test", "mockpartner", "u", CallOutcome.Success, 15, Now));
            await db.SaveChangesAsync();
        }

        await using (var db = Db())
        {
            var connection = await db.Connections.Include(c => c.Policies).SingleAsync();
            Assert.Equal(2, connection.Version);
            Assert.False(connection.PolicyFor("party-verification.verify").Ordered);
            Assert.Equal(4_000, connection.PolicyFor("party-verification.verify").TimeoutMs);
            Assert.Equal(PolicyValues.Default, connection.PolicyFor("crm.upsert-customer"));

            var secret = await db.Secrets.SingleAsync();
            Assert.Equal([1, 2, 3], secret.CipherText);
            Assert.Equal("k1", secret.KeyId);
            Assert.Equal("mockpartner", (await db.Bindings.SingleAsync()).ConnectionId);
            Assert.Equal(CallOutcome.Success, (await db.Calls.SingleAsync()).Outcome);
        }
    }

    [Fact]
    public async Task A_stale_version_loses_the_race()
    {
        await using (var db = Db())
        {
            db.Connections.Add(Connection.Create("c1", "mockpartner", "C1", "{}", true, Now, "u").Value);
            await db.SaveChangesAsync();
        }

        await using var first = Db();
        await using var second = Db();
        var a = await first.Connections.SingleAsync();
        var b = await second.Connections.SingleAsync();
        a.SetEnabled(false, Now, "a");
        b.SetEnabled(false, Now, "b");
        await first.SaveChangesAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public void Every_plan_table_is_mapped_in_the_INTEGRATION_schema()
    {
        using var db = Db();
        var tables = db.Model.GetEntityTypes().Select(e => e.GetTableName()).ToHashSet();

        Assert.Superset(
            new HashSet<string?>
            {
                "INT_CONNECTIONS", "INT_CONNECTION_POLICIES", "INT_SECRETS", "INT_BINDINGS", "INT_PARTNERS", "INT_PARTNER_KEYS",
                "INT_CALLS", "INT_ASYNC_REQUESTS", "INT_INBOUND_MESSAGES", "OUTBOX_MESSAGES", "OUTBOX_LOCK", "INBOX_MESSAGES",
                "IDEMPOTENCY_KEYS",
            },
            tables);
        Assert.All(db.Model.GetEntityTypes(), e => Assert.Equal(IntegrationDbContext.Schema, e.GetSchema()));
    }
}
