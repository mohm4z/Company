using Audit.Application.Features.AuditRecords;
using Audit.Application.Features.AuditRecords.Queries;
using Audit.Application.Features.AuditRecords.Queries.GetAuditRecord;
using Audit.Application.Features.AuditRecords.Queries.GetEntityHistory;
using Audit.Application.Features.AuditRecords.Queries.GetFacets;
using Audit.Application.Features.AuditRecords.Queries.SearchAuditTrail;
using Audit.Domain.AuditRecords.Enums;
using Audit.Domain.Errors;
using BB.Domain;

namespace Audit.Application.Tests;

public class SearchTests
{
    private static readonly AuditAccess SecurityOnly = new(DataChanges: false, SecurityEvents: true);
    private static readonly AuditAccess DataOnly = new(DataChanges: true, SecurityEvents: false);

    private readonly Fakes _f = new();

    private SearchAuditTrailQueryHandler Search() => new(_f.Records, _f.Clock);

    [Fact]
    public async Task Newest_records_come_first()
    {
        _f.AddSecurity("SignInSucceeded", Fakes.T0.AddMinutes(-3));
        _f.AddSecurity("SignInFailed", Fakes.T0.AddMinutes(-1));
        _f.AddSecurity("UserLockedOut", Fakes.T0.AddMinutes(-2));

        var page = (await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All), default)).Value;

        Assert.Equal(["SignInFailed", "UserLockedOut", "SignInSucceeded"], page.Items.Select(i => i.Action));
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task Pages_follow_each_other_without_gaps_or_repeats_even_when_times_are_equal()
    {
        for (var i = 0; i < 7; i++)
        {
            // Two records per minute: the storage position breaks the tie.
            _f.AddSecurity("SignInFailed", Fakes.T0.AddMinutes(-(i / 2)), userName: "u" + i);
        }

        var seen = new List<string?>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = (await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, Cursor: cursor, PageSize: 3), default)).Value;
            seen.AddRange(page.Items.Select(i => i.EntityLabel));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(["u1", "u0", "u3", "u2", "u5", "u4", "u6"], seen);
    }

    [Fact]
    public async Task Each_permission_sees_only_its_category()
    {
        _f.AddSecurity("SignInFailed", Fakes.T0.AddMinutes(-1));
        _f.AddDataChange("Sales", "Customer", "c1", Fakes.T0.AddMinutes(-1));

        var security = (await Search().Handle(new SearchAuditTrailQuery(SecurityOnly), default)).Value;
        var data = (await Search().Handle(new SearchAuditTrailQuery(DataOnly), default)).Value;
        var askingForTheOther = (await Search().Handle(new SearchAuditTrailQuery(SecurityOnly, Category: "DataChange"), default)).Value;
        var nothing = (await Search().Handle(new SearchAuditTrailQuery(AuditAccess.None), default)).Value;

        Assert.Equal("Security", Assert.Single(security.Items).Category);
        Assert.Equal("DataChange", Assert.Single(data.Items).Category);
        Assert.Empty(askingForTheOther.Items);
        Assert.Empty(nothing.Items);
    }

    [Fact]
    public async Task Without_a_range_the_last_seven_days_are_searched()
    {
        _f.AddSecurity("SignInFailed", Fakes.T0.AddDays(-8));
        _f.AddSecurity("SignInFailed", Fakes.T0.AddDays(-6));

        var page = (await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All), default)).Value;
        var defaultFrom = _f.Records.LastCriteria!.FromUtc;
        var all = (await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, From: Fakes.T0.AddDays(-30)), default)).Value;

        Assert.Single(page.Items);
        Assert.Equal(Fakes.T0.AddDays(-7), defaultFrom);
        Assert.Equal(2, all.Items.Count);
    }

    [Fact]
    public async Task A_correlation_id_search_has_no_default_range()
    {
        await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, CorrelationId: "trace-1"), default);

        Assert.Null(_f.Records.LastCriteria!.FromUtc);
        Assert.Equal("trace-1", _f.Records.LastCriteria.CorrelationId);
    }

    [Fact]
    public async Task Filters_are_trimmed_and_combined()
    {
        var mona = Guid.NewGuid();
        _f.AddDataChange("Sales", "Customer", "c1", Fakes.T0.AddMinutes(-1), mona);
        _f.AddDataChange("Sales", "Customer", "c2", Fakes.T0.AddMinutes(-1));
        _f.AddDataChange("Inventory", "Warehouse", "w1", Fakes.T0.AddMinutes(-1), mona);

        var page = (await Search().Handle(
            new SearchAuditTrailQuery(AuditAccess.All, Service: " Sales ", ActorId: mona, Text: "label c"), default)).Value;

        Assert.Equal("c1", Assert.Single(page.Items).EntityId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task Page_size_must_be_between_1_and_100(int pageSize)
    {
        var result = await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, PageSize: pageSize), default);

        Assert.Equal(AuditErrorCodes.Record.PageSize.OutOfRange.Code, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task Bad_input_is_a_validation_error()
    {
        var range = await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, From: Fakes.T0, To: Fakes.T0.AddDays(-1)), default);
        var cursor = await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, Cursor: "not-a-cursor"), default);
        var category = await Search().Handle(new SearchAuditTrailQuery(AuditAccess.All, Category: "Nope"), default);

        Assert.Equal(AuditErrorCodes.Record.Range.Invalid.Code, Assert.Single(range.Errors).Code);
        Assert.Equal(AuditErrorCodes.Record.Cursor.Invalid.Code, Assert.Single(cursor.Errors).Code);
        Assert.Equal(ErrorType.Validation, Assert.Single(category.Errors).Type);
    }

    [Fact]
    public void A_cursor_survives_the_round_trip()
    {
        var cursor = new AuditCursor(Fakes.T0.AddTicks(123), 42);

        Assert.True(AuditCursor.TryDecode(cursor.Encode(), out var decoded));
        Assert.Equal(cursor, decoded);
    }

    [Fact]
    public async Task A_record_of_a_hidden_category_is_not_found()
    {
        var record = _f.AddSecurity("SignInFailed", Fakes.T0);
        var handler = new GetAuditRecordQueryHandler(_f.Records);

        var visible = await handler.Handle(new GetAuditRecordQuery(SecurityOnly, record.Id.Value), default);
        var hidden = await handler.Handle(new GetAuditRecordQuery(DataOnly, record.Id.Value), default);

        Assert.Equal(record.Id.Value, visible.Value.Id);
        Assert.Equal(ErrorType.NotFound, Assert.Single(hidden.Errors).Type);
    }

    [Fact]
    public async Task Entity_history_is_oldest_first_and_only_that_entity()
    {
        _f.AddDataChange("Sales", "Customer", "c1", Fakes.T0.AddMinutes(5));
        _f.AddDataChange("Sales", "Customer", "c1", Fakes.T0);
        _f.AddDataChange("Sales", "Customer", "c2", Fakes.T0);
        var handler = new GetEntityHistoryQueryHandler(_f.Records);

        var history = (await handler.Handle(new GetEntityHistoryQuery(AuditAccess.All, "Sales", "Customer", "c1"), default)).Value;
        var missingKey = await handler.Handle(new GetEntityHistoryQuery(AuditAccess.All, "Sales", " ", "c1"), default);

        Assert.Equal([Fakes.T0, Fakes.T0.AddMinutes(5)], history.Select(h => h.OccurredAtUtc));
        Assert.True(missingKey.IsFailure);
    }

    [Fact]
    public async Task Facets_group_entity_types_by_service_and_respect_the_permissions()
    {
        _f.AddSecurity("SignInFailed", Fakes.T0);
        _f.AddSecurity("UserLockedOut", Fakes.T0);
        _f.AddDataChange("Sales", "Customer", "c1", Fakes.T0);
        _f.AddDataChange("Sales", "Order", "o1", Fakes.T0);
        var handler = new GetFacetsQueryHandler(_f.Records);

        var all = await handler.Handle(new GetFacetsQuery(AuditAccess.All), default);
        var security = await handler.Handle(new GetFacetsQuery(SecurityOnly), default);

        Assert.Equal(["DataChange", "Security"], all.Categories);
        Assert.Equal(["Identity", "Sales"], all.Services.Select(s => s.Service));
        Assert.Equal(["Customer", "Order"], all.Services[1].EntityTypes);
        Assert.Equal(["Updated", "SignInFailed", "UserLockedOut"], all.Actions.Select(a => a.Action));
        Assert.Equal(["Identity"], security.Services.Select(s => s.Service));
        Assert.DoesNotContain(security.Actions, a => a.Category == nameof(AuditCategory.DataChange));
    }
}
