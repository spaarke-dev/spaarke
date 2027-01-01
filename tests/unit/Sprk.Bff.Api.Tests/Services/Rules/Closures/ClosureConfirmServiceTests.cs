using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409b (design D2; ADR-041; notes/task-409-closure-endpoints.md): confirming a held Confirm-gated item into its Task,
/// over the real engine writer and the real stored-plan read. The caller's route-level Write check is the endpoint's (ClosureAuthTests).
/// </summary>
public sealed class ClosureConfirmServiceTests
{
    private readonly ClosureTestRig _rig = new();

    private Task<ConfirmResult> ConfirmAsync(Guid? item = null, TaskConfirmRequest? request = null, ClosureService? service = null) =>
        (service ?? _rig.Service()).ConfirmAsync(item ?? ClosureTestRig.HeldItem, request ?? ClosureTestRig.ConfirmRequest(), _rig.Caller(), CancellationToken.None);

    private Entity Held => _rig.Rows[ClosureTestRig.HeldItem];

    // ── Task 409c: Read and Write on the source Action, as the caller ──

    [Theory(DisplayName = "409c must-fire: a confirm by a caller who cannot change the source Action, or whose check faults, is 403 before the right seam and the run record; nothing is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Confirm_SourceActionNotWritable_Is403_AndNothingIsWritten(bool fault)
    {
        (fault ? _rig.FaultingWriteChecks : _rig.NotWritable).Add(ClosureTestRig.SourceAction);
        var asked = 0;
        var service = _rig.Service((_, _, _, _, _) => { asked++; return Task.FromResult(ClosureRightCheck.Matches); });

        var result = await ConfirmAsync(service: service);

        result.Refusal!.Status.Should().Be(StatusCodes.Status403Forbidden);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.SourceActionNotWritable);
        result.Refusal.Detail.Should().NotContain(ClosureTestRig.SourceAction.ToString("D"));
        asked.Should().Be(0);
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty("nobody is recorded as the confirmer");
    }

    [Fact(DisplayName = "409c must-fire: a held item re-pointed between the caller's check and the write is 409 row_changed; nothing is written")]
    public async Task Confirm_RepointedBeforeTheWrite_Is409_AndNothingIsWritten()
    {
        var other = _rig.AddOtherAction();
        _rig.OnWriterReadOfHeldItem = () => _rig.Repoint(ClosureTestRig.HeldItem, other, ClosureTestRig.HeldMember);

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _rig.WriteChecks.Should().NotContain(other);
        _rig.Writes.Should().BeEmpty();
    }

    // ── The happy path (must NOT fire) ──

    [Fact(DisplayName = "409b: confirming a held item writes the Task its run's plan describes in ONE write (type, dates, assignee, Confirmed), keeps its run id and stamps, and records the confirmer")]
    public async Task Confirm_TurnsTheHeldItemIntoItsTask_InOneWrite()
    {
        var result = await ConfirmAsync();

        result.Refusal.Should().BeNull();
        result.Value.Should().Be(new TaskConfirmResponse(ClosureTestRig.HeldItem, "Confirmed", Repeated: false));
        _rig.Writes.Should().ContainSingle("one conditional write").Which.Should().ContainSingle().Which.Id.Should().Be(ClosureTestRig.HeldItem);

        Held.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(EventOutcomeTestData.RenewalTaskType);
        Held.GetAttributeValue<string>(CreateTaskHandler.NameColumn).Should().Be(EventOutcomeTestData.RenewalTaskType, "the Task is named by its type code, as at create");
        Held.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(ClosureTestRig.HeldDue.ToDateTime(TimeOnly.MinValue));
        Held.GetAttributeValue<DateTime>(EngineEventColumns.FinalDueDate).Should().Be(ClosureTestRig.HeldBar.ToDateTime(TimeOnly.MinValue));
        Held.GetAttributeValue<EntityReference>("sprk_assignedto")!.Id.Should().Be(ClosureTestRig.Responsible, "task 404: a Task follows Assigned To, decided from the source Action");
        Held.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Confirmed);
        Held.Contains("sprk_rescheduleddate").Should().BeFalse("a new Task's first due date is not a reschedule");

        Held.GetAttributeValue<string>(EngineEventColumns.RunId).Should().Be(ClosureTestRig.Run.ToString("D"), "the item keeps its creating run (a later close reads its block plan by it)");
        Held.GetAttributeValue<OptionSetValue>(EventStateColumns.StatusCode)!.Value.Should().Be(EventStatusCode.Open, "confirming does not move the status");
        Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should()
            .Contain("\"confirmedBy\":\"" + ClosureTestRig.Person.ToString("D")).And.Contain(EngineEventColumns.ConfirmationState)
            .And.Contain(EventStateColumns.DueDate);

        // Nothing else moves: no close, no completion Action, no sibling.
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
    }

    [Fact(DisplayName = "411-pre: a confirmed held Task keeps the office zone its claim row was created with; the confirmation neither writes nor clears it")]
    public async Task Confirm_KeepsTheOfficeZone()
    {
        Held[EngineEventColumns.OfficeTimeZone] = "America/New_York"; // as PlanExecutor.ClaimOf stamps every held Task item at create
        Held.Sealed();
        EngineEventColumns.ReadOfficeTimeZone(Held, ClosureTestRig.Engine).Zone.Should().NotBeNull("the test's premise: the held item is an engine-stamped Task with a zone");

        (await ConfirmAsync()).Refusal.Should().BeNull();

        _rig.Writes.Should().ContainSingle().Which.Should().ContainSingle().Which.Fields.Should().NotContainKey(EngineEventColumns.OfficeTimeZone);
        var read = EngineEventColumns.ReadOfficeTimeZone(Held, ClosureTestRig.Engine);
        read.ReasonCode.Should().BeNull();
        read.Zone!.Id.Should().Be("America/New_York", "the miss sweep (411) reads the confirmed Task's zone");
    }

    [Fact(DisplayName = "409b: a repeat is a 200 no-op that writes nothing, so confirming twice creates nothing twice")]
    public async Task Repeat_IsA200NoOp()
    {
        (await ConfirmAsync()).Value!.Repeated.Should().BeFalse();
        var before = Held.GetAttributeValue<long>("versionnumber");

        var again = await ConfirmAsync();

        again.Refusal.Should().BeNull();
        again.Value.Should().Be(new TaskConfirmResponse(ClosureTestRig.HeldItem, "Confirmed", Repeated: true));
        _rig.Writes.Should().ContainSingle("the repeat wrote nothing");
        Held.GetAttributeValue<long>("versionnumber").Should().Be(before);
    }

    // ── Binding for 406 (ip-contract-alignment §19.1): WHO confirmed is recorded from the authenticated caller, in the field provenance ──

    [Fact(DisplayName = "409b binding for 406: the confirmer's system user id is in the provenance entry for the confirmation, and a repeat by the same person leaves it unchanged")]
    public async Task TheConfirmer_IsRecorded_AndARepeatBySamePersonIsIdempotent()
    {
        (await ConfirmAsync()).Value.Should().NotBeNull();
        var recorded = Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);
        recorded.Should().Contain("\"confirmedBy\":\"" + ClosureTestRig.Person.ToString("D"));

        (await ConfirmAsync()).Value!.Repeated.Should().BeTrue();

        Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Be(recorded);
        _rig.Writes.Should().ContainSingle();
    }

    [Fact(DisplayName = "409b binding for 406: a repeat by ANOTHER person does not overwrite who confirmed")]
    public async Task ARepeatByAnotherPerson_DoesNotChangeTheConfirmer()
    {
        await ConfirmAsync();
        var recorded = Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance);

        var other = await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), _rig.Caller(ClosureTestRig.Forger), CancellationToken.None);

        other.Value!.Repeated.Should().BeTrue();
        Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should().Be(recorded).And.NotContain(ClosureTestRig.Forger.ToString("D"));
    }

    [Fact(DisplayName = "409b binding for 406: the confirmer is the authenticated caller argument; the request body has no field that could carry one")]
    public async Task TheConfirmer_IsTheCaller_NeverTheBody()
    {
        typeof(TaskConfirmRequest).GetProperties().Select(p => p.Name).Should().Equal(["RightId", "Version", "LeaveOut"], "task 405n adds the version the person looked at, task 408b-2 a list the route refuses, and nobody");
        typeof(Sprk.Bff.Api.Services.Rules.Evaluation.LeaveOutRequest).GetProperties().Select(p => p.Name).Should().Equal(["TaskId", "DueDate", "Reason"], "and that list names nobody");

        var result = await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), _rig.Caller(ClosureTestRig.Forger), CancellationToken.None);

        result.Value.Should().NotBeNull();
        Held.GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should()
            .Contain("\"confirmedBy\":\"" + ClosureTestRig.Forger.ToString("D")).And.NotContain(ClosureTestRig.Person.ToString("D"));
    }

    [Fact(DisplayName = "409b: a source Action naming no responsible contact leaves the confirmed Task unassigned (a valid state), still confirmed")]
    public async Task NoResponsibleContact_ConfirmsUnassigned()
    {
        _rig.ActionNamesResponsible = false;

        (await ConfirmAsync()).Value.Should().NotBeNull();

        Held.Contains("sprk_assignedto").Should().BeFalse();
        Held.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)!.Value.Should().Be((int)EngineConfirmationState.Confirmed);
    }

    [Fact(DisplayName = "409b: an item a person already assigned keeps its assignee (never overwritten)")]
    public async Task AnAlreadyAssignedItem_KeepsItsAssignee()
    {
        var someoneElse = Guid.Parse("40900000-0000-4000-8000-0000000000c9");
        Held["sprk_assignedto"] = new EntityReference("contact", someoneElse);

        (await ConfirmAsync()).Value.Should().NotBeNull();

        Held.GetAttributeValue<EntityReference>("sprk_assignedto")!.Id.Should().Be(someoneElse);
    }

    // ── Origin (EngineTaskOrigin.RefusalAsync) comes before the right check and before the plan is read ──

    [Theory(DisplayName = "409b must-fire: a row a person created, the BFF created for a person, or re-pointed natively is 422 stamp_mismatch; the right is never asked, no plan is read, nothing is written")]
    [InlineData("person-created")]
    [InlineData("created-for-a-person")]
    [InlineData("on-behalf")]
    [InlineData("repointed-source-action")]
    [InlineData("source-action-gone")]
    [InlineData("member-changed")]
    [InlineData("rule-changed")]
    [InlineData("no-intent-key")]
    public async Task ARowThatIsNotTheEnginesOwn_Is422_BeforeTheRightAndThePlan(string how)
    {
        switch (how)
        {
            case "person-created":
                Held[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "created-for-a-person":
                // The BFF creates sprk_event app-only FOR people (Office quick-create, the chat create): createdby the app, a person in sprk_createdbyperson.
                Held[RecordCreatorPersonColumn.LogicalName] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "on-behalf":
                Held[EngineTaskOrigin.CreatedOnBehalfByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "repointed-source-action":
                var other = Guid.Parse("40900000-0000-4000-8000-000000000199");
                _rig.Rows[other] = EventOutcomeTestData.EngineRow(other, (ClosureService.CreatedByColumn, new EntityReference("systemuser", ClosureTestRig.Engine)));
                Held[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, other);
                break;
            case "source-action-gone":
                _rig.Rows.TryRemove(ClosureTestRig.SourceAction, out _);
                break;
            case "member-changed":
                Held[EngineEventColumns.MemberKey] = ClosureTestRig.MemberB;
                break;
            case "rule-changed":
                Held[EngineEventColumns.RuleKey] = "US-TM-OTHER";
                break;
            default:
                Held.Attributes.Remove(EngineEventColumns.IntentKey);
                break;
        }

        var asked = 0;
        var result = await ConfirmAsync(service: _rig.Service((_, _, _, _, _) =>
        {
            asked++;
            return Task.FromResult(ClosureRightCheck.Matches);
        }));

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.StampMismatch);
        asked.Should().Be(0, "the right seam is never asked about an Action the row was not created under");
        _rig.RunReads.Should().Be(0, "no stored plan is read for a row that is not the engine's");
        NothingWritten();
    }

    [Fact(DisplayName = "409b: the confirm reads sprk_createdbyperson (an unread column would let a person's row through)")]
    public void TheConfirmColumns_IncludeTheCreatorPerson() =>
        EngineTaskOrigin.TaskColumns.Should().Contain(RecordCreatorPersonColumn.LogicalName);

    [Fact(DisplayName = "409b must-fire: a row that is not engine-stamped is 422 not_engine_task; one with no source Action is 422 no_source_action; an absent row is the uniform 404")]
    public async Task NotAnEngineRow_NoSourceAction_Absent()
    {
        _rig.Rows[ClosureTestRig.HeldItem].Attributes.Remove(EngineEventColumns.ReleaseId);
        (await ConfirmAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.NotEngineTask);

        _rig.Rows[ClosureTestRig.HeldItem] = ClosureTestRig.HeldRow(ClosureTestRig.HeldItem, ClosureTestRig.HeldMember);
        Held.Attributes.Remove(EngineEventColumns.SourceAction);
        (await ConfirmAsync()).Refusal!.Should().Match<ClosureRefusal>(r => r.ErrorCode == ClosureCodes.NoSourceAction && r.Detail == ClosureService.NoSourceActionText, "it still waits");
        Held.Attributes.Remove(EngineEventColumns.ConfirmationState);
        (await ConfirmAsync()).Refusal!.Should().Match<ClosureRefusal>(r => r.ErrorCode == ClosureCodes.NoSourceAction && r.Detail != ClosureService.NoSourceActionText && !r.Detail.Contains("elete"), "a Task that does not wait has words of its own");

        var missing = Guid.Parse("40900000-0000-4000-8000-0000000000ff");
        (await ConfirmAsync(missing)).Refusal!.UniformNotFound.Should().BeTrue();
        NothingWritten();
    }

    // ── The gate state (must-fire: not Pending, a Manual review item) ──

    [Theory(DisplayName = "409b must-fire: a row that is not Pending (auto-created, dismissed, never gated) is 409 not_pending; nothing is read or written")]
    [InlineData((int)EngineConfirmationState.AutoCreated)]
    [InlineData(100000004)]
    [InlineData(-1)]
    public async Task ANonPendingRow_Is409(int state)
    {
        if (state < 0)
            Held.Attributes.Remove(EngineEventColumns.ConfirmationState);
        else
            Held[EngineEventColumns.ConfirmationState] = new OptionSetValue(state);

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.NotPending);
        _rig.RunReads.Should().Be(0);
        NothingWritten();
    }

    [Fact(DisplayName = "409b must-fire: an already-closed Task (an engine Task that is not a held item) is 409 not_pending")]
    public async Task AnOrdinaryTask_Is409()
    {
        var result = await ConfirmAsync(ClosureTestRig.TaskA);

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.NotPending);
        NothingWritten();
    }

    [Fact(DisplayName = "409b must-fire: a Pending Red item is a person's review (Manual), not a confirmation: 422 not_confirmable, nothing written")]
    public async Task AReviewItem_IsNotConfirmable()
    {
        Held[EngineEventColumns.ConfidenceBand] = new OptionSetValue((int)EngineConfidenceBand.Red);

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.NotConfirmable);
        NothingWritten();
    }

    [Fact(DisplayName = "409b must-fire: an item a person gave a due date natively is refused by the writer (409 not_pending), never overwritten")]
    public async Task AnItemCarryingAValue_IsNeverOverwritten()
    {
        Held[EventStateColumns.DueDate] = new DateTime(2027, 6, 1);

        var result = await ConfirmAsync();

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.NotPending);
        NothingWritten();
        Held.GetAttributeValue<DateTime>(EventStateColumns.DueDate).Should().Be(new DateTime(2027, 6, 1));
    }

    // ── The right (decision B2) ──

    [Fact(DisplayName = "409b: with no right source every confirmation is 503 unavailable before the plan is read or anything is written")]
    public async Task NoRightSource_Is503_BeforeAnyRead()
    {
        var result = await ConfirmAsync(service: _rig.UnwiredService());

        result.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        _rig.RunReads.Should().Be(0);
        NothingWritten();
    }

    [Fact(DisplayName = "409b: a right that is not the Action's is the uniform 404; nothing is read or written")]
    public async Task ARightThatIsNotTheActions_IsTheUniform404()
    {
        var result = await ConfirmAsync(service: _rig.Service((_, _, _, _, _) => Task.FromResult(ClosureRightCheck.RequestMismatch)));

        result.Refusal!.UniformNotFound.Should().BeTrue();
        _rig.RunReads.Should().Be(0);
        NothingWritten();
    }

    [Fact(DisplayName = "409b: no rightId is 400")]
    public async Task NoRight_Is400()
    {
        (await ConfirmAsync(request: new TaskConfirmRequest(null))).Refusal!.ErrorCode.Should().Be(ClosureCodes.InvalidRequest);
        (await ConfirmAsync(request: new TaskConfirmRequest(Guid.Empty))).Refusal!.Status.Should().Be(StatusCodes.Status400BadRequest);
        (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, null, _rig.Caller(), CancellationToken.None)).Refusal!.Status.Should().Be(StatusCodes.Status400BadRequest);
        NothingWritten();
    }

    // ── The stored plan (design D2: fails closed; the body never carries a plan) ──

    [Fact(DisplayName = "409b D2: a run whose plan was not stored is 409 plan_not_stored; nothing is written")]
    public async Task PlanNotStored_Is409()
    {
        _rig.PlanStored = false;

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.PlanNotStored);
        NothingWritten();
    }

    // ── The run's fact source (uac-r2 pre-master ruling, 2026-12-13) ──

    [Fact(DisplayName = "uac-r2 pre-master must-fire: an item whose run recorded its fact source as Synthetic is 422 synthetic_facts; nothing is written and no confirmer is recorded")]
    public async Task SyntheticRun_Is422_AndWritesNothing()
    {
        _rig.RunFactSource = nameof(Sprk.Bff.Api.Services.Rules.Facts.FactSource.Synthetic);

        var result = await ConfirmAsync();

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.SyntheticFacts);
        NothingWritten();
        _rig.ConfirmRuns.Should().BeEmpty("the confirmation record is opened only after the fact-source check");
    }

    [Theory(DisplayName = "uac-r2 pre-master must-fire (fail closed): a run that recorded no fact source, or one this build does not know, is 422 fact_source_unknown; nothing is written")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("synthetic")]
    [InlineData("2")]
    [InlineData("Live")]
    public async Task UnknownFactSource_Is422_AndWritesNothing(string? recorded)
    {
        _rig.RunFactSource = recorded;

        var result = await ConfirmAsync();

        result.Value.Should().BeNull();
        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.FactSourceUnknown);
        NothingWritten();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    [Theory(DisplayName = "uac-r2 pre-master must-not-fire: an item whose run recorded Fixture or Ip facts is confirmed (200, one write)")]
    [InlineData(nameof(Sprk.Bff.Api.Services.Rules.Facts.FactSource.Fixture))]
    [InlineData(nameof(Sprk.Bff.Api.Services.Rules.Facts.FactSource.Ip))]
    public async Task RealFactSource_IsConfirmed(string recorded)
    {
        _rig.RunFactSource = recorded;

        var result = await ConfirmAsync();

        result.Refusal.Should().BeNull();
        result.Value!.ConfirmationState.Should().Be("Confirmed");
        _rig.Writes.Should().ContainSingle();
    }

    [Theory(DisplayName = "409b D2: no run row, or an item naming no run, is 409 plan_not_stored (fail closed)")]
    [InlineData("run-gone")]
    [InlineData("no-run-id")]
    public async Task NoRun_Is409(string how)
    {
        if (how == "run-gone")
            _rig.RunExists = false;
        else
            Held.Attributes.Remove(EngineEventColumns.RunId);

        (await ConfirmAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.PlanNotStored);
        NothingWritten();
    }

    [Theory(DisplayName = "409b must-fire: a run row another identity wrote or modified, or whose plan no longer hashes to its hash, is 422 plan_untrusted")]
    [InlineData("foreign-creator")]
    [InlineData("foreign-modifier")]
    [InlineData("hash-mismatch")]
    public async Task AnUntrustedRun_Is422(string how)
    {
        switch (how)
        {
            case "foreign-creator":
                _rig.RunCreator = ClosureTestRig.Forger;
                break;
            case "foreign-modifier":
                _rig.RunModifier = ClosureTestRig.Forger;
                break;
            default:
                _rig.PlanHashOverride = "sha256:" + new string('0', 64);
                break;
        }

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status422UnprocessableEntity);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.PlanUntrusted);
        NothingWritten();
    }

    [Fact(DisplayName = "409b must-fire: a plan that holds no intent that is the item's own is 422 intent_not_in_plan")]
    public async Task AnItemTheStoredPlanDoesNotName_Is422()
    {
        _rig.PlanMembers.RemoveAll(m => m.Member == ClosureTestRig.HeldMember);

        var result = await ConfirmAsync();

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.IntentNotInPlan);
        NothingWritten();
    }

    [Theory(DisplayName = "409b must-fire: an item whose block id, closure group or rule version no longer matches the plan's intent is 422 intent_not_in_plan")]
    [InlineData("block")]
    [InlineData("group")]
    [InlineData("version")]
    public async Task AnItemDifferingFromItsIntent_Is422(string column)
    {
        switch (column)
        {
            case "block":
                Held[EngineEventColumns.BlockId] = "another-block";
                break;
            case "group":
                Held[EngineEventColumns.ClosureGroup] = "another-group";
                break;
            default:
                Held[EngineEventColumns.RuleVersion] = "4"; // a later stamped version still binds the key (a recalculation may restamp), but is not the plan's
                break;
        }

        Held.Sealed();

        (await ConfirmAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.IntentNotInPlan);
        NothingWritten();
    }

    // ── Faults and races ──

    [Fact(DisplayName = "409b: a fault reading the item is 503 unavailable (not the global 500); nothing is written")]
    public async Task AFault_Is503()
    {
        _rig.FaultingReads.Add(ClosureTestRig.HeldItem);

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status503ServiceUnavailable);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.Unavailable);
        NothingWritten();
    }

    [Fact(DisplayName = "409b: an item that changed between the read and the write is 409 row_changed; nothing is written")]
    public async Task AChangeBetweenReadAndWrite_Is409()
    {
        _rig.ChangeBeforeWrite = ClosureTestRig.HeldItem;

        var result = await ConfirmAsync();

        result.Refusal!.Status.Should().Be(StatusCodes.Status409Conflict);
        result.Refusal.ErrorCode.Should().Be(ClosureCodes.RowChanged);
        _rig.Writes.Should().BeEmpty();
        Held.Contains(CreateTaskHandler.TypeCodeColumn).Should().BeFalse();
    }

    [Fact(DisplayName = "409b: an item deleted between the read and the write is the uniform 404")]
    public async Task ADeletionBetweenReadAndWrite_Is404()
    {
        _rig.DeleteBeforeWrite = ClosureTestRig.HeldItem;

        (await ConfirmAsync()).Refusal!.UniformNotFound.Should().BeTrue();
        _rig.Writes.Should().BeEmpty();
    }

    // ── What a confirmation never does ──

    [Fact(DisplayName = "409b: a confirmation does not close, enqueue or touch another row (the group's rows and the Action stay as they were)")]
    public async Task ConfirmTouchesOnlyTheItem()
    {
        var before = _rig.Rows.ToDictionary(r => r.Key, r => r.Value.GetAttributeValue<long?>("versionnumber"));

        (await ConfirmAsync()).Value.Should().NotBeNull();

        foreach (var (id, version) in before.Where(b => b.Key != ClosureTestRig.HeldItem))
            _rig.Rows[id].GetAttributeValue<long?>("versionnumber").Should().Be(version, $"row {id} is not the item");
    }

    [Fact(DisplayName = "409b: the confirmation run id is deterministic per item and differs from the item's close run ids")]
    public void ConfirmationRunId_IsDeterministic()
    {
        ConfirmationRunId.For(ClosureTestRig.HeldItem).Should().Be(ConfirmationRunId.For(ClosureTestRig.HeldItem));
        ConfirmationRunId.For(ClosureTestRig.HeldItem).Should().NotBe(ConfirmationRunId.For(ClosureTestRig.TaskA));
        ConfirmationRunId.For(ClosureTestRig.HeldItem).Should().NotBe(ClosureRunId.For(ClosureTestRig.HeldItem, CompletionOutcomeChoice.Of(Spaarke.Rules.Model.ContentCompletionOutcome.Completed)));
        FluentActions.Invoking(() => ConfirmationRunId.For(Guid.Empty)).Should().Throw<ArgumentException>();
    }

    /// <summary>Nothing was written and the item is as it was seeded: still Pending, still carrying no Task type.</summary>
    private void NothingWritten()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        if (_rig.Rows.TryGetValue(ClosureTestRig.HeldItem, out var item))
            item.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value.Should().NotBe((int)EngineConfirmationState.Confirmed);
    }
}
