using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Signals;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Signals;

/// <summary>
/// The wire contract of <c>POST /api/v1/signals/{signalId}/claim</c> (spaarke-intake-pipeline-r1 task 025, FR-11), which replaced
/// <c>POST /api/v1/intake/requests/{requestId}/claim</c>. A minimal TestServer host maps the REAL <see cref="SignalClaimEndpoints"/>
/// (routing, <c>RequireAuthorization</c>, the handler, <see cref="DecisionResultMapper"/>) over the REAL <see cref="DecisionCapability"/>
/// claim path: the REAL <see cref="SignalCoreRecordAccess"/> over a scripted caller client (the Signal and its core record as the caller)
/// and the REAL <see cref="IntakeWorkItemClaimHandler"/> over the REAL <see cref="IntakeApprovalService"/> of
/// <see cref="IntakeApprovalTestBed"/> (the request's Read and Write, team, contact, kill switch, state and conditional write).
/// Callers are told apart by their bearer token, as the test bed does. uac-r2's pins are the must-fire rows; the byte-level cases are
/// golden files under <c>Baselines/claim.*.json</c>.
/// </summary>
/// <remarks>Maintain-class (ADR-038, contract + security path). Every refusal is checked to have written nothing.</remarks>
public sealed class SignalClaimContractTests
{
    private static readonly Guid Signal = Guid.Parse("c0250000-0000-4000-8000-000000000001");
    private static readonly Guid UnknownSignal = Guid.Parse("c0250000-0000-4000-8000-0000000000ee");
    private static readonly Guid RequestType = Guid.Parse("c0250000-0000-4000-8000-0000000000a1");
    private static readonly Guid MatterType = Guid.Parse("c0250000-0000-4000-8000-0000000000a2");
    private static readonly Guid Matter = Guid.Parse("c0250000-0000-4000-8000-0000000000b1");
    private static readonly Guid PolicyVersion = Guid.Parse("c0250000-0000-4000-8000-0000000000c1");

    private static string ClaimPath(Guid signal) => $"/api/v1/signals/{signal}/claim";

    // ── the Signal side: what the caller's own read of the Signal and its core record answers ─────────────────────────────

    /// <summary>The Signal row and its core record as the caller reads them (<see cref="SignalCoreRecordAccess"/>).</summary>
    private sealed class SignalSide
    {
        public DecisionLane Lane { get; set; } = DecisionLane.Decide;
        public Guid CoreType { get; set; } = RequestType;
        public Guid CoreId { get; set; } = IntakeRunTestBed.RequestId;
        public bool SignalUnreadable { get; set; }
        public bool CoreUnreadable { get; set; }
        public bool CallerUnresolved { get; set; }
        /// <summary>uac-r2 F4: the Signal's subject is a To Do (a table with a Do-lane "mine" rule) instead of the request.</summary>
        public bool SubjectIsTodo { get; set; }
        /// <summary>uac-r2 F4: every read other than the Signal and its core record (the "mine" caller resolution and subject read) fails with this code.</summary>
        public string? OtherReadsFail { get; set; }

        public Mock<IDataverseUserClient> User { get; } = new();
        public Mock<IGenericEntityService> Entities { get; } = new();

        public SignalSide()
        {
            User.Setup(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns((string path, CancellationToken _) => Task.FromResult(Answer(path)));
            Entities.Setup(e => e.RetrieveAsync("sprk_recordtype_ref", RequestType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_recordtype_ref", RequestType) { ["sprk_recordlogicalname"] = IntakeRunStore.RequestEntity });
            Entities.Setup(e => e.RetrieveAsync("sprk_recordtype_ref", MatterType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_recordtype_ref", MatterType) { ["sprk_recordlogicalname"] = "sprk_matter" });
            Entities.Setup(e => e.GetEntitySetNameAsync(IntakeRunStore.RequestEntity, It.IsAny<CancellationToken>())).ReturnsAsync(IntakeApprovalService.RequestEntitySet);
            Entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
        }

        private DataverseUserResponse Answer(string path)
        {
            if (CallerUnresolved)
                return DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "no user");
            if (path.StartsWith("sprk_signals(", StringComparison.Ordinal))
            {
                var id = Guid.Parse(path["sprk_signals(".Length..path.IndexOf(')')]);
                if (id != Signal || SignalUnreadable)
                    return DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no");
                return Ok(new Dictionary<string, object?>
                {
                    ["sprk_lane"] = (int)Lane,
                    ["_sprk_policyversion_value"] = PolicyVersion.ToString("D"),
                    ["_sprk_corerecordtype_value"] = CoreType.ToString("D"),
                    ["sprk_corerecordid"] = CoreId.ToString("D"),
                    [SubjectIsTodo ? "_sprk_regardingtodo_value" : "_sprk_regardingservicerequest_value"] = CoreId.ToString("D"),
                    ["sprk_regardingrecordid"] = SubjectIsTodo ? CoreId.ToString("D") : null,
                });
            }

            if (path.StartsWith(IntakeApprovalService.RequestEntitySet + "(", StringComparison.Ordinal) || path.StartsWith("sprk_matters(", StringComparison.Ordinal))
            {
                return CoreUnreadable
                    ? DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no")
                    : Ok(new Dictionary<string, object?> { ["createdon"] = "2026-11-01T00:00:00Z" });
            }

            if (OtherReadsFail is { } code)
                return DataverseUserResponse.Fail(code == DataverseUserClientErrorCodes.RateLimited ? 429 : 401, code, "scripted fault");
            return DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "unscripted");
        }

        private static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body));
    }

    // ── the host ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed class BearerAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "SignalClaimContractTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.ContainsKey("Authorization"))
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity([new Claim("oid", "c0250000-0000-4000-8000-0000000000d1"), new Claim("tid", "c0250000-0000-4000-8000-0000000000d2")], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }

    /// <summary>
    /// The claim path of the capability only reads the Signal (SignalCoreRecordAccess) and calls the claim handlers; its other
    /// collaborators (worklist, plan, describer, suppression, commit, privilege) are never reached by this route, so they are
    /// placeholders, as <c>SignalRoutesContractBaselineTests</c> does for the worklist reader it never calls.
    /// </summary>
    private static DecisionCapability Capability(SignalSide side, IntakeApprovalService service)
    {
        static T Unused<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var access = new SignalCoreRecordAccess(side.User.Object, side.Entities.Object, new Mock<IIdentityNormalizationService>().Object, NullLogger<SignalCoreRecordAccess>.Instance);
        return new DecisionCapability(
            Unused<SignalReadService>(), access, Unused<DecisionPlanService>(), Unused<RuleBodyDescriber>(), Unused<SignalSuppressionService>(),
            side.User.Object, NullLogger<SignalSuppressionService>.Instance, Unused<DecisionCommitService>(), Unused<WorkItemPrivilege>(),
            claimHandlers: [new IntakeWorkItemClaimHandler(service, new Microsoft.AspNetCore.Http.HttpContextAccessor(), NullLogger<IntakeWorkItemClaimHandler>.Instance)]);
    }

    private static async Task<WebApplication> HostAsync(SignalSide side, IntakeApprovalService service)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = BearerAuthHandler.SchemeName;
                o.DefaultChallengeScheme = BearerAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, BearerAuthHandler>(BearerAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(opt => opt.AddPolicy("dataverse-query", _ => RateLimitPartition.GetNoLimiter("dataverse-query-test")));
        builder.Services.AddSingleton<IDecisionCapability>(Capability(side, service));
        builder.WebHost.UseTestServer();

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapSignalClaimEndpoints();
        await app.StartAsync();
        return app;
    }

    /// <summary>What the route answered: the golden-contract observation, plus the response header names (the uniform 404 must not
    /// differ by header either).</summary>
    private sealed record Answer(GoldenContract.Observed Observed, IReadOnlyList<string> HeaderNames)
    {
        public int Status => Observed.Status;

        public string? ReasonCode => JsonDocument.Parse(Observed.Body).RootElement.TryGetProperty("reasonCode", out var code) ? code.GetString() : null;
    }

    private static async Task<Answer> SendAsync(HttpClient client, Caller? caller, Guid signal, string? suffix = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ClaimPath(signal) + suffix);
        if (caller is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        using var response = await client.SendAsync(request);
        var names = response.Headers.Select(h => h.Key).Concat(response.Content.Headers.Select(h => h.Key))
            .Where(n => !string.Equals(n, "Date", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return new Answer(await GoldenContract.ObserveAsync(response), names);
    }

    private static async Task<Answer> ClaimAsync(IntakeApprovalTestBed bed, Caller? caller, SignalSide? side = null, Guid? signal = null, IntakeApprovalService? service = null)
    {
        await using var app = await HostAsync(side ?? new SignalSide(), service ?? bed.Service());
        using var client = app.GetTestClient();
        return await SendAsync(client, caller, signal ?? Signal);
    }

    private static void Verify(string caseName, Answer answer, int status, string? reasonCode = null)
    {
        answer.Status.Should().Be(status, answer.Observed.Body);
        if (reasonCode is not null)
            answer.ReasonCode.Should().Be(reasonCode, answer.Observed.Body);
        GoldenContract.AssertMatches(caseName, answer.Observed);
    }

    /// <summary>Exactly the unknown-Signal 404: status, Content-Type, body (bar the per-request ids) and header names.</summary>
    private static void ShouldBeTheUniform404(Answer answer, Answer unknown, string because)
    {
        answer.Status.Should().Be(404, because + " " + answer.Observed.Body);
        answer.Observed.ContentType.Should().Be(unknown.Observed.ContentType, because);
        GoldenContract.Normalize(answer.Observed.Body, false).Should().Be(GoldenContract.Normalize(unknown.Observed.Body, false), because);
        answer.HeaderNames.Should().Equal(unknown.HeaderNames, because);
    }

    // ── 200 ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_200_AnOwningTeamMember_ClaimsTheSignalsOwnRequest_AndOnlyTheClaimerColumnIsWritten()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var before = bed.Run.Dataverse.Writes.Count;
        var side = new SignalSide();

        var answer = await ClaimAsync(bed, Alice, side);

        Verify("claim.200.claimed", answer, 200);
        var body = JsonDocument.Parse(answer.Observed.Body).RootElement;
        body.GetProperty("signalId").GetGuid().Should().Be(Signal);
        body.GetProperty("claim").GetProperty("state").GetString().Should().Be(WorkItemClaimStates.Mine);
        bed.ClaimedBy().Should().Be(Alice.ContactId);
        // uac-r2 (e): a claim grants nothing; no access-ledger row, no share; one write of the claimer column.
        var writes = bed.WritesSince(before);
        writes.Should().ContainSingle().Which.Entity.Should().Be(IntakeRunStore.RequestEntity);
        writes.Single().Fields.Keys.Should().Equal(IntakeRunStore.RequestClaimedBy);
        bed.Run.Dataverse.Mock.Verify(d => d.CreateAsync(It.Is<Entity>(e => e.LogicalName != IntakeRunStore.RunEntity), It.IsAny<CancellationToken>()), Times.Never);
        bed.Run.Enqueued.Should().BeEmpty("no job (a grant or anything else) is queued by a claim");
        // Nor as the caller: the Signal-side caller client only reads (a share would be a POST of GrantAccess as the caller).
        side.User.Verify(u => u.PostAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        side.User.Verify(u => u.PostAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        side.User.Verify(u => u.PatchAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        side.User.Verify(u => u.DeleteAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Claim_200_ATriageItem_IsClaimedTheSameWay()
    {
        var bed = await new IntakeApprovalTestBed().NeedsTriageAsync();

        var answer = await ClaimAsync(bed, Alice);

        answer.Status.Should().Be(200, answer.Observed.Body);
        bed.ClaimedBy().Should().Be(Alice.ContactId);
    }

    [Fact]
    public async Task Claim_TheClaimerClaimsAgain_Is200_AndWritesNothing()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Alice.ContactId);
        var before = bed.Run.Dataverse.Writes.Count;

        var answer = await ClaimAsync(bed, Alice);

        answer.Status.Should().Be(200, answer.Observed.Body);
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task Claim_TheClientCannotNameTheRequest_AQueryOrBodyIdIsIgnored()
    {
        // uac-r2 pin (identity): the request id comes only from the Signal's own core link. A request id in the query or the body is not read.
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        await using var app = await HostAsync(new SignalSide(), bed.Service());
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, ClaimPath(Signal) + "?requestId=" + UnknownSignal)
        {
            Content = new StringContent("{\"requestId\":\"" + UnknownSignal + "\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Alice.Token);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        bed.ClaimedBy().Should().Be(Alice.ContactId, "the Signal's own request was claimed");
    }

    // ── 401 / 403 ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_401_Anonymous_AndNothingIsWritten()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var before = bed.Run.Dataverse.Writes.Count;

        Verify("claim.401.anonymous", await ClaimAsync(bed, caller: null), 401);
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task Claim_403_CallerUnresolved_IsTheSignalRoutesSingle403()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();

        Verify("claim.403.caller-unresolved", await ClaimAsync(bed, Alice, new SignalSide { CallerUnresolved = true }), 403,
            "sdap.access.deny.caller_unresolved");
        bed.ClaimedBy().Should().BeNull();
    }

    [Fact]
    public async Task Claim_403_NotInTheOwningTeam_AndNothingIsWritten()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Teams[Alice.UserId] = [OtherTeamId];
        var before = bed.Run.Dataverse.Writes.Count;

        Verify("claim.403.forbidden", await ClaimAsync(bed, Alice), 403, IntakeWorkItemClaimHandler.ForbiddenCode);
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Theory]
    [InlineData("none")]
    [InlineData("several")]
    [InlineData("represents-others")]
    public async Task Claim_403_NotExactlyOneLinkedContact_AndNothingIsWritten(string contact)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Contacts[Alice.UserId] = contact switch
        {
            "none" => new UserContactResolution(UserContactStatus.None, null, false, null, null),
            "several" => new UserContactResolution(UserContactStatus.Several, null, false, null, null),
            _ => new UserContactResolution(UserContactStatus.One, Alice.ContactId, true, null, null),
        };
        var before = bed.Run.Dataverse.Writes.Count;

        var answer = await ClaimAsync(bed, Alice);

        answer.Status.Should().Be(403, answer.Observed.Body);
        answer.ReasonCode.Should().Be(IntakeWorkItemClaimHandler.ForbiddenCode);
        bed.WritesSince(before).Should().BeEmpty();
    }

    // ── 404: every record-check failure is the unknown-id answer ───────────────────────────────────────────────────────────

    public static TheoryData<string> RecordCheckFailures() => new()
    {
        "signal-unreadable", "core-unreadable-to-signal-access", "request-unreadable", "request-read-without-write", "request-write-without-read",
        "request-probe-fault", "core-table-is-not-intake", "do-lane-signal", "request-not-an-intake-request",
        // uac-r2 F4: a readable Do-lane Signal whose "mine" check would fault or not resolve the caller is still the uniform 404:
        // the claim route asks only readability (enforceDoLaneMine false), and a non-Decide lane has no claim handler.
        "do-lane-mine-read-throttled", "do-lane-mine-caller-unresolved",
    };

    [Theory]
    [MemberData(nameof(RecordCheckFailures))]
    public async Task Claim_404_EveryRecordCheckFailure_IsExactlyTheUnknownSignal404_AndNothingIsWritten(string failure)
    {
        var unknownBed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var unknown = await ClaimAsync(unknownBed, Alice, signal: UnknownSignal);
        Verify("claim.404.uniform", unknown, 404, "sdap.access.deny.record_unavailable");

        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var side = new SignalSide();
        switch (failure)
        {
            case "signal-unreadable": side.SignalUnreadable = true; break;
            case "core-unreadable-to-signal-access": side.CoreUnreadable = true; break;
            case "request-unreadable": bed.Rights[Alice.Token] = AccessRights.None; break;
            case "request-read-without-write": bed.Rights[Alice.Token] = AccessRights.Read; break;
            case "request-write-without-read": bed.Rights[Alice.Token] = AccessRights.Write; break;
            case "request-probe-fault": bed.RightsFault.Add(Alice.Token); break;
            case "core-table-is-not-intake": side.CoreType = MatterType; side.CoreId = Matter; break;
            case "do-lane-signal": side.Lane = DecisionLane.Do; break;
            case "do-lane-mine-read-throttled": side.Lane = DecisionLane.Do; side.SubjectIsTodo = true; side.OtherReadsFail = DataverseUserClientErrorCodes.RateLimited; break;
            case "do-lane-mine-caller-unresolved": side.Lane = DecisionLane.Do; side.SubjectIsTodo = true; side.OtherReadsFail = DataverseUserClientErrorCodes.UserContextRequired; break;
            case "request-not-an-intake-request": bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null); break;
        }

        var before = bed.Run.Dataverse.Writes.Count;
        var answer = await ClaimAsync(bed, Alice, side);

        ShouldBeTheUniform404(answer, unknown, failure + " must not be told apart from an unknown Signal");
        bed.WritesSince(before).Should().BeEmpty();
        bed.ClaimedBy().Should().BeNull();
    }

    // ── 409 ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_409_SomeoneElsesClaim_IsAlreadyClaimed_AndTheClaimStays()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetClaimer(Bob.ContactId);

        Verify("claim.409.already-claimed", await ClaimAsync(bed, Alice), 409, IntakeWorkItemClaimHandler.AlreadyClaimedCode);
        bed.ClaimedBy().Should().Be(Bob.ContactId);
    }

    [Fact]
    public async Task Claim_409_NotWaitingForADecision_IsWrongState_WithTheNeutralFixedText()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.SetRequestColumn(IntakeRunStore.RequestIntakeStage, new OptionSetValue(IntakeRequestStages.InReview));
        var before = bed.Run.Dataverse.Writes.Count;

        var answer = await ClaimAsync(bed, Alice);

        Verify("claim.409.wrong-state", answer, 409, IntakeWorkItemClaimHandler.WrongStateCode);
        JsonDocument.Parse(answer.Observed.Body).RootElement.GetProperty("detail").GetString().Should().Be("The request is not waiting for approval or triage.");
        bed.WritesSince(before).Should().BeEmpty();
    }

    [Fact]
    public async Task Claim_TwoAtOnce_ExactlyOne409_AndOneClaimerWins()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        // Both claims read the request (same row version) before either writes.
        var arrived = 0;
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bed.Run.Dataverse.RunReadGate = async () =>
        {
            if (Interlocked.Increment(ref arrived) >= 2) bothRead.TrySetResult();
            await bothRead.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };
        await using var app = await HostAsync(new SignalSide(), bed.Service());
        using var client = app.GetTestClient();

        var answers = await Task.WhenAll(
            Task.Run(() => SendAsync(client, Alice, Signal)),
            Task.Run(() => SendAsync(client, Bob, Signal)));
        bed.Run.Dataverse.RunReadGate = null;

        answers.Select(a => a.Status).Should().BeEquivalentTo(new[] { 200, 409 });
        answers.Single(a => a.Status == 409).ReasonCode.Should().Be(IntakeWorkItemClaimHandler.AlreadyClaimedCode);
        bed.ClaimedBy().Should().Be(answers[0].Status == 200 ? Alice.ContactId : Bob.ContactId);
        bed.Run.Dataverse.Writes.Count(w => w.Entity == IntakeRunStore.RequestEntity && w.Fields.ContainsKey(IntakeRunStore.RequestClaimedBy))
            .Should().Be(1, "the losing write was conditional on the version both read");
    }

    // ── 503 ────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Claim_503_HarnessSwitchedOff_OnlyForACallerWhoPassesTheRecordChecks()
    {
        var off = new IntakePipelineOptions { Harnesses = { ["nda"] = false } };

        var member = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        member.Run.Options.CurrentValue = off;
        var before = member.Run.Dataverse.Writes.Count;
        Verify("claim.503.disabled", await ClaimAsync(member, Alice), 503, IntakeWorkItemClaimHandler.DisabledCode);
        member.WritesSince(before).Should().BeEmpty();

        // The switch never answers before the record checks: a caller without Write still gets the uniform 404, an outsider the 403.
        var readOnly = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        readOnly.Run.Options.CurrentValue = off;
        readOnly.Rights[Alice.Token] = AccessRights.Read;
        (await ClaimAsync(readOnly, Alice)).Status.Should().Be(404);

        var unreadableSignal = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        unreadableSignal.Run.Options.CurrentValue = off;
        (await ClaimAsync(unreadableSignal, Alice, new SignalSide { SignalUnreadable = true })).Status.Should().Be(404);

        var outsider = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        outsider.Run.Options.CurrentValue = off;
        outsider.Teams[Alice.UserId] = [OtherTeamId];
        (await ClaimAsync(outsider, Alice)).Status.Should().Be(403);
    }

    [Fact]
    public async Task Claim_503_TheClaimWriteFaults_IsUnavailable_NotA500()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Dataverse.Mock.Setup(s => s.UpdateIfRowVersionMatchesAsync(IntakeRunStore.RequestEntity, It.IsAny<Guid>(), It.IsAny<string>(),
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse is unavailable"));

        Verify("claim.503.unavailable", await ClaimAsync(bed, Alice), 503, IntakeWorkItemClaimHandler.UnavailableCode);
        bed.ClaimedBy().Should().BeNull();
    }

    [Fact]
    public async Task Claim_TheServiceThrows_Is503Unavailable_NotA500()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var service = bed.ServiceMock();
        service.Setup(s => s.ClaimAsync(It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));

        var answer = await ClaimAsync(bed, Alice, service: service.Object);

        answer.Status.Should().Be(503, answer.Observed.Body);
        answer.ReasonCode.Should().Be(IntakeWorkItemClaimHandler.UnavailableCode);
    }

    [Fact]
    public async Task Claim_ASignalTheRouteRefuses_NeverReachesTheClaimChain()
    {
        // The Signal is authorized first (uac-r2 pin 1): an unreadable Signal, or one on a table with no handler, never asks the service.
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var service = bed.ServiceMock();

        (await ClaimAsync(bed, Alice, new SignalSide { SignalUnreadable = true }, service: service.Object)).Status.Should().Be(404);
        (await ClaimAsync(bed, Alice, new SignalSide { CoreType = MatterType, CoreId = Matter }, service: service.Object)).Status.Should().Be(404);

        service.Verify(s => s.ClaimAsync(It.IsAny<Microsoft.AspNetCore.Http.HttpContext>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never());
    }
}
