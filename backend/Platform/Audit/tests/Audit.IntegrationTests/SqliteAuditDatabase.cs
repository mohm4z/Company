using System.Text.RegularExpressions;
using Audit.Application;
using Audit.Application.Abstractions;
using Audit.Application.Features.AuditRecords.Queries;
using Audit.Application.Features.Retention;
using Audit.Domain.AuditRecords;
using Audit.Domain.AuditRecords.Enums;
using Audit.Domain.AuditRecords.ValueObjects;
using Audit.Infrastructure.Persistence;
using Audit.Infrastructure.Persistence.ReadModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Audit.IntegrationTests;

/// <summary>
/// The real <see cref="AuditDbContext"/> mapping, purger and read store on an in-memory SQLite database. SQLite has
/// neither <c>IS JSON</c> nor a database-generated non-key column, so those Oracle-only parts of the create script are
/// adjusted; the table, its columns and indexes are as mapped. The Oracle run is the phase D check in docs/plans/AUDIT-PLAN.md.
/// Every scope shares the one connection, which is not thread-safe: a test that runs work on another thread (a hosted
/// job) must wait for that work to end before it uses the database itself, or either side fails with "database is locked".
/// </summary>
internal sealed class SqliteAuditDatabase : IDisposable
{
    public static readonly DateTime Now = new(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public SqliteAuditDatabase()
    {
        _connection.Open();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AuditDbContext>(o => o.UseSqlite(_connection));
        services.AddAuditApplication();
        services.AddScoped<IExpiredRecordsPurger, ExpiredRecordsPurger>();
        services.AddScoped<IAuditRecordReadStore, AuditRecordReadStore>();
        services.AddSingleton<IClock>(new FixedClock(Now));
        Services = services.BuildServiceProvider();

        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var script = db.Database.GenerateCreateScript()
            .Replace("CONSTRAINT \"CK_AUDIT_RECORDS_CHANGES_JSON\" CHECK (\"CHANGES\" IS JSON),", string.Empty)
            .Replace("CONSTRAINT \"CK_AUDIT_RECORDS_DETAILS_JSON\" CHECK (\"DETAILS\" IS JSON)", string.Empty)
            .Replace("\"SEQ\" INTEGER NOT NULL,", "\"SEQ\" INTEGER NOT NULL DEFAULT (abs(random())),");
        db.Database.ExecuteSqlRaw(Regex.Replace(script, @",\s*\)", "\n)"));
    }

    public ServiceProvider Services { get; }

    public static AuditRecord Change(string entityId, DateTime occurredAtUtc) =>
        AuditRecord.RecordDataChange(AuditRecordId.New(), "Sales", AuditOperation.Updated,
            EntityReference.Create("Customer", entityId, "Customer " + entityId), Actor.ForUser(Guid.NewGuid(), "Mona"),
            [PropertyChange.Create("Phone", "1", "2")], occurredAtUtc, occurredAtUtc);

    public static AuditRecord Security(DateTime occurredAtUtc) =>
        AuditRecord.RecordSecurityEvent("Identity", "SignInFailed", EntityReference.Create("User", null, "ahmed"),
            Actor.ForAnonymous("ahmed"), new Dictionary<string, string?> { ["reason"] = "InvalidCredentials" }, occurredAtUtc, occurredAtUtc);

    public async Task AddAsync(IEnumerable<AuditRecord> records)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        db.Records.AddRange(records);
        await db.SaveChangesAsync();
    }

    public async Task<List<AuditRecordId>> IdsAsync()
    {
        using var scope = Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Records.Select(r => r.Id).ToListAsync();
    }

    public void Dispose()
    {
        Services.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; } = utcNow;
    }
}
