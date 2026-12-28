using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3b (uac-r2 b3b pass-1 pre-review ruling 2, 2026-12-15): a commit that writes its run Failed (a member
/// create faulted) writes the Failed run's Decision Record, best effort, through the same recorder as the run-completion job: keyed on (run,
/// Failed), the run row's requester (A) as the decider, no completer, then the share. A fault is logged with the run reference only and never
/// changes the commit's outcome or answer; a later re-drive that reaches Completed adds the Completed record.
/// </summary>
public sealed partial class IpFamilyWizardCommitTests
{
    /// <summary>The Decision Record writer's world (its own Dataverse doubles); <c>_records.H.Created</c> holds the records written.</summary>
    private readonly (Sprk.Bff.Api.Tests.Services.Signals.DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) _records =
        DecisionRecordWriterIpFamilyWizardTests.World();

    /// <summary>The share synchronizer's reads: no Secure Record business unit is found, so each share answers NotApplicable (counted).</summary>
    private readonly Mock<IGenericEntityService> _shareReads = new();

    private SecureChildShareSynchronizer Shares()
    {
        _shareReads.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
        return new SecureChildShareSynchronizer(_shareReads.Object, null!, null!, new ConfigurationBuilder().Build(), NullLogger<SecureChildShareSynchronizer>.Instance);
    }

    private List<Entity> Records => _records.H.Created;

    private int ShareCalls => _shareReads.Invocations.Count(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync)
                                                                 && i.Arguments[0] is QueryExpression { EntityName: "businessunit" });

    private static Guid RecordIdOf(string runId, IpWizardRunStatus status) =>
        DecisionRecordWriter.DecisionRecordIdOf(IpFamilyWizardDecisionKey.IdOf(Guid.Parse(runId), status));

    private static JsonElement RecordFacts(Entity record) =>
        JsonDocument.Parse(record.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");

    [Fact]
    public async Task DecisionRecord_AMemberCreateFault_FailsTheRun_AndWritesExactlyOneFailedRecord_ADecides_NoCompleter()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.Failed);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed);
        var record = Records.Should().ContainSingle("the commit wrote the run Failed: one Failed record").Subject;
        record.Id.Should().Be(RecordIdOf(preview.RunId, IpWizardRunStatus.Failed));
        RecordFacts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("failed");
        RecordFacts(record).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null, "a Failed record names no completer");
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(CallerId, "the run row's requester (A) decides");
        record.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(CallerId);
        ShareCalls.Should().Be(1, "SyncChildAsync follows the Written record");
    }

    [Fact]
    public async Task DecisionRecord_ARecordWriteFault_IsLoggedWithTheRunReferenceOnly_AndTheCommitsOutcomeAndAnswerAreUnchanged()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);
        _records.H.BeforeCreate = _ => throw new HttpRequestException("Dataverse did not answer.");

        var result = await CommitAsync(request);

        // The answer a Failed commit gives without the fault (Commit_APartialFailure_...): no failure, job Failed, the members as created.
        result.Failure.Should().BeNull("the record is best effort: its fault never reaches the caller");
        result.JobState.Should().Be(IpWizardJobState.Failed);
        result.RunId.Should().Be(preview.RunId);
        result.Members.Select(m => m.Status).Should().Equal(IpWizardCommitMemberStatus.Created, IpWizardCommitMemberStatus.Refused);
        result.Members[1].ErrorCode.Should().Be(IpErrorCodes.CheckFailed);
        var run = _runs.Single();
        ((OptionSetValue)run["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed, "the Failed status stands");
        run["sprk_statusreason"].Should().Be(IpFamilyWizardService.MemberCreateFailedReason);
        Records.Should().BeEmpty();
        ShareCalls.Should().Be(0, "no record, no share");

        string line;
        lock (_gate)
            line = _logs.Should().ContainSingle(l => l.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal)).Subject;
        line.Should().Contain(IpWizardRunTokenProtector.RunReference(Guid.Parse(preview.RunId)));
        Regex.IsMatch(line, "[0-9a-fA-F]{8}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{4}-?[0-9a-fA-F]{12}").Should().BeFalse("the run reference only: no id");
        line.Should().NotContain("Dataverse did not answer", "no exception text");
    }

    [Fact(DisplayName = "037b b3b pass 1 (F2): the request cancelled after the Failed write still gets the Failed record; the answer is unchanged")]
    public async Task DecisionRecord_TheRequestCancelledAfterTheFailedWrite_StillWritesTheFailedRecord_AndTheAnswerIsUnchanged()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);
        using var closed = new CancellationTokenSource();
        // The caller closes the wizard just after the Failed status is committed; the record writer's Dataverse honours a cancelled token.
        _afterProgress = closed.Cancel;
        DecisionRecordWriterIpFamilyWizardTests.HonourCancellation(_records.H);

        var result = await Service().CommitAsync(request, Caller, "t-commit", closed.Token);

        closed.IsCancellationRequested.Should().BeTrue("the precondition: the request was cancelled after the Failed write");
        result.Failure.Should().BeNull("the commit answers as it does without the cancellation");
        result.JobState.Should().Be(IpWizardJobState.Failed);
        result.Members.Select(m => m.Status).Should().Equal(IpWizardCommitMemberStatus.Created, IpWizardCommitMemberStatus.Refused);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().Be((int)IpWizardRunStatus.Failed);
        Records.Should().ContainSingle("the Failed status is committed, so its record is not under the request's token")
            .Which.Id.Should().Be(RecordIdOf(preview.RunId, IpWizardRunStatus.Failed));
        ShareCalls.Should().Be(1);
        lock (_gate)
            _logs.Should().NotContain(l => l.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal));
    }

    [Theory(DisplayName = "037b b3b pass 2 (F3) must-not-fire: a Failed progress this commit did not write writes no record and logs no failed-record line")]
    [InlineData("the progress write faults")]
    [InlineData("another submit moved the row (version conflict)")]
    public async Task DecisionRecord_AFailedProgressThisCommitDidNotWrite_WritesNoRecord_AndLogsNoFailedRecordLine(string because)
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);
        if (because == "the progress write faults")
        {
            _failProgress = true;
        }
        else
        {
            // Another submit of this run records its progress (Completing) between this call's start and its own Failed progress write.
            _members.BeforeCreate = () =>
            {
                var row = _runs.Single();
                row["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completing);
                row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
            };
        }

        var result = await CommitAsync(request);

        result.Failure.Should().BeNull(because);
        ((OptionSetValue)_runs.Single()["sprk_status"]).Value.Should().NotBe((int)IpWizardRunStatus.Failed, "the precondition: this commit's Failed progress was not written");
        Records.Should().BeEmpty("only a Failed progress this commit wrote is recorded");
        ShareCalls.Should().Be(0);
        lock (_gate)
            _logs.Should().NotContain(l => l.Contains(IpWizardRunCompletionJobHandler.FailedRecordNotWrittenCode, StringComparison.Ordinal), because);
    }

    [Fact]
    public async Task DecisionRecord_ALaterReDriveThatReachesCompleted_AddsTheCompletedRecord_TwoRecords()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);
        (await CommitAsync(request)).JobState.Should().Be(IpWizardJobState.Failed);
        _members.Failing.Clear();

        // The starter's re-drive leaves the run Completing and submits the job; it writes no second Failed record.
        (await CommitAsync(request)).JobState.Should().Be(IpWizardJobState.LinksPending);
        Records.Should().ContainSingle();

        // The job's links step writes Completed (b3a; stood in for here); its delivery then records the Completed run (the record-only pass).
        var row = _runs.Single();
        row["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);
        row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var services = new ServiceCollection();
        services.AddSingleton(new IpWizardRunWriter(_app.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, Log<IpWizardRunWriter>()));
        services.AddSingleton(_records.Writer);
        services.AddScoped(_ => Shares());
        var job = _submitted.Should().ContainSingle().Subject;
        var outcome = await new IpWizardRunCompletionJobHandler(services.BuildServiceProvider(), Log<IpWizardRunCompletionJobHandler>()).ProcessAsync(job, default);

        outcome.Status.Should().Be(JobStatus.Completed);
        Records.Select(r => r.Id).Should().Equal(RecordIdOf(preview.RunId, IpWizardRunStatus.Failed), RecordIdOf(preview.RunId, IpWizardRunStatus.Completed));
        Records.Select(r => RecordFacts(r).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString()).Should().Equal("failed", "completed");
        Records.Should().OnlyContain(r => r.GetAttributeValue<EntityReference>("sprk_confirmedby").Id == CallerId);
    }
}
