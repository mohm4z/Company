using System.Diagnostics;
using System.Text.Json;
using BB.Observability.Errors;
using BB.Observability.Logging;
using BB.Observability.Tests.Support;
using Elastic.CommonSchema.Serilog;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog.Events;

namespace BB.Observability.Tests;

/// <summary>docs/plans/LOGGING-PLAN.md §7 "Background jobs": a run is its own trace, with <c>labels.job</c>.</summary>
public class BackgroundRunTests
{
    [Fact]
    public async Task A_run_is_a_new_trace_with_the_job_label()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink, serviceName: "audit");
        var logger = app.Services.GetRequiredService<ILogger<BackgroundRunTests>>();

        string firstTrace;
        using (var ambient = new Activity("host start").Start())
        {
            using (var run = BackgroundRun.Start(logger, "audit-retention"))
            {
                firstTrace = run.TraceId.ToHexString();
                Assert.NotEqual(ambient.TraceId, run.TraceId);
                logger.LogInformation("Audit retention deleted {Count} records", 3);
            }

            // The previous activity is current again.
            Assert.Same(ambient, Activity.Current);
        }

        using (var second = BackgroundRun.Start(logger, "audit-retention"))
        {
            Assert.NotEqual(firstTrace, second.TraceId.ToHexString());
        }

        var line = Assert.Single(sink.Events, e => e.MessageTemplate.Text == "Audit retention deleted {Count} records");
        Assert.Equal(firstTrace, CapturingSink.Scalar(line, LogFields.TraceId));
        var document = Ecs(line);
        Assert.Equal("audit-retention", document.GetProperty("labels").GetProperty("job").GetString());
        Assert.Equal(firstTrace, document.GetProperty("trace.id").GetString());
    }

    [Fact]
    public async Task A_failed_run_is_logged_once_with_an_error_id()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink, serviceName: "audit");
        var logger = app.Services.GetRequiredService<ILogger<BackgroundRunTests>>();

        ErrorId first, second;
        string trace;
        using (var run = BackgroundRun.Start(logger, "audit-retention"))
        {
            trace = run.TraceId.ToHexString();
            first = run.Fail(new InvalidOperationException("ORA-12541: no listener"), "it runs again at the next interval");
            second = run.Fail(new InvalidOperationException("again"), "ignored");
            Assert.Equal(first, run.Failure);
        }

        Assert.Equal(first, second);
        var error = Assert.Single(sink.Events, e => e.Level == LogEventLevel.Error);
        Assert.Equal("Run of audit-retention failed; it runs again at the next interval", error.RenderMessage().Replace("\"", "", StringComparison.Ordinal));
        var document = Ecs(error);
        Assert.Equal(first.Value, document.GetProperty("error").GetProperty("id").GetString());
        Assert.Equal("System.InvalidOperationException", document.GetProperty("error").GetProperty("type").GetString());
        Assert.Equal("audit-retention", document.GetProperty("labels").GetProperty("job").GetString());
        Assert.Equal(trace, document.GetProperty("trace.id").GetString());
        // labels.job once, not also as labels.Job.
        Assert.False(document.GetProperty("labels").TryGetProperty("Job", out _));
    }

    [Fact]
    public async Task Kafka_fields_are_labels()
    {
        var sink = new CapturingSink();
        await using var app = await TestService.StartAsync(sink, serviceName: "sales");
        var logger = app.Services.GetRequiredService<ILogger<BackgroundRunTests>>();

        using (logger.BeginScope(new Dictionary<string, object>
        {
            [LogFields.KafkaTopic] = "inventory.warehouses.v1",
            [LogFields.KafkaPartition] = "2",
            [LogFields.KafkaOffset] = "41",
            [LogFields.MessageId] = "6f1c2b8e-1b9a-4a57-9d0e-3c1f7b5a2d41",
            [LogFields.EventType] = "WarehouseUpdated",
        }))
        {
            logger.LogInformation("Consumed it");
        }

        var labels = Ecs(Assert.Single(sink.Events, e => e.MessageTemplate.Text == "Consumed it")).GetProperty("labels");
        Assert.Equal("inventory.warehouses.v1", labels.GetProperty("kafka_topic").GetString());
        Assert.Equal("2", labels.GetProperty("kafka_partition").GetString());
        Assert.Equal("41", labels.GetProperty("kafka_offset").GetString());
        Assert.Equal("6f1c2b8e-1b9a-4a57-9d0e-3c1f7b5a2d41", labels.GetProperty("message_id").GetString());
        Assert.Equal("WarehouseUpdated", labels.GetProperty("event_type").GetString());
    }

    private static JsonElement Ecs(LogEvent logEvent)
    {
        var writer = new StringWriter();
        new EcsTextFormatter<PlatformLogDocument>(EcsFormatting.Configuration()).Format(logEvent, writer);
        return JsonDocument.Parse(writer.ToString()).RootElement;
    }
}
