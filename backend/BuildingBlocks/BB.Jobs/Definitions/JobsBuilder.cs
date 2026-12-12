using Microsoft.Extensions.DependencyInjection;

namespace BB.Jobs.Definitions;

/// <summary>The worker's job list, filled in <c>AddPlatformJobs(serviceName, jobs => jobs.Add&lt;TJob, TInput&gt;(...))</c>.</summary>
public sealed class JobsBuilder
{
    private readonly List<JobRegistration> _registrations = [];

    internal JobsBuilder(IServiceCollection services, string serviceName)
    {
        Services = services;
        ServiceName = serviceName;
    }

    /// <summary>The worker's service name (<c>sales</c>).</summary>
    public string ServiceName { get; }

    public IServiceCollection Services { get; }

    internal IReadOnlyList<JobRegistration> Registrations => _registrations;

    /// <summary>
    /// Registers <typeparamref name="TJob"/> (scoped: one instance per run) as the job of <paramref name="definition"/>.
    /// </summary>
    public JobsBuilder Add<TJob, TInput>(JobDefinition definition)
        where TJob : class, IJob<TInput>
        where TInput : class
    {
        ArgumentNullException.ThrowIfNull(definition);
        Services.AddScoped<TJob>();
        _registrations.Add(JobRegistration.Create<TJob, TInput>(definition));
        return this;
    }
}
