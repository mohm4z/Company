namespace Workflow.Contracts;

/// <summary>The logical request identity shared by every Workflow command on Kafka.</summary>
internal interface IWorkflowCommand
{
    Guid CommandId { get; }

    string Client { get; }

    string CommandKey { get; }
}
