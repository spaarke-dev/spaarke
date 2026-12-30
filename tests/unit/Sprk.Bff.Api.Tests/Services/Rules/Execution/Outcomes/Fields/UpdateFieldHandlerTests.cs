using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Fields;

/// <summary>
/// spaarke-rules-engine-r1 task 404: the UpdateField handler and the engine field-write path, through the real engine route
/// (<see cref="EngineEventWriter"/>), the real trust-order guard (<see cref="TrustOrderManualValueGuard"/>) and the real provenance format, over
/// an in-memory <c>sprk_event</c> table and an in-memory intent-key claim. Owner decisions U-05 / D-DK-12 (2026-12-10): Human &gt; Feed &gt;
/// Engine &gt; System default; administrators may set Never or Auto; Auto never overrides a person's value.
/// </summary>
public sealed partial class UpdateFieldHandlerTests
{
    private const string RuleKey = "US-TM-RENEWAL";
    private const string Hash = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    private static readonly Guid TaskId = Guid.Parse("40400000-0000-4000-8000-0000000f0001");
    private static readonly Guid Action = Guid.Parse("40400000-0000-4000-8000-0000000f00a1");

    /// <summary>Task 411c R3: the held Task's own engine right, which its held change is stamped with.</summary>
    private static readonly Guid TaskRight = Guid.Parse("40400000-0000-4000-8000-0000000f0e11");
    private static readonly Guid Run = Guid.Parse("40400000-0000-4000-8000-0000000f0e71");
    private static readonly Guid EarlierRun = Guid.Parse("40400000-0000-4000-8000-0000000f0e70");
    private static readonly Guid Person = Guid.Parse("40400000-0000-4000-8000-0000000f05e1");

    /// <summary>The BFF application's own systemuser (<c>GetCurrentIdentityIdAsync</c>): the creator and last modifier of every row the engine writes.</summary>
    private static readonly Guid App = Guid.Parse("40400000-0000-4000-8000-0000000f0a99");

    private static readonly EngineRunRoute Route = new(EngineRunKind.Recalculation, Run);
    private static readonly EngineEventStamp Stamp = new(RuleKey, "4", "docketing/us/2027.Q1.2", Hash);

    private static readonly DateOnly Stored = new(2027, 5, 1);
    private static readonly DateOnly Proposed = new(2027, 6, 30);

    // The Secure Record setup of the in-memory environment (uac-r2 K3): its business unit, its owner team, an ordinary team and two matters.
    private static readonly Guid SecureUnit = Guid.Parse("40400000-0000-4000-8000-0000000f0b01");
    private static readonly Guid SecureTeam = Guid.Parse("40400000-0000-4000-8000-0000000f0c01");
    private static readonly Guid OrdinaryTeam = Guid.Parse("40400000-0000-4000-8000-0000000f0c02");
    private static readonly Guid SecureMatter = Guid.Parse("40400000-0000-4000-8000-0000000f0d01");
    private static readonly Guid OrdinaryMatter = Guid.Parse("40400000-0000-4000-8000-0000000f0d02");

    // ── Acceptance 1: an allow-listed field with an engine-sourced value is updated ──

    [Fact]
    public async Task AnEngineSourcedValue_IsUpdated_AndItsProvenanceStaysTheEngines()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Engine));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Proposed);
        world.Provenance(EngineEventColumns.FinalDueDate).Should().Be(new StoredProvenance(StoredProvenanceKind.Known, FieldValueSource.Engine));
        world.Creator.Rows.Should().BeEmpty("nothing was held");
    }

    [Theory]
    [InlineData("own earlier value")]
    [InlineData("empty value")]
    public async Task TheEngine_WritesOverItsOwnEarlierValue_AndOverAnEmptyValue(string stored)
    {
        var world = new World(stored == "empty value"
            ? Row()
            : Row(EngineEventColumns.BaseDate, Stored, FieldValueSource.Engine));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EngineEventColumns.BaseDate).Should().Be(Proposed);
    }

    // ── Acceptance 2: a manual value is not updated, and a HeldFieldChange Task holds the proposed value ──

    [Theory]
    [InlineData("a person's entry")]
    [InlineData("a person's edit after the engine wrote it (stale stamp)")]
    public async Task AManualValue_IsNotUpdated_AndAHeldFieldChangeTask_CarriesTheProposedValue(string how)
    {
        var row = how.StartsWith("a person's entry", StringComparison.Ordinal)
            ? Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human)
            : Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Engine, stampedValue: new DateOnly(2027, 4, 1));
        var world = new World(row);

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.ManualValueCode);
        world.Updates.Should().BeEmpty("a person's value is never silently overwritten");
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);

        var held = world.Creator.Rows.Should().ContainSingle().Subject;
        result.HeldChangeId.Should().Be(held.Id);
        held.GetAttributeValue<string>("sprk_eventtypecode").Should().Be(HeldFieldChange.TypeCode);
        held.GetAttributeValue<string>("sprk_description").Should()
            .Contain("Proposed value: 2027-06-30").And.Contain("Current value: 2027-05-01").And.Contain("Derivation: expiry = filing + 20 years")
            .And.Contain(RuleKey);
        HeldFieldChange.TryParseKey(held.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(TaskId, EngineEventColumns.FinalDueDate, "2027-05-01", "2027-06-30"));
        world.Creator.Creates.Single().Confirmation.Should().Be(EngineConfirmationState.Pending);
        world.Creator.Creates.Single().SourceActionId.Should().Be(Action);
        world.Creator.Creates.Single().IsTask.Should().BeTrue("task 404: a HeldFieldChange Task follows Assigned To (owner 2026-12-10)");
        world.Creator.Creates.Single().AssigneeRoles.Should().BeNull("task 421 K4: a HeldFieldChange keeps task 404's Assigned To only, no role map");
        world.Creator.Creates.Single().EngineRightId.Should().Be(TaskRight, "task 411c: the held change is about the held Task's own right");
    }

    [Fact(DisplayName = "405a must-fire (uac-r2): a held change key held by a row a person created is refused claim_holder_unverified; it is never reported as the held change")]
    public async Task AHeldChangeKey_HeldByAPersonsRow_IsRefused()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        world.Creator.Rows.Single()[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", Person);

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Refused);
        result.Code.Should().Be(ExecutorCodes.ClaimHolderUnverified);
        result.HeldChangeId.Should().BeNull();
        world.Creator.Rows.Should().ContainSingle();
        world.Updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "405a ruling on modifiedby (must not fire): a held change a person has since edited (for example reassigned) is still the held change: AlreadyRaised, same id")]
    public async Task AHeldChange_APersonEdited_IsStillAlreadyRaised()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var first = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        world.Creator.Rows.Single()[RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", Person);

        var again = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        again.Should().Be(first);
        world.Creator.Rows.Should().ContainSingle();
    }

    [Fact(DisplayName = "411c condition 6 must-fire: a held write with no engine right raises no held change and is refused no_engine_right; nothing written")]
    public async Task AHeldWrite_WithNoEngineRight_RaisesNothing_AndIsRefused()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed) with { EngineRightId = Guid.Empty }, CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Refused);
        result.Code.Should().Be(UpdateFieldHandler.NoEngineRightCode);
        world.Creator.Creates.Should().BeEmpty();
        world.Updates.Should().BeEmpty();
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);
    }

    [Fact]
    public async Task AFeedValue_IsHeld_AgainstTheEngine_UnderTheTrustOrder()
    {
        var world = new World(Row(EngineEventColumns.BaseDate, Stored, FieldValueSource.Feed));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.HigherSourceCode);
        world.Updates.Should().BeEmpty();
        world.Creator.Rows.Should().ContainSingle();
    }

    [Theory]
    [InlineData("unprovenanced")]
    [InlineData("malformed")]
    [InlineData("other field only")]
    public async Task AValueWhoseProvenanceIsUnknown_IsHeld_FailClosed(string kind)
    {
        var row = Row();
        row[EngineEventColumns.FinalDueDate] = Stored.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        row[EngineEventColumns.FieldProvenance] = kind switch
        {
            "malformed" => "{not json",
            "other field only" => FieldProvenance.With(null, [(EngineEventColumns.BaseDate, FieldProvenanceEntry.For(FieldValueSource.Engine, Stored, EarlierRun))]),
            _ => null,
        };
        var world = new World(row);

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FailClosedManualValueGuard.ProvenanceUnknownCode);
        world.Updates.Should().BeEmpty();
    }

    // ── Administrator modes (owner: Never or Auto; Auto never overrides a person) ──

    [Theory]
    [InlineData("own earlier value")]
    [InlineData("empty value")]
    public async Task AdminNever_HoldsEveryEngineWrite(string stored)
    {
        var world = new World(stored == "empty value" ? Row() : Row(EngineEventColumns.BaseDate, Stored, FieldValueSource.Engine),
            (EngineEventColumns.BaseDate, FieldWriteMode.Never));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.NeverCode);
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task AdminAuto_LetsTheEngineWriteOverAFeedValue()
    {
        var world = new World(Row(EngineEventColumns.BaseDate, Stored, FieldValueSource.Feed), (EngineEventColumns.BaseDate, FieldWriteMode.Auto));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EngineEventColumns.BaseDate).Should().Be(Proposed);
    }

    [Fact]
    public async Task AdminAuto_NeverOverridesAPersonsValue()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human), (EngineEventColumns.FinalDueDate, FieldWriteMode.Auto));

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.ManualValueCode);
        world.Updates.Should().BeEmpty();
    }

    // ── Acceptance 3: a field not on the allow-list is refused, with a diagnostic ──

    // sprk_duedate left this list in task 413a-1: it is an engine-only field the WRITE path takes (FieldAllowList.FindForWrite); a rule naming
    // it is still refused (AnUpdateFieldIntent_IsRefused_FailClosed_UntilTheIpWritePathExists, TheDueDate_IsEngineOnly_RulesCannotNameIt).
    [Theory]
    [InlineData("sprk_description")]
    [InlineData("sprk_assignedto")]
    [InlineData("SPRK_FinalDueDate")]
    [InlineData(" sprk_finalduedate")]
    public async Task AFieldNotOnTheAllowList_IsRefused_WithADiagnostic_AndNothingIsReadOrWritten(string field)
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Engine));

        var result = await world.Handler().WriteFieldAsync(Write(field, Proposed), CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.NotAllowListedCode, field));
        world.Reads.Should().Be(0);
        world.Updates.Should().BeEmpty();
        world.Creator.Rows.Should().BeEmpty();
    }

    [Theory]
    [InlineData("asset.dates.grant", UpdateFieldHandler.NotAllowListedCode)]
    [InlineData("asset.dates.expiry", UpdateFieldHandler.TargetNotWritableCode)]
    [InlineData("asset.status.stageCode", UpdateFieldHandler.TargetNotWritableCode)]
    [InlineData("sprk_finalduedate", UpdateFieldHandler.NoTargetCode)]
    [InlineData("sprk_duedate", UpdateFieldHandler.NotAllowListedCode)] // task 413a-1: engine-only, a rule cannot name it
    public async Task AnUpdateFieldIntent_IsRefused_FailClosed_UntilTheIpWritePathExists(string field, string code)
    {
        var world = new World(Row());
        var handler = world.Handler();
        var context = Context(Intent(field));

        var first = await handler.ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None);
        var repeat = await handler.ApplyAsync(context, OutcomeApplyMode.Apply, CancellationToken.None);

        first.Should().Be(OutcomeApplyResult.Refused(code));
        repeat.Should().Be(first, "a repeat delivery of the same intent decides the same, and writes nothing");
        world.Reads.Should().Be(0);
        world.Updates.Should().BeEmpty();
        world.Creator.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task AnIpField_IsRefused_OnTheFieldWritePathToo()
    {
        var world = new World(Row());

        var result = await world.Handler().WriteFieldAsync(Write("asset.dates.expiry", Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Refused);
        result.Code.Should().Be(UpdateFieldHandler.TargetNotWritableCode);
        world.Reads.Should().Be(0);
    }

    // ── Acceptance 4: accepting a held change applies the value and records the override ──

    [Fact]
    public async Task AcceptingAHeldChange_AppliesTheValue_AndRecordsTheOverride_SoTheEngineCannotUndoIt()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        var accepted = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        accepted.Outcome.Should().Be(FieldWriteOutcome.Written);
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Proposed);
        var entry = FieldProvenance.Read(world.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance))![EngineEventColumns.FinalDueDate];
        entry.Source.Should().Be(nameof(FieldValueSource.Human));
        entry.Override.Should().BeTrue();
        entry.HeldChange.Should().Be(held.HeldChangeId.Value.ToString("D"));
        entry.AcceptedBy.Should().Be(Person.ToString("D"));

        // The accepted value is the person's: a later engine proposal is held again, never written over it.
        var later = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, new DateOnly(2027, 7, 31)), CancellationToken.None);
        later.Outcome.Should().Be(FieldWriteOutcome.Held);
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Proposed);
    }

    [Fact]
    public async Task Accepting_ReadsTheProposalFromTheKey_NeverFromTheDescription()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        world.Creator.Rows.Single()["sprk_description"] = "Proposed value: 2099-01-01";

        await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Proposed);
    }

    [Theory]
    [InlineData("not a held change type")]
    [InlineData("closed")]
    [InlineData("not engine-stamped")]
    [InlineData("no person")]
    public async Task Accepting_IsRefused_ForAnythingButAnOpenHeldChange(string kind)
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var row = world.Creator.Rows.Single();
        switch (kind)
        {
            case "not a held change type": row["sprk_eventtypecode"] = "PAT.RESP.OA"; row.Sealed(); break;
            case "closed": row[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Closed); break; // task 405n: its status, not statecode
            case "not engine-stamped": row[EngineEventColumns.Source] = new OptionSetValue(0); break;
        }

        var result = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, kind == "no person" ? Guid.Empty : Person, null, CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Refused);
        world.Updates.Should().BeEmpty();
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);
    }

    [Fact]
    public async Task ThePersonRoute_IsTheAcceptanceAlone()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var writer = world.Writer();

        var engineNamingAPerson = await writer.UpdateAsync(Route, new EngineEventUpdate(TaskId, Stamp) { FinalDueDate = Proposed, AcceptedBy = Person }, CancellationToken.None);
        var acceptanceWithoutOne = await writer.UpdateAsync(new EngineRunRoute(EngineRunKind.HeldChangeAccept, Run),
            new EngineEventUpdate(TaskId, Stamp) { FinalDueDate = Proposed }, CancellationToken.None);

        engineNamingAPerson.ReasonCode.Should().Be(EngineEventWriter.AcceptWithoutPersonCode);
        acceptanceWithoutOne.ReasonCode.Should().Be(EngineEventWriter.AcceptWithoutPersonCode);
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task Accepting_ForAnotherRowThanTheKeyNames_IsRefused_AndWritesNothing()
    {
        // The intent key is writer-only in the BFF but not field-secured: a key edited to name another row must not write that row.
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var authorized = Guid.Parse("40400000-0000-4000-8000-0000000f0099");

        var result = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, authorized, Person, null, CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.HeldChangeTargetMismatchCode, EngineEventColumns.FinalDueDate));
        world.Updates.Should().BeEmpty();
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);
    }

    [Theory]
    [InlineData("created by a person")]
    [InlineData("modified by a person")]
    [InlineData("created on a person's behalf")]
    [InlineData("modified on a person's behalf")]
    [InlineData("no creator")]
    [InlineData("no app identity")]
    public async Task Accepting_AHeldChangeNotWrittenByTheAppAlone_IsRefused_AndWritesNothing(string kind)
    {
        // uac-r2 (task 422 second pass): a person can create a row that looks like a held change, or edit the app's one (no field security on the
        // engine columns). Only a row the app created and last modified, never on anyone's behalf, is accepted (RunRecorder.IntegrityOf).
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var row = world.Creator.Rows.Single();
        switch (kind)
        {
            case "created by a person": row[RunRecorder.CreatedByColumn] = new EntityReference("systemuser", Person); break;
            case "modified by a person": row[RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", Person); break;
            case "created on a person's behalf": row[RunRecorder.CreatedOnBehalfByColumn] = new EntityReference("systemuser", Person); break;
            case "modified on a person's behalf": row[RunRecorder.ModifiedOnBehalfByColumn] = new EntityReference("systemuser", Person); break;
            case "no creator": row.Attributes.Remove(RunRecorder.CreatedByColumn); break;
            case "no app identity": world.AppIdentity = Guid.Empty; break;
        }

        var result = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.HeldChangeNotIntactCode, string.Empty));
        world.Updates.Should().BeEmpty();
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);
    }

    // ── Review fixes: a stale acceptance never overwrites a newer value (F1), and accepting keeps the rule stamps (K4) ──

    [Fact]
    public async Task Accepting_AfterThePersonEditedTheValue_IsRefusedAsStale_AndWritesNothing()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var edited = new DateOnly(2027, 5, 15);
        world.PersonEdits(EngineEventColumns.FinalDueDate, edited);

        var result = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, AcceptHeldChangeService.HeldChangeStaleCode, EngineEventColumns.FinalDueDate));
        world.Updates.Should().BeEmpty("the held change was raised over a value the person has since replaced");
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(edited);
    }

    [Fact(DisplayName = "405h must-fire: a held change that does not match its seal is not accepted; nothing is written")]
    public async Task AcceptingAHeldChangeThatIsNotVerified_IsRefused()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        world.Creator.Rows.Single(r => r.Id == held.HeldChangeId!.Value)[EngineEventColumns.ReleaseId] = "another-release";

        var result = await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((FieldWriteOutcome.Refused, ExecutorCodes.SealRefused));
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public async Task AcceptingAnOlderProposal_AfterANewerOneWasAccepted_IsRefusedAsStale()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var newer = new DateOnly(2027, 7, 31);
        var first = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var second = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, newer), CancellationToken.None);
        (await world.Accept().AcceptAsync(second.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None)).Outcome.Should().Be(FieldWriteOutcome.Written);

        var older = await world.Accept().AcceptAsync(first.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);

        older.Code.Should().Be(AcceptHeldChangeService.HeldChangeStaleCode);
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(newer);
        world.Updates.Should().ContainSingle("only the newer acceptance wrote");
    }

    [Fact]
    public async Task TheSameProposal_OverADifferentCurrentValue_IsANewHeldChange()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var first = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        world.PersonEdits(EngineEventColumns.FinalDueDate, new DateOnly(2027, 5, 15));

        var second = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        second.Outcome.Should().Be(FieldWriteOutcome.Held);
        second.HeldChangeId.Should().NotBe(first.HeldChangeId!.Value, "the proposal is over another value, so it is another held change");
        world.Creator.Rows.Should().HaveCount(2);
    }

    [Fact]
    public async Task Accepting_StampsOnlyTheRunId_AndKeepsTheTargetsRuleStamps()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var held = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        (await world.Accept().AcceptAsync(held.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None)).Outcome.Should().Be(FieldWriteOutcome.Written);

        world.Updates.Single().Keys.Should().BeEquivalentTo(
            [EngineEventColumns.FinalDueDate, EngineEventColumns.FieldProvenance, EngineEventColumns.RunId, EngineEventColumns.EngineSeal],
            "an acceptance is a person's write: it never moves the row's rule version, release or content hash");
        world.Target.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(held.HeldChangeId.Value.ToString("D"));
        world.Target.GetAttributeValue<string>(EngineEventColumns.RuleVersion).Should().Be("3");
        world.Target.GetAttributeValue<string>(EngineEventColumns.ReleaseId).Should().Be("docketing/us/2027.Q1.1");
    }

    // ── Repeat delivery (task 402 D4) ──

    [Fact]
    public async Task ARepeatDelivery_IsIdempotent_OneWrite_OneHeldChange_OneAcceptance()
    {
        var written = new World(Row(EngineEventColumns.BaseDate, Stored, FieldValueSource.Engine));
        (await written.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None)).Outcome.Should().Be(FieldWriteOutcome.Written);
        var provenance = written.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        (await written.Handler().WriteFieldAsync(Write(EngineEventColumns.BaseDate, Proposed), CancellationToken.None)).Outcome.Should().Be(FieldWriteOutcome.Written);
        written.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Be(provenance, "an unchanged value keeps its provenance");

        var held = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human));
        var first = await held.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        var second = await held.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);
        second.Should().Be(first, "the same proposal finds its held change already raised");
        held.Creator.Rows.Should().ContainSingle();

        await held.Accept().AcceptAsync(first.HeldChangeId!.Value, TaskId, Person, null, CancellationToken.None);
        var accepted = held.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        (await held.Accept().AcceptAsync(first.HeldChangeId.Value, TaskId, Person, null, CancellationToken.None)).Outcome.Should().Be(FieldWriteOutcome.Written);
        held.Target.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Be(accepted);
    }

    // ── uac-r2 K3 (notes/fix-404-k3-held-secure.md): no held change, and so no value in any key or text, on a secure or Restricted target ──

    [Theory]
    [InlineData("owned by the Secure Record owner team")]
    [InlineData("filed under a secure matter")]
    [InlineData("Restricted")]
    [InlineData("an Access Permission that is no known level")]
    [InlineData("filed under a matter flagged secure but not isolated")]
    [InlineData("the Secure Record owner team is ambiguous")]
    [InlineData("gone before the check")]
    [InlineData("filed under a Restricted matter, its own value still Standard")]
    [InlineData("filed under a matter that does not come back")]
    [InlineData("in a Secure Record business unit without its owner team")]
    [InlineData("in an environment with two Secure Record business units")]
    public async Task AHeldWrite_OnASecureOrRestrictedTarget_RaisesNoHeldChange_AndNoValueIsWrittenAnywhere(string target)
    {
        var row = Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human);
        row["owningteam"] = new EntityReference("team", OrdinaryTeam);
        var world = new World(row);
        switch (target)
        {
            case "owned by the Secure Record owner team": row["owningteam"] = new EntityReference("team", SecureTeam); break;
            case "filed under a secure matter": row["sprk_regardingmatter"] = new EntityReference("sprk_matter", SecureMatter); break;
            case "Restricted": row[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted); break;
            case "an Access Permission that is no known level": row[InheritedAccessPermission.Column] = new OptionSetValue(100000099); break;
            case "filed under a matter flagged secure but not isolated":
                row["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter);
                world.Roots[OrdinaryMatter]["sprk_issecure"] = true;
                break;
            case "the Secure Record owner team is ambiguous": world.SecureTeams = 2; break;
            case "gone before the check": world.TargetGoneAfterTheWrite = true; break;
            case "filed under a Restricted matter, its own value still Standard":
                // uac-r2 edge 1: the parent changed and the cascade has not reached the event yet.
                row[InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Standard);
                row["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter);
                world.Roots[OrdinaryMatter][InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted);
                break;
            case "filed under a matter that does not come back":
                row["sprk_regardingmatter"] = new EntityReference("sprk_matter", Guid.Parse("40400000-0000-4000-8000-0000000f0d99"));
                break;
            case "in a Secure Record business unit without its owner team": world.SecureTeams = 0; break; // uac-r2 edge 2
            case "in an environment with two Secure Record business units": world.SecureUnits = 2; break;
        }

        var log = new Captured();
        var result = await world.Handler(log).WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Should().Be(new FieldWriteResult(FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode, EngineEventColumns.FinalDueDate));
        world.Creator.Creates.Should().BeEmpty("no held-change Task is created on a secure or Restricted target");
        world.Creator.Rows.Should().BeEmpty();
        world.Updates.Should().BeEmpty("the write itself was held: nothing is written");
        world.Value(EngineEventColumns.FinalDueDate).Should().Be(Stored);
        log.Text.Should().Contain(UpdateFieldHandler.HeldSecureWaitingCode).And.Contain(TaskId.ToString("D"));
        foreach (var value in new[] { "2027-05-01", "2027-06-30", "2027", "expiry = filing + 20 years" })
            log.Text.Should().NotContain(value, "ids and codes only are logged");
    }

    [Theory]
    [InlineData("filed under an ordinary matter, owned by an ordinary team, Standard")]
    [InlineData("Limited")]
    [InlineData("no Secure Record setup in the environment")]
    public async Task AHeldWrite_OnAnOrdinaryTarget_StillRaisesTheHeldChange_ExactlyAsBefore(string target)
    {
        var row = Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human);
        row["owningteam"] = new EntityReference("team", OrdinaryTeam);
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter);
        row[InheritedAccessPermission.Column] = new OptionSetValue(target == "Limited" ? InheritedAccessPermission.Limited : InheritedAccessPermission.Standard);
        var world = new World(row) { SecureSetup = target != "no Secure Record setup in the environment" };

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        result.Outcome.Should().Be(FieldWriteOutcome.Held);
        result.Code.Should().Be(FieldTrustOrder.ManualValueCode);
        var held = world.Creator.Rows.Should().ContainSingle().Subject;
        result.HeldChangeId.Should().Be(held.Id);
        HeldFieldChange.TryParseKey(held.GetAttributeValue<string>(EngineEventColumns.IntentKey))
            .Should().Be(new HeldFieldChangeKey(TaskId, EngineEventColumns.FinalDueDate, "2027-05-01", "2027-06-30"));
        held.GetAttributeValue<string>("sprk_description").Should().Contain("Proposed value: 2027-06-30").And.Contain("Current value: 2027-05-01");
        world.Creator.Creates.Single().SourceActionId.Should().Be(Action);
    }

    [Theory(DisplayName = "405ag: whether a target is secure follows its right and that right's family now, whichever family the target stored when it was created")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SecureStateAndRecipients_FollowTheRightsFamilyNow(bool secureNow)
    {
        var (familyThen, familyNow) = (Guid.Parse("40400000-0000-4000-8000-0000000f0f01"), Guid.Parse("40400000-0000-4000-8000-0000000f0f02"));
        var row = Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human);
        row["owningteam"] = new EntityReference("team", OrdinaryTeam);
        row["sprk_regardingipright"] = new EntityReference("sprk_ipright", TaskRight);
        row["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", familyThen);
        var world = new World(row.Sealed());
        world.Roots[TaskRight] = new Entity("sprk_ipright", TaskRight)
        {
            ["owninguser"] = new EntityReference("systemuser", Person),
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", familyNow),
        };
        world.Roots[familyThen] = new Entity("sprk_ipfamily", familyThen) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };
        world.Roots[familyNow] = new Entity("sprk_ipfamily", familyNow)
        {
            ["owningteam"] = new EntityReference("team", secureNow ? SecureTeam : OrdinaryTeam),
            ["sprk_issecure"] = secureNow,
        };

        var result = await world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be(secureNow
            ? (FieldWriteOutcome.Refused, UpdateFieldHandler.HeldSecureWaitingCode)
            : (FieldWriteOutcome.Held, FieldTrustOrder.ManualValueCode));
        world.Creator.Creates.Should().HaveCount(secureNow ? 0 : 1);
    }

    [Fact]
    public async Task AFault_ReadingTheTargetForTheCheck_RaisesNothing_AndPropagates_SoTheRunIsRetried()
    {
        var world = new World(Row(EngineEventColumns.FinalDueDate, Stored, FieldValueSource.Human)) { FaultTheCheck = true };

        var act = () => world.Handler().WriteFieldAsync(Write(EngineEventColumns.FinalDueDate, Proposed), CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        world.Creator.Creates.Should().BeEmpty();
        world.Updates.Should().BeEmpty();
    }

    [Fact]
    public void TheK3Check_ReadsEveryLineageColumnOfTheEvent_ItsOwner_AndItsAccessPermission()
    {
        UpdateFieldHandler.HeldSecureColumns.Should().Contain(SecureChildLineage.Children[EngineEventColumns.Table].LineageColumns)
            .And.Contain(["owningteam", "owninguser", InheritedAccessPermission.Column])
            .And.Contain(UpdateFieldHandler.RestrictedColumns(SecureChildLineage.Children[EngineEventColumns.Table]))
            .And.OnlyHaveUniqueItems();
        UpdateFieldHandler.Codes.Should().Contain(UpdateFieldHandler.HeldSecureWaitingCode);
        UpdateFieldHandler.HeldSecureWaitingCode.Length.Should().BeLessThanOrEqualTo(50);
    }

    [Fact]
    public async Task TheK3Check_ReadsTheRow_ThenItsParentsInLineageOrder_ThenTheSecureTeam()
    {
        var (family, right) = (Guid.Parse("40400000-0000-4000-8000-0000000f0f01"), TaskRight);
        var row = Row();
        row["owningteam"] = new EntityReference("team", OrdinaryTeam);
        row["sprk_regardingipright"] = new EntityReference("sprk_ipright", right);
        row["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family);
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", OrdinaryMatter);
        var world = new World(row);
        world.Roots[right] = new Entity("sprk_ipright", right) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };
        world.Roots[family] = new Entity("sprk_ipfamily", family) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };

        await world.Handler().HeldSecureAsync(TaskId, CancellationToken.None);

        world.TablesRead.Take(6).Should().Equal(EngineEventColumns.Table, "sprk_matter", "sprk_ipfamily", "sprk_ipright", "businessunit", "team");
    }

    [Fact]
    public async Task TheRestrictedStep_RowsSharingAParentNotFound_AreBothUndetermined_AndItIsReadOnce()
    {
        var reads = 0;
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                reads++;
                return new EntityCollection();
            });
        var parent = Guid.Parse("40400000-0000-4000-8000-0000000f0d99");
        var read = new Dictionary<(string Table, Guid Id), Entity?>();

        var first = await RestrictedStep(dataverse.Object, parent, read);
        var second = await RestrictedStep(dataverse.Object, parent, read);

        (first, second).Should().Be(("undetermined", "undetermined"));
        reads.Should().Be(1);
    }

    [Fact]
    public async Task TheRestrictedStep_AFaultedParentRead_IsNotKept()
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("the read timed out"));
        var read = new Dictionary<(string Table, Guid Id), Entity?>();

        var act = () => RestrictedStep(dataverse.Object, OrdinaryMatter, read);

        await act.Should().ThrowAsync<TimeoutException>();
        read.Should().BeEmpty();
    }

    private static Task<string?> RestrictedStep(IGenericEntityService dataverse, Guid matter, IDictionary<(string Table, Guid Id), Entity?> read)
    {
        var row = Row();
        row["sprk_regardingmatter"] = new EntityReference("sprk_matter", matter);
        return UpdateFieldHandler.RestrictedReasonAsync(
            dataverse, SecureChildLineage.Children[EngineEventColumns.Table], row, CancellationToken.None, read);
    }

    // ── Structure ──

    [Fact]
    public void TheEngineEventEntriesOfTheAllowList_AreExactlyTheWritersFieldMembers()
    {
        var members = new EngineEventUpdate(TaskId, Stamp) { FinalDueDate = Proposed, BaseDate = Proposed, DueDate = Proposed }.Fields().Select(f => f.Column);

        // Task 413a-1: the writer's members are the rule-nameable event fields plus the engine-only ones (the working due date).
        FieldAllowList.Fields.Concat(FieldAllowList.EngineOnlyFields).Where(f => f.Target == FieldTarget.EngineEvent).Select(f => f.Key).Should().Equal(members);
        members.Should().OnlyContain(m => FieldAllowList.FindForWrite(m) != null);
        FieldAllowList.Find(EngineEventColumns.FinalDueDate)!.Ladder.Should().NotContain(FieldValueSource.Feed, "no feed reports the statutory bar");
        FieldAllowList.Find("asset.dates.expiry")!.Target.Should().Be(FieldTarget.IpRight, "owner Q-213-2; written once task 405 names the IP writer");
        UpdateFieldHandler.Codes.Concat([
                AcceptHeldChangeService.NotAHeldChangeCode, AcceptHeldChangeService.HeldChangeClosedCode,
                AcceptHeldChangeService.HeldChangeStaleCode, AcceptHeldChangeService.HeldChangeTargetMismatchCode,
                EngineEventWriter.ChangedSinceCode, EngineEventWriter.ExpectedOnAcceptCode,
                AcceptHeldChangeService.HeldChangeNotIntactCode])
            .Should().OnlyContain(c => c.Length <= 50);
    }

    [Fact]
    public void AnEngineCreate_RecordsItsAllowListedDates_AsTheEngines()
    {
        var body = EngineEventCreator.BodyOf(Route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-1", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "t", [EngineEventColumns.FinalDueDate] = "2027-06-30" },
        });

        var row = new Entity(EngineEventColumns.Table, TaskId) { [EngineEventColumns.FieldProvenance] = body[EngineEventColumns.FieldProvenance] };
        FieldProvenance.Of(row, EngineEventColumns.FinalDueDate, Proposed).Should().Be(new StoredProvenance(StoredProvenanceKind.Known, FieldValueSource.Engine));

        var bare = EngineEventCreator.BodyOf(Route, new EngineEventCreate(Action, Guid.NewGuid(), "intent-2", Stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green)
        {
            Columns = new Dictionary<string, object?> { ["sprk_eventname"] = "t" },
        });
        bare.Should().NotContainKey(EngineEventColumns.FieldProvenance);
    }

    [Fact]
    public async Task TheRulesModule_HoldsUpdateFieldIntentsWithNoHandler_UntilAWritableTargetExists_AndWiresTheTrustOrderAndTheAcceptance()
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(new ConfigurationBuilder().Build()).AddRulesModule();
        services.AddNotifyHandlerStandIns(); // task 407a: the registry builds the Notify handler too
        services.AddSingleton(Mock.Of<IGenericEntityService>(MockBehavior.Strict));
        services.Replace(ServiceDescriptor.Scoped(_ => Mock.Of<IEngineEventCreator>(MockBehavior.Strict)));
        // uac-r2 K3: the field-write path asks the secure-child synchronizer (ExternalAccessModule's scoped registration in the host).
        services.AddScoped(sp => new SecureChildShareSynchronizer(sp.GetRequiredService<IGenericEntityService>(), Mock.Of<IDataverseRecordShareService>(),
            null!, sp.GetRequiredService<IConfiguration>(), NullLogger<SecureChildShareSynchronizer>.Instance));
        // Task 405n: the acceptance asks the renewal guard and the stored change sets; their own parts come from the scheduling, IP and file modules.
        services.Replace(ServiceDescriptor.Scoped(_ => Core.RenewalGuards.Guard()));
        services.Replace(ServiceDescriptor.Scoped(_ => new Recalculation.ChangeSetStoreRig().Store));
        services.Replace(ServiceDescriptor.Scoped(sp => new Ip.SettledMistakes().Judge(sp.GetRequiredService<IEngineEventCreator>())));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<OutcomeHandlerRegistry>();

        // D-404-1 (review F1): every UpdateField intent would be refused in R1, so a registered handler would only leave a confirmation
        // item nobody can act on. Unregistered, the executor holds the intent (HeldNoHandler) and creates no row.
        registry.Resolve(IntentKind.UpdateField).Status.Should().Be(OutcomeHandlerStatus.NotAvailable);
        scope.ServiceProvider.GetRequiredService<IEngineManualValueGuard>().Should().BeOfType<TrustOrderManualValueGuard>();
        // The acceptance resolves with its field-write path and refuses what is not a held change, reading nothing (strict stand-ins).
        var refused = await scope.ServiceProvider.GetRequiredService<AcceptHeldChangeService>()
            .AcceptAsync(Guid.Empty, TaskId, Person, null, CancellationToken.None);
        refused.Code.Should().Be(AcceptHeldChangeService.NotAHeldChangeCode);
    }

    [Theory]
    [InlineData("Engine", "Default", FieldWriteMode.TrustOrder, true)]
    [InlineData("Engine", "Feed", FieldWriteMode.TrustOrder, false)]
    [InlineData("Feed", "Engine", FieldWriteMode.TrustOrder, true)]
    [InlineData("Engine", "Feed", FieldWriteMode.Auto, true)]
    [InlineData("Feed", "Human", FieldWriteMode.Auto, false)]
    [InlineData("Engine", "Engine", FieldWriteMode.Never, false)]
    [InlineData("Human", "Human", FieldWriteMode.Never, true)]
    public void TheTrustOrder_Decides(string writer, string stored, FieldWriteMode mode, bool written)
    {
        var field = FieldAllowList.Find(EngineEventColumns.BaseDate)!;

        var decision = FieldTrustOrder.Decide(field, Enum.Parse<FieldValueSource>(writer),
            new StoredProvenance(StoredProvenanceKind.Known, Enum.Parse<FieldValueSource>(stored)), mode);

        (decision.Kind == EngineFieldDecisionKind.Write).Should().Be(written);
    }

    // ── World ──

    private static FieldWriteRequest Write(string field, DateOnly value) =>
        new(Route, TaskId, field, Stamp) { Date = value, SourceActionId = Action, EngineRightId = TaskRight, Derivation = "expiry = filing + 20 years" };

    /// <summary>A stored engine Task (origin Engine, the four stamps, a row version), optionally with one field and its provenance.</summary>
    private static Entity Row(string? column = null, DateOnly? value = null, FieldValueSource? source = null, DateOnly? stampedValue = null)
    {
        var row = new Entity(EngineEventColumns.Table, TaskId)
        {
            [EngineEventColumns.Source] = new OptionSetValue(EngineEventColumns.EngineSourceValue),
            [EngineEventColumns.RuleKey] = Stamp.RuleKey,
            [EngineEventColumns.RuleVersion] = "3",
            [EngineEventColumns.ReleaseId] = "docketing/us/2027.Q1.1",
            [EngineEventColumns.ContentHash] = Hash,
            [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App),
            ["versionnumber"] = 42L,
        };
        row.RowVersion = "42";
        if (column is not null && value is { } date)
        {
            row[column] = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            if (source is { } who)
                row[EngineEventColumns.FieldProvenance] = FieldProvenance.With(null, [(column, FieldProvenanceEntry.For(who, stampedValue ?? date, EarlierRun))]);
        }

        return row.Sealed();
    }

    private static UpdateFieldIntent Intent(string field) => new()
    {
        IntentId = IntentId.Compute(Action.ToString("D"), new PlanRuleReference { RuleKey = RuleKey, Version = 4, ContentHash = Hash }, IntentKind.UpdateField, field),
        MemberKey = field,
        Gate = ContentGate.Auto,
        Trace = new DerivationTrace
        {
            Rule = new PlanRuleReference { RuleKey = RuleKey, Version = 4, ContentHash = Hash },
            EffectiveDate = new LocalDate(2026, 12, 1),
            Steps = [],
            Facts = [],
            Authorities = [],
        },
        Field = field,
        ValueKind = RuleValueKind.Date,
        DateValue = new LocalDate(2027, 6, 30),
    };

    private static OutcomeContext Context(PlanIntent intent) =>
        new(new PlanExecutionRequest(Run, Action, Guid.Parse("40400000-0000-4000-8000-0000000f0002"), null, "2027.Q1-full-draft", "settings-1", "corr-404",
                new OutcomePlan
                {
                    SchemaVersion = OutcomePlan.SupportedSchemaVersion,
                    Source = new PlanSource { ActionId = Action.ToString("D"), ActionTypeCode = "US.TM.RENEWAL.FILED" },
                    AsOf = new LocalDate(2026, 12, 1),
                    Release = "2027.Q1-full-draft",
                    EngineVersion = "engine-1",
                    CalendarVersions = [],
                    Intents = [intent],
                    Diagnostics = [],
                }),
            intent, ContentGate.Auto, new EngineRunRoute(EngineRunKind.Evaluation, Run));

    /// <summary>The engine Task, the conditional updates applied to it, and the held changes the in-memory creator made.</summary>
    private sealed class World
    {
        private readonly Mock<IGenericEntityService> _dataverse = new(MockBehavior.Strict);
        private readonly FieldWriteOptions _options = new();

        public World(Entity target, params (string Field, FieldWriteMode Mode)[] modes)
        {
            Target = target;
            Creator = new HeldStore();
            foreach (var (field, mode) in modes)
                _options.Modes[field] = mode;

            Roots[SecureMatter] = new Entity("sprk_matter", SecureMatter) { ["owningteam"] = new EntityReference("team", SecureTeam), ["sprk_issecure"] = true };
            Roots[OrdinaryMatter] = new Entity("sprk_matter", OrdinaryMatter) { ["owningteam"] = new EntityReference("team", OrdinaryTeam), ["sprk_issecure"] = false };
            _dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns<QueryExpression, CancellationToken>((query, _) =>
                {
                    Reads++;
                    TablesRead.Add(query.EntityName);
                    switch (query.EntityName)
                    {
                        // The Secure Record business unit and its owner team (SecureChildShareSynchronizer's resolution).
                        case "businessunit":
                            return Task.FromResult(new EntityCollection(Enumerable.Range(0, SecureSetup ? SecureUnits : 0)
                                .Select(i => new Entity("businessunit", i == 0 ? SecureUnit : Guid.Parse("40400000-0000-4000-8000-0000000f0b99"))).ToList()));
                        case "team":
                            return Task.FromResult(new EntityCollection(Enumerable.Range(0, SecureTeams)
                                .Select(i => new Entity("team", i == 0 ? SecureTeam : Guid.Parse("40400000-0000-4000-8000-0000000f0c99"))).ToList()));
                        case "sprk_matter" or "sprk_ipright" or "sprk_ipfamily":
                            var matter = (Guid)query.Criteria.Conditions.Single().Values.Single();
                            return Task.FromResult(Roots.TryGetValue(matter, out var root) ? new EntityCollection([root]) : new EntityCollection());
                    }

                    // The K3 check's read of the target asks for its Access Permission; the writer's read does not.
                    var check = query.ColumnSet.Columns.Contains(InheritedAccessPermission.Column);
                    if (check && FaultTheCheck)
                        throw new TimeoutException("the read timed out");
                    var id = (Guid)query.Criteria.Conditions.Single().Values.Single();
                    var row = id == Target.Id ? (check && TargetGoneAfterTheWrite ? null : Target) : Creator.Rows.SingleOrDefault(r => r.Id == id);
                    return Task.FromResult(row is null ? new EntityCollection() : new EntityCollection([row]));
                });
            _dataverse.Setup(d => d.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).Returns(() => Task.FromResult(AppIdentity));
            _dataverse.Setup(d => d.UpdateIfRowVersionMatchesAsync(EngineEventColumns.Table, It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns<string, Guid, string, Dictionary<string, object>, CancellationToken>((_, id, _, fields, _) =>
                {
                    id.Should().Be(Target.Id);
                    Updates.Add(fields);
                    foreach (var (column, value) in fields)
                        Target[column] = value;
                    return Task.CompletedTask;
                });
        }

        public Entity Target { get; }

        public HeldStore Creator { get; }

        public int Reads { get; private set; }

        /// <summary>The table of each query, in the order asked.</summary>
        public List<string> TablesRead { get; } = [];

        /// <summary>What <c>GetCurrentIdentityIdAsync</c> answers: the application's own systemuser (empty: it could not be read).</summary>
        public Guid AppIdentity { get; set; } = App;

        /// <summary>The environment has a Secure Record business unit (with <see cref="SecureTeams"/> owner teams of the configured name).</summary>
        public bool SecureSetup { get; init; } = true;

        /// <summary>How many business units carry the Secure Record name (two: ambiguous).</summary>
        public int SecureUnits { get; set; } = 1;

        /// <summary>How many owner teams carry the Secure Record name (none: missing; two: ambiguous).</summary>
        public int SecureTeams { get; set; } = 1;

        /// <summary>The matters (secure roots), IP rights and IP families by id.</summary>
        public Dictionary<Guid, Entity> Roots { get; } = new();

        /// <summary>The K3 check's read of the target finds no row.</summary>
        public bool TargetGoneAfterTheWrite { get; set; }

        /// <summary>The K3 check's read of the target faults.</summary>
        public bool FaultTheCheck { get; init; }

        public List<Dictionary<string, object>> Updates { get; } = [];

        public DateOnly? Value(string column) => Target.GetAttributeValue<DateTime?>(column) is { } stored ? DateOnly.FromDateTime(stored) : null;

        public StoredProvenance Provenance(string column) => FieldProvenance.Of(Target, column, Value(column));

        /// <summary>A person's edit outside the engine route (a form): the value changes, the provenance does not.</summary>
        public void PersonEdits(string column, DateOnly value) => Target[column] = value.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);

        public EngineEventWriter Writer() =>
            new(_dataverse.Object, new TrustOrderManualValueGuard(Mock.Of<IOptionsMonitor<FieldWriteOptions>>(m => m.CurrentValue == _options)),
                NullLogger<EngineEventWriter>.Instance);

        public UpdateFieldHandler Handler(ILogger<UpdateFieldHandler>? logger = null) =>
            new(Writer(), new HeldFieldChange(Creator, NullLogger<HeldFieldChange>.Instance), _dataverse.Object,
                new SecureChildShareSynchronizer(_dataverse.Object, Mock.Of<IDataverseRecordShareService>(MockBehavior.Strict), null!,
                    new ConfigurationBuilder().Build(), NullLogger<SecureChildShareSynchronizer>.Instance),
                logger ?? NullLogger<UpdateFieldHandler>.Instance);

        public AcceptHeldChangeService Accept() =>
            new(_dataverse.Object, Handler(), Core.RenewalGuards.Guard(), new Recalculation.ChangeSetStoreRig().Store, new Ip.SettledMistakes().Judge(Creator),
                NullLogger<AcceptHeldChangeService>.Instance);
    }

    /// <summary>Every log line the handler writes, formatted.</summary>
    private sealed class Captured : ILogger<UpdateFieldHandler>
    {
        private readonly List<string> _lines = [];

        public string Text => string.Join("\n", _lines);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Add(formatter(state, exception));
    }

    /// <summary>The intent-key alternate key in memory: each create makes an engine row the acceptance can read back.</summary>
    private sealed class HeldStore : IEngineEventCreator
    {
        public List<Entity> Rows { get; } = [];

        public List<EngineEventCreate> Creates { get; } = [];

        public Task<EngineEventCreateResult> CreateAsync(EngineRunRoute route, EngineEventCreate create, string? correlationId, CancellationToken ct)
        {
            var body = EngineEventCreator.BodyOf(route, create); // the real body: throws on anything the creator refuses
            if (Rows.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == create.IntentKey) is { } holder)
                return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.ClaimHeld, holder.Id));

            Creates.Add(create);
            // Created (and so last modified) by the application's own systemuser, as the engine's app-only create is.
            var row = new Entity(EngineEventColumns.Table, Guid.NewGuid())
            {
                [EventStateColumns.StateCode] = new OptionSetValue(0),
                [EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Draft),
                [RunRecorder.CreatedByColumn] = new EntityReference("systemuser", App),
                [RunRecorder.ModifiedByColumn] = new EntityReference("systemuser", App),
            };
            foreach (var (column, value) in body.Where(b => !b.Key.Contains('@', StringComparison.Ordinal)))
                row[column] = column is EngineEventColumns.Source or EngineEventColumns.ConfirmationState or EngineEventColumns.ConfidenceBand
                    ? new OptionSetValue((int)value!) // a choice is stored as Dataverse stores it
                    : value;
            Rows.Add(row.Sealed());
            return Task.FromResult(new EngineEventCreateResult(EngineEventCreateOutcome.Created, row.Id));
        }

        /// <summary>Task 405a: the creator's own verdict on the stored row (creator only; resumable when nobody else modified it).</summary>
        public Task<EngineClaimHolder?> FindClaimAsync(string intentKey, CancellationToken ct) =>
            Task.FromResult(Rows.FirstOrDefault(r => r.GetAttributeValue<string>(EngineEventColumns.IntentKey) == intentKey) is { } row
                ? EngineEventCreator.HolderOf(row, App)
                : null);

        public Task<bool> ReleaseClaimAsync(EngineRunRoute route, Guid eventId, string intentKey, CancellationToken ct) => throw new NotSupportedException();
    }
}
