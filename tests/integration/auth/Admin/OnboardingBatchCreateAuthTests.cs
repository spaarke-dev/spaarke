// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Admin/**`
//   - Justification: spaarke-data-onboarding-r1 task 048 (ADR-008, ADR-028; uac-r2 2026-12-08; owner D-ON-24) — who may create an
//     import batch and set its trigger policy request: OnboardingCapability.OperateBatch, membership of the configured batch approver
//     team by id, the caller resolved from their OWN token. On a route that names a batch the batch must also exist and be owned by
//     that team; a non-member, an unknown batch and a foreign batch are ONE 404, so a caller who may not operate a batch never learns
//     it exists. Every other refusal (caller, team, fault, timeout) is the same 403.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL authority and the REAL team resolution over OwnershipDirectory; WhoAmI is
// the probe's virtual method; the batch row is an IGenericEntityService answer.

using System.ServiceModel;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Admin;

[Trait("status", "new")]
public sealed class OnboardingBatchCreateAuthTests
{
    private static readonly Guid ApproverTeam = Guid.Parse("00480000-0000-4000-8000-0000000000e1");
    private static readonly Guid OtherTeam = Guid.Parse("00480000-0000-4000-8000-0000000000e2");
    private static readonly Guid Member = Guid.Parse("00480000-0000-4000-8000-0000000000a1");
    private static readonly Guid NonMember = Guid.Parse("00480000-0000-4000-8000-0000000000a9");
    private static readonly Guid OwnedBatch = Guid.Parse("00480000-0000-4000-8000-0000000000b1");
    private static readonly Guid ForeignBatch = Guid.Parse("00480000-0000-4000-8000-0000000000b2");
    private static readonly Guid UserOwnedBatch = Guid.Parse("00480000-0000-4000-8000-0000000000b3");
    private const string TeamName = "Onboarding Batch Approvers";
    private const string Token = "caller-token";

    /// <summary>0x80040217 ObjectDoesNotExist, signed.</summary>
    private const int ObjectDoesNotExist = -2147220969;

    private readonly Directory _directory = Directory.Standard();
    private readonly List<(Guid Team, Guid User)> _members = [(ApproverTeam, Member), (OtherTeam, NonMember)];
    private readonly Dictionary<Guid, EntityReference> _batchOwners = new()
    {
        [OwnedBatch] = new EntityReference("team", ApproverTeam),
        [ForeignBatch] = new EntityReference("team", OtherTeam),
        [UserOwnedBatch] = new EntityReference("systemuser", Member),
    };

    private readonly List<Guid> _batchReads = [];
    private Exception? _batchFault;

    public OnboardingBatchCreateAuthTests()
    {
        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        _directory.WithTeam(ApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, TeamName);
        _directory.WithTeam(OtherTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Someone Else's Team");
    }

    private sealed class WhoAmIProbe(Guid? answer) : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default) =>
            Task.FromResult(callerBearerToken is null ? null : answer);
    }

    private IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { [ExternalAccessOptionsValidator.CustomerBusinessUnitKey] = _directory.CustomerBusinessUnitSetting }
            .Concat(_directory.ExtraSettings)).Build();

    private IGenericEntityService Dataverse()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                if (query.EntityName != "teammembership")
                {
                    return Task.FromResult(_directory.Answer(query));
                }

                var team = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "teamid").Values[0];
                var user = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
                return Task.FromResult(new EntityCollection(_members.Where(m => m.Team == team && m.User == user)
                    .Select(m => new Entity("teammembership", Guid.NewGuid())).ToList()));
            });
        entities.Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string[] columns, CancellationToken _) =>
            {
                _batchReads.Add(id);
                columns.Should().Equal([ImportBatchStore.OwnerColumn], "the ownership read reads the owner and nothing else");
                if (_batchFault is { } fault) throw fault;
                if (!_batchOwners.TryGetValue(id, out var owner))
                {
                    throw new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = ObjectDoesNotExist });
                }

                return Task.FromResult(new Entity(ImportBatchStore.EntityName, id) { [ImportBatchStore.OwnerColumn] = owner });
            });
        return entities.Object;
    }

    private OnboardingCapabilityAuthority Authority(Guid? caller) =>
        new(new WhoAmIProbe(caller), Dataverse(), Configuration(), NullLogger<OnboardingCapabilityAuthority>.Instance);

    // ── Create: membership only ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "048 must-not-fire: a member of the approver team may create a batch; no batch is read")]
    public async Task Create_AMember_IsGranted()
    {
        var decision = await Authority(Member).DecideAsync(Token, OnboardingCapability.OperateBatch, CancellationToken.None);

        decision.IsGranted.Should().BeTrue(decision.Reason.ToString());
        decision.SystemUserId.Should().Be(Member);
        _batchReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: a member of ANOTHER team may not create a batch")]
    public async Task Create_ANonMember_IsRefused()
    {
        var decision = await Authority(NonMember).DecideAsync(Token, OnboardingCapability.OperateBatch, CancellationToken.None);

        decision.Reason.Should().Be(OnboardingCapabilityReason.NotAMember);
    }

    [Fact(DisplayName = "048 must-fire: OperateBatch binds the team by id ONLY (K-a): a name and unit alone refuse everyone")]
    public async Task Create_TeamByNameOnly_RefusesEveryone()
    {
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey);
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = TeamName;
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey] = Directory.ChildBu.ToString();

        var decision = await Authority(Member).DecideAsync(Token, OnboardingCapability.OperateBatch, CancellationToken.None);

        decision.Reason.Should().Be(OnboardingCapabilityReason.TeamUnresolved);
    }

    [Fact(DisplayName = "048 must-fire: no token is refused and nothing is read")]
    public async Task Create_NoToken_IsRefused()
    {
        var decision = await Authority(Member).DecideAsync(null, OnboardingCapability.OperateBatch, CancellationToken.None);

        decision.Reason.Should().Be(OnboardingCapabilityReason.CallerUnresolved);
        _batchReads.Should().BeEmpty();
    }

    // ── A route on one batch: membership AND the batch owned by the team ─────────────────────────────────────────────────

    [Fact(DisplayName = "048 must-not-fire: a member operating a batch the approver team owns is granted")]
    public async Task OnABatch_OwnedByTheTeam_IsGranted()
    {
        var decision = await Authority(Member).DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, OwnedBatch, CancellationToken.None);

        decision.IsGranted.Should().BeTrue(decision.Reason.ToString());
        _batchReads.Should().Equal(OwnedBatch);
    }

    [Theory(DisplayName = "048 must-fire: a batch that does not exist, is owned by another team, or by a user is BatchUnknownOrNotOwned")]
    [InlineData("unknown")]
    [InlineData("foreign")]
    [InlineData("user-owned")]
    public async Task OnABatch_NotOwnedByTheTeam_IsRefused(string shape)
    {
        var batch = shape switch { "unknown" => Guid.NewGuid(), "foreign" => ForeignBatch, _ => UserOwnedBatch };

        var decision = await Authority(Member).DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, batch, CancellationToken.None);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.BatchUnknownOrNotOwned);
    }

    [Fact(DisplayName = "048 must-fire: a non-member is refused BEFORE the batch is read (the read never tells them it exists)")]
    public async Task OnABatch_ANonMember_IsRefused_WithoutReadingTheBatch()
    {
        var decision = await Authority(NonMember).DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, ForeignBatch, CancellationToken.None);

        decision.Reason.Should().Be(OnboardingCapabilityReason.NotAMember);
        _batchReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "048 must-fire: a fault reading the batch (not 'does not exist') is ReadFault, never a grant")]
    public async Task OnABatch_AReadFault_IsRefused()
    {
        _batchFault = new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220960 });

        var decision = await Authority(Member).DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, OwnedBatch, CancellationToken.None);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.ReadFault);
    }

    [Fact(DisplayName = "048: a batch decision needs a batch id")]
    public async Task OnABatch_TheEmptyId_Throws()
    {
        var act = () => Authority(Member).DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, Guid.Empty, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ── The filter: one 404 for "may not operate this batch", 403 for the rest ──────────────────────────────────────────

    private static Mock<OnboardingCapabilityAuthority> FilterAuthority(OnboardingCapabilityDecision decision)
    {
        var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict,
            new WhoAmIProbe(null), Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
        authority.Setup(a => a.DecideForBatchAsync(It.IsAny<string?>(), OnboardingCapability.OperateBatch, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(decision);
        return authority;
    }

    private static async Task<(object? Result, bool RouteRan, HttpContext Http)> RunFilterAsync(
        Mock<OnboardingCapabilityAuthority> authority, string? routeValue)
    {
        var http = new DefaultHttpContext { TraceIdentifier = TraceId };
        http.Request.Headers.Authorization = $"Bearer {Token}";
        if (routeValue is not null)
        {
            http.Request.RouteValues["batchId"] = routeValue;
        }

        var ran = false;
        var result = await new ImportBatchAuthorizationFilter(authority.Object, OnboardingCapability.OperateBatch, "batchId").InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http), _ => { ran = true; return ValueTask.FromResult<object?>("ran"); });
        return (result, ran, http);
    }

    private static ProblemDetailsLike Problem(object? result)
    {
        var details = result.Should().BeOfType<ProblemHttpResult>().Which.ProblemDetails;
        return new ProblemDetailsLike(details.Status, details.Title, details.Detail, details.Extensions["errorCode"] as string,
            details.Extensions["correlationId"] as string);
    }

    private const string TraceId = "trace-048";

    private sealed record ProblemDetailsLike(int? Status, string? Title, string? Detail, string? Code, string? CorrelationId);

    [Fact(DisplayName = "048 must-fire: a non-member and an unknown or foreign batch get the SAME 404 body; the route never runs")]
    public async Task TheFilter_NonMemberAndUnknownBatch_AreOne404()
    {
        var (notMember, ranA, _) = await RunFilterAsync(
            FilterAuthority(new OnboardingCapabilityDecision(NonMember, OnboardingCapabilityReason.NotAMember)), OwnedBatch.ToString());
        var (notOwned, ranB, _) = await RunFilterAsync(
            FilterAuthority(new OnboardingCapabilityDecision(Member, OnboardingCapabilityReason.BatchUnknownOrNotOwned)), Guid.NewGuid().ToString());

        ranA.Should().BeFalse();
        ranB.Should().BeFalse();
        var a = Problem(notMember);
        a.Status.Should().Be(StatusCodes.Status404NotFound);
        a.Code.Should().Be(ImportBatchStore.NotFoundCode);
        a.Title.Should().Be("Not Found");
        a.CorrelationId.Should().Be(TraceId);
        Problem(notOwned).Should().Be(a, "nobody can tell a batch they may not operate from one that does not exist");
    }

    [Theory(DisplayName = "048 must-fire: on a batch route every other refusal is the usual 403")]
    [InlineData(OnboardingCapabilityReason.CallerUnresolved)]
    [InlineData(OnboardingCapabilityReason.TeamUnresolved)]
    [InlineData(OnboardingCapabilityReason.ReadFault)]
    [InlineData(OnboardingCapabilityReason.Timeout)]
    public async Task TheFilter_OtherRefusals_Are403(OnboardingCapabilityReason reason)
    {
        var (result, ran, http) = await RunFilterAsync(FilterAuthority(new OnboardingCapabilityDecision(null, reason)), OwnedBatch.ToString());

        ran.Should().BeFalse();
        var problem = Problem(result);
        problem.Status.Should().Be(StatusCodes.Status403Forbidden);
        problem.Code.Should().Be(ImportBatchAuthorizationFilter.CapabilityRequiredCode);
        problem.Title.Should().Be("Forbidden");
        problem.CorrelationId.Should().Be(TraceId);
        ImportBatchAuthorizationFilter.DecisionOf(http).Should().BeNull();
    }

    [Theory(DisplayName = "048 must-fire: a missing or empty batch route value is the 404, and the authority is never asked")]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("not-a-guid")]
    public async Task TheFilter_NoBatchId_Is404(string? routeValue)
    {
        var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict,
            new WhoAmIProbe(null), Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);

        var (result, ran, _) = await RunFilterAsync(authority, routeValue);

        ran.Should().BeFalse();
        Problem(result).Status.Should().Be(StatusCodes.Status404NotFound);
    }

    [Fact(DisplayName = "048 must-not-fire: a granted decision on the batch runs the route and is kept for it")]
    public async Task TheFilter_Granted_RunsTheRoute()
    {
        var authority = FilterAuthority(new OnboardingCapabilityDecision(Member, OnboardingCapabilityReason.Granted));

        var (result, ran, http) = await RunFilterAsync(authority, OwnedBatch.ToString());

        ran.Should().BeTrue();
        result.Should().Be("ran");
        ImportBatchAuthorizationFilter.DecisionOf(http)!.SystemUserId.Should().Be(Member);
        authority.Verify(a => a.DecideForBatchAsync(Token, OnboardingCapability.OperateBatch, OwnedBatch, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── The filter as a route gets it ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Runs a route that <paramref name="addFilter"/> guards, as the caller; no host is started.</summary>
    private async Task<(int Status, bool RouteRan)> RunRouteAsync(Action<RouteHandlerBuilder> addFilter, Guid caller, Guid batch)
    {
        var ran = false;
        await using var app = WebApplication.CreateSlimBuilder().Build();
        addFilter(app.MapGet("/batches/{batchId}", () => { ran = true; }));
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).Should().ContainSingle().Subject;

        await using var services = new ServiceCollection().AddLogging().AddSingleton(Authority(caller)).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Headers.Authorization = $"Bearer {Token}";
        http.Request.RouteValues["batchId"] = batch.ToString();
        await route.RequestDelegate!(http);
        return (http.Response.StatusCode, ran);
    }

    [Fact(DisplayName = "048: a route that names no batch runs for a member and is the 403 for anyone else")]
    public async Task ARouteWithTheCapabilityFilter_RunsOnlyForAMember()
    {
        static void Filter(RouteHandlerBuilder route) => route.AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch);

        (await RunRouteAsync(Filter, Member, ForeignBatch)).Should().Be((StatusCodes.Status200OK, true));
        (await RunRouteAsync(Filter, NonMember, ForeignBatch)).Should().Be((StatusCodes.Status403Forbidden, false));
        _batchReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "048: a route on one batch runs for a member on a batch of the team, and is the 404 on any other")]
    public async Task ARouteWithTheBatchFilter_RunsOnlyOnABatchOfTheTeam()
    {
        static void Filter(RouteHandlerBuilder route) => route.AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch, "batchId");

        (await RunRouteAsync(Filter, Member, OwnedBatch)).Should().Be((StatusCodes.Status200OK, true));
        (await RunRouteAsync(Filter, Member, ForeignBatch)).Should().Be((StatusCodes.Status404NotFound, false));
    }

    [Theory(DisplayName = "048: a batch route without the name of its batch value does not start")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ABatchFilterWithoutARouteValue_Throws(string routeValue)
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();

        var act = () => app.MapGet("/batches", () => { }).AddImportBatchAuthorizationFilter(OnboardingCapability.OperateBatch, routeValue);

        act.Should().Throw<ArgumentException>().WithParameterName("batchRouteValue");
    }
}
