using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Dataverse.Privileges;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.ExternalAccess;

/// <summary>
/// The wire contract of <c>GET /api/v1/external/servicerequests/{id}/runs</c> (spaarke-intake-pipeline-r1 task 024, FR-16): the Front Door
/// requester gets the same closed DTO as the internal route for their own request; another contact, no contact, an unknown id and a read fault
/// while deciding are one 404 <c>INTAKE_REQUEST_NOT_FOUND</c> with no data; no token is 401; a read fault after authorization is 503.
/// A minimal in-process host maps the route through <see cref="ExternalIntakeRunStatusEndpoints.MapExternalIntakeRunStatusEndpoints"/> on a
/// <c>/api/v1/external</c> group whose principal filter is a stub (the caller principal is the module boundary). Real below the route: the
/// <see cref="ExternalIntakeRunStatusAuthorizationFilter"/>, the PRODUCTION module registry (built by <c>AddExternalAccess</c>, partner switch
/// bound), the message routes' requester scope, <see cref="RecordService"/> over a doubled Dataverse row read, and the
/// <see cref="IntakeRunStatusService"/> over <see cref="IntakeApprovalTestBed"/>'s run, brought to Awaiting approval by the real orchestrator.
/// </summary>
/// <remarks>Maintain-class (ADR-038, contract).</remarks>
public sealed class ExternalIntakeRunStatusEndpointsContractTests
{
    private static readonly Guid Requester = Guid.Parse("02400000-0000-4000-8000-00000000c0a1");

    private readonly Mock<IDataverseService> _rows = new();

    /// <summary>The request's document list as <c>GET /servicerequests/{id}/documents</c> reads it (its requester, links and rows).</summary>
    private readonly RunStatusDocumentData _data = new() { Requester = Requester };

    /// <summary>The Workforce role the group's ceiling filter reads; by default every privilege the external routes need.</summary>
    private readonly WorkforceCeilingDouble _ceiling = new();

    /// <summary>The invoice (a') predicate, when a test needs one; none is registered otherwise.</summary>
    private ExternalInvoiceHiding? _hideInvoices;

    public ExternalIntakeRunStatusEndpointsContractTests()
    {
        // The app-only record read the requester scope makes: the request names its requester; any other id does not exist.
        _rows.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, Guid id, string[] _, CancellationToken _) =>
                entity == IntakeRunStore.RequestEntity && id == IntakeRunTestBed.RequestId
                    ? Task.FromResult(new Entity(entity, id) { ["sprk_requestedby"] = new EntityReference("contact", Requester) })
                    : throw new InvalidOperationException("Record Does Not Exist"));
    }

    private static CallerPrincipal WorkforceContact(Guid contactId) => new()
    {
        Plane = CallerPrincipalPlane.Workforce,
        ContactId = contactId,
        SystemUserId = null,
        Email = "staff@customer.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    private static CallerPrincipal Ciam(Guid contactId) => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = contactId,
        Email = "partner@outside.test",
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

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

    private async Task<(HttpStatusCode Status, JsonObject? Body, string Text)> GetAsync(
        IntakeApprovalTestBed bed, CallerPrincipal? principal, bool authenticated = true, Guid? id = null, bool partnerSwitch = false)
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
        builder.Services.AddSingleton(ProductionRegistry(partnerSwitch));
        builder.Services.AddSingleton(new RecordService(_rows.Object, NullLogger<RecordService>.Instance));
        builder.Services.AddSingleton<ExternalDataService>(_data);
        builder.Services.AddSingleton<IDataversePrivilegeChecker>(_ceiling);
        if (_hideInvoices is not null)
        {
            builder.Services.AddSingleton(_hideInvoices);
        }

        builder.Services.AddSingleton(new IntakeRunStatusService(bed.Run.Store, bed.Probe.Object, bed.Run.Logs.CreateLogger<IntakeRunStatusService>()));
        builder.WebHost.UseTestServer();

        await using var app = builder.Build();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        // The group's principal filter, stubbed: the resolved caller principal is the module boundary (the real group also runs it).
        var externalGroup = app.MapGroup("/api/v1/external").RequireAuthorization();
        externalGroup.AddEndpointFilter(async (context, next) =>
        {
            if (principal is not null)
            {
                context.HttpContext.Items[CallerPrincipal.HttpContextItemsKey] = principal;
            }

            return await next(context);
        });
        externalGroup.AddWorkforceCeilingFilter(); // the REAL group's ceiling filter, after the principal, as ExternalAccessEndpoints adds it
        externalGroup.MapExternalIntakeRunStatusEndpoints();
        await app.StartAsync();

        var client = app.GetTestClient();
        if (authenticated)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "external-token");
        }

        var response = await client.GetAsync($"/api/v1/external/servicerequests/{id ?? IntakeRunTestBed.RequestId}/runs");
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

    private static bool RunsWereRead(IntakeApprovalTestBed bed) =>
        bed.Run.Dataverse.Mock.Invocations.Any(i => i.Method.Name == nameof(IGenericEntityService.RetrieveMultipleAsync));

    [Fact]
    public async Task GetRuns_AsTheRequester_Is200_WithTheSameClosedShape()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!.Select(p => p.Key).Should().BeEquivalentTo("requestId", "requestStage", "runs");
        body!["requestStage"]!.GetValue<string>().Should().Be("AwaitingApproval");
        var run = body!["runs"]!.AsArray().Should().ContainSingle().Subject!.AsObject();
        run.Select(p => p.Key).Should().BeEquivalentTo("runId", "status", "currentStage", "stages", "createdOn", "completedOn", "outputDocumentIds");
        run["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
        run["stages"]!.AsArray().Should().HaveCount(Enum.GetValues<IntakeRunStage>().Length);
        run["outputDocumentIds"]!.AsArray().Should().BeEmpty("the run waits for approval");
        text.Should().NotContain(IntakeRunTestBed.SecretDocumentText).And.NotContain(IntakeRunTestBed.SecretReasoning);

        // The external plane never asks the caller-token (OBO) question.
        bed.Probe.Invocations.Should().BeEmpty();
        _data.DocumentListCalls.Should().Be(0, "no run has released outputs, so the document list is not asked");
    }

    [Fact]
    public async Task GetRuns_LeavesOutAnIpChangeRequest_EvenOneThatNamesTheRequest()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var ipChange = bed.Run.Dataverse.Get(IntakeRunStore.RunEntity, bed.RunId);
        ipChange.Id = Guid.NewGuid();
        ipChange[IntakeRunStore.RunJobType] = new OptionSetValue((int)Sprk.Bff.Api.Models.ProcessingJobType.IpFactsChanged);
        bed.Run.Dataverse.Seed(ipChange);

        var (status, body, _) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!["runs"]!.AsArray().Should().ContainSingle().Which!["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
    }

    /// <summary>Task 405an: a mark "deleted by a person" of the rules engine, as the application writes it.</summary>
    private static Entity DeletionMark() => Sprk.Bff.Api.Services.Rules.Evaluation.RunRecorder.DeletionMarkRequest(
        new Sprk.Bff.Api.Services.Rules.Evaluation.ActionDeletionMark(Guid.NewGuid(), Guid.NewGuid(), 1, [], Guid.NewGuid(), NodaTime.Instant.FromUtc(2026, 12, 26, 9, 0)),
        ofPeriod: false, Guid.NewGuid()).Target;

    [Fact(DisplayName = "405an (uac-r2 2026-12-26): the requester's run status never shows a mark of the rules engine, not even one that would name the request")]
    public async Task GetRuns_ADeletionMark_NeverAppears()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var mark = DeletionMark();
        mark[IntakeRunStore.RunRequest] = new EntityReference(IntakeRunStore.RequestEntity, IntakeRunTestBed.RequestId);
        mark[IntakeRunStore.RunCreatedOn] = DateTime.UtcNow;
        bed.Run.Dataverse.Seed(mark);

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!["runs"]!.AsArray().Should().ContainSingle().Which!["runId"]!.GetValue<Guid>().Should().Be(bed.RunId);
        text.Should().NotContain(mark.Id.ToString());
    }

    // uac-r2 ruling item 3: the output ids are only those the requester's own GET /servicerequests/{id}/documents would list.
    [Fact]
    public async Task GetRuns_OnceApproved_GivesOnlyTheOutputIds_TheRequestersDocumentListWouldReturn()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Approve(bed.RunId);

        // Must-not-fire: the output document is in the requester's list.
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId), Document(IntakeRunTestBed.DocumentId)];
        var (listedStatus, listedBody, _) = await GetAsync(bed, WorkforceContact(Requester));

        // Must-fire: the list does not return it (not filed on the request, withheld by the list's rules, or hidden by its invoice).
        _data.Documents = [Document(IntakeRunTestBed.DocumentId)];
        var (unlistedStatus, unlistedBody, unlistedText) = await GetAsync(bed, WorkforceContact(Requester));

        // Must-fire: the list returns it, but it belongs to an invoice the caller may not see (the list's invoice rule).
        var hiddenInvoice = Guid.Parse("02400000-0000-4000-8000-0000000000c9");
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId, hiddenInvoice)];
        _hideInvoices = HidingAllInvoices;
        var (hiddenStatus, hiddenBody, _) = await GetAsync(bed, WorkforceContact(Requester));

        new[] { listedStatus, unlistedStatus, hiddenStatus }.Should().OnlyContain(s => s == HttpStatusCode.OK);
        OutputIds(listedBody!).Should().Equal(IntakeRunTestBed.OutputDocumentId);
        OutputIds(unlistedBody!).Should().BeEmpty();
        unlistedText.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
        OutputIds(hiddenBody!).Should().BeEmpty();
        _data.DocumentListCalls.Should().Be(3);
        _data.ListedParents.Should().OnlyContain(p =>
            p.Kind == ExternalDataService.DocumentParentKind.ServiceRequest && p.Id == IntakeRunTestBed.RequestId);
    }

    // Issue #3519: the requester's document list was cut short at its row cap and one released output is past it. The visible id is kept,
    // the dropped one is not named, and the run says so instead of silently showing fewer outputs.
    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheDocumentListIsTruncated_AndAnOutputIsPastTheCap_SaysOutputsMayBeIncomplete()
    {
        var bed = await ApprovedWithTwoOutputsAsync();
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)]; // the other output is past the cap
        _data.Truncated = true;

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        OutputIds(body!).Should().Equal(IntakeRunTestBed.OutputDocumentId);
        text.Should().NotContain(PastTheCapDocumentId.ToString());
        var run = body!["runs"]!.AsArray().Single()!.AsObject();
        run["outputsMayBeIncomplete"]!.GetValue<bool>().Should().BeTrue();
        run.Select(p => p.Key).Should().BeEquivalentTo(
            "runId", "status", "currentStage", "stages", "createdOn", "completedOn", "outputDocumentIds", "outputsMayBeIncomplete");

        // One log line, ids and counts only (ADR-015).
        var logged = bed.Run.Logs.AllText();
        logged.Should().Contain("outputsMayBeIncomplete").And.Contain(IntakeRunTestBed.RequestId.ToString());
        logged.Should().NotContain(PastTheCapDocumentId.ToString()).And.NotContain(IntakeRunTestBed.SecretDocumentText);
    }

    // Must-not-fire: a complete list (not truncated) drops an unlisted id as before, with no new field on the wire.
    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheDocumentListIsComplete_AnUnlistedOutputIsDropped_WithNoIncompleteField()
    {
        var bed = await ApprovedWithTwoOutputsAsync();
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)];

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        OutputIds(body!).Should().Equal(IntakeRunTestBed.OutputDocumentId);
        text.Should().NotContain("outputsMayBeIncomplete");
        bed.Run.Logs.AllText().Should().NotContain("outputsMayBeIncomplete");
    }

    // Issue #3519 review: the flag must not depend on which ids are missing. An output can be absent because the requester may not see it
    // (internal-only, Restricted, hidden invoice), so a per-run flag would tell them which run holds such an output. Run A has an output the
    // list does not show; run B has every output visible. On a truncated list both are flagged identically.
    // Run A holds an output the requester cannot see; run B holds only visible outputs. Both carry the flag, so it says nothing about
    // the withheld output.
    [Fact]
    public async Task GetRuns_WhenTheDocumentListIsTruncated_ARunWithAWithheldOutputAndARunWithoutOneAreFlaggedIdentically()
    {
        var bed = await ApprovedWithTwoOutputsAsync();
        var runB = await bed.Run.CreateApprovedRunWithOutputsOfAsync(bed.RunId, "issue-3519-second-run");
        bed.Run.RemoveOutputDocument(runB, PastTheCapDocumentId); // run B released only the visible output
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)];
        _data.Truncated = true;

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        var runs = body!["runs"]!.AsArray().ToDictionary(r => r!["runId"]!.GetValue<Guid>(), r => r!.AsObject());
        runs[bed.RunId]["outputsMayBeIncomplete"]!.GetValue<bool>().Should().BeTrue();
        runs[runB]["outputsMayBeIncomplete"]!.GetValue<bool>().Should().BeTrue("a run that lost nothing is flagged like the one that did");
        runs[bed.RunId].Select(p => p.Key).Should().BeEquivalentTo(runs[runB].Select(p => p.Key));
        // The withheld id is still never named.
        text.Should().NotContain(PastTheCapDocumentId.ToString());
        runs[bed.RunId]["outputDocumentIds"]!.AsArray().Should().HaveCount(1);
        runs[runB]["outputDocumentIds"]!.AsArray().Should().HaveCount(1);
    }

    // A truncated list that still shows every released output flags the runs too: the flag does not depend on which ids are missing.
    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheDocumentListIsTruncated_ButEveryOutputIsListed_StillFlagsTheRun()
    {
        var bed = await ApprovedWithTwoOutputsAsync();
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId), Document(PastTheCapDocumentId)];
        _data.Truncated = true;

        var (status, body, _) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        OutputIds(body!).Should().BeEquivalentTo([IntakeRunTestBed.OutputDocumentId, PastTheCapDocumentId]);
        body!["runs"]!.AsArray().Single()!["outputsMayBeIncomplete"]!.GetValue<bool>().Should().BeTrue();
    }

    // Must-not-fire: a complete list flags no run, even when one of two runs holds an output the requester cannot see.
    [Fact]
    public async Task GetRuns_WhenTheDocumentListIsComplete_NoRunIsFlagged_EvenWithAWithheldOutput()
    {
        var bed = await ApprovedWithTwoOutputsAsync();
        await bed.Run.CreateApprovedRunWithOutputsOfAsync(bed.RunId, "issue-3519-second-run");
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)];

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        body!["runs"]!.AsArray().Should().HaveCount(2);
        text.Should().NotContain("outputsMayBeIncomplete");
        bed.Run.Logs.AllText().Should().NotContain("outputsMayBeIncomplete");
    }

    private static readonly Guid PastTheCapDocumentId = Guid.Parse("02400000-0000-4000-8000-0000000000d9");

    /// <summary>An approved run that released two outputs: the harness's one and <see cref="PastTheCapDocumentId"/>.</summary>
    private static async Task<IntakeApprovalTestBed> ApprovedWithTwoOutputsAsync()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.AddOutputDocument(bed.RunId, "issue-3519-second-output", PastTheCapDocumentId);
        bed.Run.Approve(bed.RunId);
        return bed;
    }

    // Review 2 F4: the document list's own workforce ceiling (Read on the request and on sprk_document) applies to the output ids too.
    [Fact]
    public async Task GetRuns_OnceApproved_AWorkforceRoleWithoutDocumentRead_SeesNoOutputIds()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Approve(bed.RunId);
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)];
        var runsOnly = new Dictionary<string, AccessRights>
        {
            [IntakeRunStore.RequestEntity] = AccessRights.Read,
            [IntakeRunStore.RunEntity] = AccessRights.Read,
        };

        // Must-fire: the role passes the runs route's ceiling but not the document list's.
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(runsOnly);
        var (withoutStatus, withoutBody, withoutText) = await GetAsync(bed, WorkforceContact(Requester));

        // Must-not-fire: the same role with Read on sprk_document.
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(new Dictionary<string, AccessRights>(runsOnly) { ["sprk_document"] = AccessRights.Read });
        var (withStatus, withBody, _) = await GetAsync(bed, WorkforceContact(Requester));

        withoutStatus.Should().Be(HttpStatusCode.OK);
        OutputIds(withoutBody!).Should().BeEmpty();
        withoutText.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString());
        withStatus.Should().Be(HttpStatusCode.OK);
        OutputIds(withBody!).Should().Equal(IntakeRunTestBed.OutputDocumentId);
    }

    [Fact]
    public async Task GetRuns_OnceApproved_WhenTheDocumentListCheckCannotBeMade_Is503_WithNoPartialAnswer()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Approve(bed.RunId);
        _data.Documents = [Document(IntakeRunTestBed.OutputDocumentId)];
        _data.RequesterReadFault = new ExternalDataService.DataverseUnavailableException("SECRET-REQUESTER-READ");

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.StatusUnavailableCode);
        text.Should().NotContain(IntakeRunTestBed.OutputDocumentId.ToString()).And.NotContain("SECRET-REQUESTER-READ");
    }

    // uac-r2 check 1: a request the requester scope VETOES (linked to an invoice the caller may not see) is the same 404 as an unknown id.
    [Fact]
    public async Task GetRuns_ARequestVetoedByItsInvoice_IsTheSame404_AsAnUnknownId_WithNoRunRead()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        var (unknownStatus, unknownBody, _) = await GetAsync(bed, WorkforceContact(Requester), id: Guid.Parse("02400000-0000-4000-8000-0000000000ee"));

        var linkColumn = InvoiceLinks.LinkColumnsOf(IntakeRunStore.RequestEntity).Should().NotBeEmpty().And.Subject.First();
        var invoice = Guid.Parse("02400000-0000-4000-8000-0000000000c8");
        _rows.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string entity, Guid id, string[] _, CancellationToken _) =>
                entity == IntakeRunStore.RequestEntity && id == IntakeRunTestBed.RequestId
                    ? Task.FromResult(new Entity(entity, id)
                    {
                        ["sprk_requestedby"] = new EntityReference("contact", Requester),
                        [linkColumn] = new EntityReference("sprk_invoice", invoice),
                    })
                    : throw new InvalidOperationException("Record Does Not Exist"));
        _hideInvoices = HidingAllInvoices;
        bed.Run.Dataverse.Mock.Invocations.Clear();

        var (vetoedStatus, vetoedBody, vetoedText) = await GetAsync(bed, WorkforceContact(Requester));

        // Must-not-fire control: the same request with its invoice visible is the requester's 200.
        _hideInvoices = ShowingAllInvoices;
        var (visibleStatus, _, _) = await GetAsync(bed, WorkforceContact(Requester));

        unknownStatus.Should().Be(HttpStatusCode.NotFound);
        vetoedStatus.Should().Be(HttpStatusCode.NotFound);
        WithoutCorrelation(vetoedBody!).Should().Be(WithoutCorrelation(unknownBody!));
        vetoedText.Should().NotContain(bed.RunId.ToString());
        visibleStatus.Should().Be(HttpStatusCode.OK);
    }

    // uac-r2 ruling (a), item 6: the route's workforce ceiling is ReadServiceRequestRuns, decided before the requester check.
    [Fact]
    public async Task GetRuns_AWorkforceContact_WhoseRoleHoldsBothPrivileges_Is200()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(new Dictionary<string, AccessRights>
        {
            [IntakeRunStore.RequestEntity] = AccessRights.Read,
            [IntakeRunStore.RunEntity] = AccessRights.Read,
        });

        var (status, _, _) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.OK);
        _ceiling.Reads.Should().Be(1);
    }

    [Fact]
    public async Task GetRuns_AWorkforceContact_WhoseRoleLacksProcessingJobRead_Is403_PrivilegeMissing_BeforeAnyRead()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        _ceiling.Ceiling = WorkforceRoleCeiling.Available(new Dictionary<string, AccessRights>
        {
            [IntakeRunStore.RequestEntity] = AccessRights.Read | AccessRights.Create | AccessRights.AppendTo,
            [IntakeRunStore.RunEntity] = AccessRights.Create | AccessRights.Write, // everything but Read
        });
        bed.Run.Dataverse.Mock.Invocations.Clear();

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.Forbidden);
        body!["reasonCode"]!.GetValue<string>().Should().Be(WorkforceRoleCeilingGate.DenyBaselinePrivilegeMissing);
        text.Should().NotContain(bed.RunId.ToString());
        _rows.Invocations.Should().BeEmpty("the ceiling refuses before the requester check reads the request");
        RunsWereRead(bed).Should().BeFalse();
    }

    private static Guid[] OutputIds(JsonObject body) =>
        body["runs"]!.AsArray().Should().ContainSingle().Subject!["outputDocumentIds"]!.AsArray().Select(n => n!.GetValue<Guid>()).ToArray();

    private static ExternalDocumentDto Document(Guid id, params Guid[] invoiceLinks) =>
        new() { SprkDocumentid = id.ToString(), SprkName = "document", InvoiceLinks = invoiceLinks };

    private static readonly ExternalInvoiceHiding HidingAllInvoices = (_, asked, _) => Task.FromResult(
        new InvoiceVisibilityResult(asked, asked.ToDictionary(id => id, _ => InvoiceHiddenReason.SourceHidden), faulted: false));

    private static readonly ExternalInvoiceHiding ShowingAllInvoices = (_, asked, _) => Task.FromResult(InvoiceVisibilityResult.NotHidden(asked));

    [Fact]
    public async Task GetRuns_AnotherContact_NoContact_AnUnknownId_OrAReadFault_IsOne404_WithNoData()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Dataverse.Mock.Invocations.Clear();

        var (otherStatus, otherBody, otherText) = await GetAsync(bed, WorkforceContact(Guid.Parse("02400000-0000-4000-8000-00000000c0b2")));
        var (noContactStatus, noContactBody, _) = await GetAsync(bed, WorkforceContact(Guid.Empty));
        var (unknownStatus, unknownBody, _) = await GetAsync(bed, WorkforceContact(Requester), id: Guid.Parse("02400000-0000-4000-8000-0000000000ee"));

        _rows.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("SECRET-TRANSPORT-DETAIL"));
        var (faultStatus, faultBody, faultText) = await GetAsync(bed, WorkforceContact(Requester));

        new[] { otherStatus, noContactStatus, unknownStatus, faultStatus }.Should().OnlyContain(s => s == HttpStatusCode.NotFound);
        unknownBody!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.RequestNotFoundCode);
        unknownBody["correlationId"].Should().NotBeNull();
        WithoutCorrelation(otherBody!).Should().Be(WithoutCorrelation(unknownBody));
        WithoutCorrelation(noContactBody!).Should().Be(WithoutCorrelation(unknownBody));
        WithoutCorrelation(faultBody!).Should().Be(WithoutCorrelation(unknownBody));
        otherText.Should().NotContain(bed.RunId.ToString());
        faultText.Should().NotContain("SECRET-TRANSPORT-DETAIL");
        RunsWereRead(bed).Should().BeFalse("a refused caller never reaches the run read");
    }

    [Fact]
    public async Task GetRuns_WithNoToken_Is401()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();

        var (status, _, _) = await GetAsync(bed, WorkforceContact(Requester), authenticated: false);

        status.Should().Be(HttpStatusCode.Unauthorized);
    }

    // Beyond the stated contract (one line): proves the route defers to the module registry's CIAM rule unchanged (POML ADR-003 constraint).
    [Fact]
    public async Task GetRuns_ACiamRequester_FollowsThePartnerSwitch_Of_TheServiceRequestsModule()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();

        var (off, _, _) = await GetAsync(bed, Ciam(Requester), partnerSwitch: false);
        var (on, _, _) = await GetAsync(bed, Ciam(Requester), partnerSwitch: true);

        off.Should().Be(HttpStatusCode.NotFound);
        on.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetRuns_AReadFaultAfterAuthorization_Is503()
    {
        var bed = await new IntakeApprovalTestBed().AwaitingApprovalAsync();
        bed.Run.Dataverse.Mock.Setup(s => s.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("SECRET-QUERY-DETAIL"));

        var (status, body, text) = await GetAsync(bed, WorkforceContact(Requester));

        status.Should().Be(HttpStatusCode.ServiceUnavailable);
        body!["errorCode"]!.GetValue<string>().Should().Be(IntakeRunStatusService.StatusUnavailableCode);
        body["correlationId"].Should().NotBeNull();
        text.Should().NotContain("SECRET-QUERY-DETAIL");
    }
}

/// <summary>
/// The service-request document list in memory, as <c>GET /servicerequests/{id}/documents</c> reads it through <see cref="ExternalDataService"/>:
/// the request's requester (the list's parent check), its invoice links and the rows the list query returns. Counts the list reads.
/// </summary>
internal sealed class RunStatusDocumentData : ExternalDataService
{
    private int _documentListCalls;

    public RunStatusDocumentData()
        : base(new HttpClient(), new ConfigurationBuilder().Build(), new NoCredential(), NullLogger<ExternalDataService>.Instance)
    {
    }

    /// <summary>The requester contact of the test request; null: no such request.</summary>
    public Guid? Requester { get; set; }

    /// <summary>When set, the requester read throws it (the list's 503).</summary>
    public Exception? RequesterReadFault { get; set; }

    /// <summary>The rows the list query returns for the request.</summary>
    public IReadOnlyList<ExternalDocumentDto> Documents { get; set; } = [];

    /// <summary>Issue #3519: the list query stopped at its row cap (<see cref="ExternalCollectionResponse{T}.Truncated"/>).</summary>
    public bool Truncated { get; set; }

    public int DocumentListCalls => Volatile.Read(ref _documentListCalls);

    public ConcurrentQueue<(DocumentParentKind Kind, Guid Id)> ListedParents { get; } = new();

    /// <summary>Documents whose own Access Permission is Restricted: the single-document check's narrowing hides them.</summary>
    public HashSet<Guid> RestrictedDocuments { get; } = new();

    /// <summary>Document id → the invoice it links to. No invoice-hiding seam is registered, so such a document's decision cannot be made.</summary>
    public Dictionary<Guid, Guid> InvoiceLinkedDocuments { get; } = new();

    /// <summary>Every document read by the single-document check, so a test can assert a refused document was asked about once.</summary>
    public ConcurrentQueue<Guid> DocumentScopeReads { get; } = new();

    /// <summary>
    /// The scope read the download route's check starts from, in memory: every document is filed on the request through the service-request
    /// lookup, with no root link, no parent and no invoice link (an explicit null each), unless the test restricted it or linked an invoice.
    /// </summary>
    public override Task<DocumentScopeRead> GetDocumentParentAndNameAsync(
        DocumentParentKind parentKind, Guid documentId, CancellationToken ct = default)
    {
        DocumentScopeReads.Enqueue(documentId);
        var row = ExternalRecordDocumentRoutesTests.InMemoryExternalDataService.NoLinks.Row!.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (RestrictedDocuments.Contains(documentId))
        {
            row[ExternalDocumentNarrowing.AccessPermissionField] = System.Text.Json.JsonSerializer.SerializeToElement(InheritedAccessPermission.Restricted);
        }

        if (InvoiceLinkedDocuments.TryGetValue(documentId, out var invoice))
        {
            row[InvoiceLinks.LinkColumnsOf("sprk_document").Select(c => $"_{c}_value").First()] =
                System.Text.Json.JsonSerializer.SerializeToElement(invoice.ToString("D"));
        }

        return Task.FromResult(new DocumentScopeRead(
            parentKind == DocumentParentKind.ServiceRequest ? IntakeRunTestBed.RequestId : null,
            "SYNTHETIC draft.docx",
            ExternalRecordDocumentRoutesTests.InMemoryExternalDataService.NoLinks with { Row = row }));
    }

    /// <summary>Every asked live parent resolves, to no root (an invoice with no matter or project).</summary>
    public override Task<LiveParentRootsRead> GetLiveParentRootsAsync(
        IReadOnlyCollection<(string Table, Guid Id)> parents, CancellationToken ct = default) =>
        Task.FromResult(new LiveParentRootsRead(
            parents.ToDictionary(p => p, _ => (IReadOnlyList<(ExternalGrantRootType Root, Guid Id)>)Array.Empty<(ExternalGrantRootType, Guid)>())));

    public override Task<Guid?> GetServiceRequestRequesterAsync(Guid serviceRequestId, CancellationToken ct = default) =>
        RequesterReadFault is { } fault
            ? Task.FromException<Guid?>(fault)
            : Task.FromResult(serviceRequestId == IntakeRunTestBed.RequestId ? Requester : null);

    public override Task<Guid[]> GetServiceRequestInvoiceLinksAsync(Guid serviceRequestId, CancellationToken ct = default) =>
        Task.FromResult(Array.Empty<Guid>());

    public override Task<ExternalCollectionResponse<ExternalDocumentDto>> GetDocumentsAsync(
        DocumentParentKind parentKind, Guid parentId, CallerPrincipal caller, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _documentListCalls);
        ListedParents.Enqueue((parentKind, parentId));
        return Task.FromResult(new ExternalCollectionResponse<ExternalDocumentDto> { Value = Documents, Truncated = Truncated });
    }

    private sealed class NoCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The in-memory store never acquires a token.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The in-memory store never acquires a token.");
    }
}
