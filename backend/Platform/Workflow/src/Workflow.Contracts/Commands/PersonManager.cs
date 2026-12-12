namespace Workflow.Contracts.Commands;

/// <summary>One manager of a person, in an <see cref="UpsertPerson"/> command.</summary>
/// <param name="Relation">The relation the manager holds to the person, e.g. <c>line</c>.</param>
/// <param name="Subject">The manager: the platform user id.</param>
public sealed record PersonManager(string Relation, Guid Subject);
