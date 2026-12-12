using System.Text.Json.Serialization;
using BB.Application.Jobs;
using BB.Infrastructure.Health;
using BB.Infrastructure.Jobs;
using BB.Jobs.Definitions;
using BB.Jobs.Diagnostics;
using BB.Jobs.Execution;
using BB.Jobs.History;
using BB.Jobs.Management;
using BB.Jobs.Metrics;
using BB.Jobs.Scheduling;
using Hangfire;
using Hangfire.Common;
using Hangfire.Oracle.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BB.Jobs.Hosting;

public static class PlatformJobsExtensions
{
    /// <summary>
    /// Everything a <c>&lt;Service&gt;.Worker</c> needs to run its jobs (docs/plans/BACKGROUND-JOBS-PLAN.md §5
    /// <c>Hosting/</c>):
    /// <list type="bullet">
    /// <item>Hangfire on the service's schema (<c>HF_</c> objects, <c>Jobs:Storage</c>, §4 values, own pool), the
    /// Hangfire 1.8 serializer settings, Hangfire's logs through <c>Microsoft.Extensions.Logging</c>;</item>
    /// <item>a Hangfire server on the <c>critical</c> and <c>default</c> queues (<c>Jobs:Server</c>);</item>
    /// <item>the definitions (<paramref name="configure"/>, plus <c>&lt;service&gt;.jobs.history-purge</c>, and
    /// <c>&lt;service&gt;.diagnostics.fail</c> in Development, <see cref="JobDiagnostics"/>), the
    /// dispatcher, the per-definition retries, the overlap lock (<see cref="IJobLock"/> on
    /// <typeparamref name="TDbContext"/> unless one is registered), the run history (JOB_RUNS, JOB_RUN_EVENTS,
    /// JOB_SCHEDULES in <typeparamref name="TDbContext"/>), the recurring-job registration and
    /// <see cref="IJobScheduler"/>;</item>
    /// <item>the metrics of §12 and the <c>jobs-storage</c> readiness check.</item>
    /// </list>
    /// The service's DbContext must be registered and apply <see cref="JobHistoryModelBuilderExtensions.ApplyJobHistory"/>
    /// and JOB_LOCK rows for <see cref="PlatformJobs.LockNames"/>. Run <see cref="JobStorageSchema.MigrateJobStorageAsync"/>
    /// for <c>--migrate</c>.
    /// </summary>
    /// <param name="serviceName">Lower case (<c>sales</c>): the prefix of every definition id and the <c>service</c> metric tag.</param>
    public static IHostApplicationBuilder AddPlatformJobs<TDbContext>(this IHostApplicationBuilder builder, string serviceName, Action<JobsBuilder>? configure = null)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (string.IsNullOrWhiteSpace(serviceName) || !JobDefinitionRegistry.IsServiceName(serviceName))
        {
            throw new ArgumentException($"'{serviceName}' is not a service name (lower case letters, digits and dashes).", nameof(serviceName));
        }

        var services = builder.Services;
        var configuration = builder.Configuration;
        var section = configuration.GetSection(JobsOptions.SectionName);
        var configured = section.Get<JobsOptions>() ?? new JobsOptions();

        // Definitions: checked now, so a broken one stops the worker before it starts.
        var jobs = new JobsBuilder(services, serviceName);
        jobs.Add<JobHistoryPurgeJob, JobHistoryPurgeInput>(PlatformJobs.HistoryPurge(serviceName, configured.History));
        // The job that fails on purpose: Development (and test stages that ask for it) only, never Production (J8).
        if (JobDiagnostics.IsEnabled(builder.Environment, configured.Diagnostics))
        {
            jobs.Add<DiagnosticFailJob, DiagnosticFailInput>(PlatformJobs.DiagnosticFail(serviceName));
        }

        configure?.Invoke(jobs);
        services.AddSingleton(new JobDefinitionRegistry(serviceName, jobs.Registrations, configured));

        services.AddOptions<JobsOptions>().Bind(section).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<JobsOptions>, JobsOptionsValidator>());
        services.TryAddSingleton(TimeProvider.System);

        // Storage.
        services.AddSingleton(sp => JobStorageTarget.Create(configuration, serviceName, sp.GetRequiredService<IOptions<JobsOptions>>().Value.Storage));
        services.AddSingleton<JobStorage>(sp =>
        {
            var settings = sp.GetRequiredService<IOptions<JobsOptions>>().Value.Storage;
            var target = sp.GetRequiredService<JobStorageTarget>();
            return new OracleStorage(target.ConnectionString, target.StorageOptions(settings)) { JobExpirationTimeout = settings.JobExpiration };
        });

        // History, filters, dispatcher.
        services.TryAddSingleton<EfJobStore<TDbContext>>();
        services.TryAddSingleton<IJobHistoryStore>(sp => sp.GetRequiredService<EfJobStore<TDbContext>>());
        services.TryAddSingleton<IJobScheduleStore>(sp => sp.GetRequiredService<EfJobStore<TDbContext>>());
        services.AddSingleton<JobFailureHandoff>();
        services.AddSingleton<JobHistoryHooks>();
        // Repairs a run whose history write failed in a committed Hangfire transaction; the purge uses it too (§7).
        services.AddSingleton<JobHistoryReconciler>();
        services.AddHostedService(sp => sp.GetRequiredService<JobHistoryReconciler>());
        services.AddSingleton<JobRunCreationFilter>();
        services.AddSingleton<DefinitionRetryFilter>();
        services.AddSingleton<JobHistoryStateFilter>();
        services.AddSingleton<JobSubmissionStateFilter>();
        // Registered before AddHangfire, whose own registration (the static GlobalJobFilters) is then skipped.
        services.AddSingleton<IJobFilterProvider, PlatformJobFilterProvider>();
        services.AddScoped(sp => new JobDispatcher(
            sp,
            sp.GetRequiredService<JobDefinitionRegistry>(),
            sp.GetRequiredService<IJobHistoryStore>(),
            sp.GetRequiredService<IOptions<JobsOptions>>().Value,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<JobDispatcher>>()));
        if (services.All(d => d.ServiceType != typeof(IJobLock)))
        {
            services.AddJobLock<TDbContext>();
        }

        // Hangfire: logs go to ILogger (Hangfire.AspNetCore's log provider), jobs are activated from DI scopes.
        services.AddHangfire(hangfire => hangfire
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings());
        services.AddHangfireServer((sp, server) =>
        {
            var settings = sp.GetRequiredService<IOptions<JobsOptions>>().Value.Server;
            server.WorkerCount = settings.WorkerCount;
            server.Queues = [JobDefinition.CriticalQueue, JobDefinition.DefaultQueue];
            server.SchedulePollingInterval = settings.SchedulePollingInterval;
            server.CancellationCheckInterval = settings.CancellationCheckInterval;
            server.StopTimeout = settings.StopTimeout;
            server.ShutdownTimeout = settings.ShutdownTimeout;
        });
        // The host must wait for the server's own shutdown (§12: ShutdownTimeout 30 s, Kubernetes grace 45 s).
        services.Configure<HostOptions>(host =>
        {
            var needed = configured.Server.ShutdownTimeout + TimeSpan.FromSeconds(5);
            if (host.ShutdownTimeout < needed)
            {
                host.ShutdownTimeout = needed;
            }
        });

        // Scheduling.
        services.AddSingleton<IRecurringJobStore, HangfireRecurringJobStore>();
        services.AddSingleton<RecurringJobSyncHooks>();
        services.AddSingleton<RecurringJobRegistrar>();
        services.AddHostedService(sp => sp.GetRequiredService<RecurringJobRegistrar>());
        services.AddSingleton<IRecurringJobSync>(sp => sp.GetRequiredService<RecurringJobRegistrar>());
        services.AddSingleton<IJobScheduler, JobScheduler>();

        // The management API (MapJobManagementEndpoints): reads of the history, pause/resume and the audit of operator
        // actions on the service's DbContext. Strict numbers: the OpenAPI document types integers as `integer` only, for
        // the generated TS client (as every API of the platform does).
        services.TryAddScoped<IJobManagementStore, EfJobManagementStore<TDbContext>>();
        // Operator actions that create or change runs: JOB_SUBMISSIONS, dispatched once, audited once, and finished by
        // the reconciler when their request stopped half way (§8, §11).
        services.TryAddSingleton<IJobSubmissionStore, EfJobSubmissionStore<TDbContext>>();
        services.AddSingleton<JobSubmissionHooks>();
        services.AddSingleton<JobSubmissionProcessor>();
        services.AddSingleton<JobSubmissionReconciler>();
        services.AddHostedService(sp => sp.GetRequiredService<JobSubmissionReconciler>());
        services.ConfigureHttpJsonOptions(json => json.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);

        // Metrics and readiness.
        services.AddSingleton<JobsStatisticsSampler>();
        services.AddHostedService(sp => sp.GetRequiredService<JobsStatisticsSampler>());
        services.AddHealthChecks().AddCheck<JobStorageReadinessCheck>("jobs-storage", tags: [PlatformHealth.ReadinessTag]);

        return builder;
    }
}
