using Workflow.Domain.Definitions.Graph;

namespace Workflow.Domain.Engine;

/// <summary>
/// What moving a case to another version of its definition follows: the plan, the version the case leaves, the
/// version it goes to, and the steps whose code changed. A step the map does not name keeps its code.
/// </summary>
public sealed record VersionMove(Guid PlanId, Guid FromDefinitionId, PinnedDefinition Target, IReadOnlyDictionary<string, string> StepMap)
{
    public string StepOf(string step) => StepMap.GetValueOrDefault(step, step);

    /// <summary>What is wrong with a step map between two versions, whatever the cases; empty when nothing is.</summary>
    public static IReadOnlyList<string> Check(CompiledDefinition source, CompiledDefinition target, IReadOnlyDictionary<string, string> stepMap)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(stepMap);
        var problems = new List<string>();
        foreach (var (from, to) in stepMap.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (source.FindStep(from) is not { } old)
            {
                problems.Add($"Step '{from}' is not a step of the version the cases leave.");
            }
            else if (target.FindStep(to) is not { } next)
            {
                problems.Add($"Step '{to}' is not a step of the version the cases go to.");
            }
            else if (old.Kind != next.Kind)
            {
                problems.Add($"Step '{from}' is a {old.Kind} and step '{to}' is a {next.Kind}: a case can only move between steps of one kind.");
            }
        }

        return problems;
    }
}
