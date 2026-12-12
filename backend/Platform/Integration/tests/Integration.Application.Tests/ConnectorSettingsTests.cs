using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using Integration.Connectors.Abstractions;
using Integration.Connectors.Abstractions.Settings;
using Integration.Connectors.MockPartner;

namespace Integration.Application.Tests;

/// <summary>docs/plans/INTEGRATION-PLAN.md §6, §10, §14: one settings record gives the JSON Schema and the server-side checks.</summary>
public sealed class ConnectorSettingsTests
{
    public enum Region
    {
        Riyadh,
        Jeddah,
    }

    [Description("Test settings")]
    public sealed record RetrySettings([property: Range(1, 10)] int MaxAttempts);

    public sealed record SampleSettings
    {
        [Required, Url, StringLength(100)]
        [Description("Vendor base URL")]
        public required string BaseUrl { get; init; }

        [RegularExpression("^[A-Z]{3}$")]
        public string? Currency { get; init; }

        public Region Region { get; init; } = Region.Riyadh;

        [Range(1, 60)]
        public int TimeoutSeconds { get; init; } = 10;

        public RetrySettings? Retry { get; init; }
    }

    private static readonly ConnectorDescriptor Sample = new()
    {
        Id = "sample",
        NameEn = "Sample",
        NameAr = "عينة",
        Vendor = "Test",
        Version = "1",
        Operations = ["party-verification.verify"],
        SettingsType = typeof(SampleSettings),
        AllowedHosts = ["api.vendor.example", "*.vendor.example"],
    };

    private static SettingsValidationResult Validate(string json, bool enforceHosts = false) =>
        ConnectorSettings.Validate(Sample, json, enforceHosts);

    [Fact]
    public void The_schema_carries_the_annotations()
    {
        var schema = SettingsSchema.For(typeof(SampleSettings));
        var baseUrl = schema["properties"]!["baseUrl"]!.AsObject();

        Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema["$schema"]!.GetValue<string>());
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.Contains("baseUrl", schema["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("uri", baseUrl["format"]!.GetValue<string>());
        Assert.Equal(100, baseUrl["maxLength"]!.GetValue<int>());
        Assert.Equal(1, baseUrl["minLength"]!.GetValue<int>());
        Assert.Equal("Vendor base URL", baseUrl["description"]!.GetValue<string>());
        Assert.Equal("^[A-Z]{3}$", schema["properties"]!["currency"]!["pattern"]!.GetValue<string>());
        Assert.Equal(60, schema["properties"]!["timeoutSeconds"]!["maximum"]!.GetValue<double>());
    }

    [Fact]
    public void For_returns_a_copy_the_caller_may_change()
    {
        var first = SettingsSchema.For(typeof(SampleSettings));
        first["properties"]!.AsObject().Remove("baseUrl");

        Assert.NotNull(SettingsSchema.For(typeof(SampleSettings))["properties"]!["baseUrl"]);
    }

    [Fact]
    public void Valid_settings_bind_and_come_back_canonical()
    {
        var result = Validate("""{ "baseUrl": "https://api.vendor.example/v1", "region": "Jeddah", "retry": { "maxAttempts": 3 } }""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var settings = Assert.IsType<SampleSettings>(result.Settings);
        Assert.Equal(Region.Jeddah, settings.Region);
        Assert.Equal(3, settings.Retry!.MaxAttempts);
        Assert.Equal(10, JsonNode.Parse(result.Json!)!["timeoutSeconds"]!.GetValue<int>());
    }

    public static TheoryData<string, string> Invalid() => new()
    {
        { """{ }""", "baseUrl" },
        { """{ "baseUrl": "" }""", "baseUrl" },
        { """{ "baseUrl": "ftp://api.vendor.example" }""", "baseUrl" },
        { """{ "baseUrl": "not a url" }""", "baseUrl" },
        { """{ "baseUrl": 12 }""", "baseUrl" },
        { """{ "baseUrl": "https://api.vendor.example", "extra": 1 }""", "extra" },
        { """{ "baseUrl": "https://api.vendor.example", "currency": "sar" }""", "currency" },
        { """{ "baseUrl": "https://api.vendor.example", "region": "Dammam" }""", "region" },
        { """{ "baseUrl": "https://api.vendor.example", "timeoutSeconds": 61 }""", "timeoutSeconds" },
        { """{ "baseUrl": "https://api.vendor.example", "timeoutSeconds": 1.5 }""", "timeoutSeconds" },
        { """{ "baseUrl": "https://api.vendor.example", "retry": { "maxAttempts": 0 } }""", "retry.maxAttempts" },
        { """{ "baseUrl": "https://api.vendor.example", "retry": { "other": 1 } }""", "retry.other" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_settings_name_the_field(string json, string field)
    {
        var result = Validate(json);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Field == field);
        Assert.Null(result.Settings);
    }

    [Fact]
    public void Error_messages_never_echo_the_value()
    {
        var result = Validate("""{ "baseUrl": "https://api.vendor.example", "currency": "TOPSECRET" }""");

        Assert.All(result.Errors, e => Assert.DoesNotContain("TOPSECRET", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Not_json_is_reported_as_a_whole() =>
        Assert.Contains(Validate("{ not json").Errors, e => e.Field.Length == 0);

    [Theory]
    [InlineData("https://api.vendor.example", true)]
    [InlineData("https://eu.vendor.example", true)]
    [InlineData("https://evil.example", false)]
    [InlineData("https://vendor.example.evil.example", false)]
    public void Outside_development_urls_must_point_to_an_allowed_host(string url, bool allowed)
    {
        var json = JsonSerializer.Serialize(new { baseUrl = url });

        Assert.Equal(allowed, Validate(json, enforceHosts: true).IsValid);
        Assert.True(Validate(json, enforceHosts: false).IsValid);
    }

    [Fact]
    public void The_mock_partner_settings_validate()
    {
        var descriptor = new MockPartnerConnector().Descriptor;

        Assert.True(ConnectorSettings.Validate(descriptor, """{"baseUrl":"http://mockpartner:8080"}""", true).IsValid);
        Assert.False(ConnectorSettings.Validate(descriptor, """{"baseUrl":"http://example.com"}""", true).IsValid);
    }
}
