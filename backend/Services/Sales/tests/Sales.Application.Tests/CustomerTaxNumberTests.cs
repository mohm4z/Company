using BB.Application.Caching;
using BB.Domain;
using Sales.Application.Abstractions;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Commands.CreateCustomer;
using Sales.Application.Features.Customers.Commands.UpdateCustomer;
using Sales.Domain.Customers;
using Sales.Domain.Errors;
using Sales.Domain.Shared.ValueObjects;
using Sales.Domain.Warehouses;

namespace Sales.Application.Tests;

/// <summary>
/// docs/plans/INTEGRATION-PLAN.md phase I3, flow 1: create/update verify a new or changed tax number and wait. Valid → saved
/// Verified; invalid → 422 (Unprocessable) and nothing saved; unavailable/timeout → 503 (Unavailable) with the error id
/// and nothing saved; Off → saved Unverified without asking; an unchanged number is not asked again.
/// </summary>
public sealed class CustomerTaxNumberTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 9, 0, 0, DateTimeKind.Utc);

    private readonly FakeCustomers _customers = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeVerifier _verifier = new();
    private readonly FakeCrm _crm = new();

    [Fact]
    public async Task A_valid_number_is_saved_verified_with_the_registry_name()
    {
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Valid, "Registry Name LLC");

        var result = await Create(" 300123456700003 ");

        Assert.True(result.IsSuccess);
        Assert.Equal("300123456700003", result.Value.TaxNumber);
        Assert.Equal(nameof(TaxNumberStatus.Verified), result.Value.TaxNumberStatus);
        Assert.Equal("Registry Name LLC", result.Value.VerifiedLegalName);
        Assert.Equal(Now, result.Value.TaxNumberVerifiedAtUtc);
        Assert.Equal(["300123456700003"], _verifier.Asked);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Fact]
    public async Task An_invalid_number_is_refused_with_422_and_nothing_is_saved()
    {
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Invalid);

        var result = await Create("300123456789000");

        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorType.Unprocessable, error.Type);
        Assert.Equal(SalesErrorCodes.Customer.TaxNumber.Rejected.Code, error.Code);
        Assert.Empty(_customers.Added);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(TaxNumberCheckOutcome.Unavailable)]
    [InlineData(TaxNumberCheckOutcome.TimedOut)]
    public async Task No_answer_is_503_with_the_error_id_and_nothing_is_saved(TaxNumberCheckOutcome outcome)
    {
        var code = outcome == TaxNumberCheckOutcome.TimedOut
            ? SalesErrorCodes.Customer.TaxNumber.VerificationTimedOut.Code
            : SalesErrorCodes.Customer.TaxNumber.VerificationUnavailable.Code;
        _verifier.Answer = new TaxNumberCheck(outcome, ErrorId: "AB12-CD34");

        var result = await Create("300123456700503");

        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorType.Unavailable, error.Type);
        Assert.Equal(code, error.Code);
        Assert.Equal("AB12-CD34", error.ErrorId);
        Assert.Empty(_customers.Added);
        Assert.Equal(0, _unitOfWork.Saves);
    }

    [Fact]
    public async Task A_malformed_number_is_a_400_and_the_registry_is_not_asked()
    {
        var result = await Create("a!");

        var error = Assert.Single(result.Errors);
        Assert.Equal(ErrorType.Validation, error.Type);
        Assert.Equal(SalesErrorCodes.Customer.TaxNumber.Invalid.Code, error.Code);
        Assert.Empty(_verifier.Asked);
    }

    [Fact]
    public async Task The_registry_is_asked_only_after_the_local_checks_pass()
    {
        _customers.EmailTaken = true;

        var result = await Create("300123456700003");

        Assert.True(result.IsFailure);
        Assert.Empty(_verifier.Asked);
    }

    [Fact]
    public async Task With_verification_off_the_number_is_saved_unverified_without_asking()
    {
        var result = await Create("300123456700003", new CustomerOptions { TaxNumberVerification = TaxNumberVerification.Off });

        Assert.True(result.IsSuccess);
        Assert.Equal(nameof(TaxNumberStatus.Unverified), result.Value.TaxNumberStatus);
        Assert.Null(result.Value.TaxNumberVerifiedAtUtc);
        Assert.Empty(_verifier.Asked);
    }

    [Fact]
    public async Task No_number_asks_nothing()
    {
        var result = await Create(null);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.TaxNumber);
        Assert.Null(result.Value.TaxNumberStatus);
        Assert.Empty(_verifier.Asked);
    }

    [Fact]
    public async Task An_update_with_the_same_number_keeps_its_status_and_does_not_ask_again()
    {
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Valid, "Registry Name LLC");
        var created = await Create("300123456700003");
        _verifier.Asked.Clear();
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Unavailable, ErrorId: "NO-CALL");

        var updated = await Update(created.Value, "300123456700003", name: "Sara H.");

        Assert.True(updated.IsSuccess);
        Assert.Equal("Sara H.", updated.Value.Name);
        Assert.Equal(nameof(TaxNumberStatus.Verified), updated.Value.TaxNumberStatus);
        Assert.Empty(_verifier.Asked);
    }

    [Fact]
    public async Task An_update_that_changes_the_number_asks_and_a_refusal_keeps_the_old_one()
    {
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Valid, "Registry Name LLC");
        var created = await Create("300123456700003");
        var saves = _unitOfWork.Saves;
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Invalid);

        var updated = await Update(created.Value, "300123456789000");

        Assert.Equal(SalesErrorCodes.Customer.TaxNumber.Rejected.Code, Assert.Single(updated.Errors).Code);
        Assert.Equal(saves, _unitOfWork.Saves);
        var stored = Assert.Single(_customers.Added);
        Assert.Equal("300123456700003", stored.TaxNumber);
        Assert.Equal(TaxNumberStatus.Verified, stored.TaxNumberStatus);
    }

    [Fact]
    public async Task An_update_that_removes_the_number_clears_it_without_asking()
    {
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Valid, "Registry Name LLC");
        var created = await Create("300123456700003");
        _verifier.Asked.Clear();

        var updated = await Update(created.Value, null);

        Assert.True(updated.IsSuccess);
        Assert.Null(updated.Value.TaxNumber);
        Assert.Null(updated.Value.TaxNumberStatus);
        Assert.Null(updated.Value.VerifiedLegalName);
        Assert.Empty(_verifier.Asked);
    }

    private Task<Result<CustomerDto>> Create(string? taxNumber, CustomerOptions? options = null) =>
        new CreateCustomerCommandHandler(_customers, new NoWarehouses(), _unitOfWork, new FixedClock(), _verifier, options ?? new CustomerOptions(), _crm)
            .Handle(new CreateCustomerCommand("Sara Hassan", "sara@example.com", "+966 500 000 000", null, taxNumber), CancellationToken.None);

    private Task<Result<CustomerDto>> Update(CustomerDto customer, string? taxNumber, string? name = null, string? phone = null) =>
        new UpdateCustomerCommandHandler(_customers, new NoWarehouses(), _unitOfWork, new FixedClock(), new NoCache(), _verifier, new CustomerOptions(), _crm)
            .Handle(
                new UpdateCustomerCommand(customer.Id, name ?? customer.Name, customer.Email, phone ?? customer.Phone, null, customer.Version, taxNumber),
                CancellationToken.None);

    // ---- flow 2 (phase I4): a verified customer goes to the partner CRM once per change of what the CRM keeps ----

    [Fact]
    public async Task A_new_customer_with_a_verified_number_is_sent_to_the_CRM_once()
    {
        var created = await Create("300123456700003");

        Assert.True(created.IsSuccess);
        var sent = Assert.Single(_crm.Sent);
        Assert.Equal(created.Value.Id, sent.Id.Value);
        Assert.Equal(1, _unitOfWork.Saves);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("300123456789000")]
    public async Task A_customer_without_a_verified_number_or_not_saved_is_not_sent(string? taxNumber)
    {
        _verifier.Answer = taxNumber is null ? _verifier.Answer : new TaxNumberCheck(TaxNumberCheckOutcome.Invalid);

        await Create(taxNumber);

        Assert.Empty(_crm.Sent);
    }

    [Fact]
    public async Task An_unverified_number_with_verification_off_is_not_sent()
    {
        var created = await Create("300123456700003", new CustomerOptions { TaxNumberVerification = TaxNumberVerification.Off });

        Assert.Equal("Unverified", created.Value.TaxNumberStatus);
        Assert.Empty(_crm.Sent);
    }

    [Fact]
    public async Task An_update_is_sent_only_when_it_changes_what_the_CRM_keeps()
    {
        var created = await Create("300123456700003");
        _crm.Sent.Clear();

        var samePhoneOnly = await Update(created.Value, "300123456700003", phone: "+966 511 111 111");
        Assert.True(samePhoneOnly.IsSuccess);
        Assert.Empty(_crm.Sent);

        var renamed = await Update(samePhoneOnly.Value, "300123456700003", name: "Sara H. Trading");
        Assert.True(renamed.IsSuccess);
        Assert.Single(_crm.Sent);

        var removed = await Update(renamed.Value, null);
        Assert.True(removed.IsSuccess);
        Assert.Single(_crm.Sent);
    }

    [Fact]
    public async Task A_refused_update_sends_nothing()
    {
        var created = await Create("300123456700003");
        _crm.Sent.Clear();
        _verifier.Answer = new TaxNumberCheck(TaxNumberCheckOutcome.Unavailable, ErrorId: "E1");

        var updated = await Update(created.Value, "300123456700011", name: "Changed Name");

        Assert.True(updated.IsFailure);
        Assert.Empty(_crm.Sent);
    }

    private sealed class FakeCrm : ICrmCustomerSync
    {
        public List<Customer> Sent { get; } = [];

        public Task EnqueueUpsertAsync(Customer customer, CancellationToken cancellationToken)
        {
            Sent.Add(customer);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeVerifier : ITaxNumberVerifier
    {
        public TaxNumberCheck Answer { get; set; } = new(TaxNumberCheckOutcome.Valid, "Registry Name LLC");

        public List<string> Asked { get; } = [];

        public Task<TaxNumberCheck> VerifyAsync(string taxNumber, CancellationToken cancellationToken)
        {
            Asked.Add(taxNumber);
            return Task.FromResult(Answer);
        }
    }

    private sealed class FakeCustomers : ICustomerRepository
    {
        public List<Customer> Added { get; } = [];

        public bool EmailTaken { get; set; }

        public Task<Customer?> GetByIdAsync(CustomerId id, CancellationToken cancellationToken) =>
            Task.FromResult(Added.SingleOrDefault(c => c.Id == id));

        public Task<bool> EmailExistsAsync(Email email, CustomerId? excludeId, CancellationToken cancellationToken) =>
            Task.FromResult(EmailTaken);

        public Task<IReadOnlyList<Customer>> ListByTaxNumberAsync(string taxNumber, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Customer>>([.. Added.Where(c => c.TaxNumber == taxNumber)]);

        public void Add(Customer customer) => Added.Add(customer);

        public void Remove(Customer customer) => Added.Remove(customer);
    }

    private sealed class NoWarehouses : IWarehouseRepository
    {
        public Task<Warehouse?> GetByIdAsync(WarehouseId id, CancellationToken cancellationToken) => Task.FromResult<Warehouse?>(null);

        public void Add(Warehouse warehouse) => throw new NotSupportedException();
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }

    private sealed class NoCache : ICacheInvalidator
    {
        public Task InvalidateAsync(params string[] tags) => Task.CompletedTask;
    }

    private sealed class FixedClock : IClock
    {
        public DateTime UtcNow => Now;
    }
}
