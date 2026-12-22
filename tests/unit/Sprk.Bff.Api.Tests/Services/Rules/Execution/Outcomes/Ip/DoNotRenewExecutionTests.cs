using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405c: a do-not-renew plan of the committed release (US-PAT-MAINT-FEE, which declares no instruction Task type)
/// from the real evaluator, through the real <see cref="PlanExecutor"/>, the real create body, IP's own W3 writer and its W5 standing hand-off.
/// Only the Dataverse service, the rows and the owner resolver are doubles. Two rulings of uac-r2 are pinned here: the record Task is stored
/// closed with the full engine stamps, and a person reopening it natively brings nothing back.
/// </summary>
public sealed class DoNotRenewExecutionTests
{
    private const string RuleKey = "US-PAT-MAINT-FEE";
    private const string RecordMember = "period:1/do-not-pay";

    private static readonly Guid Action = Guid.Parse("405c0000-0000-4000-8000-000000000001");
    private static readonly Guid Run = Guid.Parse("405c0000-0000-4000-8000-0000000000a1");
    private static readonly Guid LaterRun = Guid.Parse("405c0000-0000-4000-8000-0000000000a2");
    private static readonly Guid Right = Guid.Parse("405c0000-0000-4000-8000-0000000000b1");
    private static readonly Guid Family = Guid.Parse("405c0000-0000-4000-8000-0000000000f1");
    private static readonly Guid App = Guid.Parse("405c0000-0000-4000-8000-0000000000ee");
    private static readonly Guid Person = Guid.Parse("405c0000-0000-4000-8000-0000000000cc");
    private static readonly Guid RecordWriter = Guid.Parse("405c0000-0000-4000-8000-0000000000ab");
    private static readonly LocalDate Grant = new(2023, 6, 13);

    private readonly World _world = new();

    [Fact(DisplayName = "405c must-fire: a do-not-renew run writes the period and one Task stored closed as Abandoned, closed by the application, with every engine stamp; nothing is open and nobody is assigned")]
    public async Task ADoNotRenewRun_StoresOneClosedRecord()
    {
        var plan = Plan(await ContentAsync());
        plan.Intents.Select(i => (i.Kind, i.MemberKey)).Should().Equal((IntentKind.RaiseRenewal, "period:1"), (IntentKind.CreateTask, RecordMember));

        var result = await ExecuteAsync(plan, Run);

        result.State.Should().Be(PlanExecutionState.Executed);
        result.Intents!.Should().OnlyContain(i => i.State == nameof(IntentState.Applied));
        _world.Transactions.Should().NotBeEmpty("W3 wrote the period");
        _world.Standing.Creates.Should().Be(1, "W5 recorded the standing instruction's abandon on it");

        var intent = plan.Intents.OfType<CreateTaskIntent>().Single();
        var record = _world.Record();
        Choice(record, EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
        Choice(record, EventStateColumns.StateCode).Should().Be(0);
        Choice(record, EngineEventColumns.CompletionOutcome).Should().Be(CompletionOutcomeChoice.Of(ContentCompletionOutcome.Abandoned));
        record.Contains(EventStateColumns.CompletedDate).Should().BeFalse("nobody completed it");
        EngineTaskRow.IsOpenWork(record).Should().BeFalse("no open-work query returns it");

        // uac-r2 condition 1: an engine row like any other, bound by its intent key.
        EngineTaskRow.IsAppCreated(record, App).Should().BeTrue();
        record.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(intent.IntentId);
        record.GetAttributeValue<string>(EngineEventColumns.RuleKey).Should().Be(RuleKey);
        record.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be(intent.Rule.Version.ToString(CultureInfo.InvariantCulture));
        record.GetAttributeValue<string>(EngineEventColumns.ContentHash).Should().Be(intent.Rule.ContentHash);
        record.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be(plan.Release);
        record.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(Run.ToString("D"));
        record.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(Action);
        record.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        EngineTaskRow.CreatingVersionOf(record, Action).Should().Be(intent.Rule.Version);
        EngineTaskRow.IsDoNotPayRecord(record, Action).Should().BeTrue();
    }

    /// <summary>
    /// uac-r2's precise must-not-fire: the record Task reopened natively is no decision. Redelivered to the same run, and evaluated again by a
    /// later one, the plan is the same bytes, and no Task, W3 write or W5 write follows.
    /// </summary>
    [Fact(DisplayName = "405c must-not-fire (uac-r2): a natively reopened do-not-pay record changes no plan, creates no Task and causes no W3 or W5 write")]
    public async Task AReopenedRecord_BringsNothingBack()
    {
        var content = await ContentAsync();
        var plan = Plan(content, await OpenBlocksAsync());
        await ExecuteAsync(plan, Run);
        var rows = _world.Rows.Keys.ToList();
        var (transactions, standing, records) = (_world.Transactions.Count, _world.Standing.Creates, _world.Records.Count);

        _world.PersonReopens(_world.Record());
        EngineTaskRow.IsOpenWork(_world.Record()).Should().BeTrue("the person's reopen took");

        // The engine's only read of Task state into a plan is the open blocks: read again over the reopened row.
        var again = Plan(content, await OpenBlocksAsync());
        PlanJson.Canonical(again).Should().Equal(PlanJson.Canonical(plan), "planning follows IP's facts, never the Task's state");
        again.Intents.Select(i => i.MemberKey).Should().Equal("period:1", RecordMember);

        // Once IP reports the period recorded, the plan is again the same whatever the Task's state is.
        var recorded = Plan(content, [], lastRecordedPeriod: 1);
        recorded.Diagnostics.Should().NotContain(d => d.Kind == PlanDiagnosticKind.MissingFact);
        PlanJson.Canonical(Plan(content, await OpenBlocksAsync(), lastRecordedPeriod: 1)).Should().Equal(PlanJson.Canonical(recorded));

        foreach (var run in new[] { Run, LaterRun })
        {
            var result = await ExecuteAsync(again, run);

            result.State.Should().Be(PlanExecutionState.Executed);
            result.Intents![1].State.Should().Be(nameof(IntentState.AlreadyApplied), "the claim is held by the person's row, which is left as it is");
        }

        _world.Rows.Keys.Should().BeEquivalentTo(rows, "no new row");
        _world.Rows.Values.Select(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey)).Where(m => m is not null)
            .Should().NotContain(m => m!.EndsWith("/instruction") || m.EndsWith("/due") || m.EndsWith("/grace"));
        _world.Transactions.Should().HaveCount(transactions, "no W3 write, and none by W5 on the period");
        _world.Standing.Creates.Should().Be(standing, "no W5 record");
        _world.Records.Should().HaveCount(records);
        Choice(_world.Record(), EventStateColumns.StatusCode).Should().Be(EventStatusCode.Open, "the person's edit is not undone either");
    }

    [Fact(DisplayName = "405c: a second delivery, and a later run of the same Action, create nothing")]
    public async Task ASecondDelivery_CreatesNothing()
    {
        var plan = Plan(await ContentAsync());
        await ExecuteAsync(plan, Run);
        var transactions = _world.Transactions.Count;

        (await ExecuteAsync(plan, Run)).State.Should().Be(PlanExecutionState.Executed);
        (await ExecuteAsync(plan, LaterRun)).State.Should().Be(PlanExecutionState.Executed);

        _world.Rows.Should().HaveCount(2, "the period's claim and the record Task");
        _world.Creates.Should().Be(2);
        _world.Transactions.Should().HaveCount(transactions);
        Choice(_world.Record(), EventStateColumns.StatusCode).Should().Be(EventStatusCode.Closed);
    }

    [Fact(DisplayName = "405c must-not-fire: a period IP refuses (an earlier period abandoned) takes its record Task along; no Task is written")]
    public async Task ARefusedPeriod_CreatesNoRecord()
    {
        var plan = Plan(await ContentAsync());

        var result = await ExecuteAsync(plan, Run, new RefusingRenewal(IpRenewalPeriodRules.AfterAbandonCode));

        result.Intents!.Select(i => i.State).Should().OnlyContain(s => s == nameof(IntentState.Refused));
        result.Intents![1].Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "the refusal of its period (task 405a)");
        _world.Rows.Values.Should().NotContain(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == RecordMember);
    }

    // ── Helpers ──

    private static int? Choice(Entity row, string column) => row.GetAttributeValue<OptionSetValue>(column)?.Value;

    private static async Task<ReleaseBundleContent> ContentAsync()
    {
        var rig = new RulesStoreRig();
        (await rig.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied);
        var load = await rig.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        return load.Index!.Content;
    }

    /// <summary>The grant Action's plan for a large-entity US patent the client does not renew (the golden case <c>do-not-renew</c>'s facts).</summary>
    private static OutcomePlan Plan(ReleaseBundleContent content, IReadOnlyList<OpenBlock>? openBlocks = null, int? lastRecordedPeriod = null)
    {
        var facts = new List<KeyValuePair<string, FactValue>>
        {
            new("asset.ipType", FactValue.OfText("PATENT")),
            new("asset.office.st3Code", FactValue.OfText("US")),
            new("asset.filingType.code", FactValue.OfText("US-PAT-UTIL")),
            new("asset.status.stageCode", FactValue.OfText("GRANTED")),
            new("asset.entitySize", FactValue.OfText("LARGE")),
            new("asset.dates.grant", FactValue.OfDate(Grant)),
            new("asset.renewalScope.code", FactValue.OfText("ENGINE_MANAGED")),
            new("asset.renewalInstruction.code", FactValue.OfText("DO_NOT_RENEW")),
            new("asset.renewalInstruction.fromPeriod", FactValue.Null),
        };
        facts.AddRange(lastRecordedPeriod is { } recorded
            ?
            [
                new("asset.renewal.lastRecordedPeriod", FactValue.OfInteger(recorded)),
                new("asset.renewal.lastPaidPeriod", FactValue.Null),
                new("asset.renewal.openPeriodNumber", FactValue.Null),
            ]
            : [new("asset.renewal", FactValue.Null)]);

        return Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = Action.ToString("D"), TypeCode = "US.PAT.GRANTED", BaseDate = Grant },
            Facts = FactSnapshot.Create(facts),
            Rules = content.Rules.Where(r => r.Document.RuleKey == RuleKey).ToList(),
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
            AsOf = new LocalDate(2023, 6, 20),
            CalendarKnownAt = Instant.FromUtc(2026, 12, 9, 0, 0),
            OpenBlocks = openBlocks ?? [],
        });
    }

    private async Task<IReadOnlyList<OpenBlock>> OpenBlocksAsync()
    {
        var read = await new EngineOpenBlockReader(_world.Entities.Object, NullLogger<EngineOpenBlockReader>.Instance)
            .ReadAsync([Right], Action, createdBefore: null, CancellationToken.None);
        read.Outcome.Should().Be(EngineOpenBlocksOutcome.Ok);
        return read.Blocks;
    }

    private Task<PlanExecutionResult> ExecuteAsync(OutcomePlan plan, Guid run, IOutcomeHandler? renewal = null) =>
        new PlanExecutor(
                new OutcomeHandlerRegistry([renewal ?? new RaiseRenewalHandler(_world.Writer(), NullLogger<RaiseRenewalHandler>.Instance), new CreateTaskHandler()]),
                _world, GateSettings.None, NullLogger<PlanExecutor>.Instance)
            .ExecuteAsync(new PlanExecutionRequest(run, Action, Right, Family, plan.Release!, "settings-1", "corr-405c", plan), CancellationToken.None);

    /// <summary>A RaiseRenewal stand-in that refuses the period with a W3 code, as the real handler reports one.</summary>
    private sealed class RefusingRenewal(string code) : IOutcomeHandler
    {
        public IntentKind Kind => IntentKind.RaiseRenewal;

        public bool CanDraft => false;

        public IReadOnlyDictionary<string, object?> ClaimColumns(OutcomeContext context) =>
            new Dictionary<string, object?>(StringComparer.Ordinal) { [PlanExecutor.NameColumn] = "Renewal" };

        public Task<OutcomeApplyResult> ApplyAsync(OutcomeContext context, OutcomeApplyMode mode, CancellationToken ct) =>
            Task.FromResult(OutcomeApplyResult.Refused(code));

        public Task CompensateAsync(OutcomeContext context, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>
    /// The application's Dataverse as state: the engine's <c>sprk_event</c> rows behind the intent-key alternate key (each row built from the
    /// real create body), and the right with its renewal rows as W3 and W5 read them. A transaction applies all of its requests.
    /// </summary>
    private sealed class World : IEngineEventCreator
    {
        private static readonly HashSet<string> Choices =
            [EngineEventColumns.Source, EngineEventColumns.ConfirmationState, EngineEventColumns.ConfidenceBand, EngineEventColumns.CompletionOutcome,
             EventStateColumns.StatusCode, EventStateColumns.StateCode];

        private readonly ProcessLocalScheduledJobLease _lease = new();
        private readonly Dictionary<Guid, Entity> _renewals = [];
        private readonly Entity _right;

        public World()
        {
            _right = new Entity(IpRenewalPeriodWriter.RightTable, Right)
            {
                [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
                [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
                [IpRenewalDecisionWriter.InstructionColumn] = new OptionSetValue(659490002), // do not renew
            };
            Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(Table(q.EntityName).Where(r => q.Criteria.Conditions.All(c => Matches(r, c))).Select(Copy).ToList()));
            Entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    foreach (var request in requests)
                        Apply(request);
                    Transactions.Add(requests);
                    return Task.CompletedTask;
                });
            Standing = new Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords(Records, RecordWriter);
        }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        /// <summary>The engine's rows by id (the claims, the Tasks among them).</summary>
        public Dictionary<Guid, Entity> Rows { get; } = [];

        public int Creates { get; private set; }

        /// <summary>Every committed W3 and W5 transaction.</summary>
        public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];

        /// <summary>W5's keyed Decision Records.</summary>
        public Dictionary<Guid, Entity> Records { get; } = [];

        public Integration.DataMutation.Ip.IpRenewalDecisionWriterTests.StandingRecords Standing { get; }

        public Entity Record() => Rows.Values.Single(r => r.GetAttributeValue<string>(EngineEventColumns.MemberKey) == RecordMember);

        /// <summary>A person sets the row back to Open in the app: the status, the outcome cleared, the row now modified by them.</summary>
        public void PersonReopens(Entity row)
        {
            row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
            row[EventStateColumns.StateCode] = new OptionSetValue(0);
            row[EngineEventColumns.CompletionOutcome] = null;
            row["modifiedby"] = new EntityReference("systemuser", Person);
        }

        public IpRenewalPeriodWriter Writer() => new(
            Entities.Object, new RecordOwnershipResolverDouble(), _lease,
            new IpRenewalDecisionWriter(Entities.Object, _lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriter),
                Standing.WriteAsync, TimeProvider.System, NullLogger<IpRenewalDecisionWriter>.Instance),
            NullLogger<IpRenewalPeriodWriter>.Instance);

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var body = EngineEventCreator.BodyOf(route, create, App);
            if (Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey) is { } holder)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.Id));

            var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
            {
                // The platform's defaults; a body that names a status replaces them.
                [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Draft),
                [EventStateColumns.StateCode] = new OptionSetValue(0),
                ["createdby"] = new EntityReference("systemuser", App),
                ["modifiedby"] = new EntityReference("systemuser", App),
                [EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, create.SourceActionId),
                [EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, create.EngineRightId),
            };
            foreach (var (column, value) in body.Where(b => !b.Key.Contains('@', StringComparison.Ordinal)))
                row[column] = Choices.Contains(column) && value is int choice ? new OptionSetValue(choice) : value;
            Rows[row.Id] = row;
            Creates++;
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, row.Id));
        }

        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct)
        {
            var row = Rows.Values.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey);
            return Task.FromResult(row is null ? null : EngineEventCreator.HolderOf(row, App));
        }

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.Remove(eventId));

        private IEnumerable<Entity> Table(string name) => name switch
        {
            EngineEventColumns.Table => Rows.Values,
            IpRenewalPeriodWriter.RightTable => [_right],
            IpRenewalPeriodWriter.Table => _renewals.Values,
            IpRenewalDecisionWriter.RecordTable => Records.Values,
            "sprk_ipfamily" => [],
            _ => throw new InvalidOperationException($"Unexpected query of {name}"),
        };

        private static bool Matches(Entity row, ConditionExpression condition)
        {
            var stored = row.Contains(condition.AttributeName) ? row[condition.AttributeName] : condition.AttributeName == row.LogicalName + "id" ? row.Id : null;
            var plain = stored is EntityReference reference ? reference.Id : stored;
            return condition.Operator switch
            {
                ConditionOperator.NotNull => plain is not null,
                ConditionOperator.Equal or ConditionOperator.In => condition.Values.Any(v => Equals(v, plain)),
                _ => throw new InvalidOperationException($"Unexpected operator {condition.Operator} on {condition.AttributeName}"),
            };
        }

        private void Apply(OrganizationRequest request)
        {
            switch (request)
            {
                case CreateRequest { Target: var row } when row.LogicalName == IpRenewalPeriodWriter.Table:
                    var created = Copy(row);
                    created["createdby"] = new EntityReference("systemuser", App);
                    created["modifiedby"] = new EntityReference("systemuser", App);
                    created.RowVersion = "1";
                    _renewals.Add(row.Id, created);
                    break;
                case UpdateRequest { Target: var row }:
                    var stored = row.LogicalName == IpRenewalPeriodWriter.Table ? _renewals[row.Id] : _right;
                    foreach (var (column, value) in row.Attributes)
                        stored[column] = value;
                    stored["modifiedby"] = new EntityReference("systemuser", App);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
            }
        }

        private static Entity Copy(Entity source)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (column, value) in source.Attributes)
                copy[column] = value;
            return copy;
        }
    }
}
