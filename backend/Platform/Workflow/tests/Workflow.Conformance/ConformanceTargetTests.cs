namespace Workflow.Conformance;

/// <summary>The kit's own plumbing, checked without a deployment: how it reads where to point.</summary>
public class ConformanceTargetTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Without_an_address_the_kit_has_no_target(string? url) =>
        Assert.Null(ConformanceTarget.From(url, token: null));

    [Theory]
    [InlineData("localhost:5067")]
    [InlineData("/api/workflow")]
    [InlineData("ftp://host/workflow")]
    public void The_address_must_be_absolute_http_or_https(string url)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => ConformanceTarget.From(url, token: null));

        Assert.Contains(ConformanceTarget.UrlVariable, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://localhost:5067", "http://localhost:5067/health")]
    [InlineData("http://localhost:5067/", "http://localhost:5067/health")]
    [InlineData("https://host/api/workflow", "https://host/api/workflow/health")]
    [InlineData(" https://host/api/workflow/ ", "https://host/api/workflow/health")]
    public void A_path_is_resolved_under_the_base_address(string url, string health)
    {
        var target = ConformanceTarget.From(url, token: null);

        Assert.NotNull(target);
        Assert.Equal(new Uri(health), new Uri(target.BaseAddress, "health"));
    }

    [Fact]
    public void The_token_goes_out_as_a_bearer_header()
    {
        using var client = ConformanceTarget.From("http://localhost:5067", " abc ")!.CreateClient();

        Assert.Equal("Bearer", client.DefaultRequestHeaders.Authorization?.Scheme);
        Assert.Equal("abc", client.DefaultRequestHeaders.Authorization?.Parameter);
    }

    [Fact]
    public void Without_a_token_no_header_is_sent()
    {
        using var client = ConformanceTarget.From("http://localhost:5067", token: "  ")!.CreateClient();

        Assert.Null(client.DefaultRequestHeaders.Authorization);
    }
}
