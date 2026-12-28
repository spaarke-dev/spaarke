using System.Net;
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
using Sprk.Bff.Api.Api.Admin;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The real BFF host for the task 048 routes: the real route mapping, the real authenticated group and the real
/// <see cref="ImportBatchAuthorizationFilter"/>, with the capability decision and <see cref="OnboardingBatchCreateService"/> doubled
/// (their own tests are <c>OnboardingBatchCreateAuthTests</c> and <c>OnboardingBatchCreateServiceTests</c>).
/// </summary>
public sealed class OnboardingBatchHostFixture : AdminJobsTestFixture
{
    public OnboardingCapabilityDecision Decision { get; set; } = new(null, OnboardingCapabilityReason.NotAMember);

    public OnboardingBatchCreateResult CreateResult { get; set; } = new(OnboardingBatchCreateOutcome.Created, Guid.Empty, ImportBatchStatus.Draft);

    public OnboardingPolicyRequestResult PolicyResult { get; set; } = new(OnboardingPolicyRequestOutcome.Stored, ImportBatchStatus.Draft);

    public List<(OnboardingBatchCreateInput Input, Guid Person)> Creates { get; } = [];

    public List<(Guid Batch, string Request, Guid Person)> PolicyCalls { get; } = [];

    public OnboardingFallbackTeamResult FallbackTeamResult { get; set; } = new(OnboardingFallbackTeamOutcome.Unavailable, null);

    public List<(Guid Batch, Guid? Team, Guid Person)> FallbackTeamCalls { get; } = [];

    public List<Guid?> DecidedBatches { get; } = [];

    public void Reset(OnboardingCapabilityDecision decision)
    {
        Decision = decision;
        CreateResult = new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.Created, Guid.NewGuid(), ImportBatchStatus.Draft);
        PolicyResult = new OnboardingPolicyRequestResult(OnboardingPolicyRequestOutcome.Stored, ImportBatchStatus.Draft);
        FallbackTeamResult = new OnboardingFallbackTeamResult(OnboardingFallbackTeamOutcome.Unavailable, null);
        FallbackTeamCalls.Clear();
        Creates.Clear();
        PolicyCalls.Clear();
        DecidedBatches.Clear();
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
                authority.Setup(a => a.DecideAsync(It.IsAny<string?>(), OnboardingCapability.OperateBatch, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() =>
                    {
                        DecidedBatches.Add(null);
                        return Decision;
                    });
                authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), OnboardingCapability.OperateBatch, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((string? _, OnboardingCapability _, Guid batch, CancellationToken _) =>
                    {
                        DecidedBatches.Add(batch);
                        return Decision;
                    });
                return authority.Object;
            });

            services.RemoveAll<OnboardingBatchCreateService>();
            services.AddScoped(_ =>
            {
                var batches = new Mock<OnboardingBatchCreateService>(MockBehavior.Strict);
                batches.Setup(s => s.CreateAsync(It.IsAny<OnboardingBatchCreateInput>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((OnboardingBatchCreateInput input, Guid person, CancellationToken _) =>
                    {
                        Creates.Add((input, person));
                        return CreateResult;
                    });
                batches.Setup(s => s.SetTriggerPolicyRequestAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid batch, string request, Guid person, CancellationToken _) =>
                    {
                        PolicyCalls.Add((batch, request, person));
                        return PolicyResult;
                    });
                batches.Setup(s => s.SetFallbackTeamAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid batch, Guid? team, Guid person, CancellationToken _) =>
                    {
                        FallbackTeamCalls.Add((batch, team, person));
                        return FallbackTeamResult;
                    });
                return batches.Object;
            });
        });
    }
}

/// <summary>
/// The wire contract of <c>POST /api/admin/onboarding/batches</c>, <c>PUT /api/admin/onboarding/batches/{batchId}/trigger-policy</c>
/// (spaarke-data-onboarding-r1 task 048) and <c>PUT /api/admin/onboarding/batches/{batchId}/fallback-team</c> (task 035): 401 without a token; 403 for a create refusal; one 404 for a batch the caller may not operate;
/// 400 naming the field for a malformed body; the outcome to status and code map (ADR-019); and the person taken from the filter's
/// resolved caller, never the body.
/// </summary>
public sealed class OnboardingBatchCreateContractTests : IClassFixture<OnboardingBatchHostFixture>
{
    private const string CreateRoute = "/api/admin/onboarding/batches";
    private static readonly Guid Batch = Guid.Parse("00480000-0000-4000-8000-0000000000b1");
    private static readonly Guid Caller = Guid.Parse("00480000-0000-4000-8000-0000000000a1");
    private static readonly OnboardingCapabilityDecision Granted = new(Caller, OnboardingCapabilityReason.Granted);
    private static string PolicyRoute(Guid batch) => $"/api/admin/onboarding/batches/{batch}/trigger-policy";

    private readonly OnboardingBatchHostFixture _fixture;

    public OnboardingBatchCreateContractTests(OnboardingBatchHostFixture fixture) => _fixture = fixture;

    private static Dictionary<string, object?> CreateBody() => new()
    {
        ["name"] = "Acme main load 1",
        ["customerId"] = "acme",
        ["sourceSystem"] = "legacy-pm",
        ["kind"] = "Main",
        ["cutoverDate"] = "2027-01-15",
        ["triggerPolicyRequest"] = new Dictionary<string, object?> { ["preset"] = "initial-import", ["recordCutoff"] = "2026-12-01" },
    };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string route, object? body)
    {
        using var request = new HttpRequestMessage(method, route)
        {
            Content = new StringContent(body is string raw ? raw : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> CreateAsync(HttpClient client, object? body) =>
        SendAsync(client, HttpMethod.Post, CreateRoute, body);

    private static Task<(HttpStatusCode Status, JsonElement Body)> PutPolicyAsync(HttpClient client, object? body, Guid? batch = null) =>
        SendAsync(client, HttpMethod.Put, PolicyRoute(batch ?? Batch), body);

    // ── 401 / 403 / 404 ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "048: no token is 401 on both routes; nothing is decided and nothing runs")]
    public async Task NoToken_Is401()
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateUnauthenticatedClient();

        (await CreateAsync(client, CreateBody())).Status.Should().Be(HttpStatusCode.Unauthorized);
        (await PutPolicyAsync(client, new { preset = "delta" })).Status.Should().Be(HttpStatusCode.Unauthorized);
        _fixture.DecidedBatches.Should().BeEmpty();
        _fixture.Creates.Should().BeEmpty();
        _fixture.PolicyCalls.Should().BeEmpty();
    }

    [Theory(DisplayName = "048 must-fire: every create refusal is one 403 ONBOARDING_CAPABILITY_REQUIRED and nothing is created")]
    [InlineData(OnboardingCapabilityReason.NotAMember)]
    [InlineData(OnboardingCapabilityReason.CallerUnresolved)]
    [InlineData(OnboardingCapabilityReason.TeamUnresolved)]
    [InlineData(OnboardingCapabilityReason.ReadFault)]
    [InlineData(OnboardingCapabilityReason.Timeout)]
    public async Task Create_ARefusal_Is403(OnboardingCapabilityReason reason)
    {
        _fixture.Reset(new OnboardingCapabilityDecision(reason == OnboardingCapabilityReason.CallerUnresolved ? null : Caller, reason));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await CreateAsync(client, CreateBody());

        status.Should().Be(HttpStatusCode.Forbidden);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchAuthorizationFilter.CapabilityRequiredCode);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        _fixture.DecidedBatches.Should().Equal([null], "the create asks membership only");
        _fixture.Creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "048 must-fire: a PUT by a non-member, or on an unknown or foreign batch, is the same 404 and nothing is written")]
    [InlineData(OnboardingCapabilityReason.NotAMember)]
    [InlineData(OnboardingCapabilityReason.BatchUnknownOrNotOwned)]
    public async Task Put_NotOperable_IsOne404(OnboardingCapabilityReason reason)
    {
        _fixture.Reset(new OnboardingCapabilityDecision(Caller, reason));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, new { preset = "delta" });

        status.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchStore.NotFoundCode);
        body.GetProperty("detail").GetString().Should().Be(ImportBatchAuthorizationFilter.BatchNotFoundDetail);
        _fixture.DecidedBatches.Should().Equal([Batch], "the decision is asked about the batch the route names");
        _fixture.PolicyCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: a PUT refused for a fault or an unresolved team is 403, not 404")]
    public async Task Put_AFault_Is403()
    {
        _fixture.Reset(new OnboardingCapabilityDecision(Caller, OnboardingCapabilityReason.ReadFault));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, new { preset = "delta" });

        status.Should().Be(HttpStatusCode.Forbidden);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchAuthorizationFilter.CapabilityRequiredCode);
    }

    // ── Create: 201 / 200 / 409 / 503 ─────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "048: a create is 201 with the batch; the person is the resolved caller and the request is stored canonical")]
    public async Task Create_Is201_AsTheCaller()
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await CreateAsync(client, CreateBody());

        status.Should().Be(HttpStatusCode.Created);
        body.GetProperty("batchId").GetGuid().Should().Be(_fixture.CreateResult.BatchId);
        body.GetProperty("status").GetString().Should().Be("Draft");
        body.GetProperty("created").GetBoolean().Should().BeTrue();
        var (input, person) = _fixture.Creates.Should().ContainSingle().Which;
        person.Should().Be(Caller);
        input.Should().Be(new OnboardingBatchCreateInput("Acme main load 1", "acme", "legacy-pm", ImportBatchKind.Main,
            new DateOnly(2027, 1, 15), """{"preset":"initial-import","recordCutoff":"2026-12-01"}"""));
    }

    [Fact(DisplayName = "048: a repeat with equal fields is 200, created false")]
    public async Task Create_ARepeat_Is200()
    {
        _fixture.Reset(Granted);
        _fixture.CreateResult = new OnboardingBatchCreateResult(OnboardingBatchCreateOutcome.Existing, Batch, ImportBatchStatus.Staged);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await CreateAsync(client, CreateBody());

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("created").GetBoolean().Should().BeFalse();
        body.GetProperty("status").GetString().Should().Be("Staged");
    }

    [Theory(DisplayName = "048: the create's refusals map to their status and code")]
    [InlineData(OnboardingBatchCreateOutcome.Conflict, HttpStatusCode.Conflict, OnboardingAdminEndpoints.BatchExistsCode)]
    [InlineData(OnboardingBatchCreateOutcome.OwnerUnresolved, HttpStatusCode.Conflict, OnboardingAdminEndpoints.OwnerUnresolvedCode)]
    [InlineData(OnboardingBatchCreateOutcome.ApproverRoleMissing, HttpStatusCode.ServiceUnavailable, OnboardingAdminEndpoints.ApproverRoleMissingCode)]
    public async Task Create_Refusals_Map(OnboardingBatchCreateOutcome outcome, HttpStatusCode expected, string code)
    {
        _fixture.Reset(Granted);
        _fixture.CreateResult = new OnboardingBatchCreateResult(outcome, Batch, null);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await CreateAsync(client, CreateBody());

        status.Should().Be(expected);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
    }

    // ── Create: 400 naming the field ──────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, object?, string, string> InvalidCreates() => new()
    {
        { "name", "", "ONBOARDING_INVALID_REQUEST", "name" },
        { "name", " padded", "ONBOARDING_INVALID_REQUEST", "name" },
        { "name", new string('a', 201), "ONBOARDING_INVALID_REQUEST", "name" },
        { "name", "semi;colon", "ONBOARDING_INVALID_REQUEST", "name" },
        { "customerId", "Acme", "ONBOARDING_INVALID_REQUEST", "customerId" },
        { "customerId", "ab", "ONBOARDING_INVALID_REQUEST", "customerId" },
        { "sourceSystem", "Legacy PM", "ONBOARDING_INVALID_REQUEST", "sourceSystem" },
        { "kind", "Correction", "ONBOARDING_BATCH_KIND_INVALID", "kind" },
        { "kind", "main", "ONBOARDING_BATCH_KIND_INVALID", "kind" },
        { "cutoverDate", "15/01/2027", "ONBOARDING_INVALID_REQUEST", "cutoverDate" },
        { "cutoverDate", "today", "ONBOARDING_INVALID_REQUEST", "cutoverDate" },
        { "cutoverDate", "0001-01-01", "ONBOARDING_INVALID_REQUEST", "cutoverDate" },
        { "cutoverDate", "1752-12-31", "ONBOARDING_INVALID_REQUEST", "cutoverDate" },
        { "triggerPolicyRequest", new { preset = "weekly" }, "ONBOARDING_INVALID_REQUEST", "triggerPolicyRequest.preset" },
        { "triggerPolicyRequest", new { preset = "initial-import", recordCutoff = "-30d" }, "ONBOARDING_INVALID_REQUEST", "triggerPolicyRequest.recordCutoff" },
        { "triggerPolicyRequest", new { preset = "delta", recordCutoff = "2026-12-01" }, "ONBOARDING_INVALID_REQUEST", "triggerPolicyRequest.recordCutoff" },
        { "triggerPolicyRequest", new { preset = "custom", document = new { schemaVersion = 99 } }, "ONBOARDING_INVALID_REQUEST", "triggerPolicyRequest.document" },
        { "triggerPolicyRequest", null, "ONBOARDING_INVALID_REQUEST", "triggerPolicyRequest.request" },
    };

    [Theory(DisplayName = "048 must-fire: an invalid create field is 400 naming the field (never its value); nothing is created")]
    [MemberData(nameof(InvalidCreates))]
    public async Task Create_AnInvalidField_Is400(string field, object? value, string code, string named)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();
        var body = CreateBody();
        body[field] = value;

        var (status, problem) = await CreateAsync(client, body);

        status.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errorCode").GetString().Should().Be(code);
        problem.GetProperty("detail").GetString().Should().Contain(named);
        if (value is string text && text.Length > 3)
        {
            problem.GetProperty("detail").GetString().Should().NotContain(text, "a refusal never echoes the value");
        }

        _fixture.Creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "048 must-fire: a body naming a person, an owner or any other column is 400; it changes nothing")]
    [InlineData("createdByPerson")]
    [InlineData("ownerid")]
    [InlineData("sprk_createdbyperson")]
    [InlineData("triggerPolicy")]
    public async Task Create_AnUnknownProperty_Is400(string property)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();
        var body = CreateBody();
        body[property] = Guid.NewGuid();

        var (status, problem) = await CreateAsync(client, body);

        status.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errorCode").GetString().Should().Be(OnboardingBatchRequests.InvalidRequestCode);
        _fixture.Creates.Should().BeEmpty();
    }

    [Theory(DisplayName = "048 must-fire: a body that is not a JSON object is 400")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"name":"a","name":"b"}""")]
    public async Task Create_NotAnObject_Is400(string raw)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, _) = await CreateAsync(client, raw);

        status.Should().Be(HttpStatusCode.BadRequest);
        _fixture.Creates.Should().BeEmpty();
    }

    // ── PUT trigger-policy ────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<object, string> CanonicalRequests() => new()
    {
        { new { preset = "delta" }, """{"preset":"delta"}""" },
        { new { recordCutoff = "2026-12-01", preset = "initial-import" }, """{"preset":"initial-import","recordCutoff":"2026-12-01"}""" },
    };

    [Theory(DisplayName = "048: a PUT stores the canonical request as the resolved caller and answers 200 changed")]
    [MemberData(nameof(CanonicalRequests))]
    public async Task Put_StoresTheCanonicalRequest(object request, string canonical)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, request);

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("changed").GetBoolean().Should().BeTrue();
        _fixture.PolicyCalls.Should().Equal([(Batch, canonical, Caller)]);
    }

    [Fact(DisplayName = "048: a PUT on a Staged batch answers its status (Staged)")]
    public async Task Put_OnStaged_AnswersStaged()
    {
        _fixture.Reset(Granted);
        _fixture.PolicyResult = new OnboardingPolicyRequestResult(OnboardingPolicyRequestOutcome.Stored, ImportBatchStatus.Staged);
        using var client = _fixture.CreateNonAdminClient();

        var (_, body) = await PutPolicyAsync(client, new { preset = "delta" });

        body.GetProperty("status").GetString().Should().Be("Staged");
    }

    [Fact(DisplayName = "048: an equal request is 200 changed false")]
    public async Task Put_Unchanged_Is200()
    {
        _fixture.Reset(Granted);
        _fixture.PolicyResult = new OnboardingPolicyRequestResult(OnboardingPolicyRequestOutcome.Unchanged, ImportBatchStatus.Staged);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, new { preset = "delta" });

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("changed").GetBoolean().Should().BeFalse();
        body.GetProperty("status").GetString().Should().Be("Staged");
    }

    [Theory(DisplayName = "048: the PUT's refusals map to their status and code")]
    [InlineData(OnboardingPolicyRequestOutcome.CreatorOnly, HttpStatusCode.Conflict, OnboardingAdminEndpoints.PolicyChangeCreatorOnlyCode)]
    [InlineData(OnboardingPolicyRequestOutcome.WrongState, HttpStatusCode.Conflict, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData(OnboardingPolicyRequestOutcome.Changed, HttpStatusCode.Conflict, ImportBatchStore.ChangedCode)]
    [InlineData(OnboardingPolicyRequestOutcome.NotFound, HttpStatusCode.NotFound, ImportBatchStore.NotFoundCode)]
    public async Task Put_Refusals_Map(OnboardingPolicyRequestOutcome outcome, HttpStatusCode expected, string code)
    {
        _fixture.Reset(Granted);
        _fixture.PolicyResult = new OnboardingPolicyRequestResult(outcome, ImportBatchStatus.Approved);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, new { preset = "delta" });

        status.Should().Be(expected);
        body.GetProperty("errorCode").GetString().Should().Be(code);
    }

    [Theory(DisplayName = "048 must-fire: an invalid request body is 400 naming the field; nothing is stored")]
    [InlineData("""{"preset":"custom"}""", "document")]
    [InlineData("""{"preset":"initial-import"}""", "recordCutoff")]
    [InlineData("""{"preset":"delta","document":{}}""", "document")]
    [InlineData("""{"preset":"delta","person":"x"}""", "request")]
    [InlineData("""{"preset":"Delta"}""", "preset")]
    public async Task Put_AnInvalidRequest_Is400(string raw, string named)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutPolicyAsync(client, raw);

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("detail").GetString().Should().Contain(named);
        _fixture.PolicyCalls.Should().BeEmpty();
    }

    // ── PUT fallback-team (035) ───────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid Team = Guid.Parse("03500000-0000-4000-8000-0000000000a1");
    private const string TeamName = "Quillfeather Intake";

    private static Task<(HttpStatusCode Status, JsonElement Body)> PutTeamAsync(HttpClient client, object? body) =>
        SendAsync(client, HttpMethod.Put, $"/api/admin/onboarding/batches/{Batch}/fallback-team", body);

    [Fact(DisplayName = "035: the fallback team route without a token is 401; nothing is decided and nothing runs")]
    public async Task PutTeam_NoToken_Is401()
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateUnauthenticatedClient();

        (await PutTeamAsync(client, new { teamId = Team })).Status.Should().Be(HttpStatusCode.Unauthorized);
        _fixture.DecidedBatches.Should().BeEmpty();
        _fixture.FallbackTeamCalls.Should().BeEmpty();
    }

    [Theory(DisplayName = "035 must-fire: a batch the caller may not operate is the trigger policy route's 404, and every other refusal its 403")]
    [InlineData(OnboardingCapabilityReason.NotAMember, HttpStatusCode.NotFound)]
    [InlineData(OnboardingCapabilityReason.BatchUnknownOrNotOwned, HttpStatusCode.NotFound)]
    [InlineData(OnboardingCapabilityReason.CallerUnresolved, HttpStatusCode.Forbidden)]
    [InlineData(OnboardingCapabilityReason.TeamUnresolved, HttpStatusCode.Forbidden)]
    [InlineData(OnboardingCapabilityReason.ReadFault, HttpStatusCode.Forbidden)]
    [InlineData(OnboardingCapabilityReason.Timeout, HttpStatusCode.Forbidden)]
    public async Task PutTeam_ARefusedCaller_IsAnsweredAsTheTriggerPolicyRouteAnswers(OnboardingCapabilityReason reason, HttpStatusCode expected)
    {
        _fixture.Reset(new OnboardingCapabilityDecision(reason == OnboardingCapabilityReason.CallerUnresolved ? null : Caller, reason));
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutTeamAsync(client, new { teamId = Team });
        var (policyStatus, policyBody) = await PutPolicyAsync(client, new { preset = "delta" });

        status.Should().Be(expected);
        policyStatus.Should().Be(expected);
        foreach (var member in new[] { "errorCode", "detail", "title" })
            body.GetProperty(member).GetString().Should().Be(policyBody.GetProperty(member).GetString(), member);
        _fixture.DecidedBatches.Should().Equal([Batch, Batch], "the decision is asked about the batch the route names");
        _fixture.FallbackTeamCalls.Should().BeEmpty();
    }

    [Theory(DisplayName = "035: a choice is 200 with the team, its name and its people, stored as the resolved caller")]
    [InlineData(OnboardingFallbackTeamOutcome.Stored, true, 4)]
    [InlineData(OnboardingFallbackTeamOutcome.Unchanged, false, 0)]
    [InlineData(OnboardingFallbackTeamOutcome.Stored, true, null)]
    public async Task PutTeam_AChoice_Is200(OnboardingFallbackTeamOutcome outcome, bool changed, int? people)
    {
        _fixture.Reset(Granted);
        _fixture.FallbackTeamResult = new OnboardingFallbackTeamResult(outcome, ImportBatchStatus.Staged, Team, TeamName, people);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutTeamAsync(client, new { teamId = Team });

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("batchId").GetGuid().Should().Be(Batch);
        body.GetProperty("status").GetString().Should().Be("Staged");
        body.GetProperty("changed").GetBoolean().Should().Be(changed);
        body.GetProperty("teamId").GetGuid().Should().Be(Team);
        body.GetProperty("teamName").GetString().Should().Be(TeamName);
        if (people is { } known)
            body.GetProperty("enabledPeople").GetInt32().Should().Be(known);
        else
            ShouldBeNull(body, "enabledPeople");
        _fixture.FallbackTeamCalls.Should().Equal([(Batch, Team, Caller)]);
    }

    [Fact(DisplayName = "035: null clears the team, as the resolved caller; the answer states none")]
    public async Task PutTeam_Null_Clears()
    {
        _fixture.Reset(Granted);
        _fixture.FallbackTeamResult = new OnboardingFallbackTeamResult(OnboardingFallbackTeamOutcome.Stored, ImportBatchStatus.Staged);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutTeamAsync(client, """{"teamId":null}""");

        status.Should().Be(HttpStatusCode.OK);
        body.GetProperty("changed").GetBoolean().Should().BeTrue();
        foreach (var member in new[] { "teamId", "teamName", "enabledPeople" })
            ShouldBeNull(body, member);
        _fixture.FallbackTeamCalls.Should().Equal([(Batch, null, Caller)]);
    }

    /// <summary>Null, or left out as the host's JSON settings leave a null out.</summary>
    private static void ShouldBeNull(JsonElement body, string member) =>
        (!body.TryGetProperty(member, out var value) || value.ValueKind == JsonValueKind.Null).Should().BeTrue(member);

    [Theory(DisplayName = "035: the refusals map to their status and code, and no refusal names a rule or the team")]
    [InlineData(OnboardingFallbackTeamOutcome.WrongState, HttpStatusCode.Conflict, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData(OnboardingFallbackTeamOutcome.TeamNotAllowed, HttpStatusCode.Conflict, "ONBOARDING_FALLBACK_TEAM_NOT_ALLOWED")]
    [InlineData(OnboardingFallbackTeamOutcome.Changed, HttpStatusCode.Conflict, "ONBOARDING_BATCH_CHANGED")]
    [InlineData(OnboardingFallbackTeamOutcome.NotFound, HttpStatusCode.NotFound, "ONBOARDING_BATCH_NOT_FOUND")]
    [InlineData(OnboardingFallbackTeamOutcome.Unavailable, HttpStatusCode.ServiceUnavailable, "ONBOARDING_FALLBACK_TEAM_UNAVAILABLE")]
    public async Task PutTeam_Refusals_Map(OnboardingFallbackTeamOutcome outcome, HttpStatusCode expected, string code)
    {
        _fixture.Reset(Granted);
        _fixture.FallbackTeamResult = new OnboardingFallbackTeamResult(outcome, ImportBatchStatus.Staged);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutTeamAsync(client, new { teamId = Team });

        status.Should().Be(expected);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("detail").GetString().Should().NotContain(Team.ToString()).And.NotContainAny("Ontology", "Collaborators", "Secure", "Direct");
    }

    [Theory(DisplayName = "035 must-fire: a body that does not say what to store is 400 naming the field; nothing is stored")]
    [InlineData("""{}""", "teamId")]
    [InlineData("""{"teamId":"00000000-0000-0000-0000-000000000000"}""", "teamId")]
    [InlineData("""{"teamId":"Quill"}""", "teamId")]
    [InlineData("""{"teamId":null,"chosenBy":"x"}""", "body")]
    [InlineData("{", "body")]
    [InlineData("", "body")]
    public async Task PutTeam_AnInvalidBody_Is400(string raw, string named)
    {
        _fixture.Reset(Granted);
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await PutTeamAsync(client, raw);

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errorCode").GetString().Should().Be(OnboardingBatchRequests.InvalidRequestCode);
        body.GetProperty("detail").GetString().Should().Contain(named).And.NotContain("Quill");
        _fixture.FallbackTeamCalls.Should().BeEmpty();
    }
}
