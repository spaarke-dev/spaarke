using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 409b (binding for 406, ip-contract-alignment 19.1; uac-r2): <see cref="RunRecorder.ConfirmerOfAsync"/> answers who
/// confirmed an intent from the confirmation run row only (written and last modified by this application), while the intent is still the one
/// confirmed. The field provenance on the Task row, which anyone with Write on the event can PATCH, is never read.
/// </summary>
public sealed class ClosureConfirmerTests
{
    private static readonly Guid Other = Guid.Parse("40900000-0000-4000-8000-0000000000a2");

    private readonly ClosureTestRig _rig = new();

    private static string Intent => ClosureTestRig.IntentKeyOf(ClosureTestRig.HeldMember);

    private Entity Held => _rig.Rows[ClosureTestRig.HeldItem];

    private Task<ConfirmResult> ConfirmAsync(Guid? by = null) =>
        _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), _rig.Caller(by), CancellationToken.None);

    private Task<Guid?> ConfirmerAsync() => _rig.Runs().ConfirmerOfAsync(Intent, CancellationToken.None);

    private RunConfirmation ConfirmationOf(Guid by, Guid? task = null, string? planHash = null) =>
        new(by, Intent, task ?? ClosureTestRig.HeldItem, EventOutcomeRuleKey, "3", planHash ?? CurrentPlanHash());

    /// <summary>A COMPLETED record (opened and completed), as the service leaves after a Written write.</summary>
    private async Task RecordAsync(Guid by, Guid? task = null)
    {
        var runs = _rig.Runs();
        var opened = await runs.BeginConfirmationAsync(ClosureTestRig.SourceAction, ClosureTestRig.Right, ConfirmationOf(by, task), CancellationToken.None);
        await runs.CompleteConfirmationAsync(opened, CancellationToken.None);
    }

    private bool AnyCompletedRecord() => _rig.ConfirmRuns.Values.Any(r => RulesRunState.TryParse(r.GetAttributeValue<string>(RunRecorder.ResultColumn))?.Status == RulesRunStatus.Completed);

    private void NativelyConfirm()
    {
        Held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        Held[EngineEventColumns.FieldProvenance] = "{\"confirmedBy\":\"" + ClosureTestRig.Person.ToString("D") + "\"}";
    }

    private const string EventOutcomeRuleKey = Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events.EventOutcomeTestData.RuleKey;

    private string? CurrentPlanHash() => _rig.ConfirmRuns.Values
        .Select(r => RulesRunState.TryParse(r.GetAttributeValue<string>(RunRecorder.ResultColumn))?.Confirmation?.PlanHash).FirstOrDefault(h => h is not null);

    // ── Must not fire ──

    [Fact(DisplayName = "409b binding for 406: a genuine confirmation answers the caller who confirmed, from a Completed row of this application; the provenance names the same person")]
    public async Task AGenuineConfirm_NamesTheConfirmer()
    {
        (await ConfirmerAsync()).Should().BeNull("nothing is confirmed yet");

        (await ConfirmAsync()).Value.Should().NotBeNull();

        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
        var row = _rig.ConfirmRuns.Should().ContainSingle().Subject.Value;
        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        state.Status.Should().Be(RulesRunStatus.Completed);
        state.Confirmation.Should().Be(new RunConfirmation(ClosureTestRig.Person, Intent, ClosureTestRig.HeldItem,
            EventOutcomeRuleKey, "3", state.Confirmation!.PlanHash));
        state.Confirmation.PlanHash.Should().StartWith("sha256:");
        state.ActionEventId.Should().Be(ClosureTestRig.SourceAction);
    }

    [Fact(DisplayName = "409b binding for 406: a repeat by the same person is idempotent (one row), and a repeat by another person adds none and changes nothing")]
    public async Task Repeats_AddNoRow()
    {
        await ConfirmAsync();
        await ConfirmAsync();
        await ConfirmAsync(Other);

        _rig.ConfirmRuns.Should().ContainSingle();
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
    }

    [Fact(DisplayName = "409b binding for 406: the same user recorded twice (a retry, two rows) is still that user; the same person's record is idempotent")]
    public async Task TheSameUserTwice_IsThatUser()
    {
        await ConfirmAsync();
        var twin = _rig.ConfirmRuns.Values.Single().Id;
        var copy = new Entity(RunRecorder.RunEntity, Guid.NewGuid());
        foreach (var attribute in _rig.ConfirmRuns[twin].Attributes)
            copy[attribute.Key] = attribute.Value;
        _rig.ConfirmRuns[copy.Id] = copy;
        await RecordAsync(ClosureTestRig.Person);

        _rig.ConfirmRuns.Should().HaveCount(2);
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
    }

    // ── Must fire ──

    [Fact(DisplayName = "409b binding for 406 must-fire: a provenance entry PATCHed to name another user does not change the answer")]
    public async Task APatchedProvenance_IsIgnored()
    {
        await ConfirmAsync();
        Held[EngineEventColumns.FieldProvenance] = ((string)Held[EngineEventColumns.FieldProvenance]).Replace(ClosureTestRig.Person.ToString("D"), Other.ToString("D"));

        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
    }

    [Fact(DisplayName = "409b binding for 406 must-fire: a Task confirmed natively, with a provenance naming a person and NO trusted run row, answers null")]
    public async Task NoRunRow_IsNull()
    {
        Held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        Held[EngineEventColumns.FieldProvenance] = "{\"confirmedBy\":\"" + Other.ToString("D") + "\"}";

        (await ConfirmerAsync()).Should().BeNull();
    }

    [Theory(DisplayName = "409b binding for 406 must-fire: a row a person created, modified, or wrote on behalf of is not trusted: null")]
    [InlineData("created")]
    [InlineData("modified")]
    [InlineData("created-on-behalf")]
    [InlineData("modified-on-behalf")]
    [InlineData("no-modifier")]
    public async Task ARowAPersonWrote_IsNull(string how)
    {
        await ConfirmAsync();
        var row = _rig.ConfirmRuns.Values.Single();
        switch (how)
        {
            case "created":
                row["createdby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "modified":
                row["modifiedby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "created-on-behalf":
                row["createdonbehalfby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            case "modified-on-behalf":
                row["modifiedonbehalfby"] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
            default:
                row.Attributes.Remove("modifiedby");
                break;
        }

        (await ConfirmerAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "409b binding for 406 must-fire: a row a person wrote naming themselves, next to nothing genuine, answers null")]
    public async Task AForgedRow_IsNull()
    {
        await ConfirmAsync();
        var row = _rig.ConfirmRuns.Values.Single();
        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        row[RunRecorder.ResultColumn] = new RulesRunState
        {
            RunId = state.RunId,
            ActionEventId = state.ActionEventId,
            RightId = state.RightId,
            PassKey = state.PassKey,
            AsOf = state.AsOf,
            EvaluatedAt = state.EvaluatedAt,
            Status = RulesRunStatus.Completed,
            Confirmation = state.Confirmation! with { ConfirmedBy = Other },
        }.Serialize();

        (await ConfirmerAsync()).Should().BeNull("the row's pass key names another person than its confirmation does");
    }

    [Fact(DisplayName = "409b binding for 406 must-fire: an InProgress or Failed row, or one of another intent, is not an answer")]
    public async Task ANotCompletedRow_IsNull()
    {
        await ConfirmAsync();
        var row = _rig.ConfirmRuns.Values.Single();
        var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        state.Status = RulesRunStatus.InProgress;
        row[RunRecorder.ResultColumn] = state.Serialize();

        (await ConfirmerAsync()).Should().BeNull();
        (await _rig.Runs().ConfirmerOfAsync(ClosureTestRig.IntentKeyOf(ClosureTestRig.MemberA), CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "409b binding for 406 must-fire: two different confirmers recorded for one intent answer null, never either one")]
    public async Task TwoDifferentConfirmers_IsNull()
    {
        await ConfirmAsync();
        await RecordAsync(Other);

        _rig.ConfirmRuns.Should().HaveCount(2);
        (await ConfirmerAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "405f: a held item whose run stored its plan before standingDecision existed is confirmed, and stays confirmed, although a later plan of the same right has the member and another hash")]
    public async Task APlanStoredBeforeTheMember_IsJudgedByItsOwnRun()
    {
        _rig.PlanRaisesRenewal = true;
        var later = _rig.AddLaterRun("NONE");

        (await ConfirmAsync()).Value.Should().NotBeNull();

        _rig.AddLaterRun("PAY_AUTO").Should().NotBe(later);
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
        var recorded = _rig.ConfirmRuns.Values.Select(r => RulesRunState.TryParse(r.GetAttributeValue<string>(RunRecorder.ResultColumn))?.Confirmation).Single(c => c is not null)!;
        recorded.PlanHash.Should().NotBe(later, "the confirmation names the creating run's plan, not the newest one");
    }

    // ── Stale confirmations ──

    [Theory(DisplayName = "409b binding for 406 must-fire: a confirmation, then the intent restamped, re-opened, re-planned or removed, answers null")]
    [InlineData("intent-key")]
    [InlineData("rule-version")]
    [InlineData("rule-key")]
    [InlineData("reopened")]
    [InlineData("source-action")]
    [InlineData("re-planned")]
    [InlineData("run-changed")]
    [InlineData("deleted")]
    [InlineData("not-verified")] // task 405h
    public async Task AStaleConfirmation_IsNull(string how)
    {
        await ConfirmAsync();
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);

        switch (how)
        {
            case "intent-key":
                Held[EngineEventColumns.IntentKey] = ClosureTestRig.IntentKeyOf("another-member");
                break;
            case "rule-version":
                Held[EngineEventColumns.RuleVersion] = "4";
                break;
            case "rule-key":
                Held[EngineEventColumns.RuleKey] = "US-TM-OTHER";
                break;
            case "reopened":
                Held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Pending);
                break;
            case "source-action":
                Held[EngineEventColumns.SourceAction] = new EntityReference(EngineEventColumns.Table, Guid.NewGuid());
                break;
            case "re-planned":
                _rig.PlanHashOverride = "sha256:" + new string('0', 64);
                break;
            case "not-verified":
                Held[EngineEventColumns.OfficeTimeZone] = "Asia/Tokyo";
                break;
            case "run-changed":
                Held[EngineEventColumns.RunId] = Guid.NewGuid().ToString("D");
                break;
            default:
                _rig.Rows.TryRemove(ClosureTestRig.HeldItem, out _);
                break;
        }

        (await ConfirmerAsync()).Should().BeNull();
    }

    // ── uac-r2 pass 1 on 409b ──

    [Fact(DisplayName = "409b F2-1 must-fire: the writer refuses a row the service passed (a date entered natively in between), then a native Confirmed: null, and no Completed record exists")]
    public async Task AWriterRefusal_ThenANativeConfirmed_IsNull()
    {
        _rig.OnWriterReadOfHeldItem = () => Held[EventStateColumns.DueDate] = new DateTime(2027, 6, 1);

        var result = await ConfirmAsync();

        result.Refusal!.ErrorCode.Should().Be(ClosureCodes.NotPending);
        _rig.Writes.Should().BeEmpty();
        _rig.ConfirmRuns.Should().ContainSingle("the record was opened before the write");
        AnyCompletedRecord().Should().BeFalse();
        NativelyConfirm();
        (await ConfirmerAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "409b F2-1 must-fire: a writer conflict, then a native Confirmed: null, and no Completed record exists")]
    public async Task AWriterConflict_ThenANativeConfirmed_IsNull()
    {
        _rig.ChangeBeforeWrite = ClosureTestRig.HeldItem;

        (await ConfirmAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.RowChanged);

        AnyCompletedRecord().Should().BeFalse();
        NativelyConfirm();
        (await ConfirmerAsync()).Should().BeNull();
    }

    [Theory(DisplayName = "409b F2-1 must-fire: every refused confirmation leaves NO Completed record (asserted on the recorder rows)")]
    [InlineData("not-pending")]
    [InlineData("red")]
    [InlineData("prefilled-date")]
    [InlineData("prefilled-type")]
    [InlineData("plan-not-stored")]
    [InlineData("right-mismatch")]
    public async Task EveryRefusal_LeavesNoCompletedRecord(string how)
    {
        switch (how)
        {
            case "not-pending":
                Held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.AutoCreated);
                break;
            case "red":
                Held[EngineEventColumns.ConfidenceBand] = new OptionSetValue((int)EngineConfidenceBand.Red);
                break;
            case "prefilled-date":
                Held[EngineEventColumns.BaseDate] = new DateTime(2027, 6, 1);
                break;
            case "prefilled-type":
                Held[Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events.CreateTaskHandler.TypeCodeColumn] = "SOMETHING.ELSE";
                break;
            case "plan-not-stored":
                _rig.PlanStored = false;
                break;
            default:
                break;
        }

        var result = how == "right-mismatch"
            ? await _rig.Service((_, _, _, _, _) => Task.FromResult(ClosureRightCheck.RequestMismatch)).ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), _rig.Caller(), CancellationToken.None)
            : await ConfirmAsync();

        result.Refusal.Should().NotBeNull();
        AnyCompletedRecord().Should().BeFalse();
        (await ConfirmerAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "409b F2-1c: the plan hash and rule version are part of the row's identity: another plan is another row, and a row whose stored values were swapped is not an answer")]
    public async Task ThePlanAndVersion_BindTheRow()
    {
        await ConfirmAsync();
        var first = _rig.ConfirmRuns.Values.Single();

        var runs = _rig.Runs();
        await runs.BeginConfirmationAsync(ClosureTestRig.SourceAction, ClosureTestRig.Right, ConfirmationOf(ClosureTestRig.Person, planHash: "sha256:" + new string('1', 64)), CancellationToken.None);
        _rig.ConfirmRuns.Should().HaveCount(2, "another plan is another row; the first attempt's values cannot be resumed");

        var state = RulesRunState.TryParse(first.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
        first[RunRecorder.ResultColumn] = new RulesRunState
        {
            RunId = state.RunId,
            ActionEventId = state.ActionEventId,
            RightId = state.RightId,
            PassKey = state.PassKey,
            AsOf = state.AsOf,
            EvaluatedAt = state.EvaluatedAt,
            Status = RulesRunStatus.Completed,
            Confirmation = state.Confirmation! with { RuleVersion = "4" },
        }.Serialize();
        (await ConfirmerAsync()).Should().BeNull("the stored version no longer matches the row's pass key");
    }

    [Fact(DisplayName = "409b F2-2 must-fire: two current rows naming different users with a fault reading one answer null, not the other's user")]
    public async Task AFaultReadingOneRow_IsNullForTheWholeCall()
    {
        await ConfirmAsync();
        var second = Guid.NewGuid();
        _rig.Rows[second] = ClosureTestRig.HeldRow(second, ClosureTestRig.HeldMember);
        _rig.Rows[second][EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        await RecordAsync(Other, second);
        (await ConfirmerAsync()).Should().BeNull("two different users, both current");

        _rig.Rows.TryRemove(second, out _);
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person, "the second row's Task is gone (not found = not current)");

        _rig.Rows[second] = ClosureTestRig.HeldRow(second, ClosureTestRig.HeldMember);
        _rig.Rows[second][EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.Confirmed);
        _rig.FaultingTaskReads.Add(second);
        (await ConfirmerAsync()).Should().BeNull("a fault reading one row is not 'not current'");
    }

    [Fact(DisplayName = "409b pass 2 F1 must-fire: the completion faults after Written: 200 (not 503), no Completed row, the confirmer answers null, and an Error says so by item id")]
    public async Task ACompletionFault_AfterWritten_IsOk_NotRecorded_AndLogged()
    {
        var logger = new CapturingLogger();
        _rig.ServiceLogger = logger;
        _rig.RunUpdateFault = new TimeoutException("the run update timed out");

        var result = await ConfirmAsync();

        result.Refusal.Should().BeNull();
        result.Value.Should().Be(new TaskConfirmResponse(ClosureTestRig.HeldItem, "Confirmed", Repeated: false));
        _rig.Writes.Should().ContainSingle("the Task IS confirmed");
        AnyCompletedRecord().Should().BeFalse();
        (await ConfirmerAsync()).Should().BeNull();
        logger.Errors.Should().ContainSingle().Which.Should().Contain(ClosureTestRig.HeldItem.ToString("D")).And.Contain("confirmer not recorded")
            .And.NotContain(ClosureTestRig.Person.ToString("D"));
    }

    [Fact(DisplayName = "409b pass 2 F1 must-not-fire: a cancellation during the completion still propagates")]
    public async Task ACancellationDuringCompletion_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        _rig.RunUpdateFault = new OperationCanceledException(cts.Token);

        var act = () => _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, ClosureTestRig.ConfirmRequest(), _rig.Caller(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "409b pass 2 K2: one lookup reads each distinct Task and creating run once, whatever the number of rows, so all rows are judged on one snapshot")]
    public async Task ALookup_ReadsEachTaskAndRunOnce()
    {
        await ConfirmAsync();
        await RecordAsync(Other);
        _rig.ConfirmRuns.Should().HaveCount(2);
        _rig.TaskReadCounts.Clear();
        var runReadsBefore = _rig.RunReads;

        (await ConfirmerAsync()).Should().BeNull("two different users, both current");

        _rig.TaskReadCounts[ClosureTestRig.HeldItem].Should().Be(1);
        (_rig.RunReads - runReadsBefore).Should().Be(1);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger<ClosureService>
    {
        public List<string> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Error)
                Errors.Add(formatter(state, exception));
        }
    }

    [Fact(DisplayName = "409b: a lookup that reaches the row cap answers null (it cannot know it saw them all)")]
    public async Task ReachingTheRowCap_IsNull()
    {
        await ConfirmAsync();
        (await ConfirmerAsync()).Should().Be(ClosureTestRig.Person);
        var row = _rig.ConfirmRuns.Values.Single();
        for (var i = 0; i < RunRecorder.ConfirmationRowCap; i++)
        {
            var copy = new Entity(RunRecorder.RunEntity, Guid.NewGuid());
            foreach (var attribute in row.Attributes)
                copy[attribute.Key] = attribute.Value;
            _rig.ConfirmRuns[copy.Id] = copy;
        }

        (await ConfirmerAsync()).Should().BeNull();
    }

    [Fact(DisplayName = "409b binding for 406: the confirmation row carries no person: created and modified by the application, owned through the owner resolver")]
    public async Task TheRow_IsTheApplications()
    {
        await ConfirmAsync();

        var row = _rig.ConfirmRuns.Values.Single();
        row.GetAttributeValue<EntityReference>("createdby")!.Id.Should().Be(ClosureTestRig.Engine);
        row.GetAttributeValue<string>(RunRecorder.NameColumn).Should().Be(RunRecorder.ConfirmationNamePrefix + Intent);
        row.GetAttributeValue<string>(RunRecorder.PayloadColumn).Should().NotContain(ClosureTestRig.Person.ToString("D"), "the payload carries the Action and right, not the person");
        row.GetAttributeValue<EntityReference>("ownerid")!.LogicalName.Should().Be("team");
    }

    [Fact(DisplayName = "409b binding for 406: a refused confirmation (not Pending) records nothing")]
    public async Task ARefusal_RecordsNothing()
    {
        Held[EngineEventColumns.ConfirmationState] = new OptionSetValue((int)EngineConfirmationState.AutoCreated);

        (await ConfirmAsync()).Refusal.Should().NotBeNull();

        _rig.ConfirmRuns.Should().BeEmpty();
    }
}
