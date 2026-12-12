using System.Diagnostics;
using Audit.Application.Features.Retention;
using Audit.Application.Features.Retention.Commands.PurgeExpiredRecords;
using Audit.Domain.RetentionPolicies;
using Audit.Infrastructure.BackgroundJobs;
using Audit.Infrastructure.Persistence;
using BB.Application.Jobs;
using BB.Infrastructure.Jobs;
using BB.Observability;
using BB.Observability.Errors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Audit.IntegrationTests.SqliteAuditDatabase;

namespace Audit.IntegrationTests;

/// <summary>The retention job (docs/plans/AUDIT-PLAN.md §11) against a real database: the real batched <c>DELETE</c>.</summary>
public sealed class RetentionJobTests : IDisposable
{
    private readonly SqliteAuditDatabase _db = new();

    [Fact]
    public async Task The_job_deletes_records_older_than_the_configured_days_in_batches_and_keeps_the_rest()
    {
        var expired = Enumerable.Range(1, 23).Select(i => Change($"old-{i}", Now.AddDays(-31).AddHours(-i))).ToList();
        var atCutoff = Change("at-cutoff", Now.AddDays(-30));
        var justInside = Change("just-inside", Now.AddDays(-30).AddSeconds(1));
        var recent = Security(Now.AddHours(-1));
        await _db.AddAsync([.. expired, atCutoff, justInside, recent]);

        var scopes = _db.Services.GetRequiredService<IServiceScopeFactory>();
        // The job's clock is the database fixture's clock (Now), like the handler's IClock.
        var clock = new ManualTime(new DateTimeOffset(Now));
        var jobLock = new FirstRunSignal(new EfJobLock<AuditDbContext>(scopes, clock));
        var job = new AuditRetentionJob(
            scopes,
            jobLock,
            Options.Create(new AuditRetentionOptions { Days = 30, BatchSize = 5, Interval = TimeSpan.FromHours(1) }),
            clock,
            NullLogger<AuditRetentionJob>.Instance);

        // The start-up run happens on a background thread. The fixture's one SQLite connection must not be used by
        // the test at the same time ("database is locked"), so wait for the run to end, then stop the job, then read.
        await ((IHostedService)job).StartAsync(default);
        var outcome = await jobLock.FirstRun.WaitAsync(TimeSpan.FromSeconds(30));
        await ((IHostedService)job).StopAsync(default);
        var remaining = await _db.IdsAsync();

        Assert.Equal(JobLockOutcome.Ran, outcome);
        Assert.Equal(
            new[] { atCutoff.Id, justInside.Id, recent.Id }.Select(id => id.Value).Order(),
            remaining.Select(id => id.Value).Order());
    }

    [Fact]
    public async Task A_batch_deletes_at_most_the_batch_size_and_the_oldest_first()
    {
        var records = Enumerable.Range(1, 4).Select(i => Change($"r-{i}", Now.AddDays(-10 - i))).ToList();
        await _db.AddAsync(records);

        using var scope = _db.Services.CreateScope();
        var purger = scope.ServiceProvider.GetRequiredService<IExpiredRecordsPurger>();
        var deleted = await purger.DeleteBatchAsync(Now.AddDays(-5), 3, default);

        Assert.Equal(3, deleted);
        Assert.Equal(new[] { records[0].Id }, await _db.IdsAsync());
    }

    [Fact]
    public async Task Nothing_newer_than_the_cutoff_is_touched()
    {
        var records = Enumerable.Range(0, 10).Select(i => Change($"r-{i}", Now.AddDays(-i))).ToList();
        await _db.AddAsync(records);

        using var scope = _db.Services.CreateScope();
        var deleted = await scope.ServiceProvider.GetRequiredService<IExpiredRecordsPurger>()
            .DeleteBatchAsync(Now.AddDays(-9), 100, default);

        Assert.Equal(0, deleted);
        Assert.Equal(10, (await _db.IdsAsync()).Count);
    }

    [Fact]
    public void Settings_outside_the_allowed_range_stop_the_start()
    {
        var services = new ServiceCollection();
        services.AddOptions<AuditRetentionOptions>()
            .Configure(o => o.Interval = TimeSpan.FromSeconds(5))
            .Validate(o => o.IsValid(), "invalid");

        using var provider = services.BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<AuditRetentionOptions>>().Value);
        Assert.False(new AuditRetentionOptions { Days = 0 }.IsValid());
        Assert.False(new AuditRetentionOptions { BatchSize = 200_000 }.IsValid());
        Assert.True(new AuditRetentionOptions().IsValid());
    }

    [Fact]
    public async Task Each_run_is_its_own_trace_with_the_job_label()
    {
        await _db.AddAsync([Change("old", Now.AddDays(-40))]);
        var logger = new RecordingLogger();
        var job = Job(_db.Services.GetRequiredService<IServiceScopeFactory>(), logger);

        await job.RunOnceAsync(Command, default);
        await job.RunOnceAsync(Command, default);

        var lines = logger.Entries;
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal(AuditRetentionJob.JobName, line.Job));
        Assert.All(lines, line => Assert.NotNull(line.TraceId));
        Assert.NotEqual(lines[0].TraceId, lines[1].TraceId);
        Assert.Null(Activity.Current);
    }

    [Fact]
    public async Task A_second_pod_in_the_same_cycle_skips_the_run()
    {
        // Two pods share the database: the first runs the cycle, the second (its timer a little later) skips it.
        var scopes = _db.Services.GetRequiredService<IServiceScopeFactory>();
        await _db.AddAsync([Change("old-1", Now.AddDays(-40))]);
        await Job(scopes, NullLogger<AuditRetentionJob>.Instance).RunOnceAsync(Command, default);
        Assert.Empty(await _db.IdsAsync());

        await _db.AddAsync([Change("old-2", Now.AddDays(-40))]);
        var secondPod = new RecordingLogger();
        await Job(scopes, secondPod).RunOnceAsync(Command, default);

        Assert.Single(await _db.IdsAsync());
        Assert.Contains(secondPod.Messages, m => m.Contains(nameof(JobLockOutcome.RanRecently), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_next_cycle_runs_again()
    {
        var scopes = _db.Services.GetRequiredService<IServiceScopeFactory>();
        var time = new ManualTime(DateTimeOffset.UtcNow);
        AuditRetentionJob At(ManualTime clock) => new(
            scopes,
            new EfJobLock<AuditDbContext>(scopes, clock),
            Options.Create(new AuditRetentionOptions { Days = 30, BatchSize = 100, Interval = TimeSpan.FromHours(1) }),
            clock,
            NullLogger<AuditRetentionJob>.Instance);

        await At(time).RunOnceAsync(Command, default);
        await _db.AddAsync([Change("old", Now.AddDays(-40))]);
        time.Advance(TimeSpan.FromMinutes(61));
        await At(time).RunOnceAsync(Command, default);

        Assert.Empty(await _db.IdsAsync());
    }

    [Fact]
    public async Task A_failed_run_is_logged_once_with_an_error_id()
    {
        var logger = new RecordingLogger();
        // No handler registered: the run fails.
        using var empty = new ServiceCollection().BuildServiceProvider();
        var job = Job(empty.GetRequiredService<IServiceScopeFactory>(), logger);

        await job.RunOnceAsync(Command, default);

        var error = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, error.Level);
        Assert.True(ErrorId.IsValid(error.ErrorId));
        Assert.Equal(AuditRetentionJob.JobName, error.Job);
        Assert.IsType<InvalidOperationException>(error.Exception);
    }

    public void Dispose() => _db.Dispose();

    private static PurgeExpiredRecordsCommand Command => new(RetentionPolicy.ForDays(30), 100);

    private static AuditRetentionJob Job(IServiceScopeFactory scopeFactory, ILogger<AuditRetentionJob> logger) => new(
        scopeFactory,
        new EfJobLock<AuditDbContext>(scopeFactory, TimeProvider.System),
        Options.Create(new AuditRetentionOptions { Days = 30, BatchSize = 100, Interval = TimeSpan.FromHours(1) }),
        TimeProvider.System,
        logger);

    private sealed record Entry(LogLevel Level, Exception? Exception, string? TraceId, string? Job, string? ErrorId);

    /// <summary>Keeps each line with its trace id and the <c>labels.job</c> / <c>error.id</c> scope values.</summary>
    private sealed class RecordingLogger : ILogger<AuditRetentionJob>
    {
        private readonly AsyncLocal<Dictionary<string, object>?> _scope = new();

        public List<Entry> Entries { get; } = [];

        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            var previous = _scope.Value;
            var merged = new Dictionary<string, object>(previous ?? []);
            if (state is IEnumerable<KeyValuePair<string, object>> values)
            {
                foreach (var (key, value) in values)
                {
                    merged[key] = value;
                }
            }

            _scope.Value = merged;
            return new Restore(() => _scope.Value = previous);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var scope = _scope.Value ?? [];
            Messages.Add(formatter(state, exception));
            Entries.Add(new Entry(
                logLevel,
                exception,
                Activity.Current?.TraceId.ToHexString(),
                scope.GetValueOrDefault(LogFields.Job) as string,
                scope.GetValueOrDefault(LogFields.ErrorId) as string));
        }

        private sealed class Restore(Action restore) : IDisposable
        {
            public void Dispose() => restore();
        }
    }

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>
    /// The real lock, plus <see cref="FirstRun"/>: the outcome of the job's first run once it has ended, or the run's
    /// exception (the job itself only logs it), so a test waits for the run instead of polling the database.
    /// </summary>
    private sealed class FirstRunSignal(IJobLock inner) : IJobLock
    {
        private readonly TaskCompletionSource<Task<JobLockOutcome>> _firstRun = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<JobLockOutcome> FirstRun => _firstRun.Task.Unwrap();

        public Task<JobLockOutcome> RunAsync(string jobName, TimeSpan minimumGap, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
        {
            var run = inner.RunAsync(jobName, minimumGap, work, cancellationToken);
            _firstRun.TrySetResult(run);
            return run;
        }
    }
}
