namespace Workflow.Contracts;

/// <summary>
/// The Kafka keys of the Workflow topics (docs/plans/WORKFLOW-PLAN.md §6.2 and §6.3), as pure functions. Kafka keeps the
/// sequence of one key only, so everything that is sent to one case tree carries one string, and so does everything
/// that is published about it.
/// </summary>
public static class WorkflowKeys
{
    /// <summary>
    /// The key of the commands of a case tree: <c>{definitionKey}|{businessKey}</c>. It is the <c>CommandKey</c> of a
    /// start, of every command that names its case by definition key and business key, and of every event of the tree.
    /// A definition key has at most 61 characters and a business key at most 128, so the key fits the 200 characters
    /// of an outbox key.
    /// </summary>
    public static string Case(string definitionKey, string businessKey) => $"{definitionKey}|{businessKey}";

    /// <summary>
    /// The key of the commands of a tree whose root case was started without a business key: the root's own id, in
    /// "D" format, stands where the business key would.
    /// </summary>
    public static string Case(string definitionKey, Guid rootCaseId) => Case(definitionKey, rootCaseId.ToString("D"));

    /// <summary>
    /// The key the service publishes every case, task and job event with: the id of the root of the event's case
    /// tree, in "D" format. It is never the key of a command: that is the event's <c>CommandKey</c>.
    /// </summary>
    public static string Event(Guid rootCaseId) => rootCaseId.ToString("D");

    /// <summary>
    /// The key of a directory command: the person's subject, which is the platform user id as lower-case "D" text.
    /// </summary>
    public static string Person(Guid subject) => subject.ToString("D");
}
