using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 025: THE claim fact of an intake Work Item (<see cref="IntakeWorkItemClaimHandler.DescribeAsync"/>),
/// which the worklist row's <c>claim</c> and the decision plan's <c>prerequisites</c> both read. uac-r2 pin 2: it is the caller's OWN read
/// of the requests (the caller-identity client, with formatted values), never an app-only read; the claimer's name is only the display
/// text that read returned; "mine" is the caller's contact as the claim write resolves it (the REAL <see cref="IntakeApprovalService"/> of
/// <see cref="IntakeApprovalTestBed"/>, whose contact boundary is the bed's). The caller client answers from the bed's in-memory request,
/// so a claim made through the real service is what the describe reads back.
/// </summary>
/// <remarks>Maintain-class (ADR-038, security path: who may see who holds an item).</remarks>
public sealed class IntakeWorkItemClaimHandlerTests
{
    private const string AliceName = "Team Member A";

    /// <summary>The caller's own Dataverse reads: the requests the caller may read (with the claimer's display text). <see cref="Who"/> is
    /// the caller of the request (null: no bearer token, so the caller cannot be identified). The describe asks no WhoAmI of this client.</summary>
    private sealed class CallerReads(IntakeApprovalTestBed bed, Caller? who) : IDataverseUserClient
    {
        public Caller? Who { get; } = who;
        public HashSet<Guid> Unreadable { get; } = new();
        public Dictionary<Guid, string> DisplayNames { get; } = new() { [Alice.ContactId] = AliceName, [Bob.ContactId] = "Team Member B" };
        public DataverseUserResponse? FormattedReadFails { get; set; }
        public List<string> FormattedReads { get; } = new();
        public List<string> PlainReads { get; } = new();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            PlainReads.Add(relativePath);
            return Task.FromResult(DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "unscripted"));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken)
        {
            FormattedReads.Add(relativePath);
            if (FormattedReadFails is { } fault)
                return Task.FromResult(fault);
            var asked = Regex.Matches(relativePath, "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}").Select(m => Guid.Parse(m.Value)).ToHashSet();
            var rows = new List<Dictionary<string, object?>>();
            foreach (var id in asked.Where(i => !Unreadable.Contains(i)))
            {
                if (id != IntakeRunTestBed.RequestId)
                    continue; // the bed holds one request; any other id is not there
                var request = bed.Run.Dataverse.Get(IntakeRunStore.RequestEntity, id);
                var claimer = request.GetAttributeValue<EntityReference>(IntakeRunStore.RequestClaimedBy)?.Id;
                var row = new Dictionary<string, object?>
                {
                    ["sprk_servicerequestid"] = id.ToString("D"),
                    [IntakeRunStore.RequestIntakeStage] = request.GetAttributeValue<OptionSetValue>(IntakeRunStore.RequestIntakeStage)?.Value,
                    [IntakeWorkItemClaimHandler.ClaimerValue] = claimer?.ToString("D"),
                    [IntakeWorkItemClaimHandler.OwnerValue] = request.GetAttributeValue<EntityReference>("ownerid")?.Id.ToString("D"),
                };
                if (claimer is { } c && DisplayNames.TryGetValue(c, out var name))
                    row[IntakeWorkItemClaimHandler.ClaimerValue + IntakeWorkItemClaimHandler.FormattedValueSuffix] = name;
                rows.Add(row);
            }

            return Task.FromResult(Ok(new Dictionary<string, object?> { ["value"] = rows }));
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new InvalidOperationException("the describe never writes");
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new InvalidOperationException("the describe never writes");
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new InvalidOperationException("the describe never writes");
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new InvalidOperationException("the describe never writes");

        private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));
    }

    private static IntakeWorkItemClaimHandler Handler(IntakeApprovalTestBed bed, Caller? who, bool withHttpContext = true) =>
        new(bed.Service(), new HttpContextAccessor { HttpContext = withHttpContext ? Http(who) : null }, NullLogger<IntakeWorkItemClaimHandler>.Instance);

    private static async Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(IntakeApprovalTestBed bed, CallerReads reads, params Guid[] ids) =>
        await Handler(bed, reads.Who).DescribeAsync(reads, ids.Length == 0 ? [IntakeRunTestBed.RequestId] : ids, CancellationToken.None);

    private static WorklistClaim OnlyClaim(IReadOnlyDictionary<Guid, WorklistClaim>? claims) => claims![IntakeRunTestBed.RequestId];

    /// <summary>The claim of the bed's one request as the REAL handler answers it for <paramref name="who"/> (for the plan route's tests, which
    /// read the same fact: a fault must reach the plan exactly as this handler answers it).</summary>
    internal static async Task<WorklistClaim> RealClaimOfTheRequestAsync(IntakeApprovalTestBed bed, Caller who) =>
        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, who)));

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_AMemberWithOneContactAndReadWrite_CanClaim_WithOneBatchedRightsLookup()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var reads = new CallerReads(bed, Alice);

        var claims = await DescribeAsync(bed, reads);

        OnlyClaim(claims).Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed, CanClaim: true));
        reads.PlainReads.Should().BeEmpty("the caller is identified through the claim chain's own functions, not a WhoAmI on the describe's client");
        bed.RightsBatches.Should().Equal([1], "one batched rights question for the candidate rows, never one call per row");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequestAtANeedsTriageStage_CanBeClaimedToo()
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();

        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))).CanClaim.Should().BeTrue("a triage is claimed by the same chain");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_ACallerOutsideTheOwningTeam_CannotClaim_AndNoRightsAreAsked()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Teams[Alice.UserId] = [IntakeApprovalTestBed.OtherTeamId];

        var claim = OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice)));

        claim.Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed), "the item is unclaimed, but not by this caller");
        SignalReadService.IsWaitingOnOthers(claim).Should().BeTrue("a real 'cannot claim' answer (not a fault) moves the item to waiting");
        bed.RightsBatches.Should().BeEmpty("only a row that passed the team check is probed");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_ACallerWhoseTeamReadFaulted_IsUnclaimedWithUnknownClaimability_NotWaiting()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.TeamsFault.Add(Alice.UserId);

        AssertUnknownClaimability(OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))));
    }

    /// <summary>A fault is "no answer": the item is unclaimed and Claim is not offered (so the plan keeps its unsatisfied claim gate), but the
    /// worklist does not read it as "cannot claim" (it stays in Decide).</summary>
    private static void AssertUnknownClaimability(WorklistClaim claim)
    {
        claim.State.Should().Be(WorkItemClaimStates.Unclaimed);
        claim.CanClaim.Should().BeFalse();
        claim.ClaimabilityUnknown.Should().BeTrue("the claimable answer could not be read");
        SignalReadService.IsWaitingOnOthers(claim).Should().BeFalse("the worklist keeps an unknown-claimability item in the Decide lane");

        // The plan route builds its prerequisite from this same fact: present, unsatisfied, Claim not offered (exactly as before the fault was "no answer").
        var prerequisite = DecisionPlanPrerequisite.ForClaim(claim);
        prerequisite.Kind.Should().Be(DecisionPlanPrerequisite.ClaimKind);
        prerequisite.Satisfied.Should().BeFalse();
        prerequisite.CanClaim.Should().BeFalse();
        prerequisite.ClaimedByOther.Should().BeFalse();

        // Never serialized: the worklist row's claim contract is unchanged.
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(claim, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        json.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal(["state"], "the marker is server-side only");
        json.RootElement.GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Unclaimed);
    }

    [Fact]
    public async Task DescribeAsync_AHeldRequest_ACallerWhoseTeamReadFaulted_StillSeesTheHolder()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Bob.ContactId);
        bed.TeamsFault.Add(Alice.UserId);

        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))).State.Should().Be(WorkItemClaimStates.Other,
            "who holds a request needs only the caller's contact, not their teams");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_ACallerWhoseRightsProbeFaulted_IsUnclaimedWithUnknownClaimability_NotWaiting()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.RightsFault.Add(Alice.Token);

        AssertUnknownClaimability(OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))));
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_ARightsProbeThatCouldNotAnswer_IsUnclaimedWithUnknownClaimability_NotWaiting()
    {
        // The real probe answers a throttled (429) or faulted (5xx, transport) lookup with "unknown" (null) through GetCallerRightsForRecordsOrUnknownAsync,
        // and with AccessRights.None through the plain variant: the describe must ask the first, so a throttled lookup is not read as "cannot claim".
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.RightsUnknown.Add(Alice.Token);

        AssertUnknownClaimability(OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))));
        bed.RightsBatches.Should().Equal([1], "still one batched rights question");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_ARightsProbeThatAnsweredNone_IsARealCannotClaim_Waiting()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Rights[Alice.Token] = AccessRights.None;

        var claim = OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice)));

        claim.Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed), "a 403 answer is an answer: not claimable, and not 'unknown'");
        claim.ClaimabilityUnknown.Should().BeFalse();
        SignalReadService.IsWaitingOnOthers(claim).Should().BeTrue("a real 'no rights' answer moves the item to waiting");
    }

    [Theory]
    [InlineData("read-only")]
    [InlineData("no-rights")]
    public async Task DescribeAsync_AnUnclaimedRequest_WithoutReadAndWrite_CannotClaim_ButTheDescribeStillAnswers(string rights)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        switch (rights)
        {
            case "read-only": bed.Rights[Alice.Token] = AccessRights.Read; break;
            case "no-rights": bed.Rights[Alice.Token] = AccessRights.None; break;
        }

        var claims = await DescribeAsync(bed, new CallerReads(bed, Alice));

        OnlyClaim(claims).Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed), "a rights answer without Read and Write is not claimable");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("represents-others")]
    public async Task DescribeAsync_AnUnclaimedRequest_ACallerWithoutExactlyOneOwnContact_CannotClaim_AndNoRightsAreAsked(string shape)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Contacts[Alice.UserId] = shape == "none"
            ? new UserContactResolution(UserContactStatus.None, null, false, null, null)
            : new UserContactResolution(UserContactStatus.One, Alice.ContactId, true, null, null);

        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))).CanClaim.Should().BeFalse();
        bed.RightsBatches.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IntakeRequestStages.InReview)]
    [InlineData(IntakeRequestStages.Returned)]
    [InlineData(IntakeRequestStages.Closed)]
    public async Task DescribeAsync_ARequestAtAStageThatCannotBeClaimed_NeedsNoClaim_AndNothingIsAskedOfTheCaller(int stage)
    {
        // Issue #3449: "needs a claim" is keyed on the stages a claim is possible in, not on the table and a non-null stage.
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(stage));

        var claims = await DescribeAsync(bed, new CallerReads(bed, Alice));

        claims.Should().NotBeNull("the read was answered");
        claims!.Should().NotContainKey(IntakeRunTestBed.RequestId, "a request past approval has nothing to claim, so no Claim and no prerequisite");
        bed.RightsBatches.Should().BeEmpty("a row at a stage nobody can claim is not a candidate");
    }

    [Theory]
    [InlineData(IntakeRequestStages.InReview)]
    [InlineData(IntakeRequestStages.Returned)]
    [InlineData(IntakeRequestStages.Closed)]
    public async Task DescribeAsync_AClaimedRequestAtAStageThatCannotBeClaimed_NeedsNoClaim_AndNoIdentityIsResolved(int stage)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(stage));

        (await DescribeAsync(bed, new CallerReads(bed, Alice))).Should().NotContainKey(IntakeRunTestBed.RequestId);
        (await DescribeAsync(bed, new CallerReads(bed, Bob))).Should().NotContainKey(IntakeRunTestBed.RequestId);
    }

    [Fact]
    public async Task DescribeAsync_AClaimedRequestAtAClaimableStage_StillShowsTheHolder()
    {
        // Must-not-fire: the stage key only drops the stages a claim cannot happen in; approval and triage keep showing who holds them.
        var approval = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        approval.SetClaimer(Alice.ContactId);
        OnlyClaim(await DescribeAsync(approval, new CallerReads(approval, Alice))).State.Should().Be(WorkItemClaimStates.Mine);

        var triage = await new IntakeApprovalTestBed().NeedsTriageAsync();
        triage.SetClaimer(Alice.ContactId);
        OnlyClaim(await DescribeAsync(triage, new CallerReads(triage, Bob))).State.Should().Be(WorkItemClaimStates.Other);
    }

    [Fact]
    public async Task DescribeAsync_ANoRequestContext_OrACallerThatCannotBeIdentified_IsNull_NeverAGuessedState()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var reads = new CallerReads(bed, Alice);

        (await Handler(bed, Alice, withHttpContext: false).DescribeAsync(reads, [IntakeRunTestBed.RequestId], CancellationToken.None)).Should().BeNull();
        (await DescribeAsync(bed, new CallerReads(bed, null))).Should().BeNull("no bearer token: the caller is not identified");
    }

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_AClaimMadeByTheClaimChain_IsTheFactTheClaimAccepts()
    {
        // The describe's canClaim and the claim write answer the same question: what it offers, the claim accepts; what it withholds, the claim refuses.
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Teams[Bob.UserId] = [IntakeApprovalTestBed.OtherTeamId];

        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Alice))).CanClaim.Should().BeTrue();
        OnlyClaim(await DescribeAsync(bed, new CallerReads(bed, Bob))).CanClaim.Should().BeFalse();
        (await bed.Service().ClaimAsync(Http(Bob), IntakeRunTestBed.RequestId, CancellationToken.None)).Outcome.Should().Be(IntakeApprovalOutcome.Forbidden);
        (await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).IsDone.Should().BeTrue();
    }

    [Fact]
    public async Task DescribeAsync_AfterARealClaim_TheClaimerSeesMine_AndAnotherMemberSeesOtherWithTheClaimersName()
    {
        // Must-not-fire: one person's claim changes only the claim state the others see (no row disappears, nothing else changes).
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        (await bed.Service().ClaimAsync(Http(Alice), IntakeRunTestBed.RequestId, CancellationToken.None)).IsDone.Should().BeTrue();

        var asAlice = await DescribeAsync(bed, new CallerReads(bed, Alice));
        var asBob = await DescribeAsync(bed, new CallerReads(bed, Bob));

        asAlice![IntakeRunTestBed.RequestId].Should().Be(new WorklistClaim(WorkItemClaimStates.Mine), "the caller's own claim carries no name");
        asBob![IntakeRunTestBed.RequestId].Should().Be(new WorklistClaim(WorkItemClaimStates.Other, AliceName));
    }

    [Fact]
    public async Task DescribeAsync_TheNameIsOnlyWhatTheCallersReadReturned_NoDisplayTextIsAClaimWithNoName()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        var reads = new CallerReads(bed, Bob);
        reads.DisplayNames.Clear();

        var claims = await DescribeAsync(bed, reads);

        claims![IntakeRunTestBed.RequestId].Should().Be(new WorklistClaim(WorkItemClaimStates.Other));
    }

    [Fact]
    public async Task DescribeAsync_IsTheCallersOwnFormattedRead_OfTheIdStageAndClaimerOnly()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Bob.ContactId);
        var reads = new CallerReads(bed, Alice);

        await DescribeAsync(bed, reads);

        reads.FormattedReads.Should().ContainSingle().Which.Should().StartWith(
            $"{IntakeApprovalService.RequestEntitySet}?$select=sprk_servicerequestid,{IntakeRunStore.RequestIntakeStage},{IntakeWorkItemClaimHandler.ClaimerValue},{IntakeWorkItemClaimHandler.OwnerValue}&$filter=");
        reads.PlainReads.Should().BeEmpty("the caller is identified by the claim chain's own functions, not a WhoAmI on this client");
    }

    [Fact]
    public async Task DescribeAsync_ARequestTheCallerCannotRead_OrThatIsNotAnIntakeRequest_HasNoClaim()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var unreadable = new CallerReads(bed, Alice);
        unreadable.Unreadable.Add(IntakeRunTestBed.RequestId);
        (await DescribeAsync(bed, unreadable)).Should().BeEmpty();

        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null);
        (await DescribeAsync(bed, new CallerReads(bed, Alice))).Should().BeEmpty("a request with no intake stage needs no claim");
    }

    [Fact]
    public async Task DescribeAsync_ACallerWithoutExactlyOneOwnContact_NeverSeesMine()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        bed.Contacts[Alice.UserId] = new UserContactResolution(UserContactStatus.One, Alice.ContactId, true, null, null);

        var claims = await DescribeAsync(bed, new CallerReads(bed, Alice));

        claims![IntakeRunTestBed.RequestId].State.Should().Be(WorkItemClaimStates.Other,
            "a contact that also represents another user is not the caller's own, exactly as the claim write refuses it");
    }

    [Theory]
    [InlineData("read-fails")]
    [InlineData("who-am-i-fails")]
    [InlineData("contact-unreadable")]
    public async Task DescribeAsync_AnyReadItNeedsFaults_IsNull_NeverAGuessedState(string fault)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Bob.ContactId);
        var reads = new CallerReads(bed, fault == "who-am-i-fails" ? null : Alice);
        switch (fault)
        {
            case "read-fails": reads.FormattedReadFails = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down"); break;
            case "who-am-i-fails": break; // no bearer token: the probe cannot name the caller
            case "contact-unreadable": bed.Contacts[Alice.UserId] = UserContactResolution.Failed(null, "down"); break;
        }

        (await DescribeAsync(bed, reads)).Should().BeNull();
    }

    [Fact]
    public async Task DescribeAsync_ManyRequests_AreReadInChunks_OfTheWorklistsInListSize()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var reads = new CallerReads(bed, Alice);
        var ids = Enumerable.Range(1, SignalReadService.IdChunk + 1).Select(n => new Guid(n, 0, 0, new byte[8])).Append(IntakeRunTestBed.RequestId).ToArray();

        var claims = await DescribeAsync(bed, reads, ids);

        reads.FormattedReads.Should().HaveCount(2);
        claims.Should().ContainSingle().Which.Key.Should().Be(IntakeRunTestBed.RequestId);
    }
}
