using Workflow.Contracts.Commands;
using Workflow.Infrastructure.Messaging;

namespace Workflow.IntegrationTests;

/// <summary>
/// The commands the contracts package lets a client build are the commands the service applies: one that had no
/// handler would be sent, taken off the topic and dropped without a word.
/// </summary>
public sealed class CommandCatalogTests
{
    [Fact]
    public void Every_command_a_client_can_build_is_applied_by_the_service()
    {
        var contract = typeof(StartCase).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == typeof(StartCase).Namespace && type.GetProperty("CommandId") is not null)
            .Select(type => type.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(contract, WorkflowCommandsConsumer.Handled.Order(StringComparer.Ordinal));
    }
}
