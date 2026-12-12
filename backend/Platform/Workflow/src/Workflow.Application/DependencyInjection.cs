using System.Collections.Frozen;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Workflow.Application.Cases;
using Workflow.Application.Features;
using Workflow.Application.Ports;

namespace Workflow.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddWorkflowApplication(this IServiceCollection services)
    {
        services.AddSingleton<DefinitionCache>();
        services.AddSingleton<Observability.WorkflowMetrics>();
        services.TryAddScoped<ICallerPermissions, NoCallerPermissions>();
        services.AddScoped<RequestReceipt>();
        services.AddScoped<CaseRunner>();
        services.AddScoped<DefinitionService>();
        services.AddScoped<CaseService>();
        services.AddScoped<TaskService>();
        services.AddScoped<JobService>();
        services.AddScoped<MessageService>();
        services.AddScoped<TimerService>();
        services.AddScoped<OperationsService>();
        services.AddScoped<DirectoryService>();
        services.AddScoped<CommandDoor>();
        services.AddScoped<AdministrationService>();
        services.AddScoped<MigrationService>();
        return services;
    }
}

/// <summary>Outside a request nobody is calling: no permission code applies.</summary>
internal sealed class NoCallerPermissions : ICallerPermissions
{
    public IReadOnlySet<string> Current => FrozenSet<string>.Empty;
}
