using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The real BFF host for the onboarding admin routes (spaarke-data-onboarding-r1 task 036c): the real route mapping, the real authenticated
/// group and the real <see cref="ImportBatchAuthorizationFilter"/>, with the capability decision and the approval service doubled (their
/// own tests are <c>OnboardingApproveAuthTests</c> and <c>OnboardingApprovalServiceTests</c>).
/// </summary>
public sealed class OnboardingAdminHostFixture : AdminJobsTestFixture
{
    public OnboardingCapabilityDecision Decision { get; set; } = new(null, OnboardingCapabilityReason.NotAMember);

    public OnboardingApprovalResult Result { get; set; } = new(OnboardingApprovalOutcome.Approved, null, "Approved.");

    public List<(Guid Batch, OnboardingApprovalInput Input, Guid Approver, string? Token)> Calls { get; } = [];

    public int Decisions { get; set; }

    /// <summary>The batches the filter asked the capability on.</summary>
    public List<Guid> BatchesAsked { get; } = [];

    /// <summary>When set, the REAL capability decision answers instead of <see cref="Decision"/>.</summary>
    public OnboardingCapabilityAuthority? RealAuthority { get; set; }

    public void Reset(OnboardingCapabilityDecision decision, OnboardingApprovalResult? result = null)
    {
        Decision = decision;
        Result = result ?? new OnboardingApprovalResult(OnboardingApprovalOutcome.Approved, null, "Approved.", Guid.NewGuid(), Guid.NewGuid());
        Calls.Clear();
        Decisions = 0;
        BatchesAsked.Clear();
        RealAuthority = null;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<OnboardingCapabilityAuthority>();
            services.AddScoped(_ =>
            {
                var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict, new RecordingRightsProbe(),
                    Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
                // Strict: the approve route asks the capability ON the batch; a decision that names no batch is not answered.
                authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), OnboardingCapability.ApproveBatch, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .Returns((string? token, OnboardingCapability capability, Guid batch, CancellationToken ct) =>
                    {
                        Decisions++;
                        BatchesAsked.Add(batch);
                        return RealAuthority is { } real ? real.DecideForBatchAsync(token, capability, batch, ct) : Task.FromResult(Decision);
                    });
                return authority.Object;
            });

            services.RemoveAll<OnboardingApprovalService>();
            services.AddScoped(_ =>
            {
                var approvals = new Mock<OnboardingApprovalService>(MockBehavior.Strict);
                approvals.Setup(s => s.ApproveAsync(
                        It.IsAny<Guid>(), It.IsAny<OnboardingApprovalInput>(), It.IsAny<Guid>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid batch, OnboardingApprovalInput input, Guid approver, string? token, CancellationToken _) =>
                    {
                        Calls.Add((batch, input, approver, token));
                        return Result;
                    });
                return approvals.Object;
            });
        });
    }
}

/// <summary>
/// The wire contract of <c>POST /api/admin/onboarding/batches/{batchId}/approve</c> (spaarke-data-onboarding-r1 task 036c, FR-03): 401
/// without a token, one 404 for a caller who may not approve the batch (not a member, an unknown batch, a batch another team owns), one
/// 403 for every other capability refusal, 400 for a malformed body, the outcome to status and code map (ADR-019:
/// ProblemDetails with <c>errorCode</c> and <c>correlationId</c>), and the approver taken from the filter's resolved caller (item g).
/// </summary>
public sealed class OnboardingAdminEndpointsContractTests : IClassFixture<OnboardingAdminHostFixture>
{
    private static readonly Guid Batch = Guid.Parse("0036c000-0000-4000-8000-0000000000b1");
    private static readonly Guid Caller = Guid.Parse("0036c000-0000-4000-8000-0000000000a1");
    private static readonly Guid SomeoneElse = Guid.Parse("0036c000-0000-4000-8000-0000000000a2");
    private static readonly string ReportHash = new('a', 64);
    private static readonly string PolicyHash = new('b', 64);
    private static string Route(Guid batch) => $"/api/admin/onboarding/batches/{batch}/approve";

    private readonly OnboardingAdminHostFixture _fixture;

    public OnboardingAdminEndpointsContractTests(OnboardingAdminHostFixture fixture) => _fixture = fixture;

    private static readonly OnboardingCapabilityDecision Granted = new(Caller, OnboardingCapabilityReason.Granted);

    private static object Body(string? reportHash = null, int? mappingVersion = 3, string? policyHash = null) =>
        new { reportHash = reportHash ?? ReportHash, mappingVersion, triggerPolicyHash = policyHash ?? PolicyHash };

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(HttpClient client, object? body, Guid? batch = null)
    {
        using var response = await client.PostAsync(Route(batch ?? Batch),
            new StringContent(body is string raw ? raw : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    // ── 401 / 403 / 404 ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c: no token is 401; the capability is not asked and nothing runs")]
    public async Task NoToken_Is401()
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateUnauthenticatedClient();

        var (status, _) = await PostAsync(client, Body());

        status.Should().Be(HttpStatusCode.Unauthorized);
        _fixture.Decisions.Should().Be(0);
        _fixture.Calls.Should().BeEmpty();
    }

    public static TheoryData<OnboardingCapabilityReason> Refusals() => new()
    {
        OnboardingCapabilityReason.ReadFault,
        OnboardingCapabilityReason.Timeout,
        OnboardingCapabilityReason.TeamUnresolved,
        OnboardingCapabilityReason.CallerUnresolved,
    };

    [Theory(DisplayName = "036c must-fire: every capability refusal except the 404 ones is one 403 ONBOARDING_CAPABILITY_REQUIRED and the approval never runs")]
    [MemberData(nameof(Refusals))]
    public async Task ARefusal_Is403_AndNothingRuns(OnboardingCapabilityReason reason)
    {
        _fixture.Reset(new OnboardingCapabilityDecision(reason == OnboardingCapabilityReason.CallerUnresolved ? null : Caller, reason));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PostAsync(client, Body());

        status.Should().Be(HttpStatusCode.Forbidden);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchAuthorizationFilter.CapabilityRequiredCode);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("detail").GetString().Should().Be("You are not allowed to do this onboarding action.");
        _fixture.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "036c must-fire: a non-member gets the same 404 as an unknown or foreign batch (the route reveals nothing) and the approval never runs")]
    public async Task ACallerWhoMayNotApproveTheBatch_IsOne404()
    {
        var answers = new List<(HttpStatusCode Status, string? Code, string? Detail)>();
        foreach (var reason in new[] { OnboardingCapabilityReason.NotAMember, OnboardingCapabilityReason.BatchUnknownOrNotOwned })
        {
            _fixture.Reset(new OnboardingCapabilityDecision(Caller, reason));
            using var client = _fixture.CreateNonAdminClient();

            var (status, body) = await PostAsync(client, Body());

            answers.Add((status, body.GetProperty("errorCode").GetString(), body.GetProperty("detail").GetString()));
            body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
            _fixture.BatchesAsked.Should().Equal(Batch);
            _fixture.Calls.Should().BeEmpty();
        }

        answers.Distinct().Should().ContainSingle().Which.Should()
            .Be((HttpStatusCode.NotFound, ImportBatchStore.NotFoundCode, ImportBatchAuthorizationFilter.BatchNotFoundDetail));
    }

    // ── The batch's owner, decided by the REAL authority ───────────────────────────────────────────────────────────────

    private static readonly Guid ApproverTeam = Guid.Parse("0036c000-0000-4000-8000-0000000000e1");

    private sealed class MemberProbe() : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(Caller);
    }

    /// <summary>The real authority for a caller who IS a member of the approver team, over a batch whose owner read answers <paramref name="owner"/>.</summary>
    private static OnboardingCapabilityAuthority AuthorityOver(Func<EntityReference?> owner)
    {
        var directory = Directory.Standard();
        directory.WithTeam(ApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Onboarding Batch Approvers");
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => query.EntityName == "teammembership"
                ? new EntityCollection([new Entity("teammembership", Guid.NewGuid())])
                : directory.Answer(query));
        entities.Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity(ImportBatchStore.EntityName, Batch) { [ImportBatchStore.OwnerColumn] = owner() });
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ExternalAccessOptionsValidator.CustomerBusinessUnitKey] = Directory.ChildBu.ToString(),
            [ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString(),
        }).Build();
        return new OnboardingCapabilityAuthority(new MemberProbe(), entities.Object, configuration, NullLogger<OnboardingCapabilityAuthority>.Instance);
    }

    [Theory(DisplayName = "The approver team must own the batch: another team's, a user's or an owner that did not come back is the 404, an owner read that faults the 403; the approval never runs")]
    [InlineData("another team", HttpStatusCode.NotFound, ImportBatchStore.NotFoundCode)]
    [InlineData("a user", HttpStatusCode.NotFound, ImportBatchStore.NotFoundCode)]
    [InlineData("no owner in the row", HttpStatusCode.NotFound, ImportBatchStore.NotFoundCode)]
    [InlineData("a faulting read", HttpStatusCode.Forbidden, ImportBatchAuthorizationFilter.CapabilityRequiredCode)]
    public async Task ABatchTheApproverTeamDoesNotOwn_IsRefused_AndNothingRuns(string owner, HttpStatusCode expected, string code)
    {
        _fixture.Reset(Granted);
        _fixture.RealAuthority = AuthorityOver(() => owner switch
        {
            "another team" => new EntityReference("team", Guid.NewGuid()),
            "a user" => new EntityReference("systemuser", Caller),
            "no owner in the row" => null,
            _ => throw new TimeoutException("throttled"),
        });
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PostAsync(client, Body());

        status.Should().Be(expected);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        _fixture.Calls.Should().BeEmpty("nothing is read or written for a batch the approver team does not own");
    }

    [Fact(DisplayName = "The approver team owns the batch: its member approves it")]
    public async Task ABatchTheApproverTeamOwns_IsApproved()
    {
        _fixture.Reset(Granted);
        _fixture.RealAuthority = AuthorityOver(() => new EntityReference("team", ApproverTeam));
        using var client = _fixture.CreateNonAdminClient();

        var (status, _) = await PostAsync(client, Body());

        status.Should().Be(HttpStatusCode.OK);
        _fixture.Calls.Should().ContainSingle().Which.Approver.Should().Be(Caller);
    }

    // ── 200 and item (g) ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c item (g): the approver is the caller the filter resolved; a person named in the body is ignored")]
    public async Task TheApprover_IsTheResolvedCaller()
    {
        var record = Guid.NewGuid();
        var file = Guid.NewGuid();
        _fixture.Reset(Granted, new OnboardingApprovalResult(OnboardingApprovalOutcome.Approved, null, "Approved.", record, file));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PostAsync(client, new
        {
            reportHash = ReportHash,
            mappingVersion = 3,
            triggerPolicyHash = PolicyHash,
            approver = SomeoneElse,
            approverSystemUserId = SomeoneElse,
            confirmedBy = SomeoneElse,
        });

        status.Should().Be(HttpStatusCode.OK);
        var call = _fixture.Calls.Should().ContainSingle().Which;
        call.Approver.Should().Be(Caller);
        call.Batch.Should().Be(Batch);
        call.Input.Should().Be(new OnboardingApprovalInput(ReportHash, 3, PolicyHash));
        call.Token.Should().Be("user-token", "the caller's own token goes to the service for their Read on the batch");
        body.GetProperty("batchId").GetGuid().Should().Be(Batch);
        body.GetProperty("status").GetString().Should().Be("Approved");
        body.GetProperty("decisionRecordId").GetGuid().Should().Be(record);
        body.GetProperty("reportFileId").GetGuid().Should().Be(file);
        body.GetProperty("alreadyApproved").GetBoolean().Should().BeFalse();
    }

    [Fact(DisplayName = "036c: a repeat answers 200 with alreadyApproved")]
    public async Task ARepeat_Is200_AlreadyApproved()
    {
        _fixture.Reset(Granted, new OnboardingApprovalResult(OnboardingApprovalOutcome.AlreadyApproved, null, "Already approved.", Guid.NewGuid(), Guid.NewGuid()));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PostAsync(client, Body());

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("alreadyApproved").GetBoolean().Should().BeTrue();
    }

    // ── 400 ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> BadBodies() => new()
    {
        "",
        "{}",
        "{\"reportHash\":\"not-hex!\",\"mappingVersion\":3,\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}",
        "{\"reportHash\":\"" + new string('a', 64) + "\",\"mappingVersion\":-1,\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}",
        "{\"reportHash\":\"" + new string('a', 64) + "\",\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}",
        "{\"reportHash\":\"" + new string('a', 64) + "\",\"mappingVersion\":3}",
        "{\"reportHash\":\"" + new string('a', 200) + "\",\"mappingVersion\":3,\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}",
        // Review pass 1 (finding 5): a value of the wrong type is the route's own 400, not the framework's.
        "{\"mappingVersion\":\"x\"}",
        "{\"reportHash\":7,\"mappingVersion\":3,\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}",
        "not json",
    };

    [Theory(DisplayName = "036c must-fire: a malformed body is 400 and the approval never runs")]
    [MemberData(nameof(BadBodies))]
    public async Task AMalformedBody_Is400(string raw)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PostAsync(client, raw);

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errorCode").GetString().Should().Be(OnboardingApprovalService.InvalidRequestCode);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();

        _fixture.Calls.Should().BeEmpty();
    }

    public static TheoryData<string?> BadContentTypes() => new()
    {
        "text/plain",                       // review pass 2, finding 2: was the routing layer's bare 415
        "application/json; charset=bogus",  // review pass 2, finding 1: was the global 500
        null,                               // no Content-Type at all
    };

    [Theory(DisplayName = "036c must-fire: a body that is not readable JSON is this route's 400, with errorCode, and nothing runs")]
    [MemberData(nameof(BadContentTypes))]
    public async Task ABodyThatIsNotReadableJson_Is400(string? contentType)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();
        var valid = "{\"reportHash\":\"" + new string('a', 64) + "\",\"mappingVersion\":3,\"triggerPolicyHash\":\"" + new string('b', 64) + "\"}";
        using var content = new ByteArrayContent(Encoding.UTF8.GetBytes(valid));
        if (contentType is not null)
        {
            content.Headers.TryAddWithoutValidation("Content-Type", contentType);
        }

        using var response = await client.PostAsync(Route(Batch), content);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = JsonDocument.Parse(text).RootElement;
        body.GetProperty("errorCode").GetString().Should().Be(OnboardingApprovalService.InvalidRequestCode);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        _fixture.Calls.Should().BeEmpty();
    }

    // ── The outcome map ────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<OnboardingApprovalOutcome, string, int> Outcomes() => new()
    {
        { OnboardingApprovalOutcome.NotFound, ImportBatchStore.NotFoundCode, 404 },
        { OnboardingApprovalOutcome.WrongState, ImportBatchStateMachine.WrongStateCode, 409 },
        { OnboardingApprovalOutcome.Changed, ImportBatchStore.ChangedCode, 409 },
        { OnboardingApprovalOutcome.StagerUnknown, OnboardingApprovalService.StagerUnknownCode, 409 },
        { OnboardingApprovalOutcome.FourEyesRequired, OnboardingApprovalService.FourEyesRequiredCode, 403 },
        { OnboardingApprovalOutcome.FallbackTeamWithoutPeople, "ONBOARDING_FALLBACK_TEAM_WITHOUT_PEOPLE", 409 },
        { OnboardingApprovalOutcome.LastRunFailed, "ONBOARDING_LAST_STAGE_RUN_FAILED", 409 },
        { OnboardingApprovalOutcome.RunOpen, "ONBOARDING_STAGE_ALREADY_RUNNING", 409 },
        { OnboardingApprovalOutcome.RunsUnclear, "ONBOARDING_STAGE_RUNS_UNCLEAR", 409 },
        { OnboardingApprovalOutcome.Unavailable, OnboardingApprovalService.UnavailableCode, 503 },
    };

    [Theory(DisplayName = "036c: each refusal of the approval maps to its status and stable code, with a correlation id")]
    [MemberData(nameof(Outcomes))]
    public async Task EachOutcome_MapsToItsStatusAndCode(OnboardingApprovalOutcome outcome, string code, int status)
    {
        _fixture.Reset(Granted, new OnboardingApprovalResult(outcome, code, "detail"));
        using var client = _fixture.CreateNonAdminClient();

        var (actual, body) = await PostAsync(client, Body());

        ((int)actual).Should().Be(status);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact(DisplayName = "036c item (e): the 404 says only that no batch has that id, whatever the service's reason")]
    public async Task The404_RevealsNothing()
    {
        _fixture.Reset(Granted, new OnboardingApprovalResult(OnboardingApprovalOutcome.NotFound, ImportBatchStore.NotFoundCode, "caller may not read it"));
        using var client = _fixture.CreateNonAdminClient();

        var (_, body) = await PostAsync(client, Body());

        body.GetProperty("detail").GetString().Should().Be("No import batch with that id exists.");
    }
}
