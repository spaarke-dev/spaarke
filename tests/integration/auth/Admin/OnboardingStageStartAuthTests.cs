// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Admin/**`
//   - Justification: spaarke-data-onboarding-r1 task 042 (ADR-008, ADR-028; uac-r2 2026-12-30) — who may start a stage of an import batch, and
//     who is recorded for it: OnboardingCapability.OperateBatch on the batch the route names, for the caller resolved from their OWN token.
//
// Doubles are module boundaries only (ADR-038 §4): the REAL route, filter, authority, team resolution and start service; WhoAmI is the probe's
// virtual method; Dataverse and Azure are in memory.

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Api.Admin;
using Sprk.Bff.Api.Tests.Services.Onboarding;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Admin;

public sealed class OnboardingStageStartAuthTests : IClassFixture<OnboardingStageStartHostFixture>
{
    private static readonly Guid ApproverTeam = Guid.Parse("04200000-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherTeam = Guid.Parse("04200000-0000-4000-8000-0000000000f2");
    private static readonly Guid Member = StageStartWorld.Caller;

    private readonly OnboardingStageStartHostFixture _fixture;
    private readonly Directory _directory = Directory.Standard();
    private EntityReference _owner = new("team", ApproverTeam);
    private Guid? _caller = Member;
    private Exception? _membershipFault;

    public OnboardingStageStartAuthTests(OnboardingStageStartHostFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
        _fixture.Authority = Authority;
        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        _directory.WithTeam(ApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Onboarding Batch Approvers");
        _directory.WithTeam(OtherTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Someone Else's Team");
    }

    private sealed class WhoAmIProbe(Func<Guid?> answer) : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default) =>
            Task.FromResult(string.IsNullOrEmpty(callerBearerToken) ? null : answer());
    }

    private OnboardingCapabilityAuthority Authority()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [ExternalAccessOptionsValidator.CustomerBusinessUnitKey] = _directory.CustomerBusinessUnitSetting }
                .Concat(_directory.ExtraSettings)).Build();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => query.EntityName != "teammembership" ? _directory.Answer(query)
                : _membershipFault is { } fault ? throw fault
                : new EntityCollection(query.Criteria.Conditions.Single(c => c.AttributeName == "teamid").Values[0].Equals(ApproverTeam)
                    && query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0].Equals(Member)
                        ? [new Entity("teammembership", Guid.NewGuid())] : []));
        entities.Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, StageStartWorld.Batch, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Entity(ImportBatchStore.EntityName, StageStartWorld.Batch) { [ImportBatchStore.OwnerColumn] = _owner });
        entities.Setup(e => e.RetrieveAsync(ImportBatchStore.EntityName, It.Is<Guid>(id => id != StageStartWorld.Batch), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }));
        return new OnboardingCapabilityAuthority(new WhoAmIProbe(() => _caller), entities.Object, configuration, NullLogger<OnboardingCapabilityAuthority>.Instance);
    }

    [Fact(DisplayName = "042: a member of the batch's team starts a stage and is the person recorded, whoever the request names elsewhere")]
    public async Task AMember_Starts_AndIsRecorded()
    {
        using var client = _fixture.CreateNonAdminClient();
        var other = StageStartWorld.Another.ToString();
        foreach (var header in new[] { "MSCRMCallerID", "CallerObjectId", "x-ms-client-principal-id", "X-User-Id" })
        {
            client.DefaultRequestHeaders.Add(header, other);
        }

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client, "map");

        status.Should().Be(HttpStatusCode.Accepted);
        var run = _fixture.World.Row(StageStartWorld.Runs, body.GetProperty("runId").GetGuid());
        run.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Member);
        run.GetAttributeValue<EntityReference>("sprk_initiatedby").Id.Should().Be(Member);
        _fixture.World.BatchRow.GetAttributeValue<EntityReference>("sprk_stagedby").Id.Should().Be(Member);
    }

    [Theory(DisplayName = "042 must-fire: a person outside the team, a batch of another team and one that does not exist are one 404; nothing is read or written")]
    [InlineData("not a member")]
    [InlineData("foreign")]
    [InlineData("user-owned")]
    [InlineData("unknown")]
    public async Task ABatchTheCallerMayNotOperate_IsOne404(string how)
    {
        var calls = new List<string>();
        _fixture.World.Before = (call, table) => calls.Add($"{call} {table}");
        _caller = how == "not a member" ? StageStartWorld.Another : Member;
        _owner = how switch { "foreign" => new("team", OtherTeam), "user-owned" => new("systemuser", Member), _ => _owner };
        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client, batch: how == "unknown" ? Guid.NewGuid() : null);

        status.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("errorCode").GetString().Should().Be(ImportBatchStore.NotFoundCode);
        body.GetProperty("detail").GetString().Should().Be(Sprk.Bff.Api.Api.Filters.ImportBatchAuthorizationFilter.BatchNotFoundDetail);
        calls.Should().BeEmpty();
        _fixture.World.Azure.Bodies.Should().BeEmpty();
    }

    [Theory(DisplayName = "042 must-fire: a caller who cannot be resolved, a team that is not set, or a membership that cannot be read is 403 and nothing starts")]
    [InlineData("caller")]
    [InlineData("team")]
    [InlineData("membership")]
    public async Task WithoutACallerATeamOrAMembershipRead_Is403(string what)
    {
        switch (what)
        {
            case "caller": _caller = null; break;
            case "team": _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey); break;
            default: _membershipFault = new TimeoutException("slow"); break;
        }

        using var client = _fixture.CreateNonAdminClient();

        var (status, body) = await OnboardingStageStartHostFixture.StartAsync(client);

        status.Should().Be(HttpStatusCode.Forbidden);
        body.GetProperty("errorCode").GetString().Should().Be(Sprk.Bff.Api.Api.Filters.ImportBatchAuthorizationFilter.CapabilityRequiredCode);
        _fixture.World.Steps.Should().BeEmpty();
    }

    [Fact(DisplayName = "042 must-fire: no token is 401 and nothing starts")]
    public async Task NoToken_Is401()
    {
        using var client = _fixture.CreateUnauthenticatedClient();

        (await OnboardingStageStartHostFixture.StartAsync(client)).Status.Should().Be(HttpStatusCode.Unauthorized);
        _fixture.World.Steps.Should().BeEmpty();
    }
}
