using BB.Jobs.Execution;

namespace BB.Jobs.Definitions;

/// <summary>A definition bound to its job class and input type (<see cref="JobsBuilder.Add{TJob, TInput}"/>).</summary>
public sealed class JobRegistration
{
    private readonly Func<object, object, JobContext, CancellationToken, Task> _invoke;

    private JobRegistration(JobDefinition definition, Type jobType, Type inputType, Func<object, object, JobContext, CancellationToken, Task> invoke)
    {
        Definition = definition;
        JobType = jobType;
        InputType = inputType;
        _invoke = invoke;
    }

    /// <summary>The definition with the environment's overrides (cron, time zone) applied.</summary>
    public JobDefinition Definition { get; }

    /// <summary>The <see cref="IJob{TInput}"/> class, resolved from the run's DI scope.</summary>
    public Type JobType { get; }

    public Type InputType { get; }

    internal static JobRegistration Create<TJob, TInput>(JobDefinition definition)
        where TJob : class, IJob<TInput>
        where TInput : class =>
        new(definition, typeof(TJob), typeof(TInput), (job, input, context, token) => ((TJob)job).ExecuteAsync((TInput)input, context, token));

    internal JobRegistration WithDefinition(JobDefinition definition) => new(definition, JobType, InputType, _invoke);

    internal Task InvokeAsync(object job, object input, JobContext context, CancellationToken cancellationToken) =>
        _invoke(job, input, context, cancellationToken);
}
