using BB.Application.Paging;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Queries;
using Sales.Application.Features.Customers.Queries.GetTaxNumberStatus;
using Sales.Domain.Customers;

namespace Sales.Application.Tests;

/// <summary>
/// Phase I6 (docs/plans/INTEGRATION-PLAN.md §16 flow 4): what Sales tells a partner about a tax number through
/// <c>SalesInternal/GetCustomerStatusByTaxNumber</c>: exists + the strongest status, nothing else.
/// </summary>
public sealed class TaxNumberStatusQueryTests
{
    private readonly Store _store = new();

    private Task<BB.Domain.Result<TaxNumberStatusDto>> Ask(string taxNumber) =>
        new GetTaxNumberStatusQueryHandler(_store).Handle(new GetTaxNumberStatusQuery(taxNumber), default);

    [Fact]
    public async Task No_customer_with_the_number_answers_not_found()
    {
        var result = await Ask("300123456700003");

        Assert.Equal(new TaxNumberStatusDto(false, null), result.Value);
    }

    [Theory]
    [InlineData(new[] { TaxNumberStatus.Verified }, TaxNumberStatus.Verified)]
    [InlineData(new[] { TaxNumberStatus.Revoked, TaxNumberStatus.Verified }, TaxNumberStatus.Verified)]
    [InlineData(new[] { TaxNumberStatus.Unverified, TaxNumberStatus.Revoked }, TaxNumberStatus.Revoked)]
    [InlineData(new[] { TaxNumberStatus.Unverified, TaxNumberStatus.Unverified }, TaxNumberStatus.Unverified)]
    public async Task With_several_customers_the_strongest_status_wins(TaxNumberStatus[] statuses, TaxNumberStatus expected)
    {
        _store.Statuses = statuses;

        var result = await Ask("300123456700003");

        Assert.Equal(new TaxNumberStatusDto(true, expected), result.Value);
    }

    [Fact]
    public async Task The_number_is_normalised_as_Create_and_Update_store_it()
    {
        await Ask("  300123abc  ");

        Assert.Equal("300123ABC", _store.AskedFor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("x")]
    [InlineData("300/123")]
    public async Task An_empty_or_invalid_number_is_a_validation_error_without_a_read(string taxNumber)
    {
        var result = await Ask(taxNumber);

        Assert.True(result.IsFailure);
        Assert.Equal(CustomerErrors.TaxNumberInvalid.Code, result.Errors[0].Code);
        Assert.Null(_store.AskedFor);
    }

    private sealed class Store : ICustomerReadStore
    {
        public IReadOnlyList<TaxNumberStatus> Statuses { get; set; } = [];

        public string? AskedFor { get; private set; }

        public Task<IReadOnlyList<TaxNumberStatus>> GetTaxNumberStatusesAsync(string normalizedTaxNumber, CancellationToken cancellationToken)
        {
            AskedFor = normalizedTaxNumber;
            return Task.FromResult(Statuses);
        }

        public Task<CursorPage<CustomerDto>> ListAsync(string? search, CustomerCursor? after, int pageSize, bool includeTotal, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CustomerDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
