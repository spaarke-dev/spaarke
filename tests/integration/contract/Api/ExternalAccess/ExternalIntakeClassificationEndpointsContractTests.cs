using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// The wire contract of <c>POST /api/v1/external/servicerequests/{id}/documents/{documentId}/classification</c> (spaarke-intake-pipeline-r1
/// task 021c-4; notes/021c-design.md §8). A minimal in-process host maps the route through
/// <see cref="ExternalIntakeClassificationEndpoints.MapExternalIntakeClassificationEndpoints"/> on a <c>/api/v1/external</c> group carrying the
/// REAL group filters (<c>AddCallerPrincipalAuthorizationFilter</c> over a stub principal resolver, then <c>AddWorkforceCeilingFilter</c>).
/// Real below the route: the record gate the upload route asks (production module registry), <see cref="IntakeRunStore"/> over
/// <see cref="IntakeRunTestBed"/>'s in-memory Dataverse, and <see cref="IntakeSubjectClassifier"/> with its cache. Doubles: the AI facade,
/// the content reader, the cache when a test makes it fail, and the Workforce role read.
/// </summary>
/// <remarks>Maintain-class (ADR-038, contract). A minimal host, not the shared factory: the route's "ai-batch" limiter is per caller and the
/// shared factory's callers share one id.</remarks>
public sealed class ExternalIntakeClassificationEndpointsContractTests
{
    private static readonly Guid Requester = Guid.Parse("021c4000-0000-4000-8000-00000000c0a1");
    private static readonly Guid OtherContact = Guid.Parse("021c4000-0000-4000-8000-00000000c0a2");
    private static readonly Guid Upload = Guid.Parse("021c4000-0000-4000-8000-0000000000d1");
    private const string ETag = "\"{021C4000-0000-4000-8000-0000000000E1},1\"";

    private readonly IntakeRunTestBed _bed;
    private readonly RunStatusDocumentData _data = new() { Requester = Requester };
    private readonly WorkforceCeilingDouble _ceiling = new();
    private readonly Mock<IDataverseService> _rows = new();
    private IOptionsMonitor<IntakePipelineOptions>? _optionsOverride;
    private string _eTag = ETag;

    public ExternalIntakeClassificationEndpointsContractTests()
        : this(new IntakeRunTestBed())
    {
    }

    private ExternalIntakeClassificationEndpointsContractTests(IntakeRunTestBed bed)
    {
        _bed = bed;
        SeedUpload(Upload, Requester);
        _bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Registry(ndaThreshold: 0.8));
        _bed.TextReader.Setup(r => r.ReadVersionTagAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _eTag);

        // The run-status route's record read (the "other route" of the settings test): the request names its requester.
        _rows.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, Guid id, string[] _, CancellationToken _) =>
                entity == IntakeRunStore.RequestEntity && id == IntakeRunTestBed.RequestId
                    ? Task.FromResult(new Entity(entity, id) { ["sprk_requestedby"] = new EntityReference("contact", Requester) })
                    : throw new InvalidOperationException("Record Does Not Exist"));
    }

    private static IReadOnlyList<AgreementTypeInfo> Registry(double? ndaThreshold) =>
    [
        new AgreementTypeInfo("nda", "Non-Disclosure Agreement", ndaThreshold, "cue", false),
        new AgreementTypeInfo("msa", "Master Services Agreement", null, "cue", false),
    ];

    private void SeedUpload(Guid documentId, Guid? createdBy, Guid? requestId = null, int state = 0)
    {
        var row = new Entity(IntakeRunStore.DocumentEntity, documentId)
        {
            ["statecode"] = new OptionSetValue(state),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, requestId ?? IntakeRunTestBed.RequestId),
        };
        if (createdBy is { } contact)
        {
            row[IntakeRunStore.DocumentCreatedByContact] = new EntityReference("contact", contact);
        }

        _bed.Dataverse.Seed(row);
    }

    private static CallerPrincipal WorkforceContact(Guid contactId) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = contactId,
        SystemUserId = null,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    private static ExternalModuleRegistry ProductionRegistry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddExternalAccess();
        return services.BuildServiceProvider().GetRequiredService<ExternalModuleRegistry>();
    }

    private sealed record Answer(HttpStatusCode Status, JsonObject? Body, string Text);

    private async Task<WebApplication> StartAsync(CallerPrincipal? principal)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = IntakeStatusFakeAuthHandler.SchemeName;
                o.DefaultChallengeScheme = IntakeStatusFakeAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, IntakeStatusFakeAuthHandler>(IntakeStatusFakeAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddRateLimiter(opt =>
        {
            opt.AddPolicy("ai-batch", _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("ai-batch-test"));
            opt.AddPolicy("dataverse-query", _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("dataverse-query-test"));
        });
        builder.Services.AddSingleton<ICallerPrincipalResolver>(new ExternalTodoScopeTestFixture.StubCallerPrincipalResolver { Principal = principal });
        builder.Services.AddSingleton(ProductionRegistry());
        builder.Services.AddSingleton<ExternalDataService>(_data);
        builder.Services.AddSingleton<IDataversePrivilegeChecker>(_ceiling);
        builder.Services.AddSingleton(_optionsOverride ?? _bed.Options);
        builder.Services.AddSingleton(_bed.Store);
        builder.Services.AddSingleton(_bed.CreateClassifier());
        builder.Services.AddSingleton<TimeProvider>(_bed.Time);
        // The "other route" of the settings test: the run status, which never reads the intake settings.
        builder.Services.AddSingleton(new RecordService(_rows.Object, NullLogger<RecordService>.Instance));
        builder.Services.AddSingleton(new IntakeRunStatusService(_bed.Store, new IntakeApprovalTestBed().Probe.Object, NullLogger<IntakeRunStatusService>.Instance));
        builder.WebHost.UseTestServer();

        var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        // The REAL group filters, in ExternalAccessEndpoints' order: the principal, then the workforce ceiling.
        var externalGroup = app.MapGroup("/api/v1/external").RequireAuthorization()
            .AddCallerPrincipalAuthorizationFilter()
            .AddWorkforceCeilingFilter();
        externalGroup.MapExternalIntakeClassificationEndpoints();
        externalGroup.MapExternalIntakeRunStatusEndpoints();
        await app.StartAsync();
        return app;
    }

    private async Task<Answer> ClassifyAsync(CallerPrincipal? principal, Guid? documentId = null, bool authenticated = true)
    {
        await using var app = await StartAsync(principal);
        return await PostAsync(app, documentId ?? Upload, authenticated);
    }

    private static async Task<Answer> PostAsync(WebApplication app, Guid documentId, bool authenticated = true)
    {
        var client = app.GetTestClient();
        if (authenticated)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "external-token");
        }

        var response = await client.PostAsync(
            $"/api/v1/external/servicerequests/{IntakeRunTestBed.RequestId}/documents/{documentId}/classification", content: null);
        var text = await response.Content.ReadAsStringAsync();
        return new Answer(response.StatusCode, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)!.AsObject(), text);
    }

    private static string WithoutCorrelation(JsonObject body)
    {
        var copy = body.DeepClone().AsObject();
        copy.Remove("correlationId");
        copy.Remove("traceId");
        return copy.ToJsonString();
    }

    private void ClassifyAs(string subDomain, double confidence) =>
        _bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref _bed.ClassifyCalls))
            .ReturnsAsync(new AgreementClassifyResult
            {
                IsAgreement = true,
                Candidates = [new AgreementCandidate(subDomain, confidence)],
                Composite = false,
                Reasoning = IntakeRunTestBed.SecretReasoning,
            });

    private static void ShouldBeTheContractShape(JsonObject body) =>
        body.Select(p => p.Key).Should().BeEquivalentTo(
            "documentId", "status", "typeKey", "typeLabel", "confidence", "matchesRequestType", "suggested", "source");

    // ---- §8 shapes ----

    [Fact]
    public async Task Classify_AnNdaAtOrAboveTheThreshold_Is200_Matching_AndSuggested()
    {
        var (status, body, text) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["documentId"]!.GetValue<Guid>().Should().Be(Upload);
        body["status"]!.GetValue<string>().Should().Be("classified");
        body["typeKey"]!.GetValue<string>().Should().Be("nda");
        body["typeLabel"]!.GetValue<string>().Should().Be("Non-Disclosure Agreement");
        body["confidence"]!.GetValue<double>().Should().Be(0.93);
        body["matchesRequestType"]!.GetValue<bool>().Should().BeTrue();
        body["suggested"]!.GetValue<bool>().Should().BeTrue();
        body["source"]!.GetValue<string>().Should().Be("classifier");
        text.Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
        _bed.Logs.AllText().Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
    }

    [Fact]
    public async Task Classify_AnotherAgreementType_Is200_NotMatching_NotSuggested()
    {
        ClassifyAs("msa", 0.95);

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["status"]!.GetValue<string>().Should().Be("classified");
        body["typeKey"]!.GetValue<string>().Should().Be("msa");
        body["typeLabel"]!.GetValue<string>().Should().Be("Master Services Agreement");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse();
        body["source"]!.GetValue<string>().Should().Be("classifier");
    }

    [Fact]
    public async Task Classify_AnNdaBelowItsRegistryRowThreshold_IsNotMatching()
    {
        // 0.85 clears the global threshold but not the NDA row's own 0.9.
        _bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Registry(ndaThreshold: 0.9));
        ClassifyAs("nda", 0.85);

        var (_, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        body!["typeKey"]!.GetValue<string>().Should().Be("nda");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Classify_ADocumentWithNoReadableText_Is200_Unreadable_AndNotCached()
    {
        _bed.TextReader.Setup(r => r.ReadTextAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => Interlocked.Increment(ref _bed.TextReads))
            .ReturnsAsync((string?)null);
        await using var app = await StartAsync(WorkforceContact(Requester));

        var (status, body, _) = await PostAsync(app, Upload);
        await PostAsync(app, Upload);

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["status"]!.GetValue<string>().Should().Be("unreadable");
        body["typeKey"].Should().BeNull("written as JSON null");
        body["confidence"].Should().BeNull("written as JSON null");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse();
        body["source"]!.GetValue<string>().Should().Be("classifier");
        _bed.TextReads.Should().Be(2, "an unreadable answer is never cached");
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_PastTheSixtySecondBudget_Is200_Unavailable()
    {
        _bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .Returns((AgreementClassifyRequest _, CancellationToken token) =>
            {
                var pending = new TaskCompletionSource<AgreementClassifyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                token.Register(() => pending.TrySetCanceled(token));
                _bed.Time.Advance(TimeSpan.FromSeconds(61));
                return pending.Task;
            });

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["status"]!.GetValue<string>().Should().Be("unavailable");
        body["typeKey"].Should().BeNull("written as JSON null");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse();
        body["source"]!.GetValue<string>().Should().Be("classifier");
    }

    [Fact]
    public async Task Classify_WhenTheClassifierIsOff_Is200_Unavailable()
    {
        _bed.AgreementAi.Setup(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Sprk.Bff.Api.Configuration.FeatureDisabledException("AI_DISABLED", "SECRET-DISABLED-DETAIL"));

        var (status, body, text) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!["status"]!.GetValue<string>().Should().Be("unavailable");
        text.Should().NotContain("SECRET-DISABLED-DETAIL");
    }

    [Fact]
    public async Task Classify_ARequestTypeWithNoClassifier_AnswersFromTheProfile_AndNeverCallsTheAgreementClassifier()
    {
        var bed = new IntakeRunTestBed(requestType: 100000002); // Policy Question: no classifier (owner Q4)
        var test = new ExternalIntakeClassificationEndpointsContractTests(bed);
        bed.TextReader.Setup(r => r.ReadProfileTypeLabelAsync(Upload, It.IsAny<CancellationToken>())).ReturnsAsync("Contract");

        var (status, body, _) = await test.ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["status"]!.GetValue<string>().Should().Be("classified");
        body["source"]!.GetValue<string>().Should().Be("profile");
        body["typeLabel"]!.GetValue<string>().Should().Be("Contract");
        body["typeKey"].Should().BeNull("written as JSON null");
        body["confidence"].Should().BeNull("written as JSON null");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse();
        bed.AgreementAi.Verify(a => a.ClassifyAsync(It.IsAny<AgreementClassifyRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        bed.TextReads.Should().Be(0, "the document text is not read for a type with no classifier");
    }

    // ---- cache ----

    [Fact]
    public async Task Classify_TheSameDocumentAndVersionTwice_CallsTheClassifierOnce()
    {
        await using var app = await StartAsync(WorkforceContact(Requester));

        var first = await PostAsync(app, Upload);
        var second = await PostAsync(app, Upload);

        _bed.ClassifyCalls.Should().Be(1);
        _bed.TextReads.Should().Be(1, "a cache hit reads no text");
        second.Status.Should().Be(HttpStatusCode.OK);
        WithoutCorrelation(second.Body!).Should().Be(WithoutCorrelation(first.Body!));
    }

    [Fact]
    public async Task Classify_AfterTheFileVersionChanges_CallsTheClassifierAgain()
    {
        await using var app = await StartAsync(WorkforceContact(Requester));

        await PostAsync(app, Upload);
        _eTag = "\"{021C4000-0000-4000-8000-0000000000E1},2\"";
        await PostAsync(app, Upload);

        _bed.ClassifyCalls.Should().Be(2);
    }

    [Fact]
    public async Task Classify_WhenTheCacheThrows_StillAnswers200()
    {
        var cache = new Mock<ITenantCache>();
        cache.Setup(c => c.GetAsync<IntakeSubjectClassifier.CachedVerdict>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SECRET-REDIS-DETAIL"));
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IntakeSubjectClassifier.CachedVerdict>(), It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SECRET-REDIS-DETAIL"));
        _bed.Cache = cache.Object;

        var (status, body, text) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!["status"]!.GetValue<string>().Should().Be("classified");
        body["matchesRequestType"]!.GetValue<bool>().Should().BeTrue();
        text.Should().NotContain("SECRET-REDIS-DETAIL");
        _bed.Logs.AllText().Should().NotContain("SECRET-REDIS-DETAIL");
    }

    // ---- gates ----

    [Fact]
    public async Task Classify_WithoutAToken_Is401()
    {
        var (status, _, _) = await ClassifyAsync(WorkforceContact(Requester), authenticated: false);

        status.Should().Be(HttpStatusCode.Unauthorized);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_WithNoCallerPrincipal_IsRefused()
    {
        var (status, _, _) = await ClassifyAsync(principal: null);

        status.Should().Be(HttpStatusCode.Forbidden);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_AWorkforceCallerWhoseRoleCannotUpload_IsRefused()
    {
        var withoutDocumentCreate = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(p => p.Key, p => p.Value);
        withoutDocumentCreate["sprk_document"] = AccessRights.Read;
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(withoutDocumentCreate);

        var (status, _, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.Forbidden);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_ACallerWithoutCreateOnTheRequest_Is404_WithTheUniformBody()
    {
        var (status, body, _) = await ClassifyAsync(WorkforceContact(OtherContact));

        status.Should().Be(HttpStatusCode.NotFound);
        body!["reasonCode"]!.GetValue<string>().Should().Be(Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordUnavailableReasonCode);
        _bed.ClassifyCalls.Should().Be(0);
    }

    public static TheoryData<string> DocumentsTheRequesterDidNotUpload => new()
    {
        "another-requesters-upload",
        "run-output",
        "inactive",
        "filed-on-another-request",
        "unknown",
    };

    [Theory]
    [MemberData(nameof(DocumentsTheRequesterDidNotUpload))]
    public async Task Classify_ADocumentThatIsNotTheRequestersActiveUpload_Is404_LikeAnUnknownRequest(string kind)
    {
        var documentId = Guid.Parse("021c4000-0000-4000-8000-0000000000d9");
        switch (kind)
        {
            case "another-requesters-upload": SeedUpload(documentId, OtherContact); break;
            case "run-output": SeedUpload(documentId, createdBy: null); break;
            case "inactive": SeedUpload(documentId, Requester, state: 1); break;
            case "filed-on-another-request": SeedUpload(documentId, Requester, requestId: Guid.Parse("021c4000-0000-4000-8000-0000000000a9")); break;
        }

        var refused = await ClassifyAsync(WorkforceContact(Requester), documentId);
        var unknownRequest = await ClassifyAsync(WorkforceContact(OtherContact));

        refused.Status.Should().Be(HttpStatusCode.NotFound);
        WithoutCorrelation(refused.Body!).Should().Be(WithoutCorrelation(unknownRequest.Body!), "nothing tells the document exists");
        refused.Text.Should().NotContain(documentId.ToString());
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_WhileTheFrontDoorIsOff_Is409_DoorOff()
    {
        _bed.Options.CurrentValue = new IntakePipelineOptions { Doors = { [FrontDoorIntake.DoorName] = false } };

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorDoorOff);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_OnceTheRequestHasARun_Is409_AlreadySubmitted()
    {
        // The run the job has started: the request names it as its current run.
        var runId = await _bed.CreateRunAsync();
        var request = _bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request[IntakeRunStore.RequestCurrentRun] = new EntityReference(IntakeRunStore.RunEntity, runId);
        _bed.Dataverse.Seed(request);

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorAlreadySubmitted);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_WithUnreadableIntakeSettings_Is503_AndTheOtherExternalRoutesStillAnswer()
    {
        var settings = new Mock<IOptionsMonitor<IntakePipelineOptions>>();
        settings.SetupGet(o => o.CurrentValue).Throws(new InvalidOperationException("Failed to convert configuration value"));
        _optionsOverride = settings.Object;
        await using var app = await StartAsync(WorkforceContact(Requester));

        var classify = await PostAsync(app, Upload);
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "external-token");
        var runs = await client.GetAsync($"/api/v1/external/servicerequests/{IntakeRunTestBed.RequestId}/runs");

        classify.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        classify.Body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorIntakeSettingsUnreadable);
        classify.Text.Should().NotContain("Failed to convert");
        runs.StatusCode.Should().Be(HttpStatusCode.OK);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task ClassifyRoute_DeclaresTheUploadCeiling_AndTheAiBatchLimiter()
    {
        await using var app = await StartAsync(WorkforceContact(Requester));

        var endpoint = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "ClassifyExternalServiceRequestDocument");

        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("ai-batch");
        endpoint.Metadata.OfType<WorkforceCeilingMetadata>().Single().Requirements
            .Should().BeEquivalentTo(WorkforceRoleCeilingGate.UploadServiceRequestDocument);
    }
}
