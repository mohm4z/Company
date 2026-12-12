using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Graph;

/// <summary>A published document indexed for the engine: steps by code, the exits of each step in evaluation order.</summary>
public sealed class CompiledDefinition
{
    private static readonly Transition[] NoTransitions = [];

    private readonly Dictionary<string, Step> _steps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Transition[]> _exits;
    private readonly Dictionary<string, QueueDeclaration> _queues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DecisionTable> _decisions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MessageDeclaration> _messages = new(StringComparer.Ordinal);

    public CompiledDefinition(DefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        Document = document;

        foreach (var step in document.Steps)
        {
            _steps.TryAdd(step.Code, step);
        }

        // Evaluation order of §3.4: `order`, then `code`.
        _exits = document.Transitions
            .GroupBy(transition => transition.From, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(transition => transition.Order).ThenBy(transition => transition.Code, StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        foreach (var queue in document.Queues.OrEmpty())
        {
            _queues.TryAdd(queue.Code, queue);
        }

        foreach (var decision in document.Decisions.OrEmpty())
        {
            _decisions.TryAdd(decision.Code, decision);
        }

        foreach (var message in document.Messages.OrEmpty())
        {
            _messages.TryAdd(message.Name, message);
        }

        Start = document.Steps.FirstOrDefault(step => step.Kind == StepKind.Start)
            ?? throw new ArgumentException("The document has no start step.", nameof(document));
        UsesStarter = ReadsStarter(document);
        ManagerRules = [.. Rules(document).Where(rule => rule.ManagerOf?.Of is ReferenceSubject)];
        CallTargets = [.. document.Steps
            .Where(step => step.Call is not null)
            .Select(step => (step.Call!.Definition, step.Call.EffectiveVersion.Number))
            .Distinct()];
        RecipientGroups = [.. Recipients(document)
            .SelectMany(rule => rule.Groups.OrEmpty())
            .Select(group => group.Qualified(document.Owner))
            .Distinct(StringComparer.Ordinal)];
        LoadedQueues = [.. document.Queues.OrEmpty().Where(queue => queue.IsPush || queue.CapacityPerPerson is not null).Select(queue => queue.Code)];
        UsesBusinessTime = document.Steps.Any(step => step.Task is { EffectiveBusinessTime: true })
            || document.Transitions.Any(transition => transition.EffectiveBusinessTime);
    }

    /// <summary>
    /// The groups (`source:CODE`) whose people the engine has to know one by one: the recipients of a notify effect
    /// or an escalation entry, the voters of a multi-person step, the people a push queue distributes its tasks
    /// among, and the people the task actions of a step allow when an escalation of the step reassigns its task.
    /// </summary>
    public IReadOnlyList<string> RecipientGroups { get; }

    /// <summary>The queues whose loads the engine reads: the ones that distribute, and the ones that limit what a person holds.</summary>
    public IReadOnlyList<string> LoadedQueues { get; }

    /// <summary>True when a deadline of the definition is counted in working hours.</summary>
    public bool UsesBusinessTime { get; }

    private static IEnumerable<ActorRule> Recipients(DefinitionDocument document)
    {
        foreach (var step in document.Steps)
        {
            foreach (var notify in step.OnEnter.OrEmpty().Concat(step.OnExit.OrEmpty()).OfType<NotifyEffect>())
            {
                yield return notify.To;
            }

            // The voters of a multi-person step are fixed one by one when the step is entered.
            if (step.Task is { Multi: not null } ballots)
            {
                if (ballots.Actors is { } voters)
                {
                    yield return voters;
                }

                if (ballots.Fallback is { } fallback)
                {
                    yield return fallback;
                }
            }

            foreach (var entry in (step.Task?.Escalation).OrEmpty())
            {
                if (entry.To is { } to)
                {
                    yield return to;
                }
            }

            // An escalation that gives the task to a person first asks whether the step has an action for them.
            if ((step.Task?.Escalation).OrEmpty().Any(entry => entry.Action == EscalationAction.Reassign))
            {
                foreach (var allow in document.Transitions
                    .Where(transition => transition.From == step.Code && transition.IsTaskAction && transition.Rights?.Allow is not null)
                    .Select(transition => transition.Rights!.Allow!))
                {
                    yield return allow;
                }
            }
        }

        foreach (var notify in document.Transitions.SelectMany(transition => transition.Effects.OrEmpty()).OfType<NotifyEffect>())
        {
            yield return notify.To;
        }

        foreach (var queue in document.Queues.OrEmpty().Where(queue => queue.IsPush))
        {
            yield return queue.Audience;
            foreach (var block in document.Steps.Select(step => step.Task).Where(task => task is not null && task.Queue == queue.Code))
            {
                if (block!.Actors is { } actors)
                {
                    yield return actors;
                }

                if (block.Fallback is { } fallback)
                {
                    yield return fallback;
                }
            }
        }
    }

    /// <summary>The definitions the call steps open: the key, and the version when a numbered one is asked for.</summary>
    public IReadOnlyList<(string Key, int? Version)> CallTargets { get; }

    public DefinitionDocument Document { get; }

    public string Key => Document.Key;

    public string Owner => Document.Owner;

    /// <summary>
    /// The rule of the Kafka door (docs/WORKFLOW-PLAN.md §6.5): a client system owns a definition when it is the
    /// definition's <c>owner</c>, or when <c>access.clients</c> lists it.
    /// </summary>
    public bool OwnedBy(string client) => Owner == client || (Document.Access?.Clients?.Contains(client) ?? false);

    /// <summary>The single start step.</summary>
    public Step Start { get; }

    /// <summary>True when a rule of the document needs the person who started the case.</summary>
    public bool UsesStarter { get; }

    /// <summary>The rules that ask for the manager of a person the data of the case names.</summary>
    public IReadOnlyList<ActorRule> ManagerRules { get; }

    public Step? FindStep(string code) => _steps.GetValueOrDefault(code);

    public Step StepOf(string code) =>
        _steps.TryGetValue(code, out var step) ? step : throw new InvalidOperationException($"Step '{code}' is not in definition '{Key}'.");

    /// <summary>The transitions that leave a step, in evaluation order.</summary>
    public IReadOnlyList<Transition> ExitsOf(string step) => _exits.GetValueOrDefault(step, NoTransitions);

    public Transition? FindTransition(string step, string code) =>
        ExitsOf(step).FirstOrDefault(transition => transition.Code == code);

    public QueueDeclaration? FindQueue(string? code) => code is null ? null : _queues.GetValueOrDefault(code);

    public DecisionTable? FindDecision(string code) => _decisions.GetValueOrDefault(code);

    public MessageDeclaration? FindMessage(string name) => _messages.GetValueOrDefault(name);

    public VariableDeclaration? FindVariable(string key) => Document.Variables?.Find(key);

    /// <summary>Every actor rule the document writes.</summary>
    private static IEnumerable<ActorRule> Rules(DefinitionDocument document)
    {
        IEnumerable<ActorRule?> rules =
        [
            document.Access?.Start, document.Access?.Read, document.Access?.Administer,
            .. document.Queues.OrEmpty().Select(queue => queue.Audience),
            .. document.Steps.SelectMany(step => new[] { step.Task?.Actors, step.Task?.Fallback }),
            .. document.Steps.SelectMany(step => (step.Task?.Escalation).OrEmpty().Select(entry => entry.To)),
            .. document.Steps.SelectMany(step => step.OnEnter.OrEmpty().Concat(step.OnExit.OrEmpty())).OfType<NotifyEffect>().Select(notify => notify.To),
            .. document.Transitions.Select(transition => transition.Rights?.Allow),
            .. document.Transitions.SelectMany(transition => transition.Effects.OrEmpty()).OfType<NotifyEffect>().Select(notify => notify.To),
        ];
        return rules.OfType<ActorRule>();
    }

    /// <summary>True when a rule of the document reads who started the case. It needs no valid graph: a draft asks it too.</summary>
    internal static bool ReadsStarter(DefinitionDocument document)
    {
        static bool Reads(ActorRule? rule) => rule is not null && (rule.HasStarter || rule.ManagerOf?.Of is StarterSubject);

        return document.Steps.Any(step => step.Task is { } task
                && (task.Assignment == TaskAssignment.Starter || Reads(task.Actors) || Reads(task.Fallback)
                    || task.Escalation.OrEmpty().Any(entry => Reads(entry.To))))
            || document.Queues.OrEmpty().Any(queue => Reads(queue.Audience))
            || document.Transitions.Any(transition => transition.Rights is { } rights && (rights.EffectiveNotStarter || Reads(rights.Allow)));
    }
}
