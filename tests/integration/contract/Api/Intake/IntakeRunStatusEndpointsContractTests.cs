using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Intake;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Api.Intake;

/// <summary>
/// The wire contract of <c>GET /api/intake/requests/{requestId}/runs</c> (spaarke-intake-pipeline-r1 task 024, FR-16): the closed DTO, the
/// output ids only once a run is approved or returned, the one 404 <c>INTAKE_REQUEST_NOT_FOUND</c> whose body differs only by its correlation
/// id, 401 without a token, and 503 <c>INTAKE_STATUS_UNAVAILABLE</c> for a read fault after authorization. A minimal in-process host maps ONLY
/// <see cref="IntakeRunStatusEndpoints.MapIntakeRunStatusEndpoints"/> with a bearer-presence auth handler and a no-op <c>dataverse-query</c>
/// limiter; behind it are the REAL <see cref="IntakeRunStatusService"/> and <see cref="IntakeRunStore"/> over <see cref="IntakeApprovalTestBed"/>,
/// whose runs are brought to each state by the REAL orchestrator. The only double is the caller's rights on the request (the probe's question).
/// </summary>
/// <remarks>Maintain-class (ADR-038, contract).</remarks>
public sealed class IntakeRunStatusEndpointsContractTests
{
    private const string SecretAttention = "ADMIN-ATTENTION-names-the-staging-blob-and-the-counterparty";

    private static string RunsPath(Guid id) => $"/api/intake/requests/{id}/runs";

    private static async Task<(HttpStatusCode Status, JsonObject? Body, string Text)> GetAsync(IntakeApprovalTestBed bed, Caller? caller, Guid? id = null)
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
            opt.AddPolicy("dataverse-query", _ => System.Threading.RateLimiting.RateLimitPartition.GetNoLimiter("dataverse-query-test")));
        builder.Services.AddSingleton(new IntakeRunStatusService(bed.Run.Store, bed.Probe.Object, bed.Run.Logs.CreateLogger<IntakeRunStatusService>()));
        builder.WebHost.UseTestServer();

        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapIntakeRunStatusEndpoints();
        await app.StartAsync();

        var client = app.GetTestClient();
        if (caller is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", caller.Token);
        }

        var response = await client.GetAsync(RunsPath(id ?? IntakeRunTestBed.RequestId));
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)!.AsObject(), text);
    }

    private static string WithoutCorrelation(JsonObject body)
    {
        var copy = body.DeepClone().AsObject();
        copy.Remove("correlationId");
        copy.Remove("traceId");
        return copy.ToJsonString();
    }

    private static JsonObject OnlyRun(JsonObject body) => body["runs"]!.AsArray().Should().ContainSingle().Subject!.AsObject();

    private static string StageStatus(JsonObject run, IntakeRunStage stage) =>
        run["stages"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == stage.ToString())!["status"]!.GetValue<string>();

    private static Guid[] OutputIds(JsonObject run) => run["outputDocumentIds"]!.AsArray().Select(n => n!.GetValue<Guid>()).ToArray();

    [Fact]
    public async Task GetRuns_LeavesOutAnIpChangeRequest_EvenOneThatNamesTheRequest()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Rights[Alice.Token] = AccessRights.Read;
        var ipChange = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        ipChange.Id = Guid.NewGuid();
        ipChange[IntakeRunStore.RunJobType] = new Microsoft.Xrm.Sdk.OptionSetValue((int)ProcessingJobType.IpFactsChanged);
        bed.Run.Dataverse.Seed(ipChange);

        var (status, body, _) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        OnlyRun(body!)["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
    }

    [Fact]
    public async Task GetRuns_WithRead_AwaitingApproval_Is200_WithTheStagesAndNoOutputIds()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Rights[Alice.Token] = AccessRights.Read; // Read alone is enough: a status read needs no Write

        var (status, body, _) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        body!["requestId"]!.GetValue<Guid>().Should().Be(IntakeRunTestBed.RequestId);
        body["requestStage"]!.GetValue<string>().Should().Be("AwaitingApproval");
        var run = OnlyRun(body);
        run["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
        run["status"]!.GetValue<string>().Should().Be(nameof(ProcessingJobStatus.InProgress));
        run["currentStage"]!.GetValue<string>().Should().Be(nameof(IntakeRunStage.Approve));
        run["createdOn"].Should().NotBeNull();
        run["stages"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()).Should().Equal(Enum.GetNames<IntakeRunStage>());
        foreach (var done in new[] { IntakeRunStage.Receive, IntakeRunStage.Store, IntakeRunStage.Classify, IntakeRunStage.Route, IntakeRunStage.Analyse, IntakeRunStage.Build, IntakeRunStage.Persist })
        {
            StageStatus(run, done).Should().Be(IntakeStageStatuses.Completed, done.ToString());
        }

        StageStatus(run, IntakeRunStage.Approve).Should().Be(IntakeStageStatuses.AwaitingApproval);
        StageStatus(run, IntakeRunStage.Return).Should().Be(IntakeStageStatuses.Pending);
        OutputIds(run).Should().BeEmpty("output document ids are withheld until the run is approved (FR-11)");
    }

    [Fact]
    public async Task GetRuns_TheBody_IsTheClosedDto_AndCarriesNoTextOrAdminAttention()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var row = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        row[IntakeRunStore.RunErrorCode] = "INTAKE_ENGINE_TIMEOUT";
        row[IntakeRunStore.RunErrorMessage] = SecretAttention;
        bed.Run.Dataverse.Seed(row);
        bed.Run.Dataverse.Mock.Invocations.Clear(); // only the status read's own queries below

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        body!.Select(p => p.Key).Should().BeEquivalentTo("requestId", "requestStage", "runs");
        OnlyRun(body!).Select(p => p.Key).Should().BeEquivalentTo(
            "runId", "status", "currentStage", "stages", "createdOn", "completedOn", "outputDocumentIds");
        OnlyRun(body!)["stages"]!.AsArray().SelectMany(s => s!.AsObject().Select(p => p.Key)).Distinct().Should().BeEquivalentTo("name", "status", "at");
        text.Should().NotContain(SecretAttention).And.NotContain("INTAKE_ENGINE_TIMEOUT")
            .And.NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);

        // The admin-attention columns are never even asked for (the in-memory store returns every column, so the query is the evidence).
        var query = bed.Run.Dataverse.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync))
            .Select(i => (QueryExpression)i.Arguments[0]).Should().ContainSingle().Subject;
        query.ColumnSet.Columns.Should().NotContain([IntakeRunStore.RunErrorCode, IntakeRunStore.RunErrorMessage]);
    }

    /// <summary>Seeds the output document's row: active (statecode 0) and filed on <paramref name="requestId"/>.</summary>
    private static void SeedOutputDocument(IntakeApprovalTestBed bed, Guid requestId, int stateCode = 0) =>
        bed.Run.Dataverse.Seed(new Entity(IntakeRunStore.DocumentEntity, IntakeRunTestBed.OutputDocumentId)
        {
            ["statecode"] = new OptionSetValue(stateCode),
            [IntakeRunStore.DocumentRequest] = new EntityReference(IntakeRunStore.RequestEntity, requestId),
        });

    /// <summary>
    /// The caller's own rights on each output document (the probe's set question): <paramref name="rights"/> for every one, where null is
    /// "Dataverse gave no answer". Records the document ids asked.
    /// </summary>
    private static List<Guid> CallerRightsOnOutputs(IntakeApprovalTestBed bed, AccessRights? rights)
    {
        var asked = new List<Guid>();
        bed.Probe.Setup(p => p.GetCallerRightsForRecordsOrUnknownAsync(
                It.IsAny<string?>(), It.IsAny<IReadOnlyList<(string EntitySet, Guid RecordId)>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? token, IReadOnlyList<(string EntitySet, Guid RecordId)> targets, CancellationToken _) =>
            {
                token.Should().Be(Alice.Token, "the rights are asked as the caller");
                targets.Should().OnlyContain(t => t.EntitySet == "sprk_documents");
                asked.AddRange(targets.Select(t => t.RecordId));
                return targets.Select(_ => rights).ToList();
            });
        return asked;
    }

    [Fact]
    public async Task GetRuns_OnceApproved_AndOnceReturned_GivesTheOutputIds()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        SeedOutputDocument(bed, IntakeRunTestBed.RequestId);
        var asked = CallerRightsOnOutputs(bed, AccessRights.Read);

        bed.Run.Approve(bed.RunId); // approved, its continuation not run yet
        var (_, approvedBody, _) = await GetAsync(bed, Alice);
        var approved = OnlyRun(approvedBody!);
        StageStatus(approved, IntakeRunStage.Approve).Should().Be(IntakeStageStatuses.Completed);
        OutputIds(approved).Should().Equal(IntakeRunTestBed.OutputDocumentId);

        await bed.Run.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(bed.RunId), CancellationToken.None); // Return, Record, Completed
        var (_, returnedBody, _) = await GetAsync(bed, Alice);
        returnedBody!["requestStage"]!.GetValue<string>().Should().Be("Returned");
        var returned = OnlyRun(returnedBody);
        returned["status"]!.GetValue<string>().Should().Be(nameof(ProcessingJobStatus.Completed));
        returned["completedOn"].Should().NotBeNull();
        StageStatus(returned, IntakeRunStage.Return).Should().Be(IntakeStageStatuses.Completed);
        OutputIds(returned).Should().Equal(IntakeRunTestBed.OutputDocumentId);
        asked.Should().OnlyContain(id => id == IntakeRunTestBed.OutputDocumentId);
    }

    // Review 2 (K1 taken as a fix): intake outputs are created Restricted, so Read on the request does not imply Read on them. An output the
    // caller cannot open is not shown; a rights answer Dataverse did not give is 503, never a partial list. The test above is the control.
    [Fact]
    public async Task GetRuns_OnceApproved_AnOutputTheCallerCannotOpen_IsDropped()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        SeedOutputDocument(bed, IntakeRunTestBed.RequestId);
        var asked = CallerRightsOnOutputs(bed, AccessRights.Write); // rights on it, but not Read
        bed.Run.Approve(bed.RunId);

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        OutputIds(OnlyRun(body!)).Should().BeEmpty();
        text.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
        asked.Should().Equal(IntakeRunTestBed.OutputDocumentId);

        // Issue #3519: the internal filter asks about the ids themselves, has no capped list, and never reports "may be incomplete".
        OnlyRun(body!)["outputsMayBeIncomplete"].Should().BeNull();
        text.Should().NotContain("outputsMayBeIncomplete");
    }

    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheCallersRightsOnAnOutputAreUnanswered_Is503()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        SeedOutputDocument(bed, IntakeRunTestBed.RequestId);
        CallerRightsOnOutputs(bed, rights: null);
        bed.Run.Approve(bed.RunId);

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.StatusUnavailableCode);
        text.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
    }

    // Review 2 K3: the filed-on-the-request read faulting is 503 as well.
    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheOutputDocumentReadFaults_Is503()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        CallerRightsOnOutputs(bed, AccessRights.Read);
        bed.Run.Approve(bed.RunId);
        bed.Run.Dataverse.Mock.Setup(s => s.RetrieveAsync(IntakeRunStore.DocumentEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("SECRET-DOCUMENT-READ"));

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.StatusUnavailableCode);
        text.Should().NotContain("SECRET-DOCUMENT-READ").And.NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
    }

    // uac-r2 ruling item 3 (internal): an output id is shown only when its document is active and filed on THIS request; the approved
    // test above (the document filed on the request) is the must-not-fire control.
    [Theory]
    [InlineData("missing")]
    [InlineData("another-request")]
    [InlineData("inactive")]
    public async Task GetRuns_OnceApproved_AnOutputNotFiledOnThisRequest_IsDropped(string kind)
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        switch (kind)
        {
            case "another-request":
                SeedOutputDocument(bed, Guid.Parse("02400000-0000-4000-8000-0000000000a9"));
                break;
            case "inactive":
                SeedOutputDocument(bed, IntakeRunTestBed.RequestId, stateCode: 1);
                break;
        }

        bed.Run.Approve(bed.RunId);
        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        StageStatus(OnlyRun(body!), IntakeRunStage.Approve).Should().Be(IntakeStageStatuses.Completed, "the run IS approved");
        OutputIds(OnlyRun(body!)).Should().BeEmpty();
        text.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
    }

    // uac-r2 ruling item 4: the run query names its columns explicitly, and only the status columns.
    private static readonly string[] StatusColumns =
    [
        IntakeRunStore.RunRequest, IntakeRunStore.RunJobType, IntakeRunStore.RunStatus, IntakeRunStore.RunCurrentStage, IntakeRunStore.RunState,
        IntakeRunStore.RunCreatedOn, IntakeRunStore.RunStarted, IntakeRunStore.RunCompleted,
    ];

    /// <summary>What is wrong with a run query's column list: every column, or any column outside <see cref="StatusColumns"/>.</summary>
    private static IReadOnlyList<string> ColumnViolations(ColumnSet columns) =>
        columns.AllColumns
            ? ["AllColumns"]
            : columns.Columns.Where(c => !StatusColumns.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();

    [Fact]
    public async Task GetRuns_TheRunQuery_SelectsExactlyTheStatusColumns()
    {
        // The check's own controls: it fires on every column and on one admin-attention column, and not on the status list.
        ColumnViolations(new ColumnSet(true)).Should().NotBeEmpty("must fire: every column");
        ColumnViolations(new ColumnSet([.. StatusColumns, IntakeRunStore.RunErrorMessage])).Should().Equal(IntakeRunStore.RunErrorMessage);
        ColumnViolations(new ColumnSet([.. StatusColumns, IntakeRunStore.RunHarnessKey])).Should().Equal(IntakeRunStore.RunHarnessKey);
        ColumnViolations(new ColumnSet(StatusColumns)).Should().BeEmpty("must not fire: the status columns");

        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Dataverse.Mock.Invocations.Clear();

        var (status, _, _) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        var query = bed.Run.Dataverse.Mock.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync))
            .Select(i => (QueryExpression)i.Arguments[0]).Should().ContainSingle().Subject;
        query.EntityName.Should().Be(IntakeRunStore.RunEntity);
        ColumnViolations(query.ColumnSet).Should().BeEmpty();
        query.ColumnSet.Columns.Should().BeEquivalentTo(StatusColumns);
    }

    // Beyond the stated contract (one line): a REJECTED run is neither approved nor returned, so its outputs must stay withheld (FR-11).
    [Fact]
    public async Task GetRuns_ARejectedRun_GivesNoOutputIds()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var row = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        state.RejectedOn = bed.Run.Time.GetUtcNow();
        row[IntakeRunStore.RunState] = state.Serialize();
        row[IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Cancelled);
        bed.Run.Dataverse.Seed(row);

        var (_, body, _) = await GetAsync(bed, Alice);

        var run = OnlyRun(body!);
        StageStatus(run, IntakeRunStage.Approve).Should().Be(IntakeStageStatuses.Rejected);
        StageStatus(run, IntakeRunStage.Return).Should().Be(IntakeStageStatuses.Skipped);
        OutputIds(run).Should().BeEmpty();
    }

    [Fact]
    public async Task GetRuns_AHeldRun_ShowsItsStageHeld_WithoutTheHoldCode()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var row = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        var state = IntakeRunState.Parse(row.GetAttributeValue<string>(IntakeRunStore.RunState));
        var heldAt = bed.Run.Time.GetUtcNow();
        state.Held = new IntakeRunHold(nameof(IntakeRunStage.Approve), "INTAKE_SECRET_HOLD_CODE", heldAt);
        row[IntakeRunStore.RunState] = state.Serialize();
        bed.Run.Dataverse.Seed(row);

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        var approve = OnlyRun(body!)["stages"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == nameof(IntakeRunStage.Approve))!;
        approve["status"]!.GetValue<string>().Should().Be(IntakeStageStatuses.Held);
        approve["at"]!.GetValue<DateTimeOffset>().Should().Be(heldAt);
        text.Should().NotContain("INTAKE_SECRET_HOLD_CODE", "the hold code is admin-attention, not requester status");
    }

    [Fact]
    public async Task GetRuns_AnOfficeJobOnTheSameRequest_NeverAppears()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var officeJob = Guid.Parse("02400000-0000-4000-8000-0000000000b1");
        bed.Run.Dataverse.Seed(new Entity(IntakeRunStore.RunEntity, officeJob)
        {
            [IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId),
            [IntakeRunStore.RunJobType] = new OptionSetValue((int)ProcessingJobType.DocumentSave),
            [IntakeRunStore.RunStatus] = new OptionSetValue((int)ProcessingJobStatus.Completed),
            [IntakeRunStore.RunCreatedOn] = DateTime.UtcNow,
        });

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        OnlyRun(body!)["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
        text.Should().NotContain(officeJob.ToString());
    }

    /// <summary>Task 405an: a mark "deleted by a person" of the rules engine, as the application writes it.</summary>
    private static Entity DeletionMark() => Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.DeletionMarkRequest(
        new Sprk.Bff.Api.Services.Rules.Evaluation.ActionDeletionMark(Guid.NewGuid(), Guid.NewGuid(), 1, [], Guid.NewGuid(), NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0)),
        ofPeriod: false, Guid.NewGuid()).Target;

    [Fact(DisplayName = "405an (uac-r2 2026-12-26): the run status of a request never shows a mark of the rules engine, not even one that would name the request")]
    public async Task GetRuns_ADeletionMark_NeverAppears()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var mark = DeletionMark();
        mark[IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        mark[IntakeRunStore.RunCreatedOn] = DateTime.UtcNow;
        bed.Run.Dataverse.Seed(mark);

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.OK);
        OnlyRun(body!)["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
        text.Should().NotContain(mark.Id.ToString());
    }

    [Fact]
    public async Task GetRuns_NoRead_UnknownId_AFault_OrNotAnIntakeRequest_IsOne404_WhoseBodyDiffersOnlyByCorrelationId()
    {
        // The probe double answers per record (review 1, K4): Dataverse gives the caller no rights on a row that does not exist, so the
        // FILTER refuses the unknown id and nothing is read; the shared bed's default answers every id, which would let the handler decide.
        var unknownId = Guid.Parse("02400000-0000-4000-8000-0000000000ee");
        var unknown = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        unknown.Probe.Setup(p => p.GetCallerRightsAsync(It.IsAny<string?>(), It.IsAny<string>(), unknownId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.None);
        unknown.Run.Dataverse.Mock.Invocations.Clear();
        var (unknownStatus, unknownBody, _) = await GetAsync(unknown, Alice, unknownId);

        var noRead = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        noRead.Rights[Alice.Token] = AccessRights.Write; // Write without Read is no read
        noRead.Run.Dataverse.Mock.Invocations.Clear();
        var (noReadStatus, noReadBody, noReadText) = await GetAsync(noRead, Alice);

        var fault = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        fault.RightsFault.Add(Alice.Token);
        fault.Run.Dataverse.Mock.Invocations.Clear();
        var (faultStatus, faultBody, _) = await GetAsync(fault, Alice);

        var notIntake = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        notIntake.SetRequestColumn(IntakeRunStore.RequestIntakeStage, null); // an outbound inquiry shares the table
        var (notIntakeStatus, notIntakeBody, _) = await GetAsync(notIntake, Alice);

        new[] { unknownStatus, noReadStatus, faultStatus, notIntakeStatus }.Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        unknownBody!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.RequestNotFoundCode);
        unknownBody["correlationId"].Should().NotBeNull();
        WithoutCorrelation(noReadBody!).Should().Be(WithoutCorrelation(unknownBody));
        WithoutCorrelation(faultBody!).Should().Be(WithoutCorrelation(unknownBody));
        WithoutCorrelation(notIntakeBody!).Should().Be(WithoutCorrelation(unknownBody));
        noReadText.Should().NotContain(noRead.RunId.ToString());

        // A refused caller never reaches the handler: neither the request read nor the run read happens.
        foreach (var refused in new[] { unknown, noRead, fault })
        {
            refused.Run.Dataverse.Mock.Invocations.Should().NotContain(i =>
                i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync) || i.Method.Name == nameof(IGenericEntityService.RetrieveAsync));
        }
    }

    [Fact]
    public async Task GetRuns_WithNoToken_Is401_AndNothingIsAsked()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();

        var (status, _, _) = await GetAsync(bed, caller: null);

        status.Should().Be(HttpStatusCode.Unauthorized);
        bed.Probe.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task GetRuns_AReadFaultAfterAuthorization_Is503_WithTheCodeAndNoExceptionText()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Dataverse.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("SECRET-QUERY-DETAIL sprk_processingjob"));

        var (status, body, text) = await GetAsync(bed, Alice);

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.StatusUnavailableCode);
        body["correlationId"].Should().NotBeNull();
        text.Should().NotContain("SECRET-QUERY-DETAIL");
    }
}

/// <summary>Bearer-presence auth for the in-process host; the token itself is read by the service.</summary>
public sealed class IntakeStatusFakeAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IntakeStatusFakeAuth";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey("Authorization"))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim("oid", "02400000-0000-4000-8000-0000000000aa"), new Claim("tid", "02400000-0000-4000-8000-0000000000ab")], SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
