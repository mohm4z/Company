using BB.Observability.BrowserErrors;
using BB.Observability.Logging;
using BB.Observability.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Serilog.Events;

namespace BB.Observability.Tests;

/// <summary>
/// docs/plans/LOGGING-PLAN.md §10 "Browser errors" (B5): the logger behind Web.Bff's <c>/bff/client-errors</c> writes
/// <c>web-frontend</c> documents with the same sinks and enrichers as the service. The endpoint itself and the document
/// fields are tested in Web.Bff.Tests (ClientErrorTests).
/// </summary>
public sealed class BrowserErrorLogTests
{
    [Fact]
    public void Browser_errors_go_to_the_web_frontend_data_stream()
    {
        var frontend = new ServiceInfo(BrowserErrorLog.ServiceName, BrowserErrorLog.UnknownVersion, "development", "host");

        Assert.Equal("logs-company.web_frontend-development", PlatformLoggerFactory.DataStream(frontend, new ElasticsearchLogOptions()).ToString());
    }

    [Fact]
    public async Task Documents_carry_the_frontend_service_and_version_and_the_service_keeps_its_own()
    {
        var sink = new CapturingSink();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration["Observability:Elasticsearch:Enabled"] = "false";
        builder.AddPlatformObservability("web-bff", logger => logger.WriteTo.Sink(sink));
        builder.AddBrowserErrorLog();
        await using var app = builder.Build();

        app.Services.GetRequiredService<IBrowserErrorLog>().Write(new BrowserErrorReport
        {
            ErrorId = "Q4MZ-81RD",
            Kind = "uncaught",
            Message = "boom",
        });
        app.Services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>().CreateLogger("Test").LogServiceLine();

        var browser = Assert.Single(sink.Events, e => CapturingSink.Scalar(e, LogFields.ServiceName) == "web-frontend");
        Assert.Equal(LogEventLevel.Error, browser.Level);
        Assert.Equal(BrowserErrorLog.UnknownVersion, CapturingSink.Scalar(browser, LogFields.ServiceVersion));
        Assert.Equal("Browser error Q4MZ-81RD (uncaught) on (unknown page): boom", EcsFormatting.RenderLiteral(browser));
        var service = Assert.Single(sink.Events, e => CapturingSink.Scalar(e, "SourceContext") == "Test");
        Assert.Equal("web-bff", CapturingSink.Scalar(service, LogFields.ServiceName));
    }

    [Fact]
    public void Each_document_keeps_its_own_service_when_two_services_log_in_one_process()
    {
        // Elastic.CommonSchema caches one Service object for every document; the Elasticsearch sink serializes later,
        // in batches. Seen in the L5 demo: a web-frontend document stored with web-bff's name and version.
        static LogEvent Event(string service, string version) => new(
            DateTimeOffset.Now,
            LogEventLevel.Error,
            exception: null,
            new Serilog.Parsing.MessageTemplateParser().Parse("x"),
            [
                new LogEventProperty(LogFields.ServiceName, new ScalarValue(service)),
                new LogEventProperty(LogFields.ServiceVersion, new ScalarValue(version)),
                new LogEventProperty(LogFields.ServiceEnvironment, new ScalarValue("development")),
            ]);

        var browser = Elastic.CommonSchema.Serilog.LogEventConverter.ConvertToEcs(Event("web-frontend", "0.0.0+7438c48"), EcsFormatting.Configuration());
        var gateway = Elastic.CommonSchema.Serilog.LogEventConverter.ConvertToEcs(Event("web-bff", "1.0.0+b720684"), EcsFormatting.Configuration());

        var json = System.Text.Json.JsonSerializer.Serialize(browser);
        var service = System.Text.Json.JsonDocument.Parse(json).RootElement.GetProperty("service");
        Assert.Equal("web-frontend", service.GetProperty("name").GetString());
        Assert.Equal("0.0.0+7438c48", service.GetProperty("version").GetString());
        Assert.Equal("development", service.GetProperty("environment").GetString());
        Assert.Equal("web-bff", gateway.Service?.Name);
    }

    [Fact]
    public void Needs_AddPlatformObservability_first()
    {
        var builder = WebApplication.CreateBuilder();

        Assert.Throws<InvalidOperationException>(() => builder.AddBrowserErrorLog());
    }
}

internal static partial class BrowserErrorLogTestLog
{
    [Microsoft.Extensions.Logging.LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Warning, Message = "A line of the service itself")]
    public static partial void LogServiceLine(this Microsoft.Extensions.Logging.ILogger logger);
}
