using BB.Grpc.Server;
using Microsoft.Extensions.Configuration;

namespace BB.Grpc.Tests;

/// <summary>The REST/health port keeps the address it had before the gRPC port was added (docs/plans/INTEGRATION-PLAN.md §5.2).</summary>
public sealed class ServerSetupTests
{
    [Theory]
    [InlineData("http://localhost:5087", null, "http://localhost:5087")]
    [InlineData(null, "8080", "http://*:8080")]
    [InlineData("http://+:80;http://localhost:5000", "8080", "http://+:80|http://localhost:5000")]
    [InlineData(null, null, "http://localhost:5000")]
    public void The_configured_HTTP_addresses_are_kept(string? urls, string? httpPorts, string expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = urls,
            ["http_ports"] = httpPorts,
        }).Build();

        Assert.Equal(expected.Split('|'), GrpcServerExtensions.ConfiguredAddresses(configuration));
    }

    [Fact]
    public void The_gRPC_host_pattern_is_the_gRPC_port() =>
        Assert.Equal("*:8081", GrpcServerExtensions.GrpcHost(new GrpcServerOptions()));
}
