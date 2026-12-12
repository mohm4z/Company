using Workflow.Domain.Data;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Definitions.Validation;

/// <summary>
/// The rules a parsed document must pass before it is published (docs/WORKFLOW-PLAN.md §3.5). Pure: everything from
/// outside the document comes in with the catalog. Errors refuse the publish; warnings are reported and allowed.
/// </summary>
public static class DefinitionValidator
{
    private const int MaxWaitDays = 366;

    public static ValidationReport Validate(DefinitionDocument document, ValidationCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(catalog);

        var run = new Run(document, catalog);
        run.Header();
        run.Steps();
        run.Transitions();
        run.Flow();
        return ValidationReport.Of(run.Findings);
    }

    private sealed class Run(DefinitionDocument document, ValidationCatalog catalog)
    {
        private static readonly DefinitionPath StepsPath = DefinitionPath.Root.Property("steps");
        private static readonly DefinitionPath TransitionsPath = DefinitionPath.Root.Property("transitions");

        private readonly Dictionary<string, Step> _steps = document.Steps
            .GroupBy(step => step.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        private readonly ILookup<string, Transition> _exits = document.Transitions.ToLookup(transition => transition.From, StringComparer.Ordinal);

        // The transition whose condition or effects are being checked, and whether it is its effects.
        private Transition? _reading;
        private bool _effects;

        public List<ValidationFinding> Findings { get; } = [];

        /// <summary>
        /// A rule that says who reads every case of the definition is asked by the case list too, and the list asks it
        /// of no one case: it names people by id, by group, by permission, as the starter or as the starter's manager.
        /// </summary>
        private void ReadRule(ActorRule? rule, DefinitionPath path)
        {
            if (rule is null)
            {
                return;
            }

            if (rule.Users.OrEmpty().Any(user => user is ReferenceUser))
            {
                Error(ValidationCodes.WF011, path.Property("users"), "A rule of who reads the cases names its users by id: the case list asks it without the data of a case.");
            }

            if (rule.ManagerOf is { Of: ReferenceSubject })
            {
                Error(ValidationCodes.WF011, path.Property("managerOf"), "A rule of who reads the cases takes the manager of the starter only: the case list asks it without the data of a case.");
            }
        }

        // ---- header ---------------------------------------------------------------------------------------------

        public void Header()
        {
            if (!DefinitionDocument.SupportedSchemaVersions.Contains(document.SchemaVersion))
            {
                Error(ValidationCodes.WF001, DefinitionPath.Root.Property("schemaVersion"), $"Schema version {document.SchemaVersion} is not supported.");
            }

            if (!document.Key.StartsWith(document.Owner + ".", StringComparison.Ordinal))
            {
                Error(ValidationCodes.WF001, DefinitionPath.Root.Property("key"), $"The key must start with the owner: '{document.Owner}.'.");
            }

            ReadRule(document.Access?.Read, DefinitionPath.Root.Property("access").Property("read"));
            ReadRule(document.Access?.Administer, DefinitionPath.Root.Property("access").Property("administer"));
            Title(document.CaseTitle, DefinitionPath.Root.Property("caseTitle"));
            Duplicates(document.Steps.Select(step => step.Code), StepsPath, "step");
            Duplicates(document.Queues.OrEmpty().Select(queue => queue.Code), DefinitionPath.Root.Property("queues"), "queue");
            Duplicates(document.Decisions.OrEmpty().Select(decision => decision.Code), DefinitionPath.Root.Property("decisions"), "decision");
            Duplicates(document.Messages.OrEmpty().Select(message => message.Name), DefinitionPath.Root.Property("messages"), "message");
            Duplicates(
                document.Steps.SelectMany(step => step.Branches.OrEmpty()).Select(branch => branch.Code),
                StepsPath,
                "branch");

            if (!catalog.HasCalendar(document.Owner, document.EffectiveCalendar))
            {
                Error(ValidationCodes.WF007, DefinitionPath.Root.Property("calendar"), $"Calendar '{document.EffectiveCalendar}' is not known.");
            }

            var queues = document.Queues.OrEmpty();
            for (var i = 0; i < queues.Count; i++)
            {
                var queue = queues[i];
                var path = DefinitionPath.Root.Property("queues").Index(i);
                if (queue.IsPush && queue.CapacityPerPerson is not > 0)
                {
                    Error(ValidationCodes.WF016, path.Property("capacityPerPerson"), "A push queue needs a capacity per person above zero.");
                }

                if (queue.IsPush && !queue.Audience.IsEnumerable)
                {
                    Error(ValidationCodes.WF016, path.Property("audience"), "The audience of a push queue must name people or groups.");
                }

                Groups(queue.Audience, path.Property("audience"));
            }

            var decisions = document.Decisions.OrEmpty();
            for (var i = 0; i < decisions.Count; i++)
            {
                var decision = decisions[i];
                var path = DefinitionPath.Root.Property("decisions").Index(i);
                var keys = decision.Default.Keys.Order(StringComparer.Ordinal).ToArray();
                for (var r = 0; r < decision.Rules.Count; r++)
                {
                    if (!decision.Rules[r].Then.Keys.Order(StringComparer.Ordinal).SequenceEqual(keys, StringComparer.Ordinal))
                    {
                        Error(ValidationCodes.WF017, path.Property("rules").Index(r).Property("then"), "Every 'then' has the keys of the 'default'.");
                    }

                    Condition(decision.Rules[r].When, path.Property("rules").Index(r).Property("when"));
                }
            }
        }

        // ---- steps ----------------------------------------------------------------------------------------------

        public void Steps()
        {
            var starts = document.Steps.Count(step => step.Kind == StepKind.Start);
            if (starts != 1)
            {
                Error(ValidationCodes.WF002, StepsPath, $"A definition has exactly one start step; this one has {starts}.");
            }

            if (document.Steps.All(step => step.Kind != StepKind.End))
            {
                Error(ValidationCodes.WF003, StepsPath, "A definition needs at least one end step.");
            }

            for (var i = 0; i < document.Steps.Count; i++)
            {
                var step = document.Steps[i];
                var path = StepsPath.Index(i);
                var exits = _exits[step.Code].ToList();

                Effects(step.OnEnter, path.Property("onEnter"));
                Effects(step.OnExit, path.Property("onExit"));

                switch (step.Kind)
                {
                    case StepKind.Start or StepKind.Route:
                        LeavesAtOnce(step, exits, path);
                        break;
                    case StepKind.Task:
                        TaskStep(step, exits, path);
                        break;
                    case StepKind.Job:
                        JobStep(step, exits, path);
                        break;
                    case StepKind.Fork:
                        ForkStep(step, exits, path);
                        break;
                    case StepKind.Call:
                        CallStep(step, exits, path);
                        break;
                    case StepKind.End when exits.Count > 0:
                        Error(ValidationCodes.WF008, path, "An end step has no transition.");
                        break;
                    case StepKind.Wait when !exits.Any(exit => exit.Trigger is TransitionTrigger.Timer or TransitionTrigger.Automatic || exit.IsCaseAction):
                        Warning(ValidationCodes.WF021, path, "The wait step has no way out but a message.");
                        break;
                    default:
                        break;
                }
            }
        }

        private void LeavesAtOnce(Step step, List<Transition> exits, DefinitionPath path)
        {
            var automatic = Ordered(exits.Where(exit => exit.Trigger == TransitionTrigger.Automatic));
            if (automatic.Count == 0)
            {
                Error(ValidationCodes.WF012, path, $"A {Word(step.Kind)} step needs an automatic transition.");
            }
            else if (automatic[^1].Condition is not null)
            {
                Error(ValidationCodes.WF012, path, "The last automatic transition of the step must have no condition, or a case could be stranded.");
            }
        }

        private void TaskStep(Step step, List<Transition> exits, DefinitionPath path)
        {
            if (step.Task is not { } task)
            {
                Error(ValidationCodes.WF001, path, "A task step needs a 'task' block.");
                return;
            }

            var taskPath = path.Property("task");
            Title(task.Title, taskPath.Property("title"));
            var queue = task.Queue is null ? null : document.Queues.OrEmpty().FirstOrDefault(candidate => candidate.Code == task.Queue);
            if (task.Queue is not null && queue is null)
            {
                Error(ValidationCodes.WF007, taskPath.Property("queue"), $"Queue '{task.Queue}' is not declared.");
            }

            if (task.Actors is null && task.Queue is null)
            {
                Error(ValidationCodes.WF012, taskPath, "A task step needs 'actors' or a 'queue'.");
            }

            var actors = task.Actors ?? queue?.Audience;
            Groups(task.Actors, taskPath.Property("actors"));
            Groups(task.Fallback, taskPath.Property("fallback"));
            if (actors is { Users: null or { Count: 0 }, Groups: null or { Count: 0 }, Permission: null } && task.Fallback is null && task.Assignment != TaskAssignment.Starter)
            {
                Error(ValidationCodes.WF012, taskPath.Property("fallback"), "A rule made only of run-time parts needs a 'fallback'.");
            }

            switch (task.Assignment)
            {
                case TaskAssignment.Distribute when queue is not { IsPush: true }:
                    Error(ValidationCodes.WF016, taskPath.Property("assignment"), "'distribute' needs a queue whose distribution is not 'pull'.");
                    break;
                case TaskAssignment.Offer when queue is { IsPush: true }:
                    Error(ValidationCodes.WF016, taskPath.Property("assignment"), "'offer' needs a step without a queue or with a 'pull' queue.");
                    break;
                case TaskAssignment.Retain when task.RetainFrom is not null && _steps.GetValueOrDefault(task.RetainFrom)?.Kind != StepKind.Task:
                    Error(ValidationCodes.WF016, taskPath.Property("retainFrom"), $"'{task.RetainFrom}' is not a task step.");
                    break;
                default:
                    break;
            }

            var actions = exits.Where(exit => exit.IsTaskAction).Select(exit => exit.Code).ToList();
            if (actions.Count == 0)
            {
                Warning(ValidationCodes.WF021, path, "The task step has no manual transition.");
            }

            var deadlocks = exits.Count(exit => exit.Trigger == TransitionTrigger.Deadlock);
            if (task.Multi is { } multi)
            {
                var multiPath = taskPath.Property("multi");
                if (!multi.Completion.Keys.Order(StringComparer.Ordinal).SequenceEqual(actions.Order(StringComparer.Ordinal), StringComparer.Ordinal))
                {
                    Error(ValidationCodes.WF015, multiPath.Property("completion"), "'completion' lists every manual task transition of the step and nothing else.");
                }

                if (multi.Completion.Values.Any(rule => rule is { Kind: CompletionKind.Count, Count: not > 0 }))
                {
                    Error(ValidationCodes.WF015, multiPath.Property("completion"), "A count is at least 1.");
                }

                if (task.Assignment is not null || task.Queue is not null || task.HolderOnly is not null)
                {
                    Error(ValidationCodes.WF015, multiPath, "'multi' excludes 'assignment', 'queue' and 'holderOnly'.");
                }

                if (task.Actors is not { IsEnumerable: true })
                {
                    Error(ValidationCodes.WF015, taskPath.Property("actors"), "The actors of a multi-person step must name people.");
                }
                else if (multi.Mode == MultiMode.Sequential && task.Actors.Groups is { Count: > 0 })
                {
                    Error(ValidationCodes.WF015, taskPath.Property("actors"), "A sequential step names people, not groups.");
                }

                var canDeadlock = multi.Completion.Values.Count(rule => rule.Kind != CompletionKind.Any) >= 2
                    || multi.Completion.Values.Any(rule => rule.Kind == CompletionKind.Count);
                if (deadlocks != (canDeadlock ? 1 : 0))
                {
                    Error(ValidationCodes.WF015, path, canDeadlock
                        ? "The step needs exactly one 'deadlock' transition."
                        : "The step can never deadlock: it has no 'deadlock' transition.");
                }
            }
            else if (deadlocks > 0)
            {
                Error(ValidationCodes.WF015, path, "A 'deadlock' transition belongs to a multi-person step.");
            }

            var entries = task.Escalation.OrEmpty();
            if (entries.Count > 0 && task.Sla is null)
            {
                Error(ValidationCodes.WF020, taskPath.Property("escalation"), "Escalation needs an 'sla'.");
            }

            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var entryPath = taskPath.Property("escalation").Index(i);
                switch (entry.Action)
                {
                    case EscalationAction.Notify when string.IsNullOrEmpty(entry.Template) || entry.To is not { IsEnumerableWithHolder: true }:
                        Error(ValidationCodes.WF020, entryPath, "A 'notify' entry needs a 'template' and a 'to' that names people.");
                        break;
                    case EscalationAction.Reassign when entry.To is not { IsEnumerableWithHolder: true }:
                        Error(ValidationCodes.WF020, entryPath, "A 'reassign' entry needs a 'to' that names people.");
                        break;
                    case EscalationAction.Move when i != entries.Count - 1
                        || !exits.Any(exit => exit.Trigger == TransitionTrigger.Timer && exit.Wait is null && exit.Code == entry.Transition):
                        Error(ValidationCodes.WF020, entryPath, "A 'move' entry is the last one and names a timer transition of the step that has no 'wait'.");
                        break;
                    default:
                        break;
                }
            }
        }

        private void JobStep(Step step, List<Transition> exits, DefinitionPath path)
        {
            if (step.Job is not { } job)
            {
                Error(ValidationCodes.WF001, path, "A job step needs a 'job' block.");
                return;
            }

            if (!job.Type.StartsWith(document.Owner + ".", StringComparison.Ordinal))
            {
                Error(ValidationCodes.WF001, path.Property("job").Property("type"), $"A job type starts with the owner: '{document.Owner}.'.");
            }

            if (job.ResultInto is not null && document.Variables?.Find(job.ResultInto) is null)
            {
                Error(ValidationCodes.WF007, path.Property("job").Property("resultInto"), $"Variable '{job.ResultInto}' is not declared.");
            }

            // The input leaves the service inside the JobCreated event, which every reader of the jobs topic sees.
            foreach (var entry in job.Input.OrEmpty())
            {
                Value(entry.Value, path.Property("job").Property("input").Property(entry.Key), sensitiveAllowed: false);
            }

            var completed = Ordered(exits.Where(exit => exit.Trigger == TransitionTrigger.JobCompleted));
            if (completed.Count == 0 || completed[^1].Condition is not null)
            {
                Error(ValidationCodes.WF018, path, "A job step needs a 'jobCompleted' transition, and the last one has no condition.");
            }

            if (exits.Count(exit => exit.Trigger == TransitionTrigger.JobFailed && exit.ErrorCode is null) > 1)
            {
                Error(ValidationCodes.WF018, path, "At most one 'jobFailed' transition has no 'errorCode'.");
            }
        }

        private void ForkStep(Step step, List<Transition> exits, DefinitionPath path)
        {
            var branches = step.Branches.OrEmpty();
            if (branches.Count < 2)
            {
                Error(ValidationCodes.WF014, path.Property("branches"), "A fork has at least two branches.");
            }

            for (var i = 0; i < branches.Count; i++)
            {
                var branchPath = path.Property("branches").Index(i);
                if (!_steps.ContainsKey(branches[i].Start))
                {
                    Error(ValidationCodes.WF007, branchPath.Property("start"), $"Step '{branches[i].Start}' is not declared.");
                }

                Outputs(branches[i].Outputs, branchPath.Property("outputs"), declared: true);
            }

            if (step.Join is { Kind: JoinKind.Count } join && (join.Count < 1 || join.Count > branches.Count))
            {
                Error(ValidationCodes.WF014, path.Property("join"), "A count lies between 1 and the number of branches.");
            }

            if (step.EndEarlyOn is not null && step.Join?.Kind is not (JoinKind.All or JoinKind.Count))
            {
                Error(ValidationCodes.WF014, path.Property("endEarlyOn"), "'endEarlyOn' goes with 'all' or a count.");
            }

            OneJoined(exits, path);
        }

        private void CallStep(Step step, List<Transition> exits, DefinitionPath path)
        {
            if (step.Call is not { } call)
            {
                Error(ValidationCodes.WF001, path, "A call step needs a 'call' block.");
                return;
            }

            if (call.Definition == document.Key)
            {
                Warning(ValidationCodes.WF021, path.Property("call"), "The definition calls its own key.");
            }
            else if (!catalog.HasPublishedDefinition(call.Definition))
            {
                Error(ValidationCodes.WF014, path.Property("call").Property("definition"), $"Definition '{call.Definition}' has no published version.");
            }

            // A number names one version: it is there, and it is one a case can enter.
            if (call.EffectiveVersion.Number is { } number && !catalog.HasDefinitionVersion(call.Definition, number))
            {
                Error(ValidationCodes.WF014, path.Property("call").Property("version"), $"Definition '{call.Definition}' has no published or retired version {number}.");
            }

            // A sensitive value goes into a called case only as a variable that case keeps sensitive too.
            foreach (var entry in call.Input.OrEmpty())
            {
                var keptSecret = call.Definition == document.Key ? IsSensitive(entry.Key) : catalog.IsSensitive(call.Definition, entry.Key);
                Value(entry.Value, path.Property("call").Property("input").Property(entry.Key), sensitiveAllowed: keptSecret);
            }

            Outputs(call.Outputs, path.Property("call").Property("outputs"), declared: false);
            OneJoined(exits, path);
        }

        private void OneJoined(List<Transition> exits, DefinitionPath path)
        {
            if (exits.Count(exit => exit.Trigger == TransitionTrigger.Joined) != 1)
            {
                Error(ValidationCodes.WF014, path, "The step needs exactly one 'joined' transition.");
            }
        }

        private void Outputs(ValueList<string>? outputs, DefinitionPath path, bool declared)
        {
            foreach (var output in outputs.OrEmpty())
            {
                if (output == "outcome")
                {
                    Error(ValidationCodes.WF014, path, "No output is named 'outcome'.");
                }
                else if (declared && document.Variables?.Find(output) is null)
                {
                    Error(ValidationCodes.WF014, path, $"Output '{output}' is not a declared variable.");
                }
            }
        }

        // ---- transitions ----------------------------------------------------------------------------------------

        public void Transitions()
        {
            var seen = new HashSet<(string, string)>();
            for (var i = 0; i < document.Transitions.Count; i++)
            {
                var transition = document.Transitions[i];
                var path = TransitionsPath.Index(i);

                if (!seen.Add((transition.From, transition.Code)))
                {
                    Error(ValidationCodes.WF008, path.Property("code"), $"Step '{transition.From}' has two transitions '{transition.Code}'.");
                }

                if (!_steps.ContainsKey(transition.To))
                {
                    Error(ValidationCodes.WF007, path.Property("to"), $"Step '{transition.To}' is not declared.");
                }
                else if (_steps[transition.To].Kind == StepKind.Start)
                {
                    Error(ValidationCodes.WF008, path.Property("to"), "No transition leads to the start step.");
                }

                if (!_steps.TryGetValue(transition.From, out var from))
                {
                    Error(ValidationCodes.WF007, path.Property("from"), $"Step '{transition.From}' is not declared.");
                    continue;
                }

                if (!Allowed(from, transition))
                {
                    Error(ValidationCodes.WF008, path.Property("trigger"), $"A {Word(from.Kind)} step is not left by this kind of transition.");
                }

                Manual(transition, path);
                _reading = transition;
                Condition(transition.Condition, path.Property("condition"));
                _effects = true;
                Effects(transition.Effects, path.Property("effects"));
                _reading = null;
                _effects = false;

                switch (transition.Trigger)
                {
                    case TransitionTrigger.Automatic when transition.Condition is null && from.Kind is not (StepKind.Start or StepKind.Route):
                        Error(ValidationCodes.WF012, path, "An automatic transition without a condition leaves a start or a route step only.");
                        break;
                    case TransitionTrigger.Joined or TransitionTrigger.Deadlock when transition.Condition is not null:
                        Error(ValidationCodes.WF008, path.Property("condition"), "A 'joined' and a 'deadlock' transition have no condition.");
                        break;
                    case TransitionTrigger.Message when transition.Message is null || document.Messages.OrEmpty().All(message => message.Name != transition.Message):
                        Error(ValidationCodes.WF019, path.Property("message"), "A 'message' transition names a declared message.");
                        break;
                    case TransitionTrigger.Timer:
                        Timer(from, transition, path);
                        break;
                    default:
                        break;
                }
            }
        }

        private void Manual(Transition transition, DefinitionPath path)
        {
            if (transition.Trigger != TransitionTrigger.Manual)
            {
                if (transition.On is not null || transition.Form is not null || transition.Rights is not null
                    || transition.RequiresComment is not null || transition.RequiresReason is not null)
                {
                    Error(ValidationCodes.WF008, path, "'on', 'form', 'rights', 'requiresComment' and 'requiresReason' belong to a manual transition.");
                }

                return;
            }

            if (transition.Name is null)
            {
                Error(ValidationCodes.WF008, path.Property("name"), "A manual transition needs a name.");
            }

            if (transition.IsCaseAction && transition.Rights?.Allow is null)
            {
                Error(ValidationCodes.WF008, path.Property("rights"), "A case action carries 'rights.allow'.");
            }

            Groups(transition.Rights?.Allow, path.Property("rights").Property("allow"));
            foreach (var step in (transition.Rights?.NotActorOf).OrEmpty())
            {
                if (!_steps.ContainsKey(step))
                {
                    Error(ValidationCodes.WF007, path.Property("rights").Property("notActorOf"), $"Step '{step}' is not declared.");
                }
            }

            if (transition.EffectiveRequiresReason && transition.ReasonList is null)
            {
                Error(ValidationCodes.WF008, path.Property("reasonList"), "'requiresReason' needs a 'reasonList'.");
            }

            if (transition.ReasonList is not null && document.ReasonLists?.Find(transition.ReasonList) is null)
            {
                Error(ValidationCodes.WF007, path.Property("reasonList"), $"Reason list '{transition.ReasonList}' is not declared.");
            }

            var form = transition.Form.OrEmpty();
            for (var i = 0; i < form.Count; i++)
            {
                if (document.Variables?.Find(form[i].Key) is null)
                {
                    Error(ValidationCodes.WF010, path.Property("form").Index(i).Property("key"), $"Variable '{form[i].Key}' is not declared.");
                }
            }
        }

        private void Timer(Step from, Transition transition, DefinitionPath path)
        {
            var moves = (from.Task?.Escalation).OrEmpty()
                .Count(entry => entry.Action == EscalationAction.Move && entry.Transition == transition.Code);
            if ((transition.Wait is null ? 0 : 1) + moves != 1)
            {
                Error(ValidationCodes.WF009, path, "A timer transition has exactly one source: its own 'wait', or one escalation 'move'.");
            }

            if (transition.Wait is LiteralDuration { Period: var period } && (period.IsNegative || period.IsZero || period.Total > TimeSpan.FromDays(MaxWaitDays)))
            {
                Error(ValidationCodes.WF009, path.Property("wait"), $"A wait is positive and at most {MaxWaitDays} days.");
            }
        }

        private static bool Allowed(Step from, Transition transition) => (from.Kind, transition.Trigger) switch
        {
            (StepKind.Start or StepKind.Route, var trigger) => trigger == TransitionTrigger.Automatic,
            (StepKind.End, _) => false,
            (StepKind.Task, TransitionTrigger.Manual or TransitionTrigger.Timer or TransitionTrigger.Message or TransitionTrigger.Automatic) => true,
            (StepKind.Task, TransitionTrigger.Deadlock) => true,
            (StepKind.Wait, TransitionTrigger.Timer or TransitionTrigger.Message or TransitionTrigger.Automatic) => true,
            (StepKind.Job, TransitionTrigger.JobCompleted or TransitionTrigger.JobFailed or TransitionTrigger.Timer or TransitionTrigger.Message) => true,
            (StepKind.Fork or StepKind.Call, TransitionTrigger.Joined or TransitionTrigger.Timer or TransitionTrigger.Message) => true,
            (StepKind.Wait or StepKind.Job or StepKind.Fork or StepKind.Call, TransitionTrigger.Manual) => transition.IsCaseAction,
            _ => false,
        };

        // ---- flow -----------------------------------------------------------------------------------------------

        public void Flow()
        {
            var start = document.Steps.FirstOrDefault(step => step.Kind == StepKind.Start);
            if (start is null)
            {
                return;
            }

            // Every step belongs to one region: the main flow, or one branch of one fork.
            var regionOf = new Dictionary<string, string>(StringComparer.Ordinal);
            Region(start.Code, "the main flow", regionOf);
            foreach (var branch in document.Steps.SelectMany(step => step.Branches.OrEmpty()))
            {
                if (!_steps.ContainsKey(branch.Start))
                {
                    continue;
                }

                var steps = Region(branch.Start, "branch " + branch.Code, regionOf);
                if (!steps.Any(code => _steps[code].Kind == StepKind.End))
                {
                    Error(ValidationCodes.WF003, StepsPath, $"Branch '{branch.Code}' reaches no end step.");
                }
            }

            // An end must be reachable from every step, or a case that gets there can never close.
            var reachesEnd = new HashSet<string>(document.Steps.Where(step => step.Kind == StepKind.End).Select(step => step.Code), StringComparer.Ordinal);
            var incoming = document.Transitions.ToLookup(transition => transition.To, transition => transition.From, StringComparer.Ordinal);
            var queue = new Queue<string>(reachesEnd);
            while (queue.TryDequeue(out var code))
            {
                foreach (var from in incoming[code])
                {
                    if (reachesEnd.Add(from))
                    {
                        queue.Enqueue(from);
                    }
                }
            }

            for (var i = 0; i < document.Steps.Count; i++)
            {
                var step = document.Steps[i];
                if (!regionOf.ContainsKey(step.Code))
                {
                    Warning(ValidationCodes.WF004, StepsPath.Index(i), $"Step '{step.Code}' is not reachable.");
                }
                else if (!reachesEnd.Contains(step.Code))
                {
                    Error(ValidationCodes.WF005, StepsPath.Index(i), $"No end step is reachable from '{step.Code}'.");
                }
            }

            AutomaticCycle();
        }

        private List<string> Region(string first, string name, Dictionary<string, string> regionOf)
        {
            var steps = new List<string>();
            var stack = new Stack<string>([first]);
            while (stack.TryPop(out var code))
            {
                if (regionOf.TryGetValue(code, out var owner))
                {
                    if (owner != name)
                    {
                        Error(ValidationCodes.WF014, StepsPath, $"Step '{code}' belongs to {owner} and to {name}: regions are disjoint.");
                    }

                    continue;
                }

                regionOf[code] = name;
                steps.Add(code);
                foreach (var exit in _exits[code])
                {
                    if (_steps.ContainsKey(exit.To))
                    {
                        stack.Push(exit.To);
                    }
                }
            }

            return steps;
        }

        private void AutomaticCycle()
        {
            // A loop made only of moves that never wait never stops: unconditional automatic transitions, and the
            // joined transition of a fork that waits for no branch.
            var unwaited = document.Steps
                .Where(step => step is { Kind: StepKind.Fork, Join.Kind: JoinKind.None })
                .Select(step => step.Code)
                .ToHashSet(StringComparer.Ordinal);
            var next = document.Transitions
                .Where(transition => transition is { Trigger: TransitionTrigger.Automatic, Condition: null }
                    || (transition.Trigger == TransitionTrigger.Joined && unwaited.Contains(transition.From)))
                .ToLookup(transition => transition.From, transition => transition.To, StringComparer.Ordinal);
            var state = new Dictionary<string, int>(StringComparer.Ordinal);

            bool Visit(string code)
            {
                if (state.TryGetValue(code, out var seen))
                {
                    return seen == 1;
                }

                state[code] = 1;
                var loops = next[code].Any(Visit);
                state[code] = 2;
                return loops;
            }

            foreach (var step in document.Steps)
            {
                if (Visit(step.Code))
                {
                    Error(ValidationCodes.WF006, StepsPath, $"A cycle of moves that never wait (unconditional automatic transitions, joined transitions of forks that wait for no branch) passes through '{step.Code}'.");
                    return;
                }
            }
        }

        // ---- rules ----------------------------------------------------------------------------------------------

        private void Effects(ValueList<Effect>? effects, DefinitionPath path)
        {
            var list = effects.OrEmpty();
            for (var i = 0; i < list.Count; i++)
            {
                var effectPath = path.Index(i);
                switch (list[i])
                {
                    case SetVariablesEffect set:
                        foreach (var entry in set.Set)
                        {
                            Variable(entry.Key, effectPath.Property("set"));
                            // A sensitive value is copied only into a variable that is sensitive too: a copy in a
                            // plain variable would leave by every door the plain one may use.
                            Value(entry.Value, effectPath.Property("set").Property(entry.Key), sensitiveAllowed: IsSensitive(entry.Key));
                        }

                        break;
                    case IncrementEffect increment when document.Variables?.Find(increment.Variable) is not { Type: VariableType.Number }:
                        Error(ValidationCodes.WF013, effectPath.Property("variable"), $"'{increment.Variable}' is not a declared number variable.");
                        break;
                    case DecideEffect decide:
                        if (document.Decisions.OrEmpty().All(decision => decision.Code != decide.Decision))
                        {
                            Error(ValidationCodes.WF007, effectPath.Property("decision"), $"Decision '{decide.Decision}' is not declared.");
                        }

                        Variable(decide.Into, effectPath.Property("into"));
                        break;
                    case NotifyEffect notify when string.IsNullOrEmpty(notify.Template) || !notify.To.IsEnumerableWithHolder:
                        Error(ValidationCodes.WF013, effectPath, "A 'notify' effect has a 'template' and a 'to' that names people.");
                        break;
                    case RaiseSignalEffect signal:
                        foreach (var entry in signal.Payload)
                        {
                            Value(entry.Value, effectPath.Property("payload").Property(entry.Key), sensitiveAllowed: false);
                        }

                        break;
                    default:
                        break;
                }
            }
        }

        private void Condition(Condition? condition, DefinitionPath path)
        {
            switch (condition)
            {
                case AllCondition all:
                    foreach (var inner in all.Conditions)
                    {
                        Condition(inner, path);
                    }

                    break;
                case AnyCondition any:
                    foreach (var inner in any.Conditions)
                    {
                        Condition(inner, path);
                    }

                    break;
                case NotCondition not:
                    Condition(not.Condition, path);
                    break;
                case FieldCondition field:
                    Field(field.Field, path);
                    if (field.ValueOf is not null)
                    {
                        Field(field.ValueOf, path);
                    }

                    break;
                default:
                    break;
            }
        }

        private void Value(Value value, DefinitionPath path, bool sensitiveAllowed = true)
        {
            if (value is not ReferenceValue reference)
            {
                return;
            }

            Field(reference.Path, path);
            if (!sensitiveAllowed && SensitiveRead(reference.Path) is { } key)
            {
                Error(ValidationCodes.WF013, path, $"The sensitive variable '{key}' never leaves the service.");
            }
        }

        private bool IsSensitive(string variable) => document.Variables?.Find(variable) is { EffectiveSensitive: true };

        /// <summary>
        /// The sensitive variable a reference reads, or null: a variable of this definition, the output of a branch
        /// (a branch runs on this definition), or the output of a call (the called definition says).
        /// </summary>
        private string? SensitiveRead(FieldPath field) => field switch
        {
            { Root: FieldRoot.Vars, First: { } key } when IsSensitive(key) => key,
            { Root: FieldRoot.Branches, Segments: { Count: >= 2 } segments } when IsSensitive(segments[1]) => segments[1],
            { Root: FieldRoot.Calls, Segments: { Count: >= 2 } segments }
                when _steps.GetValueOrDefault(segments[0])?.Call is { } call
                    && (call.Definition == document.Key ? IsSensitive(segments[1]) : catalog.IsSensitive(call.Definition, segments[1])) => segments[1],
            _ => null,
        };

        /// <summary>WF010: a title shows only what anyone who sees the task or the case may see.</summary>
        private void Title(BilingualText? title, DefinitionPath path)
        {
            if (title is null)
            {
                return;
            }

            foreach (var (language, text) in new[] { ("en", title.En), ("ar", title.Ar) })
            {
                // A title that cannot be read was refused when the document was read.
                if (!TitleTemplate.TryParse(text, out var template))
                {
                    continue;
                }

                foreach (var field in template.Placeholders)
                {
                    var allowed = field is { Root: FieldRoot.Case, Tail: "businessKey" }
                        || (field is { Root: FieldRoot.Vars, First: { } key } && document.Variables?.Find(key) is { EffectiveSensitive: false });
                    if (!allowed)
                    {
                        Error(ValidationCodes.WF010, path.Property(language), $"The placeholder '{{{field}}}' is not a declared variable that is not sensitive, nor case.businessKey.");
                    }
                }
            }
        }

        private void Field(FieldPath field, DefinitionPath path)
        {
            if (field is { Root: FieldRoot.Vars, First: { } key } && document.Variables?.Find(key) is null)
            {
                Error(ValidationCodes.WF011, path, $"'{field}' reads a variable that is not declared.");
            }

            // What a trigger brings is there only while the transition it takes is chosen and its effects run: read
            // anywhere else it would be nothing, and a rule would quietly take its fallback.
            switch (field.Root)
            {
                case FieldRoot.Job when _reading?.Trigger is not (TransitionTrigger.JobCompleted or TransitionTrigger.JobFailed):
                    Error(ValidationCodes.WF011, path, $"'{field}' is read only by the condition and the effects of a 'jobCompleted' or 'jobFailed' transition.");
                    break;
                case FieldRoot.Job when !(field.First == "result" || field is { First: "errorCode", Segments.Count: 1 }):
                    Error(ValidationCodes.WF011, path, $"'{field}' is not a field of a job: job.result.<path> or job.errorCode.");
                    break;
                case FieldRoot.Message when _reading is { Trigger: not TransitionTrigger.Message }:
                    Error(ValidationCodes.WF011, path, $"'{field}' is read only by a 'message' transition.");
                    break;
                case FieldRoot.Step when field is { First: "enteredAt", Segments.Count: 1 }:
                    break;
                case FieldRoot.Step when field is { First: "votes", Segments.Count: 2 }:
                    var voted = _effects
                        && _reading is { Trigger: TransitionTrigger.Manual or TransitionTrigger.Deadlock } taken
                        && _steps.TryGetValue(taken.From, out var from)
                        && from.Task?.Multi is not null;
                    if (!voted)
                    {
                        Error(ValidationCodes.WF011, path, $"'{field}' is read only by the effects of an action or of the 'deadlock' transition of a step several people vote on.");
                    }
                    else if (!_exits[_reading!.From].Any(exit => exit.Trigger == TransitionTrigger.Manual && exit.Code == field.Segments[1]))
                    {
                        Error(ValidationCodes.WF011, path, $"'{field}' names no action of step '{_reading.From}'.");
                    }

                    break;
                case FieldRoot.Step:
                    Error(ValidationCodes.WF011, path, $"'{field}' is not a field of a step: step.enteredAt or step.votes.<TRANSITION>.");
                    break;
            }
        }

        private void Variable(string key, DefinitionPath path)
        {
            if (document.Variables?.Find(key) is null)
            {
                Error(ValidationCodes.WF007, path, $"Variable '{key}' is not declared.");
            }
        }

        private void Groups(ActorRule? rule, DefinitionPath path)
        {
            foreach (var group in (rule?.Groups).OrEmpty())
            {
                // Without any group in the catalog the caller did not load the directory: nothing to compare with.
                if (catalog.Groups.Count > 0 && catalog.MembersOf(group.EffectiveSource(document.Owner), group.Code) == 0)
                {
                    Warning(ValidationCodes.WF021, path, $"Group '{group}' has no member.");
                }
            }
        }

        private void Duplicates(IEnumerable<string> codes, DefinitionPath path, string what)
        {
            foreach (var code in codes.GroupBy(code => code, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
            {
                Error(ValidationCodes.WF001, path, $"The {what} code '{code}' is used twice.");
            }
        }

        private static List<Transition> Ordered(IEnumerable<Transition> transitions) =>
            transitions.OrderBy(transition => transition.Order).ThenBy(transition => transition.Code, StringComparer.Ordinal).ToList();

        private static string Word(StepKind kind) => DefinitionVocabulary.WordOf(kind);

        private void Error(string code, DefinitionPath path, string message) => Findings.Add(ValidationFinding.Error(code, path, message));

        private void Warning(string code, DefinitionPath path, string message) => Findings.Add(ValidationFinding.Warning(code, path, message));
    }
}
