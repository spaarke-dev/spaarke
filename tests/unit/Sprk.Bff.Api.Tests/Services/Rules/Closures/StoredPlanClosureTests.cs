using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1: closing a Task and confirming an item on a run whose stored plan a later build wrote (<c>tests/fixtures/rules-plans</c>).
/// Both read the plan and execute nothing of it, so both answer as for any other plan. A plan this build cannot read is still refused.
/// </summary>
public sealed class StoredPlanClosureTests
{
    private readonly ClosureTestRig _rig = new();

    [Theory(DisplayName = "A close on a run with a later build's plan closes the Task and its open siblings in one write")]
    [MemberData(nameof(StoredPlanFixtures.OfTheSharedAction), MemberType = typeof(StoredPlanFixtures))]
    public async Task Close_ClosesTheTaskAndItsSiblings(string fixture)
    {
        var tasks = Store(PlanJson.Parse(StoredPlanFixtures.Json(fixture)), StoredPlanFixtures.Json(fixture), StoredPlanFixtures.Hash(fixture));

        var result = await CloseAsync(tasks["ssp"]);

        result.Refusal.Should().BeNull();
        result.Value!.Status.Should().Be("Completed");
        result.Value.SiblingsClosed.Should().Be(3);
        result.Value.SiblingsNotClosed.Should().Be(0);
        _rig.Writes.Should().ContainSingle();
        _rig.Status(tasks["ssp"]).Should().Be(EventStatusCode.Completed);
        foreach (var sibling in new[] { "ext1", "ext2", "bar" })
            _rig.Status(tasks[sibling]).Should().Be(EventStatusCode.Closed);
        foreach (var other in tasks.Where(t => t.Key.StartsWith("period:", StringComparison.Ordinal)))
            _rig.Status(other.Value).Should().Be(EventStatusCode.Open, "a renewal Task is no member of the block");
    }

    [Theory(DisplayName = "A confirmation on a run with a later build's plan makes the held item the Task that plan describes")]
    [MemberData(nameof(StoredPlanFixtures.OfTheSharedAction), MemberType = typeof(StoredPlanFixtures))]
    public async Task Confirm_MakesTheItemItsTask(string fixture)
    {
        var plan = PlanJson.Parse(StoredPlanFixtures.Json(fixture));
        var tasks = Store(plan, StoredPlanFixtures.Json(fixture), StoredPlanFixtures.Hash(fixture), held: "ext2");

        await ConfirmedAsPlanned(plan, tasks["ext2"], "ext2");
    }

    [Theory(DisplayName = "A confirmation of an item on the open side of a renewal's alternatives makes it the Task that plan describes")]
    [InlineData("405c-do-not-renew")]
    [InlineData("405k-do-not-renew")]
    [InlineData("405f-do-not-renew")]
    public async Task Confirm_AnItemOfTheOpenAlternative(string fixture)
    {
        var plan = PlanJson.Parse(StoredPlanFixtures.Json(fixture));
        var tasks = Store(plan, StoredPlanFixtures.Json(fixture), StoredPlanFixtures.Hash(fixture), held: "period:1/due");
        plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == "period:1/due").Alternative.Should().Be(PlanAlternative.OpenTasks);

        RenewalsSwitchedOff();
        await ConfirmedAsPlanned(plan, tasks["period:1/due"], "period:1/due");
    }

    [Theory(DisplayName = "A stored plan with an unknown kind or member is not believed: the close and the confirmation are refused and write nothing")]
    [MemberData(nameof(StoredPlanFixtures.Unknown), MemberType = typeof(StoredPlanFixtures))]
    public async Task UnknownContent_IsRefused(string fixture, string known, string unknown)
    {
        var (json, hash) = StoredPlanFixtures.WithUnknown(fixture, known, unknown);
        var tasks = Store(PlanJson.Parse(StoredPlanFixtures.Json(fixture)), json, hash, held: "ext2");

        var close = await CloseAsync(tasks["ssp"]);
        var confirm = await ConfirmAsync(tasks["ext2"]);

        close.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        close.Refusal.ErrorCode.Should().Be(ClosureCodes.BlockPlanUntrusted);
        confirm.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        confirm.Refusal.ErrorCode.Should().Be(ClosureCodes.PlanUntrusted);
        _rig.Writes.Should().BeEmpty();
    }

    /// <summary>What a held renewal item is checked with (task 405n), while renewals are not switched on: the comparison is a note and refuses nothing.</summary>
    private void RenewalsSwitchedOff()
    {
        _rig.OtherTables = query => new EntityCollection(query.EntityName == IpRenewalPeriodWriter.RightTable
            ? [new Entity(IpRenewalPeriodWriter.RightTable, ClosureTestRig.Right) { [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0) }]
            : []);
        _rig.Register = s =>
        {
            s.AddSingleton(new IpRenewalDecisionWriter(
                new Mock<IGenericEntityService>(MockBehavior.Strict).Object, new Mock<IScheduledJobLease>(MockBehavior.Strict).Object,
                new NoEngineRenewalTaskConfirmation(), _ => throw new InvalidOperationException("not asked"), (_, _) => throw new InvalidOperationException("not asked"),
                Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance));
            s.AddSingleton(RenewalGuards.Guard(_rig.Dataverse.Object, new RenewalInputsDouble(_rig.Dataverse.Object, switchedOn: false)));
            s.AddSingleton(new RenewalPeriodTaskGuard(_rig.Dataverse.Object, NullLogger<RenewalPeriodTaskGuard>.Instance));
        };
    }

    private Task<ClosureResult> CloseAsync(Guid task) =>
        _rig.Service().CloseAsync(task, ClosureTestRig.Request(), _rig.Caller(), false, "corr-plan", CancellationToken.None);

    private Task<ConfirmResult> ConfirmAsync(Guid item) =>
        _rig.Service().ConfirmAsync(item, new TaskConfirmRequest(ClosureTestRig.Right, "1"), _rig.Caller(), CancellationToken.None);

    private async Task ConfirmedAsPlanned(OutcomePlan plan, Guid item, string member)
    {
        var intent = plan.Intents.OfType<CreateTaskIntent>().Single(i => i.MemberKey == member);

        var result = await ConfirmAsync(item);

        result.Refusal.Should().BeNull();
        result.Value!.Repeated.Should().BeFalse();
        _rig.Writes.Should().ContainSingle();
        var row = _rig.Rows[item];
        row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Confirmed);
        row.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(intent.TypeCode);
        row.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(intent.DueDate!.Value.ToDateTimeUnspecified());
        row.GetAttributeValue<DateTime>(EngineEventColumns.FinalDueDate).Should().Be(intent.FinalDueDate!.Value.ToDateTimeUnspecified());
    }

    /// <summary>
    /// The run row holds <paramref name="json"/> and <paramref name="hash"/>, and every Task of <paramref name="plan"/> is an open row as the executor
    /// writes it (<paramref name="held"/>: the one still awaiting its confirmation). By member key.
    /// </summary>
    private Dictionary<string, Guid> Store(OutcomePlan plan, string json, string hash, string? held = null)
    {
        plan.Source.ActionId.Should().Be(ClosureTestRig.SourceAction.ToString("D"), "the fixtures are plans of the rig's Action");
        _rig.StoredPlanJson = json;
        _rig.PlanHashOverride = hash;
        _rig.Catalog = Catalog;

        var rows = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var intent in plan.Intents.OfType<CreateTaskIntent>().Where(i => i.ClosedOutcome is null))
        {
            var id = Guid.NewGuid();
            var row = intent.MemberKey == held ? ClosureTestRig.HeldRow(id, intent.MemberKey) : ClosureTestRig.TaskRow(id, intent.MemberKey);
            row[EngineEventColumns.IntentKey] = intent.IntentId;
            row[EngineEventColumns.RuleKey] = intent.Rule.RuleKey;
            row[EngineEventColumns.RuleVersion] = intent.Rule.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
            row[EngineEventColumns.ReleaseId] = plan.Release;
            row[EngineEventColumns.ContentHash] = intent.Rule.ContentHash;
            Set(row, EngineEventColumns.BlockId, intent.BlockId);
            Set(row, EngineEventColumns.ClosureGroup, intent.ClosureGroup);
            if (intent.MemberKey != held)
                row[CreateTaskHandler.TypeCodeColumn] = intent.TypeCode;
            _rig.Rows[id] = row.Sealed();
            rows[intent.MemberKey] = id;

            _rig.RulesHeld.Add((intent.Rule.RuleKey, intent.Rule.Version));
            if (intent.BlockId is not null)
            {
                _rig.Members[(intent.Rule.RuleKey, intent.Rule.Version, intent.MemberKey)] =
                    new ClosureMemberRule(ContentCloseMode.Quick, ContentTaskClass.Recommended, RuleClosurePolicy.FirstCompletes, ContentGate.Auto);
            }
        }

        return rows;
    }

    private static void Set(Entity row, string column, string? value)
    {
        if (value is null)
            row.Attributes.Remove(column);
        else
            row[column] = value;
    }

    /// <summary>The Task type of the fixtures' block.</summary>
    private static readonly CatalogSet Catalog = CatalogSet.Load([new CatalogSource("catalog/US-PAT.json", """
        {
          "schemaVersion": "1.0",
          "catalogId": "US-PAT",
          "assurance": "authored-draft",
          "actionTypes": [
            { "code": "US.PAT.RESPONSE.FILED", "label": "Response filed", "kind": "completion", "scope": { "offices": ["US"], "ipTypes": ["PATENT"] } }
          ],
          "taskTypes": [
            { "code": "PAT.RESP.OA", "label": "Respond to office action", "category": "response", "completionOutcomes": [
              { "outcome": "Completed", "completionAction": "US.PAT.RESPONSE.FILED" } ] }
          ],
          "referenceCodes": {
            "referenceRelease": "ip-ref-2027.1",
            "stages": [{ "code": "PENDING", "label": "Pending" }],
            "closedReasons": [{ "code": "EXPIRED", "label": "Expired" }]
          }
        }
        """)]).Value!;
}
