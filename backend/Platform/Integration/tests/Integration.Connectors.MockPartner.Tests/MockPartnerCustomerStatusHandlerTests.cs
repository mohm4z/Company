using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Internal;

namespace Integration.Connectors.MockPartner.Tests;

/// <summary>Phase I6: the mock partner's <c>customer-status</c> query, mapped to Sales' internal API and back.</summary>
public sealed class MockPartnerCustomerStatusHandlerTests
{
    private static readonly DateTimeOffset Deadline = new(2026, 12, 12, 8, 0, 5, TimeSpan.Zero);

    private static readonly ConnectorContext Context = new()
    {
        ConnectionId = "mockpartner",
        ConnectorId = MockPartnerConnector.Id,
        Settings = new MockPartnerSettings { BaseUrl = "http://localhost/" },
        Secrets = new NoSecrets(),
        Http = new HttpClient(),
        CallId = Guid.NewGuid().ToString(),
        Deadline = Deadline,
    };

    private readonly Directory _sales = new();

    private Task<ConnectorResult<object>> Ask(Dictionary<string, string> parameters, string query = MockPartnerConnector.CustomerStatusQuery) =>
        new MockPartnerCustomerStatusHandler(_sales).HandleAsync(query, parameters, Context, default);

    [Theory]
    [InlineData(CustomerTaxNumberState.Verified, "verified")]
    [InlineData(CustomerTaxNumberState.Unverified, "unverified")]
    [InlineData(CustomerTaxNumberState.Revoked, "revoked")]
    public async Task A_known_number_answers_exists_and_its_status_only(CustomerTaxNumberState state, string expected)
    {
        _sales.Answer = ConnectorResult<CustomerTaxNumberStatus>.Success(new CustomerTaxNumberStatus(true, state));

        var result = await Ask(new() { ["taxNumber"] = " 300 123 abc " });

        Assert.True(result.IsSuccess);
        Assert.Equal(new CustomerStatusAnswer(true, expected), result.Value);
        // The number is normalised before Sales sees it, and the partner's deadline goes with it.
        Assert.Equal(("300123ABC", Deadline), (_sales.AskedFor, _sales.Deadline));
    }

    [Fact]
    public async Task An_unknown_number_answers_not_found_with_no_status()
    {
        _sales.Answer = ConnectorResult<CustomerTaxNumberStatus>.Success(new CustomerTaxNumberStatus(false, null));

        var result = await Ask(new() { ["taxNumber"] = "300123456700003" });

        Assert.Equal(new CustomerStatusAnswer(false, null), result.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("x")]
    [InlineData("300/123")]
    [InlineData("1234567890123456789012345678901")]
    public async Task A_missing_or_invalid_tax_number_is_refused_without_asking_Sales(string? taxNumber)
    {
        var parameters = taxNumber is null ? new Dictionary<string, string>() : new() { ["taxNumber"] = taxNumber };

        var result = await Ask(parameters);

        Assert.Equal(ConnectorResultKind.Invalid, result.Kind);
        Assert.Null(_sales.AskedFor);
    }

    [Fact]
    public async Task Unknown_parameters_and_another_query_are_refused()
    {
        Assert.Equal(ConnectorResultKind.Invalid, (await Ask(new() { ["taxNumber"] = "300123", ["name"] = "Acme" })).Kind);
        Assert.Equal(ConnectorResultKind.Invalid, (await Ask(new() { ["taxNumber"] = "300123" }, "customer-orders")).Kind);
        Assert.Null(_sales.AskedFor);
    }

    [Fact]
    public async Task Sales_failures_keep_their_kind()
    {
        _sales.Answer = ConnectorResult<CustomerTaxNumberStatus>.TransientFailure("Sales did not answer: Unavailable.");
        Assert.Equal(ConnectorResultKind.TransientFailure, (await Ask(new() { ["taxNumber"] = "300123" })).Kind);

        _sales.Answer = ConnectorResult<CustomerTaxNumberStatus>.PermanentFailure("refused");
        Assert.Equal(ConnectorResultKind.PermanentFailure, (await Ask(new() { ["taxNumber"] = "300123" })).Kind);

        _sales.Answer = ConnectorResult<CustomerTaxNumberStatus>.Invalid("tax_number: bad");
        Assert.Equal(ConnectorResultKind.Invalid, (await Ask(new() { ["taxNumber"] = "300123" })).Kind);
    }

    private sealed class NoSecrets : ISecretReader
    {
        public ValueTask<string?> GetAsync(string name, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);
    }

    private sealed class Directory : ICustomerDirectory
    {
        public ConnectorResult<CustomerTaxNumberStatus> Answer { get; set; } = ConnectorResult<CustomerTaxNumberStatus>.Success(new CustomerTaxNumberStatus(false, null));

        public string? AskedFor { get; private set; }

        public DateTimeOffset? Deadline { get; private set; }

        public Task<ConnectorResult<CustomerTaxNumberStatus>> GetStatusByTaxNumberAsync(string taxNumber, DateTimeOffset? deadline, CancellationToken cancellationToken)
        {
            AskedFor = taxNumber;
            Deadline = deadline;
            return Task.FromResult(Answer);
        }
    }
}
