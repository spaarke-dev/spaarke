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
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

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

    public void Reset(OnboardingCapabilityDecision decision, OnboardingApprovalResult? result = null)
    {
        Decision = decision;
        Result = result ?? new OnboardingApprovalResult(OnboardingApprovalOutcome.Approved, null, "Approved.", Guid.NewGuid(), Guid.NewGuid());
        Calls.Clear();
        Decisions = 0;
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
                authority.Setup(a => a.DecideAsync(It.IsAny<string?>(), OnboardingCapability.ApproveBatch, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() =>
                    {
                        Decisions++;
                        return Decision;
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
/// without a token, one 403 for every capability refusal, 400 for a malformed body, the outcome to status and code map (ADR-019:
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

    // ── 401 / 403 ─────────────────────────────────────────────────────────────────────────────────────────────────────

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
        OnboardingCapabilityReason.NotAMember,
        OnboardingCapabilityReason.ReadFault,
        OnboardingCapabilityReason.Timeout,
        OnboardingCapabilityReason.TeamUnresolved,
        OnboardingCapabilityReason.CallerUnresolved,
    };

    [Theory(DisplayName = "036c must-fire: every capability refusal is one 403 ONBOARDING_CAPABILITY_REQUIRED and the approval never runs")]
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

    [Fact(DisplayName = "036c must-fire: a refused caller gets the same 403 for a batch that does not exist (the route reveals nothing)")]
    public async Task ARefusal_IsTheSameForAnyBatch()
    {
        _fixture.Reset(new OnboardingCapabilityDecision(Caller, OnboardingCapabilityReason.NotAMember));
        using var client = _fixture.CreateNonAdminClient();

        var (a, bodyA) = await PostAsync(client, Body());
        var (b, bodyB) = await PostAsync(client, Body(), Guid.NewGuid());

        a.Should().Be(b);
        bodyA.GetProperty("detail").GetString().Should().Be(bodyB.GetProperty("detail").GetString());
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
