using System.Collections;
using System.Reflection;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;
using Workflow.Domain.Definitions.Model;
using Workflow.Domain.Rules;

namespace Workflow.Domain.Tests.Definitions;

/// <summary>The parser reads <see cref="FullDocument"/>, and the model holds each value as it is written.</summary>
public sealed class DefinitionParserTests
{
    private static readonly DefinitionDocument Document = Parse(FullDocument.Json);

    [Fact]
    public void parser_reads_the_document_that_writes_every_property()
    {
        var result = DefinitionParser.Parse(FullDocument.Json);

        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Findings));
        Assert.Empty(result.Findings);
        Assert.True(result.Report.IsValid);
    }

    [Fact]
    public void header_holds_each_value()
    {
        Assert.Equal(1, Document.SchemaVersion);
        Assert.Equal("buying.purchase-approval", Document.Key);
        Assert.Equal("buying", Document.Owner);
        Assert.Equal(new BilingualText("Purchase approval", "اعتماد الشراء"), Document.Name);
        Assert.Equal(new BilingualText("Purchase {vars.reference}", "شراء {vars.reference}"), Document.CaseTitle);
        Assert.Equal("default", Document.Calendar);
    }

    [Fact]
    public void access_holds_each_value()
    {
        var expected = new DefinitionAccess
        {
            Start = Groups("REQUESTERS"),
            Read = Groups("AUDITORS"),
            Administer = Groups("BUYING_ADMINS"),
            Clients = ["reporting"],
        };

        Assert.Equal(expected, Document.Access);
    }

    [Fact]
    public void variables_hold_each_value_in_the_sequence_of_the_document()
    {
        var variables = Document.Variables!;

        Assert.Equal(
            ["reference", "amount", "managerId", "iban", "category", "urgent", "neededOn", "approvedAt", "committee", "level"],
            variables.Keys);
        Assert.Equal(new VariableDeclaration { Type = VariableType.String, Required = true, MaxLength = 40 }, variables["reference"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Number, Required = true, Min = 0, Max = 5000000.5m }, variables["amount"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.String }, variables["managerId"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.String, Sensitive = true }, variables["iban"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.String, Enum = ["GOODS", "SERVICES"] }, variables["category"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Boolean }, variables["urgent"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Date }, variables["neededOn"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Datetime }, variables["approvedAt"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Array }, variables["committee"]);
        Assert.Equal(new VariableDeclaration { Type = VariableType.Object }, variables["level"]);
    }

    [Fact]
    public void queues_hold_each_value()
    {
        ValueList<QueueDeclaration> expected =
        [
            new()
            {
                Code = "FINANCE",
                Name = new("Finance", "المالية"),
                Audience = Groups("FINANCE"),
                Distribution = QueueDistribution.ShortestQueue,
                CapacityPerPerson = 15,
                ReturnAfterAbsence = Period("PT30M"),
            },
            new()
            {
                Code = "LEGAL",
                Name = new("Legal", "الشؤون القانونية"),
                Audience = Groups("LEGAL"),
                Distribution = QueueDistribution.Pull,
            },
            new()
            {
                Code = "DESK",
                Name = new("Desk", "المكتب"),
                Audience = Groups("hr:LINE_MANAGERS"),
                Distribution = QueueDistribution.RoundRobin,
                CapacityPerPerson = 4,
                ReturnAfterAbsence = new SettingDuration("desk.return-after"),
            },
        ];

        AssertSame(expected, Document.Queues);
    }

    [Fact]
    public void reason_lists_hold_each_value()
    {
        OrderedMap<ValueList<Reason>> expected =
        [
            new("REJECT_REASONS", [new Reason("BUDGET", new("No budget", "لا توجد ميزانية"))]),
        ];

        Assert.Equal(expected, Document.ReasonLists);
    }

    [Fact]
    public void decisions_hold_each_value()
    {
        ValueList<DecisionTable> expected =
        [
            new()
            {
                Code = "LEVEL",
                HitPolicy = HitPolicy.First,
                Rules =
                [
                    new()
                    {
                        When = Test("vars.amount", ConditionOperator.Gt, 100000),
                        Then = OrderedMap.Of<DataValue>(("route", "DIRECTOR"), ("sla", "P1D")),
                    },
                ],
                Default = OrderedMap.Of<DataValue>(("route", "MANAGER"), ("sla", "P2D")),
            },
            new()
            {
                Code = "RISK",
                HitPolicy = HitPolicy.Unique,
                Rules = [],
                Default = OrderedMap.Of<DataValue>(("risk", 0)),
            },
        ];

        AssertSame(expected, Document.Decisions);
    }

    [Fact]
    public void messages_hold_each_value()
    {
        ValueList<MessageDeclaration> expected =
        [
            new()
            {
                Name = "purchase-withdrawn",
                Payload = [new("reason", new VariableDeclaration { Type = VariableType.String, MaxLength = 200 })],
                WhenNotAwaited = WhenNotAwaited.Refuse,
            },
            new()
            {
                Name = "purchase-requested",
                Payload =
                [
                    new("reference", new VariableDeclaration { Type = VariableType.String, Required = true }),
                    new("amount", new VariableDeclaration { Type = VariableType.Number }),
                ],
                WhenNotAwaited = WhenNotAwaited.Keep,
                KeepFor = Period("P7D"),
                Starts = new MessageStarts
                {
                    Variables = [new("reference", Reference("message.reference")), new("amount", Reference("message.amount"))],
                },
            },
        ];

        AssertSame(expected, Document.Messages);
    }

    [Fact]
    public void steps_of_the_kinds_without_a_block_hold_each_value()
    {
        Assert.Equal(new Step { Code = "START", Kind = StepKind.Start, Name = new("Start", "البداية") }, StepOf("START"));
        Assert.Equal(new Step { Code = "HOLD", Kind = StepKind.Wait, Name = new("Hold", "انتظار") }, StepOf("HOLD"));
        Assert.Equal(
            new Step
            {
                Code = "CLASSIFY",
                Kind = StepKind.Route,
                Name = new("Classify", "تصنيف"),
                OnEnter = [new DecideEffect { Decision = "LEVEL", Into = "level" }],
                OnExit = [new IncrementEffect { Variable = "amount", By = 2.5m }],
            },
            StepOf("CLASSIFY"));
        Assert.Equal(
            new Step { Code = "APPROVED", Kind = StepKind.End, Name = new("Approved", "معتمد"), Outcome = "APPROVED" },
            StepOf("APPROVED"));
    }

    [Fact]
    public void task_step_holds_every_property_of_the_task_block()
    {
        var expected = new TaskBlock
        {
            Title = new("Approve purchase", "اعتماد الشراء"),
            Queue = "FINANCE",
            Actors = new ActorRule
            {
                Users = [new LiteralUser(FullDocument.UserId), new ReferenceUser(Field("vars.managerId"))],
                Groups = [new GroupRef(null, "FINANCE"), new GroupRef("hr", "LINE_MANAGERS")],
                Scoped = true,
                Permission = "Workflow.Tasks.Administer",
                ManagerOf = new ManagerOf { Of = ManagerOfSubject.Starter },
                Starter = true,
            },
            Assignment = TaskAssignment.Distribute,
            RetainFrom = "REVIEW",
            HolderOnly = true,
            Multi = new MultiBlock
            {
                Mode = MultiMode.Parallel,
                Completion = [new("APPROVE", CompletionRule.OfCount(2)), new("REJECT", CompletionRule.Any)],
            },
            Sla = Period("P2D"),
            SlaFrom = SlaFrom.StepEntry,
            BusinessTime = true,
            Escalation =
            [
                new() { After = Period("-PT4H"), Action = EscalationAction.Notify, To = new ActorRule { Holder = true }, Template = "task-due-soon" },
                new()
                {
                    After = Period("PT0S"),
                    Action = EscalationAction.Notify,
                    To = new ActorRule { ManagerOf = new ManagerOf { Of = ManagerOfSubject.Holder } },
                    Template = "task-overdue",
                },
                new() { After = Period("P1D"), Action = EscalationAction.Reassign, To = Groups("SUPERVISORS") },
                new() { After = Period("P2D"), Action = EscalationAction.Move, Transition = "ESCALATE" },
            ],
            Fallback = Groups("BUYING_ADMINS"),
        };

        var step = StepOf("MANAGER_REVIEW");

        Assert.Equal(StepKind.Task, step.Kind);
        Assert.Equal(new BilingualText("Manager review", "مراجعة المدير"), step.Name);
        Assert.Equal(expected.Actors, step.Task!.Actors);
        Assert.Equal(expected.Multi, step.Task.Multi);
        AssertSame(expected.Escalation, step.Task.Escalation);
        Assert.Equal(expected, step.Task);
    }

    [Fact]
    public void task_steps_hold_the_other_spellings()
    {
        var committee = new TaskBlock
        {
            Title = new("Decide on {case.businessKey}", "قرار {case.businessKey}"),
            Actors = new ActorRule
            {
                Users = [new ReferenceUser(Field("vars.committee"))],
                ManagerOf = new ManagerOf { Of = new ReferenceSubject(Field("vars.managerId")), Relation = "line", Source = "hr" },
            },
            Multi = new MultiBlock { Mode = MultiMode.Sequential, Completion = [new("APPROVE", CompletionRule.All)] },
            Sla = new SettingDuration("committee.sla"),
            SlaFrom = SlaFrom.CaseStart,
        };

        Assert.Equal(committee, StepOf("COMMITTEE").Task);
        Assert.Equal(
            new TaskBlock { Title = new("Offered", "معروضة"), Assignment = TaskAssignment.Offer, Sla = new ReferenceDuration(Field("vars.level.sla")) },
            StepOf("OFFERED").Task);
        Assert.Equal(TaskAssignment.Direct, StepOf("DIRECT").Task!.Assignment);
        Assert.Equal(TaskAssignment.Starter, StepOf("BY_STARTER").Task!.Assignment);
        Assert.Equal(TaskAssignment.Retain, StepOf("RETAINED").Task!.Assignment);
    }

    [Fact]
    public void job_step_holds_each_value()
    {
        var expected = new JobBlock
        {
            Type = "buying.record-approval",
            Input = [new("reference", Reference("vars.reference"))],
            ResultInto = "record",
            Retries = 3,
            Backoff = Period("PT1M"),
            Timeout = Period("PT15M"),
        };

        Assert.Equal(expected, StepOf("RECORD").Job);
        Assert.Equal(StepKind.Job, StepOf("RECORD").Kind);
    }

    [Fact]
    public void fork_steps_hold_each_value()
    {
        var reviews = new Step
        {
            Code = "REVIEWS",
            Kind = StepKind.Fork,
            Name = new("Reviews", "المراجعات"),
            Branches =
            [
                new() { Code = "FINANCE", Start = "FIN_REVIEW", Outputs = ["finNote"] },
                new() { Code = "LEGAL", Start = "LEGAL_REVIEW" },
            ],
            Join = Join.All,
            EndEarlyOn = ["REJECTED"],
        };

        Assert.Equal(reviews, StepOf("REVIEWS"));
        Assert.Equal(Join.Any, StepOf("FIRST_OF").Join);
        Assert.Equal(Join.OfCount(2), StepOf("TWO_OF").Join);
        Assert.Equal(JoinKind.Count, StepOf("TWO_OF").Join!.Kind);
        Assert.Equal(2, StepOf("TWO_OF").Join!.Count);
        Assert.Equal(Join.None, StepOf("DETACHED").Join);
    }

    [Fact]
    public void call_steps_hold_each_value()
    {
        var expected = new CallBlock
        {
            Definition = "buying.vendor-check",
            Version = CallVersion.Latest,
            Input = [new("vendorId", Reference("vars.vendorId"))],
            Outputs = ["score"],
        };

        Assert.Equal(expected, StepOf("VENDOR_CHECK").Call);
        Assert.Equal(new CallBlock { Definition = "buying.vendor-check", Version = CallVersion.Of(3) }, StepOf("PINNED_CHECK").Call);
    }

    [Fact]
    public void manual_transition_holds_every_property()
    {
        var expected = new Transition
        {
            Code = "APPROVE",
            From = "FIN_REVIEW",
            To = "FIN_OK",
            Trigger = TransitionTrigger.Manual,
            Order = 1,
            Name = new("Approve", "اعتماد"),
            On = TransitionOn.Task,
            Condition = new AllCondition(
            [
                Test("vars.amount", ConditionOperator.Gt, 1000),
                new AnyCondition(
                [
                    Test("vars.category", ConditionOperator.In, DataValue.ListOf("GOODS")),
                    new NotCondition(Test("actor.groups", ConditionOperator.Contains, "FINANCE")),
                ]),
            ]),
            Rights = new TransitionRights
            {
                Allow = new ActorRule { Permission = "Workflow.Tasks.Work" },
                NotStarter = true,
                NotActorOf = ["MANAGER_REVIEW"],
            },
            Form =
            [
                new() { Key = "finNote", Label = new("Note", "ملاحظة"), Type = FormFieldType.Textarea, MaxLength = 500 },
                new() { Key = "reference", Label = new("Reference", "المرجع"), Type = FormFieldType.Text, Required = true },
                new() { Key = "amount", Label = new("Amount", "المبلغ"), Type = FormFieldType.Number, Min = 0, Max = 100 },
                new() { Key = "urgent", Label = new("Urgent", "عاجل"), Type = FormFieldType.Boolean },
                new() { Key = "neededOn", Label = new("Needed on", "مطلوب في"), Type = FormFieldType.Date },
                new() { Key = "approvedAt", Label = new("Approved at", "اعتمد في"), Type = FormFieldType.Datetime },
                new()
                {
                    Key = "category",
                    Label = new("Category", "الفئة"),
                    Type = FormFieldType.Select,
                    Options = [new FormOption("GOODS", new("Goods", "بضائع")), new FormOption("SERVICES", new("Services", "خدمات"))],
                },
                new()
                {
                    Key = "committee",
                    Label = new("Committee", "اللجنة"),
                    Type = FormFieldType.Multiselect,
                    Options = [new FormOption(1, new("One", "واحد"))],
                },
            ],
            RequiresComment = false,
            RequiresReason = false,
            ReasonList = "REJECT_REASONS",
            Effects =
            [
                new SetVariablesEffect
                {
                    Set = [new("approvedAt", NowValue.Instance), new("urgent", new LiteralValue(false)), new("category", Reference("vars.category"))],
                },
                new IncrementEffect { Variable = "amount" },
                new DecideEffect { Decision = "LEVEL", Into = "level" },
                new SetPriorityEffect { Value = new LiteralValue(7) },
                new RaiseSignalEffect
                {
                    Type = "purchase-approved",
                    Payload =
                    [
                        new("reference", Reference("vars.reference")),
                        new("at", NowValue.Instance),
                        new("tags", new LiteralValue(DataValue.ListOf("a", 1, true, DataValue.Null, DataValue.MapOf(("k", "v"))))),
                    ],
                },
                new NotifyEffect
                {
                    To = new ActorRule { ManagerOf = new ManagerOf { Of = ManagerOfSubject.Holder }, Holder = true },
                    Template = "purchase-approved",
                },
            ],
        };

        var transition = TransitionOf("APPROVE");

        Assert.Equal(expected.Condition, transition.Condition);
        Assert.Equal(expected.Rights, transition.Rights);
        AssertSame(expected.Form, transition.Form);
        AssertSame(expected.Effects, transition.Effects);
        Assert.Equal(expected, transition);
    }

    [Fact]
    public void case_action_holds_each_value()
    {
        var expected = new Transition
        {
            Code = "WITHDRAW",
            From = "MANAGER_REVIEW",
            To = "APPROVED",
            Trigger = TransitionTrigger.Manual,
            Order = 2,
            Name = new("Withdraw", "سحب"),
            On = TransitionOn.Case,
            Rights = new TransitionRights { Allow = new ActorRule { Starter = true } },
            RequiresComment = true,
            RequiresReason = true,
            ReasonList = "REJECT_REASONS",
        };

        Assert.Equal(expected, TransitionOf("WITHDRAW"));
    }

    [Fact]
    public void condition_holds_every_operator_and_every_root()
    {
        var expected = new AllCondition(
        [
            Test("vars.level.route", ConditionOperator.Eq, "DIRECTOR"),
            Test("case.priority", ConditionOperator.Ne, 5),
            Test("vars.amount", ConditionOperator.Gte, valueOf: "settings.limit"),
            Test("vars.amount", ConditionOperator.Lt, 100000),
            Test("vars.amount", ConditionOperator.Lte, 100000),
            Test("vars.category", ConditionOperator.Nin, DataValue.ListOf("GOODS", "SERVICES")),
            Test("vars.reference", ConditionOperator.StartsWith, "PO-"),
            Test("vars.managerId", ConditionOperator.Exists),
            Test("vars.iban", ConditionOperator.Empty),
            Test("step.enteredAt", ConditionOperator.Lt, valueOf: "now"),
            Test("branches.FINANCE.outcome", ConditionOperator.Eq, "REJECTED"),
            Test("calls.VENDOR_CHECK.score", ConditionOperator.Gt, 0.5m),
            Test("message.reason", ConditionOperator.Ne, DataValue.Null),
            Test("job.errorCode", ConditionOperator.Eq, "DUPLICATE"),
        ]);

        var condition = Assert.IsType<AllCondition>(TransitionOf("SORT").Condition);

        AssertSame(expected.Conditions, condition.Conditions);
        Assert.Equal(TransitionTrigger.Automatic, TransitionOf("SORT").Trigger);
    }

    [Fact]
    public void transitions_of_the_other_triggers_hold_each_value()
    {
        Assert.Equal(
            Timer("GIVE_UP", "HOLD", "APPROVED", 1) with { Wait = Period("P10D"), BusinessTime = false },
            TransitionOf("GIVE_UP"));
        Assert.Equal(
            Timer("BY_SETTING", "HOLD", "APPROVED", 2) with { Wait = new SettingDuration("hold.limit"), BusinessTime = true },
            TransitionOf("BY_SETTING"));
        Assert.Equal(
            Timer("BY_FIELD", "HOLD", "APPROVED", 3) with { Wait = new ReferenceDuration(Field("vars.level.sla")) },
            TransitionOf("BY_FIELD"));
        Assert.Equal(Timer("ESCALATE", "MANAGER_REVIEW", "COMMITTEE", 4), TransitionOf("ESCALATE"));
        Assert.Equal(
            Timer("HOST_WITHDREW", "HOLD", "APPROVED", 5) with { Trigger = TransitionTrigger.Message, Message = "purchase-withdrawn" },
            TransitionOf("HOST_WITHDREW"));
        Assert.Equal(
            Timer("RECORDED", "RECORD", "APPROVED", 1) with { Trigger = TransitionTrigger.JobCompleted },
            TransitionOf("RECORDED"));
        Assert.Equal(
            Timer("REFUSED", "RECORD", "APPROVED", 2) with { Trigger = TransitionTrigger.JobFailed, ErrorCode = "DUPLICATE" },
            TransitionOf("REFUSED"));
        Assert.Equal(
            Timer("JOINED", "REVIEWS", "CLASSIFY", 1) with { Trigger = TransitionTrigger.Joined },
            TransitionOf("JOINED"));
        Assert.Equal(
            Timer("STUCK", "MANAGER_REVIEW", "COMMITTEE", 9) with { Trigger = TransitionTrigger.Deadlock },
            TransitionOf("STUCK"));
    }

    [Fact]
    public void layout_is_kept_as_it_is_written()
    {
        var expected = DataValue.MapOf(
            ("steps", DataValue.MapOf(("START", DataValue.MapOf(("x", 40), ("y", 80.5m))))),
            ("zoom", 1),
            ("$designer", "v2"),
            ("notes", DataValue.ListOf("draft", DataValue.Null, true)));

        Assert.Equal(expected, Document.Layout);
        Assert.Equal(["steps", "zoom", "$designer", "notes"], Document.Layout!.AsMap()!.Keys);
    }

    [Fact]
    public void lists_keep_the_sequence_of_the_document()
    {
        Assert.Equal(
            ["START", "CLASSIFY", "MANAGER_REVIEW", "COMMITTEE", "OFFERED", "DIRECT", "BY_STARTER", "RETAINED", "HOLD", "RECORD", "REVIEWS", "FIRST_OF", "TWO_OF", "DETACHED", "VENDOR_CHECK", "PINNED_CHECK", "APPROVED"],
            Document.Steps.Select(step => step.Code));
        Assert.Equal(
            ["APPROVE", "WITHDRAW", "SORT", "GIVE_UP", "BY_SETTING", "BY_FIELD", "ESCALATE", "HOST_WITHDREW", "RECORDED", "REFUSED", "JOINED", "STUCK"],
            Document.Transitions.Select(transition => transition.Code));
    }

    [Fact]
    public void parser_applies_no_default()
    {
        var minimal = Parse(Documents.Minimal);

        Assert.Null(minimal.CaseTitle);
        Assert.Null(minimal.Calendar);
        Assert.Null(minimal.Access);
        Assert.Null(minimal.Variables);
        Assert.Null(minimal.Queues);
        Assert.Null(minimal.ReasonLists);
        Assert.Null(minimal.Decisions);
        Assert.Null(minimal.Messages);
        Assert.Null(minimal.Layout);
        Assert.Equal(new Transition { Code = "BEGIN", From = "START", To = "DONE", Trigger = TransitionTrigger.Automatic, Order = 1 }, minimal.Transitions[0]);
        Assert.Equal("default", minimal.EffectiveCalendar);
    }

    [Fact]
    public void written_empty_is_not_the_same_as_not_written()
    {
        var withEmptyLists = Parse(Documents.Minimal.Replace("\"steps\":", "\"queues\": [], \"variables\": {}, \"steps\":", StringComparison.Ordinal));

        Assert.NotNull(withEmptyLists.Queues);
        Assert.Empty(withEmptyLists.Queues);
        Assert.NotNull(withEmptyLists.Variables);
        Assert.Empty(withEmptyLists.Variables);
        Assert.NotEqual(Parse(Documents.Minimal), withEmptyLists);
    }

    [Fact]
    public void a_whole_number_is_read_however_it_is_spelled()
    {
        var spelled = Parse(Documents.Minimal.Replace("\"order\": 1", "\"order\": 1.0e0", StringComparison.Ordinal));

        Assert.Equal(1, spelled.Transitions[0].Order);
        Assert.Equal(Parse(Documents.Minimal), spelled);
    }

    [Fact]
    public void a_user_id_is_stored_in_lower_case()
    {
        var upper = Parse(FullDocument.Json.Replace(FullDocument.UserId, FullDocument.UserId.ToUpperInvariant(), StringComparison.Ordinal));

        Assert.Equal(Document, upper);
    }

    [Fact]
    public void the_long_form_of_manager_of_with_nothing_but_of_is_the_short_form()
    {
        var longForm = Parse(FullDocument.Json.Replace("\"managerOf\": \"starter\"", "\"managerOf\": { \"of\": \"starter\" }", StringComparison.Ordinal));

        Assert.Equal(Document, longForm);
    }

    [Fact]
    public void full_document_writes_every_property_of_every_model_type()
    {
        var seen = new ModelWalk();
        seen.Visit(Document);

        var unwritten = seen.Types
            .SelectMany(type => WritableProperties(type).Where(property => !seen.Written.Contains((type, property.Name))).Select(property => $"{type.Name}.{property.Name}"))
            .ToList();
        Assert.Empty(unwritten);

        Type[] expectedTypes =
        [
            typeof(DefinitionDocument), typeof(BilingualText), typeof(DefinitionAccess), typeof(VariableDeclaration), typeof(QueueDeclaration),
            typeof(Reason), typeof(DecisionTable), typeof(DecisionRule), typeof(MessageDeclaration), typeof(MessageStarts), typeof(Step),
            typeof(TaskBlock), typeof(MultiBlock), typeof(CompletionRule), typeof(EscalationEntry), typeof(JobBlock), typeof(ForkBranch),
            typeof(Join), typeof(CallBlock), typeof(CallVersion), typeof(Transition), typeof(TransitionRights), typeof(FormField),
            typeof(FormOption), typeof(ActorRule), typeof(LiteralUser), typeof(ReferenceUser), typeof(GroupRef), typeof(ManagerOf),
            typeof(StarterSubject), typeof(HolderSubject), typeof(ReferenceSubject), typeof(AllCondition), typeof(AnyCondition),
            typeof(NotCondition), typeof(FieldCondition), typeof(LiteralValue), typeof(ReferenceValue), typeof(NowValue),
            typeof(LiteralDuration), typeof(SettingDuration), typeof(ReferenceDuration), typeof(SetVariablesEffect), typeof(IncrementEffect),
            typeof(DecideEffect), typeof(SetPriorityEffect), typeof(RaiseSignalEffect), typeof(NotifyEffect), typeof(FieldPath),
        ];
        Assert.Empty(expectedTypes.Except(seen.Types));
    }

    [Fact]
    public void full_document_writes_every_word_of_every_word_list()
    {
        var seen = new ModelWalk();
        seen.Visit(Document);

        foreach (var vocabulary in DefinitionVocabulary.Enums)
        {
            var enumType = AllEnums().Single(type => type.Name == vocabulary.Name);
            var missing = Enum.GetValues(enumType).Cast<object>().Where(value => !seen.Words.Contains(value)).ToList();
            Assert.True(missing.Count == 0, $"{vocabulary.Name}: {string.Join(", ", missing)}");
        }
    }

    internal static DefinitionDocument Parse(string json)
    {
        var result = DefinitionParser.Parse(json);
        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Findings));
        return result.Document;
    }

    private static Step StepOf(string code) => Document.Steps.Single(step => step.Code == code);

    private static Transition TransitionOf(string code) => Document.Transitions.Single(transition => transition.Code == code);

    private static FieldPath Field(string text) => FieldPath.Parse(text);

    private static Value Reference(string field) => new ReferenceValue(Field(field));

    private static DurationSpec Period(string text) => new LiteralDuration(IsoPeriod.Parse(text));

    private static ActorRule Groups(params string[] groups) => new()
    {
        Groups = groups.Select(text => GroupRef.TryParse(text, out var group) ? group : throw new FormatException(text)).ToValueList(),
    };

    private static FieldCondition Test(string field, ConditionOperator op, DataValue? value = null, string? valueOf = null) => new()
    {
        Field = Field(field),
        Op = op,
        Value = value,
        ValueOf = valueOf is null ? null : Field(valueOf),
    };

    private static Transition Timer(string code, string from, string to, int position) => new()
    {
        Code = code,
        From = from,
        To = to,
        Trigger = TransitionTrigger.Timer,
        Order = position,
    };

    /// <summary>Item by item first, so that a difference is reported where it is.</summary>
    private static void AssertSame<T>(ValueList<T>? expected, ValueList<T>? actual)
    {
        Assert.NotNull(expected);
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i], actual[i]);
        }

        Assert.Equal(expected, actual);
    }

    private static IEnumerable<Type> AllEnums() =>
        typeof(DefinitionDocument).Assembly.GetExportedTypes().Where(type => type.IsEnum);

    /// <summary>The properties a document writes: those a model type lets its maker set.</summary>
    private static IEnumerable<PropertyInfo> WritableProperties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(property => property.CanWrite && property.GetIndexParameters().Length == 0);

    /// <summary>Walks a model and notes the types it meets, the properties that hold a value and the words of the word lists.</summary>
    private sealed class ModelWalk
    {
        public HashSet<Type> Types { get; } = [];

        public HashSet<(Type Type, string Property)> Written { get; } = [];

        public HashSet<object> Words { get; } = [];

        public void Visit(object? value)
        {
            switch (value)
            {
                case null or string or DataValue:
                    return;
                case Enum word:
                    Words.Add(word);
                    return;
                case IEnumerable items:
                    foreach (var item in items)
                    {
                        Visit(item is not null && item.GetType().IsGenericType && item.GetType().GetGenericTypeDefinition() == typeof(KeyValuePair<,>)
                            ? item.GetType().GetProperty("Value")!.GetValue(item)
                            : item);
                    }

                    return;
            }

            var type = value.GetType();
            if (type.Assembly != typeof(DefinitionDocument).Assembly)
            {
                return;
            }

            Types.Add(type);
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetIndexParameters().Length > 0 || IsComputed(property))
                {
                    continue;
                }

                var held = property.GetValue(value);
                if (held is not null)
                {
                    Written.Add((type, property.Name));
                    Visit(held);
                }
            }
        }

        // A value the document writes is one its maker sets, or one of the few a closed type gives through its factory.
        private static bool IsComputed(PropertyInfo property) =>
            !property.CanWrite
            && !(property.DeclaringType == typeof(Join)
                 || property.DeclaringType == typeof(CompletionRule)
                 || property.DeclaringType == typeof(CallVersion)
                 || property.DeclaringType == typeof(GroupRef)
                 || (property.DeclaringType == typeof(FieldPath) && property.Name is nameof(FieldPath.Root) or nameof(FieldPath.Segments))
                 || (typeof(Effect).IsAssignableFrom(property.DeclaringType) && property.Name == nameof(Effect.Do)));
    }
}
