namespace Workflow.Contracts.Commands;

/// <summary>One group a person is in, in an <see cref="UpsertPerson"/> command.</summary>
/// <param name="Code">The code of the group.</param>
/// <param name="Scope">The scope the membership holds in; <c>*</c> for every scope.</param>
public sealed record PersonGroup(string Code, string Scope);
