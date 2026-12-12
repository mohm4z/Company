using System.ComponentModel;
using BB.Application.Paging;
using BB.Domain;
using BB.Web;
using BB.Web.Idempotency;
using Microsoft.AspNetCore.Http.HttpResults;
using Platform.Authorization.Client.Enforcement;
using Sales.Api.Requests;
using Sales.Application.Features.Customers;
using Sales.Application.Features.Customers.Commands.CreateCustomer;
using Sales.Application.Features.Customers.Commands.DeleteCustomer;
using Sales.Application.Features.Customers.Commands.UpdateCustomer;
using Sales.Application.Features.Customers.Queries.GetCustomerById;
using Sales.Application.Features.Customers.Queries.ListCustomers;
using Sales.Application.Permissions;
using Sales.Domain.Errors;

namespace Sales.Api.Endpoints.Customers;

/// <summary>HTTP surface of the Customers feature. Thin: binds input, calls the use-case handler, maps the result.</summary>
public static class CustomerEndpoints
{
    // Reads need Sales.Customers.View (or Manage: who may change may also read), changes Sales.Customers.Manage (docs/plans/AUTH-PLAN.md §7).
    public static IEndpointRouteBuilder MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/customers").WithTags("Customers");

        group.MapGet("/", ListCustomers)
            .WithName("ListCustomers")
            .WithSummary("List customers")
            .WithDescription("One page of customers ordered by name (case-insensitive), then email. `search` matches the start of the name or "
                + "email (case-insensitive) or of the phone. Pass the response's `nextCursor` as `cursor` for the next page "
                + "(null on the last page). `totalCount` is filled only with `includeTotal=true`: ask for it once per search, "
                + "not on every page. 400: the cursor is not valid.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .RequirePermission(SalesPermissions.CustomersView, SalesPermissions.CustomersManage);

        group.MapGet("/{id:guid}", GetCustomerById)
            .WithName("GetCustomerById")
            .WithSummary("Get a customer")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(SalesPermissions.CustomersView, SalesPermissions.CustomersManage);

        group.MapPost("/", CreateCustomer)
            .WithIdempotency()
            .WithName("CreateCustomer")
            .WithSummary("Create a customer")
            .WithDescription("Name, email and phone are required. The email is stored lower-case and must be unique. "
                + "`defaultWarehouseId` is optional and must be an active warehouse from GET /warehouses. "
                + "`taxNumber` is optional; when given it is checked with the tax registry (through Integration) and the request "
                + "waits for the answer, then it is stored Verified with the registry's legal name. "
                + "400: invalid fields (`errors` is keyed by field). 409: the email is already used "
                + $"({Described(SalesErrorCodes.Customer.Email.Taken)}). 422: the registry does not know the tax number "
                + $"(`errors.TaxNumber`, {Described(SalesErrorCodes.Customer.TaxNumber.Rejected)}). 503: the registry could not be asked "
                + $"({Described(SalesErrorCodes.Customer.TaxNumber.VerificationUnavailable)} or "
                + $"{Described(SalesErrorCodes.Customer.TaxNumber.VerificationTimedOut)}, with `errorId`). "
                + "Nothing is saved on any error.")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(SalesPermissions.CustomersManage);

        group.MapPut("/{id:guid}", UpdateCustomer)
            .WithName("UpdateCustomer")
            .WithSummary("Update a customer")
            .WithDescription("Replaces name, email, phone, default warehouse and tax number. Same rules as create; the tax number is "
                + "checked with the registry only when it is new or changed (an unchanged one keeps its status).")
            .ProducesValidationProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesValidationProblem(StatusCodes.Status409Conflict)
            .ProducesValidationProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .RequirePermission(SalesPermissions.CustomersManage);

        group.MapDelete("/{id:guid}", DeleteCustomer)
            .WithName("DeleteCustomer")
            .WithSummary("Delete a customer")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .RequirePermission(SalesPermissions.CustomersManage);

        return app;
    }

    private static async Task<Results<Ok<CursorPage<CustomerDto>>, ProblemHttpResult>> ListCustomers(
        [Description("Start of the name, email or phone to look for.")] string? search,
        [Description("The previous page's nextCursor; omit for the first page.")] string? cursor,
        [Description("Rows per page, 1-100. Default 10.")] int? pageSize,
        [Description("Also count the matching customers (totalCount). Default false.")] bool? includeTotal,
        ListCustomersQueryHandler handler,
        CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new ListCustomersQuery(search, cursor, pageSize ?? 10, includeTotal ?? false), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<CustomerDto>, ProblemHttpResult>> GetCustomerById(
        [Description("Customer id.")] Guid id, GetCustomerByIdQueryHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new GetCustomerByIdQuery(id), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<Created<CustomerDto>, ProblemHttpResult>> CreateCustomer(
        CustomerRequest request, CreateCustomerCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new CreateCustomerCommand(request.Name, request.Email, request.Phone, request.DefaultWarehouseId, request.TaxNumber), cancellationToken);
        return result.IsSuccess ? TypedResults.Created($"/customers/{result.Value.Id}", result.Value) : result.ToProblem();
    }

    private static async Task<Results<Ok<CustomerDto>, ProblemHttpResult>> UpdateCustomer(
        [Description("Customer id.")] Guid id, CustomerRequest request, UpdateCustomerCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new UpdateCustomerCommand(id, request.Name, request.Email, request.Phone, request.DefaultWarehouseId, request.Version, request.TaxNumber), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : result.ToProblem();
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteCustomer(
        [Description("Customer id.")] Guid id, DeleteCustomerCommandHandler handler, CancellationToken cancellationToken)
    {
        var result = await handler.Handle(new DeleteCustomerCommand(id), cancellationToken);
        return result.IsSuccess ? TypedResults.NoContent() : result.ToProblem();
    }

    /// <summary>How the API document names a code: the numbered code and its name, from the catalog definition.</summary>
    private static string Described(ErrorCode code) => $"code `{code.Code}` `{code.Name}`";
}
