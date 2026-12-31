using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Ontology;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 041 (rules agreed with ontology-r1 and uac-r2, 2026-12-31): a run leaves out flagged records and records
/// of an import batch that has not ended, takes no subject it left out for "condition false", and does not run or write unless it has proven
/// that it reads what it judges by. The terms in the query itself: <see cref="SignalGuardTermsTests"/>.
/// </summary>
public partial class SignalReevaluationJobTests
{
    private static Entity SubjectOf(Harness h, Guid id) => h.Sysadmin.SubjectRows.Values.SelectMany(r => r).Single(r => r.Id == id);

    private static Entity RelatedCommunication(Harness h) => h.Sysadmin.WitnessRows["sprk_communication"].Single();

    private static EntityReference BatchRef(Guid id) => new(ImportBatchStore.EntityName, id);

    /// <summary>A matter that holds (its Signal would be created) and an open Signal of another matter that does not (it would be closed).</summary>
    private static (Harness H, Guid Open) WithSomethingToCreateAndToClose()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var open = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", OtherMatterId, 1), SignalWriter.SignalStatusOpen, coreId: OtherMatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));
        return (h, open);
    }

    private static void ShouldHaveWrittenNothing(Harness h)
    {
        h.Org.CreateCalls.Should().Be(0);
        h.Org.Updates.Should().BeEmpty();
        h.Org.ConditionalUpdates.Should().BeEmpty();
        h.Org.WriteCalls.Should().Be(0);
    }

    // ── The terms ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Guard_AFlaggedSubject_RaisesNothing_AndAnEmptyFlagIsNotFlagged(bool? flag, bool raised)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        if (flag is { } value) SubjectOf(h, MatterId)[SignalGuardTerms.FlagColumn] = value;

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Guard_AFlaggedRelatedRow_SatisfiesNoExistsClause(bool? flag, bool raised)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        if (flag is { } value) RelatedCommunication(h)[SignalGuardTerms.FlagColumn] = value;

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0);
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("plain", false)]
    [InlineData("flagged", false)]
    public async Task Guard_AFlaggedRow_StillBlocksANotExistsClause(string related, bool raised)
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var row = new Entity("sprk_budgetrevision", Guid.NewGuid())
        {
            ["sprk_matter"] = new EntityReference("sprk_matter", MatterId),
            ["sprk_revisedon"] = RunAt.UtcDateTime.AddDays(-1),
        };
        if (related == "flagged") row[SignalGuardTerms.FlagColumn] = true;
        h.Sysadmin.WitnessRows["sprk_budgetrevision"] = related == "none" ? [] : [row];

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0);
    }

    [Fact]
    public async Task Guard_AFlaggedRelatedRow_IsNoWitness_WhenAnotherRowSatisfiesTheClause()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var flagged = Guid.NewGuid();
        h.Sysadmin.WitnessRows["sprk_communication"].Insert(0, new Entity("sprk_communication", flagged)
        {
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", MatterId),
            ["sprk_receiveddate"] = RunAt.UtcDateTime.AddDays(-1),
            [SignalGuardTerms.FlagColumn] = true,
        });

        await h.RunAsync();

        h.Org.CreatedPayloads.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_evidencerefs")
            .Should().Contain(Lower(CommunicationId)).And.NotContain(Lower(flagged));
    }

    [Theory]
    [InlineData(ImportBatchStatus.Loaded, true, false)]
    [InlineData(ImportBatchStatus.Baselining, true, false)]
    [InlineData(ImportBatchStatus.Released, true, true)]
    [InlineData(ImportBatchStatus.Released, false, false)] // no person released it
    [InlineData(ImportBatchStatus.RolledBack, true, true)]
    [InlineData(ImportBatchStatus.RolledBack, false, false)] // no person rolled it back
    [InlineData(ImportBatchStatus.Failed, true, false)]
    public async Task Guard_ARowOfABatch_CountsOnlyOnceTheBatchHasEnded_AsSubjectAndAsRelatedRow(ImportBatchStatus status, bool named, bool raised)
    {
        foreach (var related in new[] { false, true })
        {
            var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
            h.Sysadmin.Guard.Batch(ImportBatchStatus.Released); // another batch, released
            var batch = h.Sysadmin.Guard.Batch(status, named);
            (related ? RelatedCommunication(h) : SubjectOf(h, MatterId))[SignalGuardTerms.BatchColumn] = BatchRef(batch);

            var result = await h.RunAsync();

            result.Success.Should().BeTrue(result.ErrorMessage);
            h.Org.CreatedPayloads.Should().HaveCount(raised ? 1 : 0, $"related: {related}");
        }
    }

    [Fact]
    public async Task Guard_ARunMayCountOneMoreBatch_AndOnlyThatRun()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        var batch = h.Sysadmin.Guard.Batch(ImportBatchStatus.Baselining);
        SubjectOf(h, MatterId)[SignalGuardTerms.BatchColumn] = BatchRef(batch);

        var own = await h.Evaluator.EvaluateAsync(h.PathBPolicy(), null, await h.Evaluator.BeginRunAsync(alsoCounted: batch));
        var other = await h.Evaluator.EvaluateAsync(h.PathBPolicy(), null, await h.Evaluator.BeginRunAsync());

        own.Hits.Should().ContainSingle();
        other.Hits.Should().BeEmpty();
    }

    // ── A subject that is left out was not judged ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("flagged", SignalWriter.ResolutionBaselined)]
    [InlineData("unreleased", null)]
    [InlineData("seen", SignalWriter.ResolutionConditionCleared)]
    public async Task Guard_AnOpenSignalOfALeftOutSubject_IsNotClosedAsConditionCleared(string subject, int? resolution)
    {
        var h = new Harness().WithPathBPolicy();
        var row = new Entity("sprk_matter", MatterId) { ["sprk_matterid"] = MatterId };
        if (subject == "flagged") row[SignalGuardTerms.FlagColumn] = true;
        if (subject == "unreleased") row[SignalGuardTerms.BatchColumn] = BatchRef(h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded));
        h.Sysadmin.SubjectRows["sprk_matter"].Add(row); // no communication: the rule does not hold for it
        var open = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusOpen, coreId: MatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode), versionId: h.Sysadmin.CurrentVersionOf(PolicyCode));

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        StatusOf(h, open).Should().Be(resolution is null ? SignalWriter.SignalStatusOpen : SignalWriter.SignalStatusResolved);
        h.Org.Rows[open].GetAttributeValue<OptionSetValue>("sprk_resolutiontype")?.Value.Should().Be(resolution);
        ResultCount(result, "guardLeftOut").Should().Be(subject == "seen" ? 0 : 1);
    }

    [Fact]
    public async Task Guard_AnOpenSignalWhoseSubjectIsAHit_AsksNothingMore()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        await h.RunAsync();

        await h.RunAsync();

        h.Sysadmin.Guard.LeftOutAsked.Should().BeEmpty("only a subject that would read as condition false is asked about");
    }

    [Fact]
    public async Task Guard_Baselined_NightlyBeforeTheRelease_Release_NightlyAfter_RaisesNothing()
    {
        // If the night before the release read the hidden subject as "condition false", it would mark the Signal cleared and the night
        // after the release would raise a second episode.
        var h = new Harness().WithThresholdPolicy().WithMatterUtilization(MatterId, 95m, "MAT-1");
        var batch = h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded);
        SubjectOf(h, MatterId)[SignalGuardTerms.BatchColumn] = BatchRef(batch);
        var baselined = RunAt.UtcDateTime.AddHours(-6);
        var signal = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusResolved, SignalWriter.ResolutionBaselined,
            resolvedOn: baselined, coreId: MatterId, policyId: h.Sysadmin.PolicyIdOf(PolicyCode),
            versionId: h.Sysadmin.CurrentVersionOf(PolicyCode), lastEvaluated: baselined);

        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.Rows[signal].GetAttributeValue<DateTime?>("sprk_lastevaluated").Should().Be(baselined, "a subject that was not judged is not marked cleared");

        h.Sysadmin.Guard.SetStatus(batch, ImportBatchStatus.Released);
        h.Clock.Advance(TimeSpan.FromDays(1));
        (await h.RunAsync()).Success.Should().BeTrue();

        ShouldHaveWrittenNothing(h);
    }

    // ── The proof ─────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> FlagTables() => new(SignalGuardTerms.FlagTables.Order());

    [Theory]
    [MemberData(nameof(FlagTables))]
    public async Task Proof_OneTableOfTheTenNotProven_NothingIsEvaluatedOrWritten(string table)
    {
        var (h, open) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.FlagNotGranted.Add(table);

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.FlagNotProven);

        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
        h.Sysadmin.Guard.AdministratorReads.Should().Be(0, "an administrator role proves nothing, so it is not asked for");
    }

    [Fact]
    public async Task Proof_AFault_NothingIsEvaluatedOrWritten()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.PermissionFault = new TimeoutException("Dataverse timed out.");

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.ReadFaulted);
    }

    [Fact]
    public async Task Proof_NoAnswerAboutTheConnectionsUser_NothingIsEvaluatedOrWritten()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.NoOwnUser = true;

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.ReadFaulted);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(PrivilegeDepth.Deep, false)]
    [InlineData(PrivilegeDepth.Global, true)]
    public async Task Proof_ReadOnEveryBatchNotHeld_NothingIsEvaluatedOrWritten(PrivilegeDepth? depth, bool filtered)
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchReadHeld = depth is { } held ? (held, filtered) : null;

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchReadNotGlobal);
    }

    [Fact]
    public async Task Proof_ABatchColumnMissing_NothingIsEvaluatedOrWritten()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.WithoutBatchColumn.Add("sprk_invoice");

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchColumnUnreadable);
    }

    [Fact]
    public async Task Proof_ABatchWithAStatusThatIsNotKnown_NothingIsEvaluatedOrWritten()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.Batches.Add(new Entity(ImportBatchStore.EntityName, Guid.NewGuid()) { [ImportBatchStore.StatusColumn] = new OptionSetValue(1) });

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchesIncomplete);
    }

    [Fact]
    public async Task Guard_ABatchReadWithoutAStatus_IsNotEnded_IsLoggedOncePerRun_AndTheRunGoesOn()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId).WithMatterHit(OtherMatterId).WithTodoPolicy();
        var batch = h.Sysadmin.Guard.Batch(ImportBatchStatus.Released); // its person is there; only the status is not
        h.Sysadmin.Guard.Batches.Single()[ImportBatchStore.StatusColumn] = null;
        SubjectOf(h, OtherMatterId)[SignalGuardTerms.BatchColumn] = BatchRef(batch);

        var result = await h.RunAsync();

        result.Success.Should().BeTrue(result.ErrorMessage);
        h.Org.CreatedPayloads.Should().ContainSingle("its rows stay out; a row of no batch is judged as before")
            .Which.GetAttributeValue<string>("sprk_dedupekey").Should().Contain(Lower(MatterId));
        ResultCount(result, "batchesWithoutStatus").Should().Be(1);
        ResultCount(result, "batchesWithoutPerson").Should().Be(0);
        h.Log.Should().ContainSingle(e => e.Message.Contains(MigrationGuard.BatchUnreadableCode) && e.Message.Contains(batch.ToString("D")))
            .Which.Level.Should().Be(LogLevel.Warning);
    }

    // ── Field security of the columns the run judges by ───────────────────────────────────────────────────────────

    [Fact]
    public async Task Proof_TheBatchStatusIsNotSecured_NeedsNoProfile_WhileThePersonsKeepTheirs()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchColumnSecured = (column, _) => column != ImportBatchStore.StatusColumn;
        h.Sysadmin.Guard.BatchColumnNotGranted.Add(ImportBatchStore.StatusColumn);

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.CreatedPayloads.Should().ContainSingle();
        h.Sysadmin.Guard.Proof.Should().Be(2);
    }

    [Fact]
    public async Task Proof_TheBatchStatusIsSecuredBetweenTheTwoProofs_WithoutAProfile_NoSignalIsWritten()
    {
        var (h, open) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchColumnSecured = (column, proof) => column != ImportBatchStore.StatusColumn || proof >= 2;
        h.Sysadmin.Guard.BatchColumnNotGranted.Add(ImportBatchStore.StatusColumn);

        var result = await h.RunAsync();

        h.Sysadmin.Fetches.Should().NotBeEmpty("precondition: the first proof held and the rule was evaluated");
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(SignalEvaluationProbe.BatchEndNotProven);
        ShouldHaveWrittenNothing(h);
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
    }

    [Theory]
    [InlineData("fault", SignalEvaluationProbe.ReadFaulted)]
    [InlineData("columnMissing", SignalEvaluationProbe.BatchEndNotProven)]
    [InlineData("securityUnknown", SignalEvaluationProbe.BatchEndNotProven)]
    public async Task Proof_TheBatchStatusMetadataIsNotAnswered_NothingIsEvaluatedOrWritten(string answer, string reason)
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        if (answer == "fault") h.Sysadmin.Guard.BatchMetadataFault = new TimeoutException("Dataverse timed out.");
        if (answer == "columnMissing") h.Sysadmin.Guard.BatchColumnMissing.Add(ImportBatchStore.StatusColumn);
        if (answer == "securityUnknown") h.Sysadmin.Guard.BatchColumnSecured = (column, _) => column == ImportBatchStore.StatusColumn ? null : true;

        await ShouldBeRefusedAsync(h, reason);
    }

    [Theory] // the profiles still grant Read on the column
    [InlineData(ImportBatchStore.ReleasedByColumn)]
    [InlineData(ImportBatchStore.RolledBackByColumn)]
    public async Task Proof_APersonColumnThatIsNotSecured_NothingIsEvaluatedOrWritten(string person)
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.BatchColumnSecured = (column, _) => column != person;

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.BatchEndNotProven);
    }

    [Theory] // the profiles still grant Read on the column
    [MemberData(nameof(FlagTables))]
    public async Task Proof_AFlagColumnThatIsNotSecured_NothingIsEvaluatedOrWritten(string table)
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.FlagNotSecured.Add(table);

        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.FlagNotProven);
    }

    [Fact]
    public async Task Proof_TheBatches_AreReadToTheLastPage_AndAFaultOnALaterPageRefuses()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.Guard.BatchPageSize = 1;
        h.Sysadmin.Guard.Batch(ImportBatchStatus.Loaded);
        SubjectOf(h, MatterId)[SignalGuardTerms.BatchColumn] = BatchRef(h.Sysadmin.Guard.Batch(ImportBatchStatus.Released));

        h.Sysadmin.Guard.BatchFaultOnPage = 2;
        await ShouldBeRefusedAsync(h, SignalEvaluationProbe.ReadFaulted);

        h.Sysadmin.Guard.BatchFaultOnPage = null;
        (await h.RunAsync()).Success.Should().BeTrue();
        h.Org.CreatedPayloads.Should().ContainSingle("the released batch is on the second page");
    }

    [Fact]
    public async Task Proof_ThroughATeamsProfile_IsAProof()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        h.Sysadmin.Guard.ThroughTeam = true;

        (await h.RunAsync()).Success.Should().BeTrue();

        h.Org.CreatedPayloads.Should().ContainSingle();
    }

    [Theory]
    [InlineData("flag")]
    [InlineData("batches")]
    [InlineData("fault")]
    public async Task Proof_AtTheStartButNotBeforeTheFirstWrite_NothingIsWritten(string lost)
    {
        var (h, open) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.During = proof => proof >= 2;
        if (lost == "flag") h.Sysadmin.Guard.FlagNotGranted.Add("sprk_budget");
        if (lost == "batches") h.Sysadmin.Guard.BatchReadHeld = null;
        if (lost == "fault") h.Sysadmin.Guard.PermissionFault = new TimeoutException("Dataverse timed out.");

        var result = await h.RunAsync();

        h.Sysadmin.Fetches.Should().NotBeEmpty("precondition: the first proof held and the rule was evaluated");
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(SignalEvaluationRefusedException.Code);
        ShouldHaveWrittenNothing(h);
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);
    }

    [Fact]
    public async Task Proof_LostBeforeTheStepsAfterThePolicies_ClosesNothingThere()
    {
        // No enabled policy, so the first write would be the close of a switched-off policy's Signal.
        var h = new Harness().WithPathBPolicy(enabled: false);
        var open = h.Org.SeedSignal(Key(PolicyCode, "sprk_matter", MatterId, 1), SignalWriter.SignalStatusOpen, coreId: MatterId,
            policyId: h.Sysadmin.PolicyIdOf(PolicyCode));
        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_event");
        h.Sysadmin.Guard.During = proof => proof == 2;

        (await h.RunAsync()).Success.Should().BeFalse();
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusOpen);

        (await h.RunAsync()).Success.Should().BeTrue();
        StatusOf(h, open).Should().Be(SignalWriter.SignalStatusResolved, "control: proven again, the next run closes it");
    }

    [Fact]
    public async Task Proof_Refused_OnTheTriggerThePublishAndTheDryRunPath_WritesNothing_AndIsReported()
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_todo");
        var engine = new OntologyAdminAuthoringSignalEngine(h.Evaluator, h.Job);
        var paths = new Func<Task>[]
        {
            () => h.Job.EvaluateSubjectAsync("sprk_matter", MatterId, default),
            () => engine.ReevaluateAsync(h.Sysadmin.PolicyIdOf(PolicyCode), default),
            () => engine.EvaluateAsync(h.PathBPolicy(), null, default),
        };

        foreach (var path in paths)
        {
            h.Log.Clear();
            (await path.Should().ThrowAsync<SignalEvaluationRefusedException>()).Which.Reason.Should().Be(SignalEvaluationProbe.FlagNotProven);
            h.Log.Should().ContainSingle(e => e.EventId.Id == OntologyWriterEvents.EvaluationRefused.Id);
        }

        h.Sysadmin.Fetches.Should().BeEmpty();
        ShouldHaveWrittenNothing(h);
    }

    [Theory]
    [InlineData(true, 1, true)]   // a failed read, attempts left: the host retries
    [InlineData(true, 3, false)]  // a failed read, the last attempt
    [InlineData(false, 1, false)] // answered no: a retry this tick changes nothing
    public async Task Proof_Refused_OnlyAFailedReadIsRetried(bool fault, int attempt, bool retried)
    {
        var (h, _) = WithSomethingToCreateAndToClose();
        if (fault) h.Sysadmin.Guard.PermissionFault = new TimeoutException("Dataverse timed out.");
        else h.Sysadmin.Guard.FlagNotGranted.Add("sprk_todo");

        var run = () => h.RunAsync(attempt, maxAttempts: 3);

        if (retried) await run.Should().ThrowAsync<InvalidOperationException>();
        else (await run()).Success.Should().BeFalse();
    }

    [Fact]
    public async Task Proof_Refused_ThenProvenButFailed_TheHealthCheckNoLongerSaysRefused()
    {
        var h = new Harness().WithPathBPolicy().WithMatterHit(MatterId);
        async Task<string?> Refused() => await h.Cache.GetStringAsync(SignalReevaluationJob.RefusedCacheKey);
        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_matter");
        await h.RunAsync();
        (await Refused()).Should().NotBeNull("precondition");

        h.Sysadmin.Guard.FlagNotGranted.Clear();
        h.Sysadmin.FetchFaultOn = _ => new TimeoutException("Dataverse timed out.");
        (await h.RunAsync()).Success.Should().BeFalse("precondition: proven, and failed");

        (await Refused()).Should().BeNull();
        var health = await new SignalEvaluatorHealthCheck(h.Cache, new ConfigurationBuilder().Build(), h.Clock).CheckHealthAsync(new HealthCheckContext());
        health.Status.Should().Be(HealthStatus.Unhealthy, "no run has succeeded yet");
        health.Data.Should().NotContainKey("code");
    }

    [Fact]
    public async Task Proof_Refused_TurnsTheHealthCheckUnhealthyAtOnce_UntilARunSucceeds()
    {
        var h = new Harness().WithPathBPolicy();
        var check = new SignalEvaluatorHealthCheck(h.Cache, new ConfigurationBuilder().Build(), h.Clock);
        async Task<HealthCheckResult> Health() => await check.CheckHealthAsync(new HealthCheckContext());
        await h.RunAsync();
        (await Health()).Status.Should().Be(HealthStatus.Healthy);

        h.Sysadmin.Guard.FlagNotGranted.Add("sprk_matter");
        await h.RunAsync();
        var refused = await Health();
        refused.Status.Should().Be(HealthStatus.Unhealthy);
        refused.Data["code"].Should().Be(SignalEvaluationRefusedException.Code);

        h.Sysadmin.Guard.FlagNotGranted.Clear();
        await h.RunAsync();
        (await Health()).Status.Should().Be(HealthStatus.Healthy);
    }

    private static async Task ShouldBeRefusedAsync(Harness h, string reason)
    {
        using var metrics = new MetricCapture();

        var result = await h.RunAsync();

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(SignalEvaluationRefusedException.Code).And.Contain(reason);
        h.Sysadmin.Fetches.Should().BeEmpty("no rule is evaluated");
        ShouldHaveWrittenNothing(h);
        h.Log.Should().ContainSingle(e => e.EventId.Id == OntologyWriterEvents.EvaluationRefused.Id && e.Message.Contains(reason));
        metrics.Counter("ontology.writer.failures", "reason", OntologyWriterFailureReason.EvaluationRefused)
            .Should().BeGreaterThan(0, "the writer-failures alert fires on it");
    }
}
