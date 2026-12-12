using Integration.Domain.Bindings;
using Integration.Domain.Connections;
using Integration.Domain.Connections.Enums;
using Integration.Domain.Shared;

namespace Integration.Domain.Tests;

public sealed class ConnectionTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    private static Connection NewConnection() =>
        Connection.Create("mockpartner", "mockpartner", "Mock partner", """{"baseUrl":"http://localhost:5099"}""", true, Now, "system:integration").Value;

    [Theory]
    [InlineData("mockpartner")]
    [InlineData("wathq.prod-1")]
    [InlineData("a")]
    public void Valid_ids_are_accepted(string id) => Assert.True(Ids.IsValid(id));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Mock")]
    [InlineData("1abc")]
    [InlineData("a b")]
    [InlineData("a_b")]
    public void Invalid_ids_are_refused(string? id) => Assert.False(Ids.IsValid(id));

    [Fact]
    public void Ids_longer_than_the_limit_are_refused() => Assert.False(Ids.IsValid(new string('a', Ids.MaxLength + 1)));

    [Fact]
    public void Create_reports_every_problem()
    {
        var result = Connection.Create("Bad Id", "mockpartner", " ", " ", true, Now, "u");

        Assert.True(result.IsFailure);
        Assert.Contains(ConnectionErrors.IdInvalid, result.Errors);
        Assert.Contains(ConnectionErrors.NameRequired, result.Errors);
        Assert.Contains(ConnectionErrors.SettingsRequired, result.Errors);
    }

    [Fact]
    public void A_new_connection_starts_at_version_1()
    {
        var connection = NewConnection();

        Assert.Equal(1, connection.Version);
        Assert.True(connection.Enabled);
        Assert.Equal(Now, connection.CreatedAtUtc);
    }

    [Fact]
    public void Enable_and_disable_change_the_version_only_when_the_state_changes()
    {
        var connection = NewConnection();

        Assert.False(connection.SetEnabled(true, Now, "u"));
        Assert.Equal(1, connection.Version);

        Assert.True(connection.SetEnabled(false, Now.AddMinutes(1), "u2"));
        Assert.False(connection.Enabled);
        Assert.Equal(2, connection.Version);
        Assert.Equal("u2", connection.ChangedBy);
    }

    [Fact]
    public void Changing_settings_keeps_the_name_and_log_level_when_not_given()
    {
        var connection = NewConnection();

        var result = connection.ChangeSettings("""{"baseUrl":"http://mockpartner:8080"}""", null, null, Now, "u");

        Assert.True(result.IsSuccess);
        Assert.Equal("Mock partner", connection.Name);
        Assert.Equal(CallLogLevel.Metadata, connection.LogLevel);
        Assert.Equal(2, connection.Version);
    }

    [Fact]
    public void Changing_settings_with_a_blank_name_fails_and_changes_nothing()
    {
        var connection = NewConnection();

        var result = connection.ChangeSettings("{}", "  ", CallLogLevel.Masked, Now, "u");

        Assert.True(result.IsFailure);
        Assert.Equal(1, connection.Version);
        Assert.Equal(CallLogLevel.Metadata, connection.LogLevel);
    }

    [Fact]
    public void A_policy_defaults_to_the_code_defaults_and_is_replaced_in_place()
    {
        var connection = NewConnection();
        Assert.Equal(PolicyValues.Default, connection.PolicyFor("party-verification.verify"));

        var first = PolicyValues.Default with { TimeoutMs = 5_000 };
        var second = PolicyValues.Default with { TimeoutMs = 3_000, Ordered = false };
        Assert.True(connection.SetPolicy("party-verification.verify", first, Now, "u").IsSuccess);
        Assert.True(connection.SetPolicy("party-verification.verify", second, Now, "u").IsSuccess);

        Assert.Single(connection.Policies);
        Assert.Equal(second, connection.PolicyFor("party-verification.verify"));
        Assert.Equal(3, connection.Version);
    }

    [Fact]
    public void An_invalid_policy_is_refused_and_changes_nothing()
    {
        var connection = NewConnection();

        var result = connection.SetPolicy("party-verification.verify", PolicyValues.Default with { TimeoutMs = 10 }, Now, "u");

        Assert.True(result.IsFailure);
        Assert.Empty(connection.Policies);
        Assert.Equal(1, connection.Version);
    }

    [Fact]
    public void A_secret_change_counts_as_a_change_of_the_connection()
    {
        var connection = NewConnection();

        connection.SecretChanged(Now, "u");

        Assert.Equal(2, connection.Version);
    }

    [Fact]
    public void A_binding_changes_only_when_something_differs()
    {
        var binding = Binding.Create("party-verification", "mockpartner", true, Now, "u");

        Assert.False(binding.Change("mockpartner", true, Now, "u"));
        Assert.Equal(1, binding.Version);
        Assert.True(binding.Change("other", true, Now, "u"));
        Assert.Equal("other", binding.ConnectionId);
        Assert.Equal(2, binding.Version);
        Assert.Equal("party-verification", binding.CapabilityId);
    }
}
