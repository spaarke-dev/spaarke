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
    private static readonly Guid SecondUpload = Guid.Parse("021c4000-0000-4000-8000-0000000000d2");
    private static readonly Guid SystemUser = Guid.Parse("021c5000-0000-4000-8000-00000000b0a1");
    private const string ETag = "\"{021C4000-0000-4000-8000-0000000000E1},1\"";
    private const string SecretNote = "REQUESTER-NOTE-TEXT this one is the signed copy";

    private readonly IntakeRunTestBed _bed;
    private readonly RunStatusDocumentData _data = new() { Requester = Requester };
    private readonly WorkforceCeilingDouble _ceiling = new();
    private readonly Mock<IDataverseService> _rows = new();
    private IOptionsMonitor<IntakePipelineOptions>? _optionsOverride;
    private string _eTag = ETag;
    private readonly Dictionary<Guid, string> _fileNames = new();
    private bool _partnerServiceRequestsEnabled;

    public ExternalIntakeClassificationEndpointsContractTests()
        : this(new IntakeRunTestBed())
    {
    }

    private ExternalIntakeClassificationEndpointsContractTests(IntakeRunTestBed bed)
    {
        _bed = bed;
        // Task 021c-5: the Front Door is off unless it is switched on (021a review finding 3); these routes are tested with it on.
        _bed.Options.CurrentValue = new IntakePipelineOptions { Doors = { [FrontDoorIntake.DoorName] = true } };
        SeedUpload(Upload, Requester);
        _bed.AgreementAi.Setup(a => a.GetAgreementTypesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Registry(ndaThreshold: 0.8));
        _bed.TextReader.Setup(r => r.ReadVersionTagAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _eTag);
        // Task 021 review: the file the harness would locate; a Word file unless a test names another (FileNames).
        _bed.TextReader.Setup(r => r.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) =>
                new IntakeSourceFile(id, "drive", "item", _fileNames.TryGetValue(id, out var name) ? name : "SYNTHETIC draft.docx"));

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

    /// <summary>Task 021c-5: a workforce caller who resolves to a systemuser as well as the request's requester contact.</summary>
    private static CallerPrincipal WorkforceSystemUser(Guid contactId, Guid systemUserId) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = contactId,
        SystemUserId = systemUserId,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    /// <summary>Task 021c-5: the request as the create route leaves it (no intake stage, no channel), before its first submit.</summary>
    private void RequestAsCreated()
    {
        var request = _bed.Dataverse.Get(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        request.Attributes.Remove(IntakeRunStore.RequestIntakeStage);
        request.Attributes.Remove(IntakeRunStore.RequestChannel);
        _bed.Dataverse.Seed(request);
    }

    private static ExternalModuleRegistry ProductionRegistry(bool partnerServiceRequestsEnabled)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalAccess:PartnerServiceRequestsEnabled"] = partnerServiceRequestsEnabled ? "true" : "false",
        }).Build());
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
        builder.Services.AddSingleton(ProductionRegistry(_partnerServiceRequestsEnabled));
        builder.Services.AddSingleton<ExternalDataService>(_data);
        builder.Services.AddSingleton<IDataversePrivilegeChecker>(_ceiling);
        builder.Services.AddSingleton(_optionsOverride ?? _bed.Options);
        builder.Services.AddSingleton(_bed.Store);
        builder.Services.AddSingleton(_bed.CreateClassifier());
        builder.Services.AddSingleton<TimeProvider>(_bed.Time);
        // Task 021c-5: the submit route's REAL Front Door intake over the same store and classifier cache; the job queue is the bed's
        // recorded double. The routes' own logs go to the bed's capture too (a requester's note must never appear there).
        builder.Services.AddSingleton(sp => new FrontDoorIntake(
            _bed.Store, _bed.Jobs.Object, sp.GetRequiredService<IntakeSubjectClassifier>(), _bed.Time, _bed.Logs.CreateLogger<FrontDoorIntake>()));
        builder.Services.AddSingleton<ILogger<Program>>(_bed.Logs.CreateLogger<Program>());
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
            "documentId", "status", "typeKey", "typeLabel", "confidence", "matchesRequestType", "suggested", "source", "reviewable");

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
        body["reviewable"]!.GetValue<bool>().Should().BeTrue("a Word file");
        text.Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
        _bed.Logs.AllText().Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);
    }

    [Theory]
    [InlineData("SYNTHETIC nda.pdf")]
    [InlineData("SYNTHETIC nda.doc")]
    [InlineData("SYNTHETIC nda")]
    public async Task Classify_AnNdaThatIsNotAWordFile_IsNotReviewable_AndNeverSuggested(string fileName)
    {
        // Task 021 review: the NDA harness reads .docx only (its SourceNotDocx hold). The picker learns it here, so the file is never pre-ticked.
        _fileNames[Upload] = fileName;

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        ShouldBeTheContractShape(body!);
        body!["matchesRequestType"]!.GetValue<bool>().Should().BeTrue("it is still recognised as an NDA");
        body["reviewable"]!.GetValue<bool>().Should().BeFalse();
        body["suggested"]!.GetValue<bool>().Should().BeFalse("a file the review cannot read is never pre-ticked");
    }

    [Fact]
    public async Task Classify_ARequestTypeWithNoFileRule_IsReviewable_WithoutLocatingTheFile()
    {
        var bed = new IntakeRunTestBed(requestType: 100000002); // Policy Question: no harness file rule
        var test = new ExternalIntakeClassificationEndpointsContractTests(bed);
        test._fileNames[Upload] = "SYNTHETIC question.pdf";

        var (_, body, _) = await test.ClassifyAsync(WorkforceContact(Requester));

        body!["reviewable"]!.GetValue<bool>().Should().BeTrue();
        bed.TextReader.Verify(r => r.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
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

    // =====================================================================
    // Task 021c-5: the requester-content gate applies the upload writer's creator rule (uac-r2 ruling), on both routes.
    // =====================================================================

    /// <summary>(caller kind, how the document was stamped, whether the caller may use it).</summary>
    public static TheoryData<string, string, bool> CreatorRuleCases => new()
    {
        { "contact", "by-contact-caller", true },
        { "systemuser", "by-systemuser-caller", true },
        { "systemuser", "contact-column-only", false },
        { "contact", "person-column-only", false },
        { "contact", "no-creator", false },
    };

    private static CallerPrincipal CallerOfKind(string kind) =>
        kind == "systemuser" ? WorkforceSystemUser(Requester, SystemUser) : WorkforceContact(Requester);

    /// <summary>The upload stamped as <paramref name="stamp"/> says: through the upload writer itself for its two kinds of caller.</summary>
    private void SeedStampedUpload(Guid documentId, string stamp)
    {
        var row = new Entity(IntakeRunStore.DocumentEntity, documentId)
        {
            ["statecode"] = new OptionSetValue(0),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
        };
        switch (stamp)
        {
            case "by-contact-caller": ExternalDataService.StampCreator(row, WorkforceContact(Requester)); break;
            case "by-systemuser-caller": ExternalDataService.StampCreator(row, WorkforceSystemUser(Requester, SystemUser)); break;
            // The column the caller's OTHER identity would match: never "either column".
            case "contact-column-only": row[IntakeRunStore.DocumentCreatedByContact] = new EntityReference("contact", Requester); break;
            case "person-column-only": row[IntakeRunStore.DocumentCreatedByPerson] = new EntityReference("systemuser", SystemUser); break;
        }

        _bed.Dataverse.Seed(row);
    }

    [Theory]
    [MemberData(nameof(CreatorRuleCases))]
    public async Task Classify_TheRequesterContentGate_FollowsTheUploadWritersCreatorRule(string caller, string stamp, bool allowed)
    {
        var documentId = Guid.Parse("021c5000-0000-4000-8000-0000000000e1");
        SeedStampedUpload(documentId, stamp);

        var (status, _, _) = await ClassifyAsync(CallerOfKind(caller), documentId);

        status.Should().Be(allowed ? HttpStatusCode.OK : HttpStatusCode.NotFound);
    }

    [Theory]
    [MemberData(nameof(CreatorRuleCases))]
    public async Task Submit_TheRequesterContentGate_FollowsTheUploadWritersCreatorRule(string caller, string stamp, bool allowed)
    {
        var documentId = Guid.Parse("021c5000-0000-4000-8000-0000000000e1");
        SeedStampedUpload(documentId, stamp);
        RequestAsCreated();

        var (status, _, _) = await SubmitAsync(CallerOfKind(caller), Selection(documentId));

        status.Should().Be(allowed ? HttpStatusCode.Accepted : HttpStatusCode.NotFound);
        (await _bed.Store.ReadRunAsync(RunId, CancellationToken.None) is not null).Should().Be(allowed);
    }

    // =====================================================================
    // Task 021c-5: POST /api/v1/external/servicerequests/{id}/submit (design §8)
    // =====================================================================

    private static Guid RunId => IntakeRunStore.RunIdFor(IntakeRunTestBed.RequestId, FrontDoorIntake.PassKey);

    private static object Selection(params Guid[] subjects) => new { subjectDocumentIds = subjects };

    private async Task<Answer> SubmitAsync(CallerPrincipal? principal, object body)
    {
        await using var app = await StartAsync(principal);
        return await PostSubmitAsync(app, body);
    }

    private static async Task<Answer> PostSubmitAsync(WebApplication app, object body)
    {
        var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "external-token");
        var response = await client.PostAsync(
            $"/api/v1/external/servicerequests/{IntakeRunTestBed.RequestId}/submit", System.Net.Http.Json.JsonContent.Create(body));
        var text = await response.Content.ReadAsStringAsync();
        return new Answer(response.StatusCode, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)!.AsObject(), text);
    }

    [Fact]
    public async Task Submit_TwoOwnUploads_Is202_WithTheRunId_AndStartsTheRunWithThemAsSubjects()
    {
        SeedUpload(SecondUpload, Requester);
        RequestAsCreated();

        var (status, body, _) = await SubmitAsync(WorkforceContact(Requester), Selection(SecondUpload, Upload));

        status.Should().Be(HttpStatusCode.Accepted);
        body!.Select(p => p.Key).Should().BeEquivalentTo("runId");
        body!["runId"]!.GetValue<Guid>().Should().Be(RunId);
        _bed.Run(RunId).State.SubjectDocumentIds.Should().Equal([SecondUpload, Upload], "the ticked documents, in tick order");
        var request = (await _bed.Store.ReadRequestAsync(IntakeRunTestBed.RequestId, CancellationToken.None))!;
        request.IntakeStage.Should().Be(IntakeRequestStages.Submitted);
        request.Channel.Should().Be(IntakeChannels.FrontDoor);
        request.CurrentRunId.Should().Be(RunId);
        _bed.Enqueued.Should().ContainSingle().Which.IdempotencyKey.Should().Be(FrontDoorIntake.EnqueueKey(IntakeRunTestBed.RequestId));
    }

    [Fact]
    public async Task Submit_TheSameSetAgainInAnotherOrder_Is202_WithTheSameRunId_AndSendsNothingMore()
    {
        SeedUpload(SecondUpload, Requester);
        RequestAsCreated();
        await using var app = await StartAsync(WorkforceContact(Requester));

        var first = await PostSubmitAsync(app, Selection(Upload, SecondUpload));
        var again = await PostSubmitAsync(app, Selection(SecondUpload, Upload));

        again.Status.Should().Be(HttpStatusCode.Accepted);
        again.Body!["runId"]!.GetValue<Guid>().Should().Be(first.Body!["runId"]!.GetValue<Guid>());
        _bed.Enqueued.Should().ContainSingle();
    }

    [Fact]
    public async Task Submit_ADifferentSetOnceTheRequestHasARun_Is409_AlreadySubmitted()
    {
        SeedUpload(SecondUpload, Requester);
        RequestAsCreated();
        await using var app = await StartAsync(WorkforceContact(Requester));

        await PostSubmitAsync(app, Selection(Upload));
        var (status, body, _) = await PostSubmitAsync(app, Selection(Upload, SecondUpload));

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorAlreadySubmitted);
        _bed.Run(RunId).State.SubjectDocumentIds.Should().Equal(Upload);
        _bed.Enqueued.Should().ContainSingle();
    }

    [Fact]
    public async Task Submit_WhileTheFrontDoorIsOff_Is409_DoorOff_AndWritesNothing()
    {
        _bed.Options.CurrentValue = new IntakePipelineOptions { Doors = { [FrontDoorIntake.DoorName] = false } };
        RequestAsCreated();

        var (status, body, _) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload));

        status.Should().Be(HttpStatusCode.Conflict);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorDoorOff);
        _bed.Dataverse.Writes.Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
    }

    public static TheoryData<string> InvalidSelections => new()
    {
        "no-body-ids",
        "no-ids",
        "more-than-the-setting",
        "a-repeated-id",
        "a-note-on-an-unticked-document",
        "two-notes-on-one-document",
        "a-note-over-the-stored-bound",
        "a-note-of-150-characters-that-stores-as-151",
    };

    [Theory]
    [MemberData(nameof(InvalidSelections))]
    public async Task Submit_AnInvalidSelection_Is400_SubjectsInvalid_AndWritesNothing(string kind)
    {
        RequestAsCreated();
        var tooMany = Enumerable.Range(0, new IntakePipelineOptions().EffectiveMaxSubjectsPerRun() + 1).Select(_ => Guid.NewGuid()).ToArray();
        object body = kind switch
        {
            "no-body-ids" => new { },
            "no-ids" => Selection(),
            "more-than-the-setting" => Selection(tooMany),
            "a-repeated-id" => Selection(Upload, Upload),
            "a-note-on-an-unticked-document" => new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = SecondUpload, reason = "x" } } },
            "two-notes-on-one-document" => new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = Upload, reason = "a" }, new { documentId = Upload, reason = "b" } } },
            "a-note-over-the-stored-bound" => new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = Upload, reason = new string('x', 151) } } },
            // 150 characters, but a quote is two in the stored JSON: 149 + 2 = 151, over the bound by the stored measure.
            "a-note-of-150-characters-that-stores-as-151" => new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = Upload, reason = new string('x', 149) + "\"" } } },
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var (status, response, _) = await SubmitAsync(WorkforceContact(Requester), body);

        status.Should().Be(HttpStatusCode.BadRequest);
        response!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorSubjectsInvalid);
        _bed.Dataverse.Writes.Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ATickedFileTheRequestTypesReviewCannotRead_Is400_SubjectsInvalid_AndWritesNothing()
    {
        // Task 021 review: one .pdf among the ticked NDA files would hold the whole run at its target step (SourceNotDocx). Submit refuses it
        // with the existing selection code instead; the harness hold stays as the email door's backstop.
        SeedUpload(SecondUpload, Requester);
        _fileNames[SecondUpload] = "SYNTHETIC signed copy.pdf";
        RequestAsCreated();

        var (status, body, text) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload, SecondUpload));

        status.Should().Be(HttpStatusCode.BadRequest);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorSubjectsInvalid);
        text.Should().NotContain("signed copy", "the file name is not echoed");
        _bed.Dataverse.Writes.Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ANoteOfExactly150PlainCharacters_IsAcceptedAndStoredWhole()
    {
        // Task 021 review F1: the route's limit is the stored bound (IntakeRunState.MaxStoredAssertionReasonLength), so a note the route
        // accepts is never cut on the way into the run; 151 characters is refused with the selection code (the invalid-selection theory).
        FrontDoorIntake.MaxAssertionReasonLength.Should().Be(IntakeRunState.MaxStoredAssertionReasonLength).And.Be(150);
        RequestAsCreated();
        var note = string.Concat(Enumerable.Repeat("0123456789", 15));

        var (status, _, _) = await SubmitAsync(WorkforceContact(Requester),
            new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = Upload, reason = note } } });

        status.Should().Be(HttpStatusCode.Accepted);
        _bed.Run(RunId).State.AssertionReasons.Should().BeEquivalentTo(new Dictionary<Guid, string> { [Upload] = note });
    }

    [Fact]
    public async Task Submit_A150CharacterNoteWithApostrophesAmpersandsAndNonAscii_IsAcceptedAndStoredWhole()
    {
        // The state is stored without HTML-safe escaping, so an apostrophe, an ampersand, angle brackets, a plus and non-ASCII text each
        // take one stored character: a note of 150 characters is accepted and the run stores all of it (it was cut to about 25 before).
        RequestAsCreated();
        var note = string.Concat(Enumerable.Repeat("don't&caf\u00e9\u2014\u2019<>+x", 12))[..150];
        note.Should().HaveLength(150);

        var (status, _, _) = await SubmitAsync(WorkforceContact(Requester),
            new { subjectDocumentIds = new[] { Upload }, assertions = new[] { new { documentId = Upload, reason = note } } });

        status.Should().Be(HttpStatusCode.Accepted);
        _bed.Run(RunId).State.AssertionReasons.Should().BeEquivalentTo(new Dictionary<Guid, string> { [Upload] = note });
    }

    [Theory]
    [MemberData(nameof(DocumentsTheRequesterDidNotUpload))]
    public async Task Submit_AnyTickedDocumentThatIsNotTheRequestersActiveUpload_Is404_LikeAnUnknownRequest(string kind)
    {
        var documentId = Guid.Parse("021c4000-0000-4000-8000-0000000000d9");
        switch (kind)
        {
            case "another-requesters-upload": SeedUpload(documentId, OtherContact); break;
            case "run-output": SeedUpload(documentId, createdBy: null); break;
            case "inactive": SeedUpload(documentId, Requester, state: 1); break;
            case "filed-on-another-request": SeedUpload(documentId, Requester, requestId: Guid.Parse("021c4000-0000-4000-8000-0000000000a9")); break;
        }

        RequestAsCreated();

        var refused = await SubmitAsync(WorkforceContact(Requester), Selection(Upload, documentId));
        var unknownRequest = await SubmitAsync(WorkforceContact(OtherContact), Selection(Upload));

        refused.Status.Should().Be(HttpStatusCode.NotFound);
        WithoutCorrelation(refused.Body!).Should().Be(WithoutCorrelation(unknownRequest.Body!), "nothing tells the document exists");
        refused.Text.Should().NotContain(documentId.ToString());
        _bed.Dataverse.Writes.Should().BeEmpty("nothing is written when any ticked document is refused");
        _bed.Enqueued.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ACallerWithoutCreateOnTheRequest_Is404_WithTheUniformBody()
    {
        var (status, body, _) = await SubmitAsync(WorkforceContact(OtherContact), Selection(Upload));

        status.Should().Be(HttpStatusCode.NotFound);
        body!["reasonCode"]!.GetValue<string>().Should().Be(Sprk.Bff.Api.Infrastructure.Errors.ProblemDetailsHelper.RecordUnavailableReasonCode);
        _bed.Dataverse.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_WithANoteOnADocumentThePickerRatedAnotherType_StoresTheSignal_AndNeverLogsTheNote()
    {
        // The picker classified Upload as an MSA (cached); the requester ticks it anyway with a note. The server re-derives "asserted"
        // from its own cache; the note is stored as data on the run and appears in no log line.
        ClassifyAs("msa", 0.95);
        SeedUpload(SecondUpload, Requester);
        RequestAsCreated();
        await using var app = await StartAsync(WorkforceContact(Requester));
        await PostAsync(app, Upload);

        var (status, _, text) = await PostSubmitAsync(app,
            new { subjectDocumentIds = new[] { Upload, SecondUpload }, assertions = new[] { new { documentId = Upload, reason = SecretNote } } });

        status.Should().Be(HttpStatusCode.Accepted);
        var state = _bed.Run(RunId).State;
        state.Classifications!.Keys.Should().BeEquivalentTo(new[] { Upload }, "only the picker's cached classification is carried; the run classifies the rest");
        state.AssertedSubjectIds.Should().Equal(Upload);
        state.AssertionReasons.Should().BeEquivalentTo(new Dictionary<Guid, string> { [Upload] = SecretNote });
        text.Should().NotContain("REQUESTER-NOTE-TEXT");
        _bed.Logs.AllText().Should().NotContain("REQUESTER-NOTE-TEXT", "a requester's note is data, never logged");
    }

    [Fact]
    public async Task SubmitRoute_DeclaresTheCreateRouteCeiling_NotTheUploadSet_AndTheDataverseQueryLimiter()
    {
        // uac-r2 ruling (task 021 review): submit completes the requester's own create, so it declares the create route's set.
        await using var app = await StartAsync(WorkforceContact(Requester));

        var endpoint = app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "SubmitExternalServiceRequestForReview");

        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("dataverse-query");
        var requirements = endpoint.Metadata.OfType<WorkforceCeilingMetadata>().Single().Requirements;
        requirements.Should().BeEquivalentTo(WorkforceRoleCeilingGate.SubmitServiceRequest);
        requirements.Should().NotBeEquivalentTo(WorkforceRoleCeilingGate.UploadServiceRequestDocument);
    }

    // =====================================================================
    // The download route's single-document check (secure-root rule, document narrowing, invoice hiding) follows the requester-content
    // gate on both routes, and on the requester's other uploads the run lists as content.
    // =====================================================================

    private static readonly Guid Invoice = Guid.Parse("021c5000-0000-4000-8000-0000000000f1");

    [Fact]
    public async Task Classify_AnOwnActiveUploadTheReadableCheckRefuses_Is404_LikeAnUnknownRequest_AndIsNeverClassified()
    {
        _data.RestrictedDocuments.Add(Upload);

        var refused = await ClassifyAsync(WorkforceContact(Requester));
        var unknownRequest = await ClassifyAsync(WorkforceContact(OtherContact));

        refused.Status.Should().Be(HttpStatusCode.NotFound);
        WithoutCorrelation(refused.Body!).Should().Be(WithoutCorrelation(unknownRequest.Body!), "nothing tells the document exists");
        refused.Text.Should().NotContain(Upload.ToString());
        _data.DocumentScopeReads.Should().Contain(Upload, "the refusal came from the single-document check");
        _bed.ClassifyCalls.Should().Be(0);
        _bed.TextReads.Should().Be(0);
    }

    [Fact]
    public async Task Classify_AnOwnUploadWhoseInvoiceDecisionCannotBeMade_Is503_DataverseUnavailable_AndIsNeverClassified()
    {
        _data.InvoiceLinkedDocuments[Upload] = Invoice;

        var (status, body, _) = await ClassifyAsync(WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorDataverseUnavailable);
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Classify_ADocumentTheRequesterGateRefuses_NeverReachesTheReadableCheck()
    {
        // Order: the requester-content gate first, so an unknown id and a denied id are the same 404 and the check reads nothing for them.
        var (status, _, _) = await ClassifyAsync(WorkforceContact(Requester), Guid.Parse("021c4000-0000-4000-8000-0000000000d9"));

        status.Should().Be(HttpStatusCode.NotFound);
        _data.DocumentScopeReads.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_ATickedOwnUploadTheReadableCheckRefuses_Is404_LikeAnUnknownRequest_AndWritesNothing()
    {
        SeedUpload(SecondUpload, Requester);
        _data.RestrictedDocuments.Add(SecondUpload);
        RequestAsCreated();

        var refused = await SubmitAsync(WorkforceContact(Requester), Selection(Upload, SecondUpload));
        var unknownRequest = await SubmitAsync(WorkforceContact(OtherContact), Selection(Upload));

        refused.Status.Should().Be(HttpStatusCode.NotFound, "never a silent drop of the ticked file");
        WithoutCorrelation(refused.Body!).Should().Be(WithoutCorrelation(unknownRequest.Body!), "nothing tells the document exists");
        refused.Text.Should().NotContain(SecondUpload.ToString());
        _data.DocumentScopeReads.Should().Contain(SecondUpload);
        _bed.Dataverse.Writes.Should().BeEmpty("nothing is written when any ticked document is refused");
        _bed.Enqueued.Should().BeEmpty();
        _bed.ClassifyCalls.Should().Be(0);
    }

    [Fact]
    public async Task Submit_ATickedOwnUploadWhoseInvoiceDecisionCannotBeMade_Is503_DataverseUnavailable_AndWritesNothing()
    {
        SeedUpload(SecondUpload, Requester);
        _data.InvoiceLinkedDocuments[SecondUpload] = Invoice;
        RequestAsCreated();

        var (status, body, _) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload, SecondUpload));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorDataverseUnavailable);
        _bed.Dataverse.Writes.Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
        (await _bed.Store.ReadRunAsync(RunId, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task Submit_ADocumentTheRequesterGateRefuses_NeverReachesTheReadableCheck()
    {
        var other = Guid.Parse("021c4000-0000-4000-8000-0000000000d9");
        SeedUpload(other, OtherContact);
        RequestAsCreated();

        var (status, _, _) = await SubmitAsync(WorkforceContact(Requester), Selection(other));

        status.Should().Be(HttpStatusCode.NotFound);
        _data.DocumentScopeReads.Should().BeEmpty();
    }

    [Fact]
    public async Task Submit_AnOtherUploadOfTheRequesterTheReadableCheckRefuses_IsLeftOutOfTheRunsContent_AndTheRunIsStillMade()
    {
        // SecondUpload is the requester's own upload that is not ticked: the run would list it as content. It was restricted since.
        SeedUpload(SecondUpload, Requester);
        var thirdUpload = Guid.Parse("021c4000-0000-4000-8000-0000000000d3");
        SeedUpload(thirdUpload, Requester);
        _data.RestrictedDocuments.Add(SecondUpload);
        RequestAsCreated();

        var (status, _, _) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload));

        status.Should().Be(HttpStatusCode.Accepted);
        var run = _bed.Run(RunId).State;
        run.SubjectDocumentIds.Should().Equal(Upload);
        run.ContentDocumentIds.Should().NotContain(SecondUpload);
        run.ContentDocumentIds.Should().Contain([Upload, thirdUpload]);
    }

    [Fact]
    public async Task Submit_AnOtherUploadOfTheRequesterThatCannotBeChecked_Is503_DataverseUnavailable_AndMakesNoRun()
    {
        SeedUpload(SecondUpload, Requester);
        _data.InvoiceLinkedDocuments[SecondUpload] = Invoice;
        RequestAsCreated();

        var (status, body, _) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(ExternalIntakeEndpoints.ErrorDataverseUnavailable);
        (await _bed.Store.ReadRunAsync(RunId, CancellationToken.None)).Should().BeNull();
        _bed.Dataverse.Writes.Should().NotContain(w => w.Entity == IntakeRunStore.RunEntity);
        _bed.Enqueued.Should().BeEmpty();
    }

    /// <summary>The Workforce role as the owner grants it, less Create on the service request (document Create and request AppendTo kept).</summary>
    private void RoleWithoutRequestCreate()
    {
        var withoutRequestCreate = WorkforceCeilingDouble.OwnerPrerequisite.ToDictionary(p => p.Key, p => p.Value);
        withoutRequestCreate["sprk_servicerequest"] = AccessRights.Read | AccessRights.AppendTo | AccessRights.Delete;
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(withoutRequestCreate);
    }

    [Fact]
    public async Task Submit_AWorkforceContactWhoseRoleLacksCreateOnTheRequest_Is403_BeforeAnyRecordOrDocumentRead()
    {
        // The role can still upload (document Create, request AppendTo): only the create route's ceiling refuses it.
        RoleWithoutRequestCreate();
        RequestAsCreated();
        _data.RequesterReadFault = new InvalidOperationException("the record gate must not be asked");

        var (status, body, _) = await SubmitAsync(WorkforceContact(Requester), Selection(Upload));

        status.Should().Be(HttpStatusCode.Forbidden);
        body!["reasonCode"]!.GetValue<string>().Should().Be(WorkforceRoleCeilingGate.DenyBaselinePrivilegeMissing);
        _bed.Dataverse.Mock.Invocations.Should().BeEmpty("no request, document or run is read before the ceiling refuses");
        _bed.Dataverse.Writes.Should().BeEmpty();
        _bed.Enqueued.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ciam-partner")]
    [InlineData("licensed-systemuser")]
    public async Task Submit_ACallerTheCeilingDoesNotApplyTo_SkipsIt_AndIs202(string kind)
    {
        // Must-not-fire control: the ceiling binds workforce contacts only. A CIAM partner contact and a licensed systemuser keep their own
        // access, so a role without request Create neither refuses them nor is read.
        RoleWithoutRequestCreate();
        RequestAsCreated();
        var documentId = Guid.Parse("021c5000-0000-4000-8000-0000000000e2");
        CallerPrincipal caller;
        if (kind == "ciam-partner")
        {
            // A CIAM partner reaches a service request only with the partner switch on (FR-06).
            _partnerServiceRequestsEnabled = true;
            caller = new CallerPrincipal
            {
                Plane = CallerPrincipalPlane.CiamContact,
                ContactId = Requester,
                SystemUserId = null,
                Email = "partner@firm.test",
                ProjectAccess = Array.Empty<CallerProjectAccess>(),
            };
            SeedStampedUpload(documentId, "by-contact-caller");
        }
        else
        {
            caller = WorkforceSystemUser(Requester, SystemUser);
            SeedStampedUpload(documentId, "by-systemuser-caller");
        }

        var (status, body, _) = await SubmitAsync(caller, Selection(documentId));

        status.Should().Be(HttpStatusCode.Accepted, body?.ToJsonString());
        _ceiling.Reads.Should().Be(0, "the ceiling does not apply, so the role is never read");
    }
}
