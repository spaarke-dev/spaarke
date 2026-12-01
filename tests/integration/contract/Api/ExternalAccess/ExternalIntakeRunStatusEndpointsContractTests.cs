using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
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
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake;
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
        builder.Services.AddSingleton<ExternalDataService>(new InMemoryServiceRequestData());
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
    }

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
