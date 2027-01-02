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
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Onboarding;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Onboarding.StageStartWorld;

namespace Sprk.Bff.Api.Tests.Api.Admin;

/// <summary>
/// The real BFF host for the task 042 route: the real route, filter and start service, over one batch in memory (<see cref="StageStartWorld"/>).
/// The capability decision is a double here; <c>OnboardingStageStartAuthTests</c> puts the real authority in its place.
/// </summary>
public sealed class OnboardingStageStartHostFixture : AdminJobsTestFixture
{
    internal StageStartWorld World { get; private set; } = new();

    internal OnboardingCapabilityDecision Decision { get; set; } = new(null, OnboardingCapabilityReason.NotAMember);

    /// <summary>The authority that decides; null: <see cref="Decision"/> is the answer.</summary>
    internal Func<OnboardingCapabilityAuthority>? Authority { get; set; }

    internal StageStartWorld Reset(ImportBatchStatus? status = ImportBatchStatus.Staged)
    {
        (World, Authority, Decision) = (new StageStartWorld(status), null, new OnboardingCapabilityDecision(Caller, OnboardingCapabilityReason.Granted));
        return World;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<OnboardingCapabilityAuthority>();
            services.AddScoped(_ => Authority?.Invoke() ?? Decided());
            services.RemoveAll<OnboardingStageStartService>();
            services.AddScoped(_ => World.Service());
        });
    }

    private OnboardingCapabilityAuthority Decided()
    {
        var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict, new RecordingRightsProbe(),
            Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
        authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), OnboardingCapability.OperateBatch, Batch, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Decision);
        return authority.Object;
    }

    internal static async Task<(HttpStatusCode Status, JsonElement Body)> StartAsync(
        HttpClient client, string stage = "extract", string? body = null, Guid? batch = null, string mediaType = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/onboarding/batches/{batch ?? Batch}/stages/{stage}/start");
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, mediaType);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }
}

/// <summary>
/// The wire contract of <c>POST /api/admin/onboarding/batches/{batchId}/stages/{stage}/start</c> (spaarke-data-onboarding-r1 task 042): the
/// answer to an accepted start, the body that is taken, and the status and code of every refusal (ADR-019).
/// </summary>
public sealed class OnboardingStageStartContractTests(OnboardingStageStartHostFixture fixture) : IClassFixture<OnboardingStageStartHostFixture>
{
    [Fact(DisplayName = "042: an accepted start is 202 with the batch, the stage, the run, the execution and whether it is confirmed; nothing else")]
    public async Task AnAcceptedStart_Is202()
    {
        fixture.Reset();
        using var client = fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client);

        status.Should().Be(HttpStatusCode.Accepted);
        body.EnumerateObject().Select(p => p.Name).Should().Equal("batchId", "stage", "runId", "executionName", "startConfirmed");
        body.GetProperty("batchId").GetGuid().Should().Be(Batch);
        body.GetProperty("stage").GetString().Should().Be("extract");
        body.GetProperty("runId").GetGuid().Should().Be(ImportBatchStageRuns.RunIdFor(Batch, "extract", 1));
        body.GetProperty("executionName").GetString().Should().Be(Execution);
        body.GetProperty("startConfirmed").GetBoolean().Should().BeTrue();
    }

    [Fact(DisplayName = "042: a start that Azure took but nobody can find yet is 202, not confirmed, without an execution")]
    public async Task AStartThatIsNotFound_IsNotConfirmed()
    {
        fixture.Reset().Azure.Start = () => FakeAzure.Json(HttpStatusCode.Accepted, "");
        using var client = fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client);

        status.Should().Be(HttpStatusCode.Accepted);
        body.GetProperty("startConfirmed").GetBoolean().Should().BeFalse();
        body.GetProperty("executionName").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory(DisplayName = "042: the body is empty or says voidApproval; an approved batch is only extracted again when it is true")]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("{}", false)]
    [InlineData("""{"voidApproval":false}""", false)]
    [InlineData("""{"voidApproval":true}""", true)]
    public async Task TheBody_SaysWhetherTheApprovalGoes(string? text, bool isStarted)
    {
        var world = fixture.Reset();
        world.Approve();
        using var client = fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client, body: text);

        status.Should().Be(isStarted ? HttpStatusCode.Accepted : HttpStatusCode.Conflict);
        world.Status.Should().Be(isStarted ? ImportBatchStatus.Staged : ImportBatchStatus.Approved);
        if (!isStarted)
        {
            body.GetProperty("errorCode").GetString().Should().Be("ONBOARDING_APPROVAL_WOULD_BE_VOIDED");
        }
    }

    [Theory(DisplayName = "042: any other body is 400 and nothing is written; no body can name a person, a run or an owner")]
    [InlineData("null", "application/json")]
    [InlineData("[]", "application/json")]
    [InlineData("{", "application/json")]
    [InlineData("""{"voidApproval":"yes"}""", "application/json")]
    [InlineData("""{"voidApproval":null}""", "application/json")]
    [InlineData("""{"voidApproval":true,"voidApproval":false}""", "application/json")]
    [InlineData("""{"startedBy":"04200000-0000-4000-8000-0000000000a2"}""", "application/json")]
    [InlineData("""{"voidApproval":true,"ownerId":"04200000-0000-4000-8000-0000000000a2"}""", "application/json")]
    [InlineData("""{"runId":"04200000-0000-4000-8000-0000000000a2"}""", "application/json")]
    [InlineData("""{"voidApproval":true}""", "text/plain")]
    public async Task AnotherBody_Is400(string text, string mediaType)
    {
        var world = fixture.Reset();
        using var client = fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client, body: text, mediaType: mediaType);

        status.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errorCode").GetString().Should().Be("ONBOARDING_INVALID_REQUEST");
        world.Steps.Should().BeEmpty();
    }

    [Theory(DisplayName = "042: every refusal has its own status and code, and starts nothing")]
    [InlineData("unknown stage", 400, "ONBOARDING_INVALID_REQUEST")]
    [InlineData("load", 400, "ONBOARDING_INVALID_REQUEST")]
    [InlineData("no batch", 404, "ONBOARDING_BATCH_NOT_FOUND")]
    [InlineData("status", 409, "ONBOARDING_BATCH_WRONG_STATE")]
    [InlineData("open run", 409, "ONBOARDING_STAGE_ALREADY_RUNNING")]
    [InlineData("unclear runs", 409, "ONBOARDING_STAGE_RUNS_UNCLEAR")]
    [InlineData("rollback role", 409, "ONBOARDING_ROLLBACK_ROLE_HELD")]
    [InlineData("owner", 409, "ONBOARDING_OWNER_UNRESOLVED")]
    [InlineData("batch race", 409, "ONBOARDING_BATCH_CHANGED")]
    [InlineData("no job", 503, "ONBOARDING_JOB_NOT_CONFIGURED")]
    [InlineData("fault", 503, "ONBOARDING_STAGE_START_UNAVAILABLE")]
    public async Task ARefusal_HasItsCode(string what, int expected, string code)
    {
        var world = fixture.Reset(what == "status" ? ImportBatchStatus.Loading : ImportBatchStatus.Staged);
        switch (what)
        {
            case "no batch": world.Remove(Batches, Batch); break;
            case "open run": world.AddRun("map", 1, 0, TimeSpan.FromMinutes(1)); break;
            case "unclear runs": world.AddRun("map", 2, 2); break;
            case "rollback role": world.Roles[world.OwnRoles[0]] = RollbackRole.Name; break;
            case "owner": world.Owner = new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "record_owner_unresolved", "none"); break;
            case "batch race": world.After = (call, _) => { if (call == "create") world.Change(Batches, Batch, ("sprk_name", "x")); }; break;
            case "no job": world.Options.JobResourceId = null; break;
            case "fault": world.Before = (_, table) => { if (table == Batches) throw new TimeoutException("quill@example.test"); }; break;
        }

        using var client = fixture.CreateNonAdminClient();
        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client, what is "load" ? "load" : what is "unknown stage" ? "noop" : "extract");

        ((int)status).Should().Be(expected);
        body.GetProperty("errorCode").GetString().Should().Be(code);
        body.GetProperty("correlationId").GetString().Should().NotBeNullOrEmpty();
        body.ToString().Should().NotContain("quill");
        world.Azure.Bodies.Should().BeEmpty();
    }

    [Fact(DisplayName = "042: a start that is not accepted is 502; it says what became of the batch and does not say that nothing was started")]
    public async Task AFailedStart_Is502()
    {
        fixture.Reset().Azure.Start = () => FakeAzure.Json(HttpStatusCode.Forbidden, "quill@example.test");
        using var client = fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client);

        status.Should().Be(HttpStatusCode.BadGateway);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchStageRuns.StartFailedCode);
        body.GetProperty("detail").GetString().Should().Contain("Staged").And.Contain("validation is gone").And.NotContain("nothing").And.NotContain("not started");
        body.ToString().Should().NotContain("quill");
    }
}
