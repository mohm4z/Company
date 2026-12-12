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
    public void An_error_can_be_made_only_from_a_definition()
    {
        // Plan D8 (phase E4): no public constructor and no string factory, so outside BB.Domain the only way to an Error is
        // a generated ErrorCode's ToError(...).
        Assert.Empty(typeof(Error).GetConstructors());
        Assert.DoesNotContain(
            typeof(Error).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static),
            method => method.ReturnType == typeof(Error));
    }

    [Theory]
    [InlineData(nameof(Error.Code))]
    [InlineData(nameof(Error.Type))]
    [InlineData(nameof(Error.Name))]
    public void Code_kind_and_name_cannot_be_changed_outside_the_building_block(string property)
    {
        var setter = typeof(Error).GetProperty(property)!.SetMethod;

        Assert.NotNull(setter);
        Assert.False(setter.IsPublic, $"{property} has a public setter: `with {{ {property} = ... }}` would make a code that is not in a catalog.");
    }

    [Fact]
    public void A_site_may_change_message_field_error_id_and_params_but_keeps_the_definition()
    {
        var error = TooLong.ToError(("max", 200), ("length", 3)) with { Message = "More precise.", Field = "LegalName", ErrorId = "AB12-CD34" };

        Assert.Equal((TooLong.Code, TooLong.Name, TooLong.Kind), (error.Code, error.Name, error.Type));
        Assert.Equal(("More precise.", "LegalName", "AB12-CD34"), (error.Message, error.Field, error.ErrorId));
    }
}
