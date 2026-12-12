using BB.Domain;
using BB.Domain.Errors;

namespace ErrorCatalog.Tests;

/// <summary>
/// The <c>BB.Domain</c> error model the generated definitions use (docs/plans/ERROR-HANDLING-PLAN.md §4.4). BB.Domain
/// has no test project of its own; its error model is tested here, next to the tool that generates its definitions.
/// </summary>
public sealed class ErrorCodeTests
{
    private static readonly ErrorCode TooLong = new("VAL-SAL-0002", "Customer.Name.TooLong", ErrorType.Validation, "Name",
        "Name can be at most {max} characters, you sent {length}.", ["max", "length"]);

    [Fact]
    public void ToError_carries_code_name_kind_field_and_message()
    {
        var error = PlatformErrorCodes.Concurrency.Conflict.ToError();

        Assert.Equal("SYS-PLT-0002", error.Code);
        Assert.Equal("Concurrency.Conflict", error.Name);
        Assert.Equal(ErrorType.Conflict, error.Type);
        Assert.Null(error.Field);
        Assert.Equal(PlatformErrorCodes.Concurrency.Conflict.Message, error.Message);
        Assert.Empty(error.Params);
    }

    [Fact]
    public void ToError_uses_the_default_field_unless_given_another()
    {
        Assert.Equal("Version", PlatformErrorCodes.Concurrency.VersionRequired.ToError().Field);
        Assert.Equal("version", PlatformErrorCodes.Concurrency.VersionRequired.ToError("version").Field);
    }

    [Fact]
    public void ToError_fills_the_placeholders_with_invariant_values_in_catalog_order()
    {
        var error = TooLong.ToError(("length", 1234), ("max", 200));

        Assert.Equal("Name can be at most 200 characters, you sent 1234.", error.Message);
        Assert.Equal(["max", "length"], error.Params.Keys);
        Assert.Equal(200, error.Params["max"]);
    }

    [Fact]
    public void ToError_refuses_a_missing_unknown_or_repeated_placeholder()
    {
        Assert.Throws<ArgumentException>(() => TooLong.ToError(("max", 200)));
        Assert.Throws<ArgumentException>(() => TooLong.ToError(("max", 200), ("length", 3), ("min", 1)));
        Assert.Throws<ArgumentException>(() => TooLong.ToError(("max", 200), ("max", 300), ("length", 3)));
    }

    [Fact]
    public void Errors_with_the_same_params_are_equal()
    {
        Assert.Equal(TooLong.ToError(("max", 200), ("length", 3)), TooLong.ToError(("length", 3), ("max", 200)));
        Assert.NotEqual(TooLong.ToError(("max", 200), ("length", 3)), TooLong.ToError(("max", 200), ("length", 4)));
        Assert.Equal(PlatformErrorCodes.Unexpected.ToError(), PlatformErrorCodes.Unexpected.ToError());
    }

    [Fact]
    public void The_string_factories_still_work_until_every_code_is_in_a_catalog()
    {
        var error = Error.Conflict("Customer.Email.Taken", "Taken.", "Email");

        Assert.Null(error.Name);
        Assert.Empty(error.Params);
        Assert.Equal(new Error("Customer.Email.Taken", "Taken.", ErrorType.Conflict, "Email"), error);
    }
}
