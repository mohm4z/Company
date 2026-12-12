using System.ComponentModel.DataAnnotations;
using BB.Jobs.Definitions;
using BB.Jobs.Execution;
using BB.Jobs.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BB.Jobs.Diagnostics;

/// <summary>Input of <c>&lt;service&gt;.diagnostics.fail</c>.</summary>
/// <param name="FailTimes">
/// Attempts that fail before one succeeds: attempts 1 to <paramref name="FailTimes"/> fail, the next one succeeds. With
/// the definition's two automatic retries, 3 (the default) ends <b>Failed</b> and an operator retry then succeeds; 1 or 2
/// succeed on an automatic retry; 0 succeeds at once.
/// </param>
/// <param name="Message">The failure message shown to operators (it is the operator's own text, so it is safe to show).</param>
/// <param name="DurationSeconds">Seconds of work (progress every second) before the attempt fails or succeeds.</param>
public sealed record DiagnosticFailInput(
    [property: Range(0, 20)] int FailTimes = 3,
    [property: StringLength(200)] string? Message = null,
    [property: Range(0, 600)] int DurationSeconds = 0);

/// <summary>
/// <c>&lt;service&gt;.diagnostics.fail</c> (docs/plans/BACKGROUND-JOBS-PLAN.md J8): fails on purpose, so the failure path can be
/// checked end to end in a real worker (error id and trace id on the run, automatic retries, the Failed state, the
/// operator's Retry, then Succeeded), and, with <see cref="DiagnosticFailInput.DurationSeconds"/>, a long run to stop a
/// pod under. It changes no data. Registered only where <see cref="JobDiagnostics.IsEnabled"/> allows it, never in
/// Production.
/// </summary>
internal sealed partial class DiagnosticFailJob(ILogger<DiagnosticFailJob> logger) : IJob<DiagnosticFailInput>
{
    public const string Step = "working";

    public async Task ExecuteAsync(DiagnosticFailInput input, JobContext context, CancellationToken cancellationToken)
    {
        for (var second = 0; second < input.DurationSeconds; second++)
        {
            await context.ReportProgressAsync(Step, second, input.DurationSeconds, cancellationToken: cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }

        await context.ReportProgressAsync(Step, input.DurationSeconds, input.DurationSeconds, flush: true, cancellationToken: cancellationToken);
        if (context.Attempt <= input.FailTimes)
        {
            var message = string.IsNullOrWhiteSpace(input.Message) ? "Diagnostic failure" : input.Message.Trim();
            throw new JobFailedException($"{message} (attempt {context.Attempt}; attempts 1-{input.FailTimes} fail on purpose).");
        }

        Succeeded(logger, context.Attempt, input.FailTimes);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information,
        Message = "Diagnostic job succeeded on attempt {Attempt} after {FailTimes} failures on purpose")]
    private static partial void Succeeded(ILogger logger, int attempt, int failTimes);
}

/// <summary>Where <c>&lt;service&gt;.diagnostics.fail</c> exists (<c>Jobs:Diagnostics:Enabled</c>).</summary>
public static class JobDiagnostics
{
    /// <summary>
    /// <b>Never in Production</b>: there <c>Jobs:Diagnostics:Enabled = true</c> stops the start, anything else leaves the
    /// job out. In Development it is on unless the setting is <c>false</c>; in any other environment (a test stage) only
    /// when the setting is <c>true</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Production with <c>Jobs:Diagnostics:Enabled = true</c>.</exception>
    public static bool IsEnabled(IHostEnvironment environment, JobDiagnosticsSettings settings)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(settings);
        if (environment.IsProduction())
        {
            return settings.Enabled == true
                ? throw new InvalidOperationException(
                    "Jobs:Diagnostics:Enabled is true in Production. The diagnostic job fails on purpose and must never run in "
                    + "Production: remove the setting.")
                : false;
        }

        return environment.IsDevelopment() ? settings.Enabled != false : settings.Enabled == true;
    }
}
