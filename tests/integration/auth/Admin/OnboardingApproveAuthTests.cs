// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Admin/**`
//   - Justification: spaarke-data-onboarding-r1 task 036c (ADR-008, ADR-028; uac-r2 rulings 2026-12-08) — who may approve an import
//     batch: a member of the configured batch approver team, the caller resolved from their OWN token (WhoAmI over OBO) and the
//     membership read app-only from teammembership on every call. Fail closed: an unresolved caller or team, a non-member, a fault or
//     a timeout all refuse. The route also needs the batch to be owned by that team (OnboardingBatchCreateAuthTests, and on the wire
//     OnboardingAdminEndpointsContractTests).
//
// Doubles are module boundaries only (ADR-038 §4): the REAL authority and the REAL team resolution over OwnershipDirectory; WhoAmI is
// the probe's virtual method.

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Admin;

[Trait("status", "new")]
public sealed class OnboardingApproveAuthTests
{
    private static readonly Guid ApproverTeam = Guid.Parse("0036c000-0000-4000-8000-0000000000e1");
    private static readonly Guid Member = Guid.Parse("0036c000-0000-4000-8000-0000000000a1");
    private static readonly Guid NonMember = Guid.Parse("0036c000-0000-4000-8000-0000000000a9");
    private const string TeamName = "Onboarding Batch Approvers";
    private const string Token = "caller-token";

    private readonly Directory _directory = Directory.Standard();
    private readonly List<(Guid Team, Guid User)> _members = [(ApproverTeam, Member)];
    private readonly List<QueryExpression> _membershipReads = [];
    private Exception? _membershipFault;
    private Func<CancellationToken, Task>? _membershipDelay;

    public OnboardingApproveAuthTests()
    {
        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        // uac-r2 gate K-a: the approver team is configured by its id; the name and unit beside it only narrow the id.
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = TeamName;
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey] = Directory.ChildBu.ToString();
        _directory.WithTeam(ApproverTeam, Directory.ChildBu, isDefault: false, teamType: 0, TeamName);
        // Another team in the unit whose member is the non-member: membership of ANOTHER team never grants.
        var otherTeam = Guid.NewGuid();
        _directory.WithTeam(otherTeam, Directory.ChildBu, isDefault: false, teamType: 0, "Someone Else's Team");
        _members.Add((otherTeam, NonMember));
    }

    private sealed class WhoAmIProbe(Guid? answer, Exception? fault = null) : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
    {
        public List<string?> Tokens { get; } = [];

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            Tokens.Add(callerBearerToken);
            return fault is not null ? Task.FromException<Guid?>(fault) : Task.FromResult(answer);
        }
    }

    private IConfiguration Configuration() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?> { [ExternalAccessOptionsValidator.CustomerBusinessUnitKey] = _directory.CustomerBusinessUnitSetting }
            .Concat(_directory.ExtraSettings)).Build();

    private IGenericEntityService Dataverse()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression query, CancellationToken ct) =>
            {
                if (query.EntityName != "teammembership")
                {
                    return _directory.Answer(query);
                }

                _membershipReads.Add(query);
                if (_membershipDelay is { } delay) await delay(ct);
                if (_membershipFault is { } fault) throw fault;
                var team = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "teamid").Values[0];
                var user = (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == "systemuserid").Values[0];
                return new EntityCollection(_members.Where(m => m.Team == team && m.User == user)
                    .Select(m => new Entity("teammembership", Guid.NewGuid()) { ["teamid"] = m.Team, ["systemuserid"] = m.User }).ToList());
            });
        return entities.Object;
    }

    private OnboardingCapabilityAuthority Authority(WhoAmIProbe probe) =>
        new(probe, Dataverse(), Configuration(), NullLogger<OnboardingCapabilityAuthority>.Instance);

    private Task<OnboardingCapabilityDecision> DecideAsync(Guid? caller, Exception? whoAmIFault = null, string? token = Token) =>
        Authority(new WhoAmIProbe(caller, whoAmIFault)).DecideAsync(token, OnboardingCapability.ApproveBatch, CancellationToken.None);

    // ── Must not fire ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-not-fire: a member of the configured approver team is granted, as the caller WhoAmI resolved")]
    public async Task AMember_IsGranted()
    {
        var probe = new WhoAmIProbe(Member);

        var decision = await Authority(probe).DecideAsync(Token, OnboardingCapability.ApproveBatch, CancellationToken.None);

        decision.IsGranted.Should().BeTrue(decision.Reason.ToString());
        decision.SystemUserId.Should().Be(Member);
        probe.Tokens.Should().Equal([Token], "the caller is resolved from their own token");
        var read = _membershipReads.Should().ContainSingle().Which;
        read.Criteria.Conditions.Should().Contain(c => c.AttributeName == "teamid" && Equals(c.Values[0], ApproverTeam));
        read.Criteria.Conditions.Should().Contain(c => c.AttributeName == "systemuserid" && Equals(c.Values[0], Member));
    }

    [Fact(DisplayName = "036c must-not-fire: the team configured by id is the one whose membership is read")]
    public async Task TheTeamById_IsRead()
    {
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey);
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey);
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = ApproverTeam.ToString();

        (await DecideAsync(Member)).IsGranted.Should().BeTrue();
    }

    [Fact(DisplayName = "036c: membership is read on every call, never cached")]
    public async Task Membership_IsReadEveryCall()
    {
        var authority = Authority(new WhoAmIProbe(Member));

        (await authority.DecideAsync(Token, OnboardingCapability.ApproveBatch, CancellationToken.None)).IsGranted.Should().BeTrue();
        _members.Clear();
        (await authority.DecideAsync(Token, OnboardingCapability.ApproveBatch, CancellationToken.None)).IsGranted.Should().BeFalse(
            "a member removed from the team is refused at once");
        _membershipReads.Should().HaveCount(2);
    }

    // ── Must fire ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "036c must-fire: a caller who is not a member of the approver team is refused (a member of another team included)")]
    public async Task ANonMember_IsRefused()
    {
        var decision = await DecideAsync(NonMember);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.NotAMember);
    }

    [Theory(DisplayName = "036c must-fire: an unresolved caller (no token, WhoAmI empty or failing) is refused and no membership is read")]
    [InlineData("no-token")]
    [InlineData("whoami-empty")]
    [InlineData("whoami-fault")]
    public async Task AnUnresolvedCaller_IsRefused(string shape)
    {
        var decision = shape switch
        {
            "no-token" => await DecideAsync(null, token: null),
            "whoami-empty" => await DecideAsync(Guid.Empty),
            _ => await DecideAsync(null, new HttpRequestException("WhoAmI failed")),
        };

        decision.IsGranted.Should().BeFalse();
        _membershipReads.Should().BeEmpty();
    }

    [Theory(DisplayName = "036c must-fire: an unset or missing approver team (an id no team has, or an id whose team no longer carries the configured name) refuses everyone")]
    [InlineData("unset")]
    [InlineData("missing")]
    [InlineData("no-such-id")]
    public async Task AnUnusableTeam_RefusesEveryone(string shape)
    {
        switch (shape)
        {
            case "unset":
                _directory.ExtraSettings.Clear();
                break;
            case "missing":
                _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = "No Such Team";
                break;
            default:
                _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = Guid.NewGuid().ToString();
                break;
        }

        var decision = await DecideAsync(Member);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.TeamUnresolved);
        _membershipReads.Should().BeEmpty();
    }

    // ── uac-r2 gate (2026-12-09) K-a: the approver team by its immutable id ──────────────────────────────────────────────

    /// <summary>The name an administrator gives ANOTHER team in the approver team's business unit after renaming the configured one.</summary>
    private const string ConfiguredName = "Batch Approvers (configured)";

    /// <summary>
    /// The rename scenario: the configured approver team (<see cref="ApproverTeam"/>, member <see cref="Member"/>) no longer carries
    /// <see cref="ConfiguredName"/>; an impostor team in the same business unit, whose member is <see cref="NonMember"/>, now does.
    /// </summary>
    private void ImpostorTakesTheConfiguredName()
    {
        var impostor = Guid.NewGuid();
        _directory.WithTeam(impostor, Directory.ChildBu, isDefault: false, teamType: 0, ConfiguredName);
        _members.Add((impostor, NonMember));
    }

    [Fact(DisplayName = "uac-r2 K-a must-fire: with the approver team configured by name and business unit only, the impostor's member is refused (403) and no membership is read")]
    public async Task ANameOnlyConfiguration_RefusesEveryone_TheImpostorsMemberIncluded()
    {
        ImpostorTakesTheConfiguredName();
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey);
        _directory.ExtraSettings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey] = ConfiguredName;

        var impostorMember = await DecideAsync(NonMember);
        var member = await DecideAsync(Member);

        impostorMember.IsGranted.Should().BeFalse("a team found by name is never this capability's team");
        impostorMember.Reason.Should().Be(OnboardingCapabilityReason.TeamUnresolved);
        member.IsGranted.Should().BeFalse();
        member.Reason.Should().Be(OnboardingCapabilityReason.TeamUnresolved);
        _membershipReads.Should().BeEmpty();
    }

    [Fact(DisplayName = "uac-r2 K-a must-not-fire: with the team configured by id, the rename does not move the capability: the member is granted, the impostor's member refused")]
    public async Task AnIdConfiguration_IsUnmovedByARename()
    {
        ImpostorTakesTheConfiguredName();
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverTeamNameKey);
        _directory.ExtraSettings.Remove(ConfiguredOwnerTeamReference.ImportBatchApproverBusinessUnitIdKey);

        (await DecideAsync(Member)).IsGranted.Should().BeTrue();
        var impostorMember = await DecideAsync(NonMember);
        impostorMember.IsGranted.Should().BeFalse();
        impostorMember.Reason.Should().Be(OnboardingCapabilityReason.NotAMember);
    }

    [Fact(DisplayName = "036c must-fire: a faulting membership read refuses (fail closed)")]
    public async Task AFaultingMembershipRead_Refuses()
    {
        _membershipFault = new TimeoutException("throttled");

        var decision = await DecideAsync(Member);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.ReadFault);
    }

    [Fact(DisplayName = "036c must-fire: a membership read that outlasts the check's timeout refuses")]
    public async Task ASlowMembershipRead_Refuses()
    {
        _membershipDelay = ct => Task.Delay(Timeout.InfiniteTimeSpan, ct);
        var authority = Authority(new WhoAmIProbe(Member));

        var started = DateTime.UtcNow;
        var decision = await authority.DecideAsync(Token, OnboardingCapability.ApproveBatch, CancellationToken.None);

        decision.IsGranted.Should().BeFalse();
        decision.Reason.Should().Be(OnboardingCapabilityReason.Timeout);
        (DateTime.UtcNow - started).Should().BeLessThan(OnboardingCapabilityAuthority.CheckTimeout + TimeSpan.FromSeconds(20));
    }

    // ── The route's one answer ────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<OnboardingCapabilityReason> RefusalReasons() => new()
    {
        OnboardingCapabilityReason.CallerUnresolved,
        OnboardingCapabilityReason.TeamUnresolved,
        OnboardingCapabilityReason.NotAMember,
        OnboardingCapabilityReason.ReadFault,
        OnboardingCapabilityReason.Timeout,
    };

    [Theory(DisplayName = "036c must-fire: the filter answers every refusal with one 403 ONBOARDING_CAPABILITY_REQUIRED and never runs the route")]
    [MemberData(nameof(RefusalReasons))]
    public async Task TheFilter_AnswersEveryRefusalAlike(OnboardingCapabilityReason reason)
    {
        var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict,
            new WhoAmIProbe(null), Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
        authority.Setup(a => a.DecideAsync(It.IsAny<string?>(), OnboardingCapability.ApproveBatch, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OnboardingCapabilityDecision(reason == OnboardingCapabilityReason.CallerUnresolved ? null : Member, reason));
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = $"Bearer {Token}";
        var routeRan = false;

        var result = await new ImportBatchAuthorizationFilter(authority.Object, OnboardingCapability.ApproveBatch).InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http), _ => { routeRan = true; return ValueTask.FromResult<object?>(Results.Ok()); });

        routeRan.Should().BeFalse();
        var problem = result.Should().BeAssignableTo<IStatusCodeHttpResult>().Which;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        var details = ((Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult)result!).ProblemDetails;
        details.Extensions["errorCode"].Should().Be(ImportBatchAuthorizationFilter.CapabilityRequiredCode);
        details.Detail.Should().Be("You are not allowed to do this onboarding action.", "one wording whatever the reason");
        ImportBatchAuthorizationFilter.DecisionOf(http).Should().BeNull();
    }

    [Fact(DisplayName = "036c must-not-fire: a granted decision runs the route and is kept for it")]
    public async Task TheFilter_AdmitsAMember_AndKeepsTheDecision()
    {
        var authority = new Mock<OnboardingCapabilityAuthority>(MockBehavior.Strict,
            new WhoAmIProbe(null), Mock.Of<IGenericEntityService>(), new ConfigurationBuilder().Build(), NullLogger<OnboardingCapabilityAuthority>.Instance);
        authority.Setup(a => a.DecideAsync(Token, OnboardingCapability.ApproveBatch, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OnboardingCapabilityDecision(Member, OnboardingCapabilityReason.Granted));
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = $"Bearer {Token}";

        var result = await new ImportBatchAuthorizationFilter(authority.Object, OnboardingCapability.ApproveBatch).InvokeAsync(
            new DefaultEndpointFilterInvocationContext(http), _ => ValueTask.FromResult<object?>("ran"));

        result.Should().Be("ran");
        ImportBatchAuthorizationFilter.DecisionOf(http)!.SystemUserId.Should().Be(Member);
    }
}
