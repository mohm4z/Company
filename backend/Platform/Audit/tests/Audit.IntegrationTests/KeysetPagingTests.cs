using Audit.Application.Features.AuditRecords.Queries;
using Audit.Domain.AuditRecords.Enums;
using Microsoft.Extensions.DependencyInjection;
using static Audit.IntegrationTests.SqliteAuditDatabase;

namespace Audit.IntegrationTests;

/// <summary>"Load more" against a real database: the cursor condition as translated to SQL (docs/plans/AUDIT-PLAN.md §8).</summary>
public sealed class KeysetPagingTests : IDisposable
{
    private readonly SqliteAuditDatabase _db = new();

    [Fact]
    public async Task Pages_follow_each_other_without_gaps_or_repeats_even_when_records_share_a_time()
    {
        // Seven records at the same time between older and newer ones: only the position (SEQ) orders them.
        var sameTime = Now.AddHours(-2);
        var records = Enumerable.Range(0, 7).Select(i => Change($"same-{i}", sameTime))
            .Concat(Enumerable.Range(1, 4).Select(i => Change($"newer-{i}", sameTime.AddMinutes(i))))
            .Concat(Enumerable.Range(1, 4).Select(i => Change($"older-{i}", sameTime.AddMinutes(-i))))
            .ToList();
        await _db.AddAsync(records);

        var all = await SearchAsync(after: null, take: 100);
        var paged = new List<AuditRecordRow>();
        AuditCursor? cursor = null;
        do
        {
            var page = await SearchAsync(cursor, take: 3);
            paged.AddRange(page);
            cursor = page.Count == 3 ? new AuditCursor(page[^1].Record.OccurredAtUtc, page[^1].Position) : null;
        }
        while (cursor is not null);

        Assert.Equal(records.Count, all.Count);
        Assert.Equal(all.Select(r => r.Record.Id), paged.Select(r => r.Record.Id));
        Assert.True(all.Zip(all.Skip(1)).All(p =>
            p.First.Record.OccurredAtUtc > p.Second.Record.OccurredAtUtc
            || (p.First.Record.OccurredAtUtc == p.Second.Record.OccurredAtUtc && p.First.Position > p.Second.Position)));
    }

    public void Dispose() => _db.Dispose();

    private async Task<IReadOnlyList<AuditRecordRow>> SearchAsync(AuditCursor? after, int take)
    {
        using var scope = _db.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditRecordReadStore>().SearchAsync(
            new AuditSearchCriteria([AuditCategory.DataChange, AuditCategory.Security], null, null, null, null, null, null,
                Now.AddDays(-7), null, null, after, take),
            default);
    }
}
