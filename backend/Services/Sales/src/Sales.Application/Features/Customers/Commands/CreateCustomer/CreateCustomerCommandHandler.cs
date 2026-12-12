using BB.Domain;
using Sales.Application.Abstractions;
using Sales.Domain.Customers;
using Sales.Domain.Warehouses;

namespace Sales.Application.Features.Customers.Commands.CreateCustomer;

/// <summary>
/// Handles <see cref="CreateCustomerCommand"/>: validates through the aggregate, checks the default warehouse
/// (against Sales' Kafka-fed copy) and email uniqueness, then a tax number with the registry (<see cref="TaxNumberRule"/>,
/// waiting for the answer), saves. Nothing is saved when any step fails. A customer saved with a verified tax number is
/// also sent to the partner CRM (<see cref="CrmSyncRule"/>, async, in the same transaction).
/// </summary>
public sealed class CreateCustomerCommandHandler(
    ICustomerRepository customers, IWarehouseRepository warehouses, IUnitOfWork unitOfWork, IClock clock,
    ITaxNumberVerifier taxNumbers, CustomerOptions options, ICrmCustomerSync crm)
{
    public async Task<Result<CustomerDto>> Handle(CreateCustomerCommand command, CancellationToken cancellationToken)
    {
        var warehouseId = command.DefaultWarehouseId is { } id ? new WarehouseId(id) : (WarehouseId?)null;
        var created = Customer.Create(command.Name, command.Email, command.Phone, warehouseId, clock.UtcNow);
        var taxNumber = Customer.NormalizeTaxNumber(command.TaxNumber);
        var warehouse = await DefaultWarehouseRule.CheckAsync(warehouses, command.DefaultWarehouseId, currentId: null, cancellationToken);
        if (created.IsFailure || warehouse.IsFailure || taxNumber.IsFailure)
        {
            return Result.Failure<CustomerDto>([.. created.Errors, .. warehouse.Errors, .. taxNumber.Errors]);
        }

        var customer = created.Value;
        if (await customers.EmailExistsAsync(customer.Email, excludeId: null, cancellationToken))
        {
            return CustomerErrors.EmailTaken;
        }

        // Last, after every local check: the registry is asked only for a customer that would otherwise be saved.
        var verified = await TaxNumberRule.ApplyAsync(customer, taxNumber.Value, taxNumbers, options, clock.UtcNow, cancellationToken);
        if (verified.IsFailure)
        {
            return Result.Failure<CustomerDto>([.. verified.Errors]);
        }

        customers.Add(customer);
        await CrmSyncRule.ApplyAsync(before: null, customer, crm, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return customer.ToDto(warehouse.Value);
    }
}
