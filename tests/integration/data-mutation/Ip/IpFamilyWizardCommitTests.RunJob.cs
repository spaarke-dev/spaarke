using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b slice b3a: the commit submits the run's completion job (<see cref="IpWizardRunCompletionJobHandler"/>) through
/// its seam whenever it leaves the run Completing, and the message carries the run key only (uac-r2 037b condition 1). A Failed or Completed run
/// submits none; a submit that fails does not change the answer (links pending), and the next commit of the run submits again.
/// </summary>
public sealed partial class IpFamilyWizardCommitTests
{
    [Fact]
    public async Task RunJob_ACommitThatLeavesTheRunCompleting_SubmitsOneJob_CarryingTheRunKeyOnly()
    {
        var (request, _, preview) = await PreviewedAsync();

        var result = await CommitAsync(request);

        result.JobState.Should().Be(IpWizardJobState.LinksPending);
        var job = _submitted.Should().ContainSingle("one job per commit that leaves the run Completing").Subject;
        job.JobType.Should().Be(IpWizardRunCompletionJobHandler.JobTypeName);
        job.Payload!.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.GetString()))
            .Should().Equal([("runId", preview.RunId)], "the message carries the run key only: no member, right, family, person or input");
        job.IdempotencyKey.Should().Be($"{IpWizardRunCompletionJobHandler.JobTypeName}:{preview.RunId}");
        job.CorrelationId.Should().Be("t-commit");
        IpWizardRunCompletionJobHandler.TryReadRunId(job, out var runId).Should().BeTrue();
        runId.Should().Be(Guid.Parse(preview.RunId));
    }

    [Fact]
    public async Task RunJob_AFailedCommit_SubmitsNoJob_AndItsRedriveSubmitsOne()
    {
        var (request, _, preview) = await PreviewedAsync();
        _members.Failing.Add(preview.Members[1].MemberKey!);

        var first = await CommitAsync(request);

        first.JobState.Should().Be(IpWizardJobState.Failed);
        _submitted.Should().BeEmpty("a Failed run is not completed by the job; its starter re-drives it");

        _members.Failing.Clear();
        var redrive = await CommitAsync(request);

        redrive.JobState.Should().Be(IpWizardJobState.LinksPending);
        _submitted.Should().ContainSingle();
    }

    [Fact]
    public async Task RunJob_ACommitOfACompletedRun_SubmitsNoJob()
    {
        var (request, _, _) = await PreviewedAsync();
        await CommitAsync(request);
        _submitted.Clear();
        _runs.Single()["sprk_status"] = new OptionSetValue((int)IpWizardRunStatus.Completed);

        await CommitAsync(request);

        _submitted.Should().BeEmpty();
    }

    [Fact]
    public async Task RunJob_ASubmitThatFails_KeepsTheAnswerLinksPending_AndTheRetrySubmitsAgain()
    {
        var (request, _, _) = await PreviewedAsync();
        _failSubmit = true;

        var first = await CommitAsync(request);

        first.Failure.Should().BeNull();
        first.JobState.Should().Be(IpWizardJobState.LinksPending, "the members stand and the run is Completing; only the job is not queued yet");
        _submitted.Should().ContainSingle();

        _failSubmit = false;
        var retry = await CommitAsync(request);

        retry.JobState.Should().Be(IpWizardJobState.LinksPending);
        _submitted.Should().HaveCount(2, "a retried commit of a Completing run submits the job again (the job is idempotent per run key)");
    }

    [Fact]
    public async Task RunJob_TheRunRowRecordsTheCarriedClaims_TheCommittersCompositionKept_AndNoOtherLink()
    {
        var claimed = Guid.NewGuid();
        var related = Guid.NewGuid();
        _user.AddRight(Family, "US-PAT-PROV", "US", id: claimed);
        _user.AddRight(Family, "US-PAT-PROV", "US", id: related);
        foreach (var (to, type, isClaimed) in new[] { (claimed, "PRIORITY", true), (related, "PRIORITY", false), (related, "RELATED_SUBJECT_MATTER", true) })
        {
            _user.Add("sprk_iprightlinks", new JsonObject
            {
                ["sprk_iprightlinkid"] = Guid.NewGuid().ToString(),
                ["_sprk_fromrightid_value"] = Pct.ToString(),
                ["_sprk_torightid_value"] = to.ToString(),
                ["_sprk_linktypeid_value"] = _user.IdOf("sprk_iplinktype_refs", "sprk_code", type).ToString(),
                ["sprk_claimed"] = isClaimed,
            });
        }

        var (request, _, _) = await PreviewedAsync();
        await CommitAsync(request);

        var recorded = IpWizardRunInputs.Read((string)_runs.Single()["sprk_inputs"])!;
        recorded.Version.Should().Be(IpWizardRunInputs.Version);
        recorded.Carried.Should().Equal([new IpWizardRunInputs.RecordedClaim(claimed, null, null, null)],
            "the job writes only the claimed PRIORITY claims the committer's composition carried; an unclaimed or other link is not one");
        recorded.Members.Should().OnlyContain(m => m.OfficeId != null && m.ParentRightId == Pct && m.FilingTypeId != null,
            "the member check the job runs needs the office and parent the server chose");
    }
}
