using System.Text.Json;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ontology;
using Sprk.Bff.Api.Services.Signals;
using Xunit;
using Xunit.Abstractions;
using Ownership = Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 041 (rules agreed with ontology-r1, 2026-12-31): when a Baselined Signal's condition raises again, how an
/// open Signal of a record that is not monitored closes, and what a run does when only rows of a batch that has not ended satisfy a rule.
/// </summary>
public partial class SignalReevaluationJobTests
{
    private const string EventPolicyCode = "EVENT-RULE";

    private const string EventBody = """{"type":"Existence","subject":"sprk_event","when":{"statuscode":659490001},"all":[]}""";

    private static readonly Guid EventId = Guid.Parse("04100000-0000-4000-8000-0000000000e1");

    private static ExistingSignal Baselined(DateTime resolvedOn, DateTime? dueDate = null, Guid? core = null) =>
        Existing(CommHit(MatterId), 1, SignalWriter.SignalStatusResolved, SignalWriter.ResolutionBaselined, resolvedOn, due: dueDate)
            with
        { CoreRecordId = core ?? MatterId };

    private static SignalHit HitOf(DateTime? witness, DateTime? dueDate = null) =>
        WithEvidence(CommHit(MatterId), witness is { } on ? Iso(on) : null) with { DueDate = dueDate };

    private static EpisodePlan PlanOf(int lane, SignalHit hit, ExistingSignal latest) =>
        SignalEpisodePlanner.Plan(lane, 14, RunAt, [hit], [latest]);

    // ── The resolution ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Baselined_IsTheNextResolutionValue() => SignalWriter.ResolutionBaselined.Should().Be(100000005);

    /// <summary>The value the pass writes is the option of the packaged column, so a Signal it closes is not refused or shown as another.</summary>
    [Fact]
    public void Baselined_IsTheOptionOfThePackagedColumn()
    {
        var entity = XDocument.Load(Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_Signal", "Entity.xml"));
        var options = entity.Descendants("optionset").Single(set => (string?)set.Attribute("Name") == "sprk_signal_sprk_resolutiontype").Descendants("option");

        options.Where(option => option.Descendants("label").Any(label => (string?)label.Attribute("description") == "Closed - before monitoring"))
            .Select(option => (int)option.Attribute("value")!).Should().Equal(SignalWriter.ResolutionBaselined);

        static string RepoRoot()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
            {
                directory = directory.Parent;
            }

            return directory?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
        }
    }

    // ── When a Baselined condition raises again ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(1, true)]   // a witness dated after the baseline
    [InlineData(-1, false)] // one dated before it
    [InlineData(null, false)]
    public void Plan_DecideBaselined_RaisesOnlyOnAWitnessDatedAfterIt(int? witnessDays, bool raised)
    {
        var baselinedOn = RunAt.UtcDateTime.AddDays(-3);

        var plan = PlanOf(SignalWriter.LaneDecide, HitOf(witnessDays is { } days ? baselinedOn.AddDays(days) : null), Baselined(baselinedOn));

        plan.Creates.Should().HaveCount(raised ? 1 : 0);
        plan.NoDatedEvidence.Should().Be(witnessDays is null ? 1 : 0, "a hit with no dated witness stays silent and is counted");
        plan.AwaitingEvidence.Should().Be(witnessDays is -1 ? 1 : 0);
        if (raised) plan.Creates[0].Episode.Should().Be(2);
    }

    [Theory]
    [InlineData(SignalWriter.LaneDecide)]
    [InlineData(SignalWriter.LaneDo)]
    public void Plan_Baselined_AnotherCoreRecordAlone_RaisesNothing(int lane)
    {
        var baselinedOn = RunAt.UtcDateTime.AddDays(-3);

        var plan = PlanOf(lane, HitOf(baselinedOn.AddDays(-1)), Baselined(baselinedOn, core: OtherMatterId));

        plan.Creates.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(5, true)]
    public void Plan_DoBaselined_RaisesOnlyOnAChangedDate_WhateverTheEvidence(int movedDays, bool raised)
    {
        var due = new DateTime(2026, 10, 1);

        var plan = PlanOf(SignalWriter.LaneDo, HitOf(RunAt.UtcDateTime, due.AddDays(movedDays)), Baselined(RunAt.UtcDateTime.AddDays(-3), due));

        plan.Creates.Should().HaveCount(raised ? 1 : 0);
        plan.DateUnchanged.Should().Be(raised ? 0 : 1);
    }

    [Fact]
    public async Task Run_ThresholdBaselined_RaisesOnlyAfterItWasSeenClearedAndCrossesAgain()
    {
        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        var on = RunAt.UtcDateTime.AddHours(-6);
        var signal = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionBaselined,
            resolvedOn: on, coreId: MatterId, policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode),
            lastEvaluated: on);

        await h.RunAsync();
        ShouldHaveWrittenNothing(h);

        h.Sysadmin.InvoiceRows.Clear();
        h.WithInvoice("sprk_matter", MatterId, 10000m);
        await h.RunAsync();
        h.Org.Rows[signal].GetAttributeValue<DateTime?>("sprk_lastevaluated").Should().BeAfter(on, "the condition was seen false once");
        h.Org.CreatedPayloads.Should().BeEmpty();

        h.WithInvoice("sprk_matter", MatterId, 90000m);
        await h.RunAsync();
        h.Org.CreatedPayloads.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_dedupekey").Should().EndWith("|2");
    }

    // ── A record that is not monitored: its open Signal closes Baselined ──────────────────────────────────────────

    /// <summary>An open Signal of <paramref name="lane"/> on a matter; the rule asks for a communication of it.</summary>
    private static (Harness H, Guid Open) WithOpenSignalOnAMatter(int lane, params Entity[] communications)
    {
        var h = new Harness();
        h.Sysadmin.AddPolicy(PolicyCode, lane, true, PathBBody, PathBTemplate);
        h.WithMatterHit(MatterId);
        h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        h.Sysadmin.WitnessRows["sprk_communication"].AddRange(communications);
        h.Sysadmin.Stub(new Entity("sprk_matter", MatterId) { ["owningbusinessunit"] = new EntityReference("businessunit", BusinessUnitId) });
        h.Sysadmin.Person(OtherUserId);
        h.Sysadmin.LastChange[MatterId] = (OtherUserId, RunAt.UtcDateTime.AddDays(-1));
        var open = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusOpen, coreId: MatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));
        h.Org.Rows[open]["createdon"] = RunAt.UtcDateTime.AddDays(-3);
        return (h, open);
    }

    private static Entity Communication(Guid? batch = null, bool flagged = false)
    {
        var row = new Entity("sprk_communication", Guid.NewGuid())
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId),
            ["sprk_receiveddate"] = RunAt.UtcDateTime.AddDays(-2),
        };
        if (batch is { } id) row[SignalGuardTerms.BatchColumn] = BatchRef(id);
        if (flagged) row[SignalGuardTerms.FlagColumn] = true;
        return row;
    }

    private static int ResultCount(JobRunResult result, string name) =>
        JsonDocument.Parse(result.ResultJson!).RootElement.GetProperty(name).GetInt32();

    [Theory]
    [InlineData(SignalWriter.LaneDecide, false)]
    [InlineData(SignalWriter.LaneDo, false)]
    [InlineData(SignalWriter.LaneDecide, true)] // with a version published since: Baselined, not Superseded
    [InlineData(SignalWriter.LaneDo, true)]
    public async Task Run_AnOpenSignalOfAFlaggedRecord_ClosesBaselined_WithNoDecisionRecord(int lane, bool newVersion)
    {
        var (h, open) = WithOpenSignalOnAMatter(lane, Communication());
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        if (newVersion) h.Sysadmin.PublishNewVersion(PolicyCode, PathBBody, PathBTemplate);

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        AssertSystemClosure(h.Org.Rows[open], SignalWriter.ResolutionBaselined);
        h.Org.Rows[open].GetAttributeValue<DateTime?>("sprk_lastevaluated").Should()
            .Be(h.Org.Rows[open].GetAttributeValue<DateTime?>("sprk_resolvedon"), "one write sets both to one time, so it does not read as seen cleared");
        h.Org.ConditionalUpdates.Should().ContainSingle();
        h.Org.DecisionRecordRows.Should().BeEmpty();
        h.Org.CreatedPayloads.Should().BeEmpty();
        ResultCount(result, "baselinedClosed").Should().Be(1);
        ResultCount(result, "supersededClosed").Should().Be(0);

        await h.RunAsync();
        h.Org.ConditionalUpdates.Should().ContainSingle("the next run finds nothing to change");
        h.Org.DecisionRecordRows.Should().BeEmpty();
    }

    [Fact]
    public async Task Run_AnOpenSignalOfAFlaggedRecord_ChangedSinceTheRead_IsLeftForTheNextRun()
    {
        var (h, open) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide, Communication());
        SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        h.Sysadmin.PublishNewVersion(PolicyCode, PathBBody, PathBTemplate);
        h.Org.TouchBeforeConditionalUpdateFor = _ => true;

        var result = await h.RunAsync();

        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen, "neither Baselined nor, instead, Superseded or ConditionCleared");
        ResultCount(result, "changedSinceRead").Should().Be(1);
        h.Org.DecisionRecordRows.Should().BeEmpty();
    }

    /// <summary>A To Do whose Signal was raised on its date of October 1, now due <paramref name="due"/> and flagged.</summary>
    private static async Task<Harness> WithToDoMovedAndFlagged(DateTime due)
    {
        var owner = new EntityReference("systemuser", UserId);
        var h = new Harness().WithTodoPolicy().WithTodo(TodoId, due: new DateTime(2026, 10, 1), owner: owner);
        await h.RunAsync();
        h.WithTodo(TodoId, due: due, owner: owner);
        SubjectOf(h, TodoId)[SignalGuardTerms.FlagColumn] = true;
        h.Org.ResetCounts();
        return h;
    }

    [Fact]
    public async Task Run_ADoSignalWhoseDateMovedTheDayItWasFlagged_ClosesWithTheNewDate_SoClearingTheFlagRaisesNothing()
    {
        var moved = new DateTime(2026, 10, 3);
        var h = await WithToDoMovedAndFlagged(moved);

        (await h.RunAsync()).Success.Should().BeTrue();

        var signal = h.Org.Rows.Values.Should().ContainSingle().Subject;
        signal.GetAttributeValue<OptionSetValue>("sprk_resolutiontype")!.Value.Should().Be(SignalWriter.ResolutionBaselined);
        h.Org.ConditionalUpdates.Should().ContainSingle("one write").Which.Fields.Keys.Should().BeEquivalentTo(
            "sprk_signalstatus", "sprk_resolutiontype", "sprk_resolvedon", "sprk_lastevaluated", "sprk_duedate");
        signal.GetAttributeValue<DateTime?>("sprk_duedate").Should().Be(moved);

        SubjectOf(h, TodoId)[SignalGuardTerms.FlagColumn] = false;
        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.Rows.Should().ContainSingle("the date is the one it was closed on");

        h.WithTodo(TodoId, due: moved.AddDays(1), owner: new EntityReference("systemuser", UserId));
        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.Rows.Should().HaveCount(2, "control: a date moved after it raises");
    }

    [Fact]
    public async Task Run_ADoSignalOfAFlaggedRecordWithNoDate_ClosesWithAnEmptyDate_SoClearingTheFlagRaisesNothing()
    {
        var h = WithEvent(source: null);
        var signal = h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusOpen, due: new DateTime(2026, 10, 1),
            policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(EventPolicyCode));
        SubjectOf(h, EventId)[SignalGuardTerms.FlagColumn] = true;

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.ConditionalUpdates.Should().ContainSingle().Which.Fields.Should().ContainKey("sprk_duedate").WhoseValue.Should().BeNull();
        h.Org.Rows[signal].GetAttributeValue<OptionSetValue>("sprk_resolutiontype")!.Value.Should().Be(SignalWriter.ResolutionBaselined);

        SubjectOf(h, EventId)[SignalGuardTerms.FlagColumn] = false;
        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.Rows.Should().ContainSingle();
    }

    // ── Which closed Signals the left-out read asks about ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SignalWriter.LaneDecide, SignalWriter.ResolutionActed, 1, false)]
    [InlineData(SignalWriter.LaneDecide, SignalWriter.ResolutionBaselined, 1, false)]
    [InlineData(SignalWriter.LaneDecide, SignalWriter.ResolutionConditionCleared, 1, false)]
    [InlineData(SignalWriter.LaneDo, SignalWriter.ResolutionActed, 1, false)]
    [InlineData(SignalWriter.LaneDo, SignalWriter.ResolutionConditionCleared, 1, true)]  // may still get its record
    [InlineData(SignalWriter.LaneDo, SignalWriter.ResolutionConditionCleared, 8, false)] // past the window
    public async Task Guard_AClosedSignal_IsAskedAbout_OnlyWhereThePassCanStillWriteForIt(int lane, int resolution, int closedDaysAgo, bool asked)
    {
        var (h, signal) = WithOpenSignalOnAMatter(lane);
        h.Org.Rows[signal]["sprk_signalstatus"] = new OptionSetValue(SignalWriter.SignalStatusResolved);
        h.Org.Rows[signal]["sprk_resolutiontype"] = new OptionSetValue(resolution);
        h.Org.Rows[signal]["sprk_resolvedon"] = RunAt.UtcDateTime.AddDays(-closedDaysAgo);
        h.Org.Rows[signal]["sprk_lastevaluated"] = RunAt.UtcDateTime.AddDays(-closedDaysAgo);

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Sysadmin.Guard.LeftOutAsked.Should().HaveCount(asked ? 1 : 0);
    }

    // ── The Decision Record repair ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)] // the closure links an earlier reminder
    [InlineData(true, true)]
    public async Task Run_TheRecordOfAnEarlierClosure_IsNotWrittenForARecordFlaggedSince(bool linksAReminder, bool flagged)
    {
        var (h, signal) = linksAReminder ? Two(ToDoWithAReminderCompletedByAColleague()) : ToDoCompletedByAColleague();
        var link = h.Org.Rows[signal].GetAttributeValue<EntityReference>("sprk_decisionrecord")?.Id;
        h.Org.CreateFaultFor = entity => entity.LogicalName == "sprk_decisionrecord" ? new InvalidOperationException("Simulated create failure.") : null;
        ResultCount(await h.RunAsync(), "closureRecordFailures").Should().Be(1, "precondition: closed, and not recorded yet");
        h.Org.CreateFaultFor = null;
        h.Sysadmin.SubjectRows["sprk_todo"] = [new Entity("sprk_todo", TodoId) { ["sprk_todoid"] = TodoId, [SignalGuardTerms.FlagColumn] = flagged }];
        h.Clock.Advance(TimeSpan.FromDays(1));

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.DecisionRecordRows.Should().HaveCount(flagged ? 0 : 1, "control: not flagged, the repair writes it");
        if (flagged) (h.Org.Rows[signal].GetAttributeValue<EntityReference>("sprk_decisionrecord")?.Id).Should().Be(link);

        static (Harness, Guid) Two((Harness H, Guid SignalId, Guid ReminderId) three) => (three.H, three.SignalId);
    }

    [Theory]
    [InlineData(1, false, true)] // controls
    [InlineData(1, true, true)]
    [InlineData(4, false, false)]
    [InlineData(4, true, false)]
    public async Task Run_TheRecordOfAnEarlierClosure_IsNotWrittenForAHistoryEvent(int source, bool linksAReminder, bool recorded)
    {
        var h = WithEvent(source, body: """{"type":"Existence","subject":"sprk_event","when":{"sprk_duedate":{"null":true}},"all":[]}""");
        SubjectOf(h, EventId)["sprk_duedate"] = new DateTime(2026, 10, 1); // the rule does not hold
        h.Sysadmin.Person(OtherUserId);
        h.Sysadmin.LastChange[EventId] = (OtherUserId, RunAt.UtcDateTime.AddDays(-2));
        var closed = RunAt.UtcDateTime.AddDays(-1);
        var signal = h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionConditionCleared,
            resolvedOn: closed, lastEvaluated: closed, policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(EventPolicyCode));
        h.Org.Rows[signal]["createdon"] = RunAt.UtcDateTime.AddDays(-3);
        if (linksAReminder)
        {
            var reminder = ForeignReminderRecord(Guid.NewGuid(), createdBy: WriterOrg.WriterUserId);
            reminder.Attributes.Remove("sprk_regardingtodo");
            reminder["sprk_regardingevent"] = new EntityReference("sprk_event", EventId);
            h.Sysadmin.DecisionRecords[reminder.Id] = reminder;
            h.Org.Rows[signal]["sprk_decisionrecord"] = reminder.ToEntityReference();
        }

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.DecisionRecordRows.Should().HaveCount(recorded ? 1 : 0);
    }

    // ── History events ────────────────────────────────────────────────────────────────────────────────────────────

    private static Harness WithEvent(int? source, EntityReference? batch = null, string body = EventBody)
    {
        var h = new Harness();
        h.Sysadmin.AddPolicy(EventPolicyCode, SignalWriter.LaneDo, true, body, "This event is waiting.");
        var row = new Entity("sprk_event", EventId) { ["sprk_eventid"] = EventId, ["statuscode"] = new OptionSetValue(659490001) };
        if (source is { } value) row[MigrationGuard.EventSourceColumn] = new OptionSetValue(value);
        if (batch is not null) row[SignalGuardTerms.BatchColumn] = batch;
        h.Sysadmin.Stub(row);
        h.Sysadmin.SubjectRows["sprk_event"] = [row];
        return h;
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    public async Task Guard_AHistoryEvent_RaisesNothing_AndAnEventWithNoSourceDoes(int? source, bool raised)
    {
        var h = WithEvent(source);

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0);
    }

    [Theory]
    [InlineData(ImportBatchStatus.Released)]
    [InlineData(ImportBatchStatus.RolledBack)]
    [InlineData(ImportBatchStatus.Loaded)]
    public async Task Guard_AHistoryEvent_RaisesNothing_WhateverTheStatusOfItsBatch(ImportBatchStatus status)
    {
        foreach (var source in new int?[] { 4, null })
        {
            var h = WithEvent(source);
            var row = SubjectOf(h, EventId);
            row[SignalGuardTerms.BatchColumn] = BatchRef(h.Sysadmin.Guard.Batch(status));

            (await h.RunAsync()).Success.Should().BeTrue();

            var raised = source is null && status != ImportBatchStatus.Loaded; // control: without the source value the batch alone decides
            h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0, $"source {source}");
        }
    }

    [Fact]
    public async Task Run_AnOpenSignalOfAHistoryEvent_ClosesBaselined_WithNoRecord_AndIsNotCountedAsAwaitingJudgement()
    {
        var h = WithEvent(source: 4);
        h.Sysadmin.Person(OtherUserId);
        h.Sysadmin.LastChange[EventId] = (OtherUserId, RunAt.UtcDateTime.AddDays(-1));
        var open = h.Org.SeedSignal(Key(EventPolicyCode, "sprk_event", EventId, 1), SignalWriter.SignalStatusOpen,
            policyId: h.Sysadmin.PolicyIdOf(EventPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(EventPolicyCode));
        h.Org.Rows[open]["createdon"] = RunAt.UtcDateTime.AddDays(-3);
        h.Sysadmin.PublishNewVersion(EventPolicyCode, EventBody, "This event is waiting.");

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        AssertSystemClosure(h.Org.Rows[open], SignalWriter.ResolutionBaselined);
        h.Org.DecisionRecordRows.Should().BeEmpty();
        ResultCount(result, "guardLeftOut").Should().Be(0);
        ResultCount(result, "missingInputs").Should().Be(0);
        ResultCount(result, "baselinedClosed").Should().Be(1);
    }

    // ── The subject counts, only its exists rows do not ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(SignalWriter.LaneDecide, ImportBatchStatus.Loaded, true)]
    [InlineData(SignalWriter.LaneDo, ImportBatchStatus.Loaded, true)]
    [InlineData(SignalWriter.LaneDecide, ImportBatchStatus.Released, false)] // an end without its person
    [InlineData(SignalWriter.LaneDecide, ImportBatchStatus.RolledBack, false)]
    [InlineData(SignalWriter.LaneDo, ImportBatchStatus.RolledBack, false)]
    public async Task Run_OnlyARowOfAnOpenBatchHolds_TheOpenSignalStaysOpen_BeforeAndAfterTheRelease(int lane, ImportBatchStatus status, bool named)
    {
        var (h, open) = WithOpenSignalOnAMatter(lane);
        var batch = h.Sysadmin.Guard.Batch(status, named);
        h.Sysadmin.WitnessRows["sprk_communication"].Add(Communication(batch));

        var before = await h.RunAsync();

        before.Success.Should().BeTrue(before.ErrorMessage);
        ResultCount(before, "guardLeftOut").Should().Be(1);
        ShouldHaveWrittenNothing(h);
        h.Org.DecisionRecordRows.Should().BeEmpty();

        h.Sysadmin.Guard.SetStatus(batch, ImportBatchStatus.Released);
        (await h.RunAsync()).Success.Should().BeTrue();

        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
        h.Org.CreatedPayloads.Should().BeEmpty("it is the same open Signal, not a new one");
        h.Org.DecisionRecordRows.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)] // control: nothing holds, the repair writes it
    [InlineData(ImportBatchStatus.Loaded)]
    [InlineData(ImportBatchStatus.RolledBack)] // an end without its person
    public async Task Run_TheRecordOfAnEarlierClosure_IsNotWritten_WhileARowOfAnOpenBatchHolds(ImportBatchStatus? status)
    {
        var (h, signal) = WithOpenSignalOnAMatter(SignalWriter.LaneDo);
        h.Org.CreateFaultFor = entity => entity.LogicalName == "sprk_decisionrecord" ? new InvalidOperationException("Simulated create failure.") : null;
        ResultCount(await h.RunAsync(), "closureRecordFailures").Should().Be(1, "precondition: closed, and not recorded yet");
        h.Org.CreateFaultFor = null;
        if (status is { } open) h.Sysadmin.WitnessRows["sprk_communication"].Add(Communication(h.Sysadmin.Guard.Batch(open, named: false)));
        h.Clock.Advance(TimeSpan.FromDays(1));

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        ResultCount(result, "guardLeftOut").Should().Be(status is null ? 0 : 1);
        h.Org.DecisionRecordRows.Should().HaveCount(status is null ? 1 : 0);
        StatusOf(h, signal).Should().Be(SignalWriter.SignalStatusResolved);
    }

    [Theory]
    [InlineData(SignalWriter.LaneDecide)]
    [InlineData(SignalWriter.LaneDo)]
    public async Task Run_OnlyAFlaggedRowHolds_TheOpenSignalClosesConditionCleared(int lane)
    {
        var (h, open) = WithOpenSignalOnAMatter(lane, Communication(flagged: true));

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.Rows[open].GetAttributeValue<OptionSetValue>("sprk_signalstatus")!.Value.Should().Be(SignalWriter.SignalStatusResolved);
        h.Org.Rows[open].GetAttributeValue<OptionSetValue>("sprk_resolutiontype")!.Value.Should().Be(SignalWriter.ResolutionConditionCleared);
    }

    [Fact]
    public async Task Run_AFlaggedRowBesideACountingOne_IsStillAHit()
    {
        var (h, open) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide, Communication(flagged: true), Communication());

        var result = await h.RunAsync();

        ResultCount(result, "hits").Should().Be(1);
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
    }

    [Theory]
    [InlineData(false, true)]  // the batch row stays a match after the release
    [InlineData(true, false)]  // it is flagged before the release: judged normally, nothing holds
    public async Task Run_ARowOfAnOpenBatchBesideAFlaggedOne_StaysOpenUntilTheRelease_ThenIsJudged(bool flaggedMeanwhile, bool staysOpen)
    {
        var (h, open) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide, Communication(flagged: true));
        var batch = h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded);
        var landed = Communication(batch);
        h.Sysadmin.WitnessRows["sprk_communication"].Add(landed);

        await h.RunAsync();
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);

        if (flaggedMeanwhile) landed[SignalGuardTerms.FlagColumn] = true;
        h.Sysadmin.Guard.SetStatus(batch, ImportBatchStatus.Released);
        await h.RunAsync();

        StatusOf(h, open).Should().Be(staysOpen ? SignalWriter.SignalStatusOpen : SignalWriter.SignalStatusResolved);
    }

    [Fact]
    public async Task Run_TheSecondReadOfTheRuleFails_NothingIsClosed_AndThePolicyIsAFailure()
    {
        // The flagged matter's Signal would close first; the read comes before every write, so it does not either.
        var (h, open) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide);
        h.Sysadmin.SubjectRows["sprk_matter"].Add(new Entity("sprk_matter", OtherMatterId) { ["sprk_matterid"] = OtherMatterId, [SignalGuardTerms.FlagColumn] = true });
        var flagged = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", OtherMatterId, 1), SignalWriter.SignalStatusOpen, coreId: OtherMatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));
        var asked = 0;
        h.Sysadmin.FetchFaultOn = name => name == "sprk_matter" && ++asked == 2 ? new TimeoutException("Dataverse timed out.") : null;

        var result = await h.RunAsync();

        asked.Should().Be(2, "precondition: the rule was read a second time");
        result.Success.Should().BeFalse();
        ResultCount(result, "policyFailures").Should().Be(1);
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
        StatusOf(h, flagged).Should().Be(SignalWriter.SignalStatusOpen);
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData("noOpenSignal")]
    [InlineData("subjectIsAHit")]
    [InlineData("noExistsClause")]
    public async Task Run_TheRuleIsReadASecondTime_OnlyWhenItCanMatter(string without)
    {
        Harness h;
        if (without == "noExistsClause")
        {
            h = new Harness().WithTodoPolicy();
            h.Org.SeedSignal(Key(TodoPolicyCode, "sprk_todo", TodoId, 1), SignalWriter.SignalStatusOpen,
                policyId: h.Sysadmin.PolicyIdOf(TodoPolicyCode), versionId: h.Sysadmin.CurrentVersionOf(TodoPolicyCode));
        }
        else if (without == "noOpenSignal")
        {
            h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
            h.Sysadmin.WitnessRows["sprk_communication"].Clear();
        }
        else
        {
            h = WithOpenSignalOnAMatter(SignalWriter.LaneDecide, Communication()).H;
        }

        await h.RunAsync();

        h.Sysadmin.Fetches.Count(f => (string?)XElement.Parse(f).Element("entity")!.Attribute("name") is "sprk_matter" or "sprk_todo").Should().Be(1);
    }

    [Fact]
    public async Task Run_TheSecondReadOfTheRule_KeepsTheOtherTerms_AndAsksOnlyForTheSubjectsInDoubt()
    {
        var (h, _) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide);
        await h.RunAsync();

        var matters = h.Sysadmin.Fetches.Select(f => XElement.Parse(f).Element("entity")!).Where(e => (string?)e.Attribute("name") == "sprk_matter").ToList();
        matters.Should().HaveCount(2);
        matters[0].Descendants("condition").Should().Contain(c => (string?)c.Attribute("attribute") == SignalGuardTerms.BatchColumn);
        matters[1].Descendants("condition").Should().NotContain(c => (string?)c.Attribute("attribute") == SignalGuardTerms.BatchColumn);
        matters[1].Descendants("condition").Count(c => (string?)c.Attribute("attribute") == SignalGuardTerms.FlagColumn)
            .Should().Be(4, "the flag term of the subject and of the exists link, two conditions each");
        matters[1].Element("filter")!.Elements("condition").Should().ContainSingle(c => (string?)c.Attribute("operator") == "in")
            .Which.Elements("value").Select(v => v.Value).Should().Equal(MatterId.ToString("D"));
    }

    // ── The batches of a run ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Guard_BatchesThatNameNoPersonForTheirEnd_AreLoggedOncePerRun_AndTheRunGoesOn()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId).WithTodoPolicy();
        var released = h.Sysadmin.Guard.Batch(ImportBatchStatus.Released, named: false);
        var rolledBack = h.Sysadmin.Guard.Batch(ImportBatchStatus.RolledBack, named: false);

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().ContainSingle("a row of no batch is judged as before");
        ResultCount(result, "batchesWithoutPerson").Should().Be(2);
        foreach (var batch in new[] { released, rolledBack })
        {
            h.Log.Should().ContainSingle(e => e.Message.Contains(MigrationGuard.BatchPersonMissingCode) && e.Message.Contains(batch.ToString("D")));
        }
    }

    [Fact]
    public async Task Guard_ARowNamingABatchTheRunDidNotRead_StaysOut_AndTheNextRunPicksItUp()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.Guard.Batch(ImportBatchStatus.Released);
        var unread = Guid.NewGuid();
        SubjectOf(h, MatterId)[SignalGuardTerms.BatchColumn] = BatchRef(unread);

        (await h.RunAsync()).Success.Should().BeTrue("a row that stays out is no refusal");
        ShouldHaveWrittenNothing(h);

        var row = h.Sysadmin.Guard.Batches.Single();
        h.Sysadmin.Guard.Batches.Add(new Entity(ImportBatchStore.EntityName, unread) { Attributes = row.Attributes });
        await h.RunAsync();
        h.Org.CreatedPayloads.Should().ContainSingle();
    }

    [Fact]
    public async Task Proof_TheBatches_AreReadBeforeTheFirstRuleIs()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var rulesReadBefore = new List<int>();
        h.Sysadmin.Guard.OnBatchPage = () => rulesReadBefore.Add(h.Sysadmin.Fetches.Count);

        await h.RunAsync();

        rulesReadBefore.Should().Equal(0);
        h.Sysadmin.Fetches.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Proof_MoreBatchesThanAreRead_NothingIsEvaluatedOrWritten()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchPageSize = 1;
        for (var i = 0; i <= SignalEvaluationProbe.MaxBatchPages; i++) h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded);

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchesIncomplete);
    }

    // ── The proof before the first write ──────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> BatchEndColumns() =>
        new(ImportBatchStore.StatusColumn, ImportBatchStore.ReleasedByColumn, ImportBatchStore.RolledBackByColumn);

    [Theory]
    [MemberData(nameof(BatchEndColumns))]
    public async Task Proof_ABatchColumnNotProven_NothingIsEvaluatedOrWritten_NeitherAtTheStartNorBeforeTheFirstWrite(string column)
    {
        var (h, open) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchColumnNotGranted.Add(column);
        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchEndNotProven);

        var (later, _) = WithSomethingToCreateAndToClose();
        later.Sysadmin.Guard.BatchColumnNotGranted.Add(column);
        later.Sysadmin.Guard.During = proof => proof >= 2;
        (await later.RunAsync()).ErrorMessage.Should().Contain(SignalEvaluationProbe.BatchEndNotProven);

        ShouldHaveWrittenNothing(later);
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
    }

    [Theory]
    [InlineData("raise")]
    [InlineData("supersede")]
    [InlineData("conditionCleared")]
    [InlineData("baselined")]
    [InlineData("clearedMark")]
    [InlineData("policyRetired")]
    [InlineData("reown")]
    public async Task Proof_WhateverTheFirstWriteIs_ItIsProvenRightBefore(string first)
    {
        var h = await FirstWriteIs(first);
        var earlier = h.Sysadmin.Guard.Proof;
        (await h.RunAsync()).Success.Should().BeTrue();
        (h.Org.CreateCalls + h.Org.ConditionalUpdates.Count + h.ReownApi.ConditionalWrites.Count).Should().BeGreaterThan(0, "control: proven, the write goes out");
        (h.Sysadmin.Guard.Proof - earlier).Should().Be(2, "one at the start and one before the first write, however many writes there are");

        var refused = await FirstWriteIs(first);
        refused.Sysadmin.Guard.FlagNotGranted.Add("sprk_budget");
        refused.Sysadmin.Guard.During = proof => proof >= earlier + 2;
        var result = await refused.RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(SignalEvaluationRefusedException.Code);
        (refused.Sysadmin.Guard.Proof - earlier).Should().Be(2, "one refusal ends the run");
        ShouldHaveWrittenNothing(refused);
        refused.ReownApi.ConditionalWrites.Should().BeEmpty();
        refused.Org.DecisionRecordRows.Should().BeEmpty();
        refused.Log.Should().ContainSingle(e => e.EventId.Id == OntologyWriterEvents.EvaluationRefused.Id);
    }

    private static async Task<Harness> FirstWriteIs(string first)
    {
        if (first == "reown")
        {
            // The owner answer of a To Do moved since its Signal was raised (an earlier run): the only write is the new owner.
            var r = new Harness().WithTodoPolicy().WithTodo(TodoId, due: new DateTime(2026, 10, 1), owner: new EntityReference("systemuser", UserId));
            await r.RunAsync();
            r.Ownership.AnswerFor[TodoId] = Ownership.RecordOwnerResolution.Owned(OtherTeamId);
            r.Org.ResetCounts();
            return r;
        }

        if (first == "raise") return new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        if (first == "clearedMark")
        {
            var t = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 10m, "MAT-1");
            var on = RunAt.UtcDateTime.AddDays(-2);
            t.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionActed, resolvedOn: on,
                coreId: MatterId, policyId: t.Sysadmin.PolicyIdOf(PolicyCode), versionId: t.Sysadmin.CurrentVersionOf(PolicyCode), lastEvaluated: on);
            return t;
        }

        var (h, _) = WithOpenSignalOnAMatter(SignalWriter.LaneDecide);
        if (first == "supersede") h.Sysadmin.PublishNewVersion(PolicyCode, PathBBody, PathBTemplate);
        if (first == "baselined") SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = true;
        if (first == "policyRetired") h.Sysadmin.SetPolicyState(PolicyCode, enabled: false);
        return h;
    }

    [Fact]
    public async Task Proof_ARunThatWritesNothing_IsProvenOnce()
    {
        var h = new Harness().WithPathBPolicy();

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Sysadmin.Guard.Proof.Should().Be(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Proof_BeforeTheFirstWrite_HoldsOnTheTriggerAndThePublishPath(bool trigger)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_todo");
        h.Sysadmin.Guard.During = proof => proof == 2;
        var run = async () =>
        {
            if (trigger) await h.Job.EvaluateSubjectAsync("sprk_matter", MatterId, default);
            else await h.Job.ReevaluatePolicyAsync(h.Sysadmin.PolicyIdOf(PolicyCode));
        };

        await run.Should().ThrowAsync<SignalEvaluationRefusedException>();
        ShouldHaveWrittenNothing(h);

        await run.Should().NotThrowAsync("control: proven again, the same path writes");
        h.Org.CreatedPayloads.Should().ContainSingle();
    }

    // ── The guard's reads, counted ────────────────────────────────────────────────────────────────────────────────

    /// <summary>The reads the guard adds to a run over ten policies of which each raises: with the grants in the user's own profile, and
    /// (one more read per table) through a team's.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Proof_TheGuardsReads_DoNotGrowWithThePolicies(bool trigger, bool throughTeam)
    {
        async Task<(int First, int Later)> Count(int policies)
        {
            var h = new Harness().WithMatterHit(MatterId);
            for (var i = 0; i < policies; i++) h.Sysadmin.AddPolicy($"POL-{i}", SignalWriter.LaneDecide, true, PathBBody, PathBTemplate);
            h.Sysadmin.Guard.ThroughTeam = throughTeam;
            async Task<int> Run()
            {
                foreach (var row in h.Org.Rows.Values) // each run raises again, so each has a first write
                {
                    row["sprk_signalstatus"] = new OptionSetValue(SignalWriter.SignalStatusResolved);
                    row["sprk_resolutiontype"] = new OptionSetValue(SignalWriter.ResolutionConditionCleared);
                    row["sprk_resolvedon"] = RunAt.UtcDateTime.AddDays(-1);
                }

                h.Org.CreatedPayloads.Clear();
                h.Sysadmin.Guard.Reads = 0;
                if (trigger) await h.Job.EvaluateSubjectAsync("sprk_matter", MatterId, default);
                else (await h.RunAsync()).Success.Should().BeTrue();
                h.Org.CreatedPayloads.Should().HaveCount(policies);
                return h.Sysadmin.Guard.Reads;
            }

            return (await Run(), await Run());
        }

        var (first, later) = await Count(10);

        // One proof: the own user, eleven tables (one read each, two through a team), the batch table's columns, the held privileges. Two
        // proofs and one page of batches.
        var proof = 1 + (11 * (throughTeam ? 2 : 1)) + 1 + 1;
        later.Should().Be((2 * proof) + 1);
        first.Should().Be(later + 10 + 1, "ten tables' columns and the batch table's privileges, once in a process");
        (await Count(1)).Should().Be((first, later));
    }
}
