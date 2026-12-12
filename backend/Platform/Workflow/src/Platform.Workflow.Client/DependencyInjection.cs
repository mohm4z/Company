using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Platform.Workflow.Client;

public static class DependencyInjection
{
    /// <summary>
    /// What a system needs to use the Workflow service: the command sender over its own outbox, and the dispatcher
    /// of the jobs it serves. The host registers its <see cref="IWorkflowJobHandler"/>s, and its outbox
    /// (<c>IOutbox</c>) as it does for its own events.
    /// </summary>
    /// <param name="services">The services of the host.</param>
    /// <param name="clientCode">The code the system is registered under in the Workflow service: lowercase, 2 to 30 characters.</param>
    public static IServiceCollection AddWorkflowClient(this IServiceCollection services, string clientCode)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (clientCode is not { Length: >= 2 and <= 30 }
            || !char.IsAsciiLetterLower(clientCode[0])
            || !clientCode.All(letter => char.IsAsciiLetterLower(letter) || char.IsAsciiDigit(letter) || letter == '-'))
        {
            throw new ArgumentException("A client code is 2 to 30 lowercase letters, digits or hyphens, and begins with a letter.", nameof(clientCode));
        }

        services.TryAddSingleton(new WorkflowClientIdentity(clientCode));
        services.TryAddScoped<IWorkflowCommands, OutboxWorkflowCommands>();
        services.TryAddScoped<WorkflowJobDispatcher>();
        return services;
    }
}
