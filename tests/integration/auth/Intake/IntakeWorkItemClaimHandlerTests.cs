using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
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

    /// <summary>The caller's own Dataverse reads: the requests the caller may read (with the claimer's display text) and WhoAmI.</summary>
    private sealed class CallerReads(IntakeApprovalTestBed bed, Caller caller) : IDataverseUserClient
    {
        public HashSet<Guid> Unreadable { get; } = new();
        public Dictionary<Guid, string> DisplayNames { get; } = new() { [Alice.ContactId] = AliceName, [Bob.ContactId] = "Team Member B" };
        public DataverseUserResponse? FormattedReadFails { get; set; }
        public DataverseUserResponse? WhoAmIFails { get; set; }
        public List<string> FormattedReads { get; } = new();
        public List<string> PlainReads { get; } = new();

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            PlainReads.Add(relativePath);
            return Task.FromResult(relativePath == "WhoAmI()"
                ? WhoAmIFails ?? Ok(new Dictionary<string, object?> { ["UserId"] = caller.UserId.ToString("D") })
                : DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "unscripted"));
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

    private static IntakeWorkItemClaimHandler Handler(IntakeApprovalTestBed bed) =>
        new(bed.Service(), NullLogger<IntakeWorkItemClaimHandler>.Instance);

    private static async Task<IReadOnlyDictionary<Guid, WorklistClaim>?> DescribeAsync(IntakeApprovalTestBed bed, CallerReads reads, params Guid[] ids) =>
        await Handler(bed).DescribeAsync(reads, ids.Length == 0 ? [IntakeRunTestBed.RequestId] : ids, CancellationToken.None);

    [Fact]
    public async Task DescribeAsync_AnUnclaimedRequest_IsUnclaimed_AndAsksNoIdentity()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var reads = new CallerReads(bed, Alice);

        var claims = await DescribeAsync(bed, reads);

        claims![IntakeRunTestBed.RequestId].Should().Be(new WorklistClaim(WorkItemClaimStates.Unclaimed));
        reads.PlainReads.Should().BeEmpty("the caller's contact is needed only when a request has a claimer");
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
            $"{IntakeApprovalService.RequestEntitySet}?$select=sprk_servicerequestid,{IntakeRunStore.RequestIntakeStage},{IntakeWorkItemClaimHandler.ClaimerValue}&$filter=");
        reads.PlainReads.Should().Equal("WhoAmI()");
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
        var reads = new CallerReads(bed, Alice);
        switch (fault)
        {
            case "read-fails": reads.FormattedReadFails = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down"); break;
            case "who-am-i-fails": reads.WhoAmIFails = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down"); break;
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
