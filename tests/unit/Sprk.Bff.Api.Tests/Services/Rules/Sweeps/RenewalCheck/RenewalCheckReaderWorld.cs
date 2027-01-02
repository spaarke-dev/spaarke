using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;
using ServedFacts = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;

/// <summary>
/// Task 405l: an in-memory Dataverse for the renewal check's reader. The reader, the planner, the rule store and the release are real; the rows and the facts are the
/// test's. A query is answered by its own conditions, columns and pages, so a condition or a column the reader leaves out shows.
/// </summary>
internal sealed class RenewalCheckReaderWorld
{
    internal const string FeeRule = "US-PAT-MAINT-FEE";

    /// <summary>The Action type <see cref="FeeRule"/> answers.</summary>
    internal const string GrantCode = "US.PAT.GRANTED";

    /// <summary>The completion Actions of the rule's due Task type: paid, not payable (in <see cref="ReleaseRead"/>'s catalog) and abandoned.</summary>
    internal const string PaidAction = RenewalReleaseTestData.PaidAction, NotPayableAction = RenewalReleaseTestData.NotPayableAction, LapseAction = RenewalReleaseTestData.LapseAction;

    internal static readonly Guid App = RenewalWorld.App;
    internal static readonly Guid Person = RenewalWorld.Person;
    internal static readonly Guid RightA = Guid.Parse("405a0000-0000-4000-8000-0000000000a1");
    internal static readonly Guid RightB = Guid.Parse("405a0000-0000-4000-8000-0000000000b2");
    internal static readonly Guid Action = Guid.Parse("405a0000-0000-4000-8000-00000000ac01");
    internal static readonly DateTime SealStart = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private static readonly Guid SealDefinition = Guid.Parse("405a0000-0000-4000-8000-00000000de01");
    private static readonly Lazy<Task<CompiledRuleIndex>> Current = new(LoadAsync);

    private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
    private readonly Dictionary<string, Dictionary<Guid, Entity>> _tables = new(StringComparer.Ordinal);
    private long _version = 100;

    private RenewalCheckReaderWorld(CompiledRuleIndex release)
    {
        Release = release;
        Mistakes = new MistakeRecords(() => Table(IpRenewalPeriodWriter.Table).Values);
        _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
        _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                Queries.Add(query);
                return Fault?.Invoke(query) is { } fault ? Task.FromException<EntityCollection>(fault) : Task.FromResult(Answer(query));
            });
        _dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
                RowFault?.Invoke(table, id) is { } fault ? Task.FromException<Entity>(fault)
                : Table(table).TryGetValue(id, out var row) ? Task.FromResult(Projected(row, columns))
                : Task.FromException<Entity>(RenewalCheckWorld.Fault(RenewalCheckWorld.NoSuchRow)));
        Table("environmentvariabledefinition")[SealDefinition] = new Entity("environmentvariabledefinition", SealDefinition)
        {
            ["schemaname"] = EngineSealStart.DefinitionSchemaName,
            ["type"] = new OptionSetValue(100000000),
        };
        Table("environmentvariablevalue")[EngineSealStart.ValueRowId] = new Entity("environmentvariablevalue", EngineSealStart.ValueRowId)
        {
            ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", SealDefinition),
            ["value"] = SealStart.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["createdon"] = SealStart,
            ["modifiedon"] = SealStart,
        };
        Facts[RightA] = Patent();
        Facts[RightB] = Patent();
        AddRight(RightA);
        AddRight(RightB);
    }

    /// <summary>The committed release, in force, and two patents with no rows and no Tasks.</summary>
    internal static async Task<RenewalCheckReaderWorld> CreateAsync() => new(await Current.Value);

    internal CompiledRuleIndex Release { get; }

    internal string Slot => SlotOf(FeeRule);

    internal Dictionary<Guid, Dictionary<string, FactValue>> Facts { get; } = [];

    /// <summary>What the fact source does for a right instead of answering with <see cref="Facts"/>.</summary>
    internal Dictionary<Guid, Func<FactResolution>> Resolves { get; } = [];

    /// <summary>The family every right names, unless <see cref="WithoutFamily"/> has the right.</summary>
    internal static readonly Guid Family = Guid.Parse("405a0000-0000-4000-8000-00000000fa01");

    /// <summary>The rights that name no family.</summary>
    internal HashSet<Guid> WithoutFamily { get; } = [];

    /// <summary>The row of the family that <paramref name="right"/> names is not found, or its read faults with <paramref name="cause"/>.</summary>
    internal void FamilyUnread(Guid? right = null, Exception? cause = null) => Resolves[right ?? RightA] = () => throw new IpFamilyUnreadException(cause);

    internal List<FactRequest> Asked { get; } = [];

    internal List<QueryExpression> Queries { get; } = [];

    /// <summary>The reads of whole runs: the one question a page asks, which Actions have a failed run, is not among them.</summary>
    internal IEnumerable<QueryExpression> RunReads => Queries.Where(ReadsRuns);

    /// <summary>The query reads whole runs.</summary>
    internal static bool ReadsRuns(QueryExpression query) => query.EntityName == RunRecorder.RunEntity && query.ColumnSet.Columns.Contains(RunRecorder.ResultColumn);

    /// <summary>The query asks which Actions of a page have a failed run.</summary>
    internal static bool AsksForFailedRuns(QueryExpression query) =>
        query.EntityName == RunRecorder.RunEntity && query.Criteria.Conditions.Any(c => c.AttributeName == RunRecorder.StatusColumn && Equals(c.Values[0], (int)ProcessingJobStatus.Failed));

    /// <summary>The fault of a query; null: it is answered.</summary>
    internal Func<QueryExpression, Exception?>? Fault { get; set; }

    internal Func<string, Guid, Exception?>? RowFault { get; set; }

    /// <summary>The most rows a page of a query with pages holds, below what the query asks for.</summary>
    internal int RowsPerPage { get; set; } = int.MaxValue;

    /// <summary>Whether a page that says there are more gives the way to the next one.</summary>
    internal bool GivesCookie { get; set; } = true;

    /// <summary>The table whose answers say that there are more rows, whatever they hold.</summary>
    internal string? AlwaysMore { get; set; }

    internal RenewalAttemptSource Attempts { get; set; } = new();

    /// <summary>What people stated about periods closed by mistake.</summary>
    internal MistakeRecords Mistakes { get; }

    /// <summary>The release a stamp names, whatever its id: the rule with a due Task type that has an Action for each outcome.</summary>
    internal Func<string, ReleaseContentRead> ReleaseRead { get; set; } = _ => WithNotPayable.Value;

    private static readonly Lazy<ReleaseContentRead> WithNotPayable = new(() => RenewalReleaseTestData.Holding(FeeRule, 1, RenewalReleaseTestData.CatalogWithNotPayable()));

    /// <summary>The switch of the engine's renewal writes.</summary>
    internal bool RenewalsAreOn { get; set; }

    /// <summary>The planner's clock.</summary>
    internal Microsoft.Extensions.Time.Testing.FakeTimeProvider PlannerClock { get; } = new(RulesStoreRig.Now);

    internal CapturedLog Log { get; } = new();

    internal IGenericEntityService Dataverse => _dataverse.Object;

    internal Dictionary<Guid, Entity> Table(string name) => _tables.TryGetValue(name, out var rows) ? rows : _tables[name] = [];

    internal Dictionary<Guid, Entity> Events => Table(EngineEventColumns.Table);

    internal string SlotOf(string ruleKey) => Release.Content.Rules.First(r => r.Document.RuleKey == ruleKey).Document.Slot;

    // ── The calls ──

    internal RenewalCheckReader Reader() => new(
        Dataverse,
        new RenewalInputsReader(Dataverse, new ServiceCollection().AddSingleton<IFactResolver>(new StubFactResolver(Resolve)).BuildServiceProvider(),
            PlannerClock, RenewalGuards.Switch(RenewalsAreOn), NullLogger<RenewalInputsReader>.Instance),
        new RunRecorder(Dataverse, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
        Attempts, Mistakes.Statements(), Mistakes.Reinstatements(), (id, _) => Task.FromResult(ReleaseRead(id)), Log.For<RenewalCheckReader>());

    /// <summary>The reads for the decision what to start (task 405o).</summary>
    internal RenewalStartActions StartActions() =>
        new(Dataverse, new RunRecorder(Dataverse, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
            new CorrectedCompletionActions(Mistakes.Reader().ReadAsync, (id, _) => Task.FromResult(ReleaseRead(id)), Mock.Of<IEngineEventCreator>(MockBehavior.Strict), NullLogger<CorrectedCompletionActions>.Instance),
            Log.For<RenewalStartActions>());

    /// <summary>The slot of a right's fee; the release has others, whose rules answer that they do not match it.</summary>
    internal RenewalCheckSlot FeeOf(RenewalCheckRight right) => right.Slots.Single(s => s.Plan.Expected.Slot == Slot);

    internal Task<RenewalTaskSealCheck> SealAsync() => RenewalTaskSealCheck.ForTickAsync(Dataverse, RenewalIdentityAnswer.NotChanged(App), Log.For<RenewalCheckReader>(), CancellationToken.None);

    internal async Task<IReadOnlyList<RenewalRightRead>> ReadAsync(params Guid[] rights) =>
        await Reader().ReadRightsAsync(rights, Release, await SealAsync(), FactCaller.ForBackgroundRun(), CancellationToken.None);

    /// <summary>Right A, which can be checked.</summary>
    internal async Task<RenewalCheckRight> RightAsync()
    {
        var read = (await ReadAsync(RightA)).Single();
        return read.Right ?? throw new InvalidOperationException(read.Code);
    }

    internal async Task<RenewalCheckCompletions> CompletionsAsync(RenewalCheckRight right, RenewalCheckRuns? runs = null) =>
        await Reader().ReadCompletionsAsync(right, runs, RenewalPeriodQuestions.None, await SealAsync(), CancellationToken.None);

    internal async Task<RenewalCheckRuns> RunsAsync(RenewalCheckRight right) => await Reader().ReadRunsAsync(right, Release, await SealAsync(), CancellationToken.None);

    // ── What is stored ──

    /// <summary>One more right the engine manages, in force.</summary>
    internal Guid AddPatent()
    {
        var id = Guid.NewGuid();
        Facts[id] = Patent();
        AddRight(id);
        return id;
    }

    internal void AddRight(Guid id, int state = 0) => Table(IpRenewalPeriodWriter.RightTable)[id] = new Entity(IpRenewalPeriodWriter.RightTable, id) { ["statecode"] = new OptionSetValue(state) };

    internal static string KeyOf(Guid action, string member, string rule = FeeRule, int version = 1) =>
        IntentId.Compute(action.ToString("D"), RenewalWorld.RuleOf(rule, version), IntentKind.CreateTask, member);

    /// <summary>An engine Task as the engine creates it, with a seal, unless <paramref name="change"/> says otherwise before the seal is made.</summary>
    internal Entity AddTask(string member, Guid? right = null, Guid? run = null, Action<Entity>? change = null, bool isSealed = true, string rule = FeeRule)
    {
        var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = rule,
            [EngineEventColumns.RuleVersion] = "1",
            [EngineEventColumns.ReleaseId] = "2027.Q1-full-draft",
            [EngineEventColumns.ContentHash] = "sha256:" + new string('1', 64),
            [EngineEventColumns.MemberKey] = member,
            [EngineEventColumns.IntentKey] = KeyOf(Action, member, rule),
            [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right ?? RightA),
            [EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, right ?? RightA),
            [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Action),
            [EngineEventRegardingLock.TypeCodeColumn] = "PAT.RENEWAL.DEADLINE",
            [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open),
            [EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.StateActive),
            [EventStateColumns.DueDate] = new DateTime(2027, 2, 16),
            ["createdon"] = SealStart.AddDays(1),
        };
        if (run is { } id)
            row[EngineEventColumns.RunId] = id.ToString("D");
        change?.Invoke(row);
        if (isSealed)
            row.Sealed();
        return Put(row);
    }

    /// <summary>The claim row of a period as the engine keeps it: the raise's own key, and no type.</summary>
    internal Entity AddClaim(int period, Guid? action = null, Guid? right = null, Action<Entity>? change = null, bool isSealed = true) =>
        AddTask(CycleMemberKeys.Of(period), right, change: r =>
        {
            r[EngineEventColumns.IntentKey] = IntentId.Compute((action ?? Action).ToString("D"), RenewalWorld.RuleOf(FeeRule, 1), IntentKind.RaiseRenewal, CycleMemberKeys.Of(period));
            r[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, action ?? Action);
            r.Attributes.Remove(EngineEventRegardingLock.TypeCodeColumn);
            r.Attributes.Remove(EventStateColumns.DueDate);
            change?.Invoke(r);
        }, isSealed: isSealed);

    /// <summary>A period's completion Action as the engine records it: no member, and the key of the right, the type and the period.</summary>
    internal Entity AddCompletion(int period, string type = PaidAction, Guid? source = null, Guid? right = null, Action<Entity>? change = null, bool isSealed = true) =>
        AddTask("none", right, change: r =>
        {
            r.Attributes.Remove(EngineEventColumns.MemberKey);
            r.Attributes.Remove(EventStateColumns.DueDate);
            r[EngineEventColumns.IntentKey] = CompletionActionKey.For(right ?? RightA, type, period);
            r[EngineEventRegardingLock.TypeCodeColumn] = type;
            r[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, source ?? Action);
            r[EngineEventColumns.BaseDate] = new DateTime(2027, 1, 15);
            r.Attributes.Remove(EngineEventRegardingLock.RightColumn);
            var kept = (source ?? Action).ToString("D");
            r[EngineEventColumns.FieldProvenance] = FieldProvenance.With(
                null, [(EngineEventColumns.SourceAction, FieldProvenanceEntry.For(FieldValueSource.Engine, kept, Guid.NewGuid()) with { SourceAction = kept })]);
            r[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed);
            change?.Invoke(r);
        }, isSealed: isSealed);

    /// <summary>A mark that a person deleted <paramref name="action"/>: of the period it raised, or of the completion Action with <paramref name="outcomeKey"/> it had.</summary>
    internal void AddMark(int period, string? outcomeKey = null, Guid? action = null)
    {
        var of = new ActionDeletionMark(action ?? Action, RightA, period, [], null, Instant.FromUtc(2026, 12, 1, 9, 0))
        {
            Outcome = outcomeKey is null ? null : new ActionDeletionOutcome(outcomeKey, action ?? Action, RunId: null),
        };
        Put(RunRecorder.DeletionMarkRequest(of, ofPeriod: outcomeKey is null, RecordOwnershipResolverDouble.DefaultTeamId).Target);
    }

    internal Entity Put(Entity row, Guid? by = null)
    {
        row["createdby"] = new EntityReference("systemuser", by ?? App);
        row["modifiedby"] = new EntityReference("systemuser", by ?? App);
        row.RowVersion = (++_version).ToString(CultureInfo.InvariantCulture);
        return Table(row.LogicalName)[row.Id] = row;
    }

    /// <summary>A renewal row at the period's own id; the facts are told by the test.</summary>
    internal Entity AddRow(int period, int? outcome = null, Guid? by = null, DateTime? due = null, int? covered = null, Guid? right = null, Guid? names = null, Guid? designItem = null,
        Action<Entity>? change = null)
    {
        var id = IpRenewalRowId.RowIdOf(right ?? RightA, designItem, period);
        var row = new Entity(IpRenewalPeriodWriter.Table, id)
        {
            [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, names ?? right ?? RightA),
            [IpRenewalPeriodWriter.PeriodColumn] = period,
        };
        if (designItem is { } item)
            row[IpRenewalPeriodWriter.DesignItemColumn] = new EntityReference("sprk_ipdesignitem", item);
        if (outcome is { } value)
            row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue(value);
        if (due is { } day)
            row[IpRenewalPeriodWriter.DueDateColumn] = day;
        if (covered is { } periods)
            row[IpRenewalPeriodWriter.PeriodsCoveredColumn] = periods;
        change?.Invoke(row);
        return Put(row, by);
    }

    /// <summary>What the facts of right A state of its rows.</summary>
    internal void States(int? recorded, int? paid, int? open, Guid? right = null)
    {
        var facts = Facts[right ?? RightA];
        facts["asset.renewal.lastRecordedPeriod"] = Whole(recorded);
        facts["asset.renewal.lastPaidPeriod"] = Whole(paid);
        facts["asset.renewal.openPeriodNumber"] = Whole(open);
    }

    /// <summary>What the facts of right A say could not be used; those facts are left out of the document.</summary>
    internal void Unavailable(params string[] names)
    {
        var facts = Facts[RightA];
        facts["asset.unavailableFacts"] = FactValue.OfCodes(names);
        foreach (var name in facts.Keys.Where(k => names.Any(n => k == "asset." + n || k.StartsWith("asset." + n + ".", StringComparison.Ordinal))).ToList())
            facts.Remove(name);
    }

    internal static FactValue Whole(int? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;

    /// <summary>The Action a grant recorded, as a person entered it.</summary>
    internal void AddAction(Guid? id = null, Guid? right = null, string type = GrantCode) => Put(new Entity(EngineEventColumns.Table, id ?? Action)
    {
        [EngineEventRegardingLock.TypeCodeColumn] = type,
        [EngineEventRegardingLock.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, right ?? RightA),
        [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Completed),
    }, Person);

    /// <summary>The run of one Action over a right, with the plan of one period: the raise, and one Task for each member.</summary>
    /// <param name="renewals">False: the stored plan has no renewal in it.</param>
    /// <param name="inputs">What the run was planned with; null: inputs that are not today's.</param>
    /// <param name="intents">What became of each part ("row", "due", ...): its state, code and event.</param>
    internal Guid AddRun(
        int period = 1, Guid? action = null, Guid? right = null, string pass = "evaluate", RulesRunStatus status = RulesRunStatus.Completed, string? error = null, bool planned = true,
        RunExecution? execution = null, string evaluatedAt = "2026-12-01T09:00:00Z", DateTime? modifiedOn = null, Guid? by = null, bool truncated = false, bool keepsPlan = true, bool renewals = true,
        RenewalInputs? inputs = null, string? standing = null, RunDiagnostic? diagnostic = null,
        params (string Member, string State, string? Code, Guid? EventId)[] intents)
    {
        var source = action ?? Action;
        var about = right ?? RightA;
        var id = RunRecorder.RunIdFor(source, about, pass);
        var state = new RulesRunState
        {
            RunId = id,
            ActionEventId = source,
            RightId = about,
            PassKey = pass,
            Status = status,
            EvaluatedAt = evaluatedAt,
            ErrorCode = error,
            Diagnostics = diagnostic is null ? null : [diagnostic],
        };
        if (planned)
        {
            var plan = PlanOf(source, period, standing, hasRecord: intents.Any(i => i.Member == RenewalMembers.DoNotPay));
            if (!renewals)
                plan = plan with { Intents = [] };
            using var document = JsonDocument.Parse(PlanJson.Canonical(plan));
            state.PlanHash = PlanJson.Hash(plan);
            state.PlanStored = keepsPlan;
            state.Plan = keepsPlan ? document.RootElement.Clone() : null;
            state.RenewalInputs = !renewals ? null : inputs ?? new RenewalInputs(RenewalInputsFingerprint.TextFormat, RenewalInputsFingerprint.PlannerNumber, GrantCode, "2023-08-15", about, null,
                [new RenewalPeriodInput(FeeRule, Slot, period, "sha256:" + new string('2', 64))]);
            state.Execution = execution ?? new RunExecution(nameof(PlanExecutionState.Executed), null, [.. intents.Select(i =>
            {
                var intent = plan.Intents.Single(p => p is RaiseRenewalIntent ? i.Member == "row" : p.MemberKey!.EndsWith("/" + i.Member, StringComparison.Ordinal));
                return new IntentOutcome(intent.IntentId, intent is RaiseRenewalIntent ? nameof(IntentKind.RaiseRenewal) : nameof(IntentKind.CreateTask), "auto", i.State, i.Code, i.EventId);
            })], truncated);
        }
        else
        {
            state.Execution = execution;
        }

        var row = Put(new Entity(RunRecorder.RunEntity, id)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)(status switch
            {
                RulesRunStatus.InProgress => ProcessingJobStatus.InProgress,
                RulesRunStatus.Failed => ProcessingJobStatus.Failed,
                _ => ProcessingJobStatus.Completed,
            })),
            [RunRecorder.ResultColumn] = state.Serialize(),
            ["sprk_payload"] = $"{{\"actionEventId\":\"{source:D}\"}}",
            ["modifiedon"] = modifiedOn ?? new DateTime(2026, 12, 1, 9, 5, 0, DateTimeKind.Utc),
        }, by);
        return row.Id;
    }

    /// <summary>Task 408b-2: the row that keeps which Tasks a person left out when <paramref name="action"/> was recorded. It names the Action and the right as an evaluation does.</summary>
    internal void AddTaskChoice(Guid action, int period, Guid? right = null)
    {
        var about = right ?? RightA;
        var state = new RulesRunState
        {
            RunId = RunRecorder.RunIdFor(action, about, RunRecorder.TaskChoicePassKey),
            ActionEventId = action,
            RightId = about,
            PassKey = RunRecorder.TaskChoicePassKey,
            Status = RulesRunStatus.Completed,
            TaskChoice = new RunTaskChoice
            {
                ChosenBy = Person,
                ChosenAt = "2026-12-01T09:00:00Z",
                Tasks = [new RunLeftOutTask { RuleKey = FeeRule, RuleVersion = 1, MemberKey = CycleMemberKeys.Of(period) + "/due", RightId = about }],
            },
        };
        Put(new Entity(RunRecorder.RunEntity, state.RunId)
        {
            [RunRecorder.JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
            [RunRecorder.StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
            [RunRecorder.ResultColumn] = state.Serialize(),
            ["sprk_payload"] = $"{{\"actionEventId\":\"{action:D}\"}}",
            ["modifiedon"] = new DateTime(2026, 12, 1, 9, 5, 0, DateTimeKind.Utc),
        });
    }

    /// <summary>The choice row of <paramref name="action"/> as the real writer stores it: the fee's due Task of one period is left out.</summary>
    internal async Task<Entity> AddWrittenTaskChoiceAsync(Guid action, int period = 2)
    {
        var written = new RunRowsFake();
        var writer = new RunRecorder(written.Service, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance);
        var outcome = await writer.RecordTaskChoiceAsync(
            action, RightA, PaidAction, Person, [TaskChoiceRowTests.Entry(action, RightA, CycleMemberKeys.Of(period) + "/due", ruleKey: FeeRule)],
            RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId), CancellationToken.None);
        return outcome == TaskChoiceWriteOutcome.Stored ? Put(written.Runs.Single()) : throw new InvalidOperationException(outcome.ToString());
    }

    /// <summary>The record of a close that left Tasks out, as the real writer stores it, before its completion Action of the type is used: the choice row is still to come.</summary>
    internal async Task<Entity> AddWrittenCloseChoiceAsync(string type = PaidAction, Guid? right = null, Func<RunCloseChoice, RunCloseChoice>? later = null)
    {
        var written = new RunRowsFake();
        var writer = new RunRecorder(written.Service, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance);
        var (close, planned) = (Guid.NewGuid(), Guid.NewGuid());
        var opened = await writer.OpenCloseChoiceAsync(
            new RunCloseChoice { CloseId = close, TaskId = Guid.NewGuid(), SourceActionId = Action, Outcome = "Completed", ClosedOn = "2026-12-01", ClosedBy = Person, PlannedActionId = planned },
            right ?? RightA, type, [TaskChoiceRowTests.Entry(planned, right ?? RightA, CycleMemberKeys.Of(2) + "/due", ruleKey: FeeRule)], CancellationToken.None);
        var row = written.Runs.Single();
        foreach (var (column, value) in writer.CloseChoiceCompletion(opened.Opened ?? throw new InvalidOperationException(opened.Outcome.ToString())).Target.Attributes)
            row[column] = value;
        if (later is not null)
        {
            var closed = (await writer.ReadCloseChoiceAsync(close, CancellationToken.None)).Found!;
            _ = await writer.WriteCloseChoiceAsync(closed, later, CancellationToken.None) ?? throw new InvalidOperationException("The record was not written.");
            row = written.Runs.Single();
        }

        return Put(row);
    }

    private static OutcomePlan PlanOf(Guid action, int period, string? standing, bool hasRecord)
    {
        var rule = RenewalWorld.RuleOf(FeeRule, 1);
        var due = new LocalDate(2027, 2, 16);
        var trace = new DerivationTrace { Rule = rule, EffectiveDate = due, Steps = [new TraceStep { Operator = "anchor", Value = due }], Facts = [], Authorities = [] };
        var key = CycleMemberKeys.Of(period);
        return new OutcomePlan
        {
            SchemaVersion = OutcomePlan.SupportedSchemaVersion,
            Source = new PlanSource { ActionId = action.ToString("D"), ActionTypeCode = GrantCode },
            AsOf = new LocalDate(2026, 12, 1),
            Release = "2027.Q1-full-draft",
            EngineVersion = "engine-1",
            CalendarVersions = ["USPTO 2027.1"],
            Intents =
            [
                new RaiseRenewalIntent
                {
                    IntentId = IntentId.Compute(action.ToString("D"), rule, IntentKind.RaiseRenewal, key), MemberKey = key, Gate = ContentGate.Auto, Trace = trace, PeriodNumber = period,
                    PeriodKind = ParametersCyclePeriodKind.Annuity, BasisDate = due, BasisDateKind = "GRANT", DueDate = due, NextRenewalDate = due, StandingDecision = standing,
                },
                .. new[] { "instruction", "due", "grace" }.Concat(hasRecord ? [RenewalMembers.DoNotPay] : []).Select(m => RenewalWorld.TaskOf(action, trace, key + "/" + m, "PAT.RENEWAL.DEADLINE", due)),
            ],
            Diagnostics = [],
        };
    }

    // ── The facts ──

    /// <summary>A US utility patent in force that the engine manages, granted 2023-08-15, with no renewal row.</summary>
    private static Dictionary<string, FactValue> Patent()
    {
        var counted = RenewalInputsDouble.Facts();
        var facts = counted.Names.ToDictionary(n => n, _ => FactValue.Null, StringComparer.Ordinal);
        facts["asset.office.st3Code"] = FactValue.OfText("US");
        facts["asset.ipType"] = FactValue.OfText("PATENT");
        facts["asset.filingType.code"] = FactValue.OfText("US-PAT-UTIL");
        facts["asset.filingType.routeCode"] = FactValue.OfText("NATIONAL");
        facts["asset.status.lifecycle"] = FactValue.OfText("IN_FORCE");
        facts["asset.status.stageCode"] = FactValue.OfText("GRANTED");
        facts["asset.dates.grant"] = FactValue.OfDate(new LocalDate(2023, 8, 15));
        facts["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED");
        facts["asset.renewalInstruction.code"] = FactValue.OfText("ASK");
        facts["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT");
        facts["asset.renewal.lastRecordedPeriod"] = FactValue.Null;
        facts["asset.renewal.lastPaidPeriod"] = FactValue.Null;
        facts["asset.renewal.openPeriodNumber"] = FactValue.Null;
        return facts;
    }

    private FactResolution Resolve(FactRequest request)
    {
        Asked.Add(request);
        return Resolves.TryGetValue(request.RightId, out var instead) ? instead() : Found(request.RightId, FactSource.Ip);
    }

    internal FactResolution Found(Guid right, FactSource source) => FactResolution.Found(new ServedFacts
    {
        RightId = right,
        FamilyId = WithoutFamily.Contains(right) ? null : Family,
        ContractVersion = "1.13.0",
        AsOf = Instant.FromDateTimeOffset(RulesStoreRig.Now),
        Source = source,
        Facts = EngineFacts.Create(Facts[right]),
        NullFacts = [],
    });

    private static async Task<CompiledRuleIndex> LoadAsync()
    {
        var rig = new RulesStoreRig();
        await rig.ImportAsync();
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        return load.Index ?? throw new InvalidOperationException("The release did not load.");
    }

    // ── Dataverse ──

    /// <summary>The table of IP's Decision Records, which are those of <see cref="Mistakes"/>.</summary>
    internal const string DecisionRecords = "sprk_decisionrecord";

    private EntityCollection Answer(QueryExpression query)
    {
        var rows = (query.EntityName == DecisionRecords ? Mistakes.Records : (IEnumerable<Entity>)Table(query.EntityName).Values).Where(r => Matches(r, query.Criteria)).OrderBy(r => r.Id).ToList();
        if (query.PageInfo is { Count: > 0 } page)
        {
            var size = Math.Min(page.Count, RowsPerPage);
            var skipped = page.PagingCookie is { } cookie ? int.Parse(cookie, CultureInfo.InvariantCulture) : 0;
            var some = rows.Skip(skipped).Take(size).ToList();
            var more = AlwaysMore == query.EntityName || rows.Count > skipped + some.Count;
            return new EntityCollection(some.Select(r => Projected(r, query.ColumnSet.Columns)).ToList())
            {
                MoreRecords = more,
                PagingCookie = more && GivesCookie ? (skipped + some.Count).ToString(CultureInfo.InvariantCulture) : null,
            };
        }

        return new EntityCollection(rows.Take(query.TopCount ?? int.MaxValue).Select(r => Projected(r, query.ColumnSet.Columns)).ToList()) { MoreRecords = AlwaysMore == query.EntityName };
    }

    private static bool Matches(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Matches(row, f))).ToList();
        return parts.Count == 0 || (filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p));
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var stored = condition.AttributeName == row.LogicalName + "id" ? row.Id : row.GetAttributeValue<object>(condition.AttributeName);
        var plain = stored is EntityReference reference ? reference.Id : stored is OptionSetValue choice ? choice.Value : stored;
        return condition.Operator switch
        {
            ConditionOperator.NotNull => plain is not null,
            ConditionOperator.Null => plain is null,
            ConditionOperator.Equal or ConditionOperator.In => condition.Values.Any(v => Equals(v, plain)),
            ConditionOperator.NotEqual => plain is not null && !Equals(condition.Values[0], plain),
            ConditionOperator.GreaterThan => ((Guid)plain!).CompareTo((Guid)condition.Values[0]) > 0,
            ConditionOperator.Like => plain is string text && text.StartsWith(((string)condition.Values[0]).TrimEnd('%'), StringComparison.Ordinal),
            ConditionOperator.BeginsWith => plain is string text && text.StartsWith((string)condition.Values[0], StringComparison.Ordinal),
            ConditionOperator.DoesNotBeginWith => plain is string text && !text.StartsWith((string)condition.Values[0], StringComparison.Ordinal),
            ConditionOperator.OlderThanXMinutes => true,
            _ => throw new InvalidOperationException($"Unexpected operator {condition.Operator} on {condition.AttributeName}"),
        };
    }

    private static Entity Projected(Entity source, IEnumerable<string> columns)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var column in columns)
        {
            if (column == "versionnumber" && source.RowVersion is { } version)
                copy[column] = long.Parse(version, CultureInfo.InvariantCulture);
            else if (source.Attributes.TryGetValue(column, out var value) && value is not null)
                copy[column] = value;
        }

        return copy;
    }
}
