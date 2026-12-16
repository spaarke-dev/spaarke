using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

/// <summary>
/// spaarke-ip-module-r1 task 062 (FR-23): the REAL child-records update (<see cref="ChildRecordEndpoints.UpdateAsync"/>) of a right raises its
/// creating Action (CONFIRMED) AFTER the caller's PATCH, only when the PATCH succeeded and set a base date that was empty before (as the caller
/// read the row before the write), and never changes the route's answer: 204 with a working engine, with a failing one, and with none.
/// </summary>
public sealed partial class SecureChildOwnershipAiToolTests
{
    private static readonly Guid RaiseRight = Guid.Parse("a0620000-0000-4000-8000-0000000000b1");
    private static readonly Guid RaiseFamily = Guid.Parse("a0620000-0000-4000-8000-0000000000f1");
    private static readonly Guid RaiseFilingType = Guid.Parse("a0620000-0000-4000-8000-0000000000c1");
    private static readonly Guid RaiseActingUser = Guid.Parse("a0620000-0000-4000-8000-0000000000d1");
    private const string RaiseToken = "raise-caller-token";

    private readonly StubRulesEngine _raiseEngine = new();
    private readonly List<string> _raiseSteps = [];
    private readonly List<Entity> _raiseActions = [];

    /// <summary>The raiser over a scripted application Dataverse whose right has its filing date set (the PATCH landed).</summary>
    private IpCreatingActionRaiser RaiserForUpdate()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.NewGuid());
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => q.EntityName switch
            {
                "sprk_ipright" => new EntityCollection([new Entity("sprk_ipright", RaiseRight)
                {
                    ["sprk_familyid"] = new EntityReference("sprk_ipfamily", RaiseFamily),
                    ["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", RaiseFilingType),
                    ["sprk_filingdate"] = new DateTime(2026, 3, 14),
                }]),
                "sprk_ipfilingtype_ref" => new EntityCollection([new Entity("sprk_ipfilingtype_ref", RaiseFilingType)
                {
                    ["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode,
                }]),
                _ => new EntityCollection(),
            });
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Entity row, CancellationToken _) =>
            {
                _raiseSteps.Add($"action:{_user.Patches.Count}");
                _raiseActions.Add(row);
                return row.Id;
            });

        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(RaiseToken, "sprk_iprights", RaiseRight, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.Write | AccessRights.AppendTo);
        probe.Setup(p => p.GetCallerSystemUserIdAsync(RaiseToken, It.IsAny<CancellationToken>())).ReturnsAsync(RaiseActingUser);

        _raiseEngine.Assets[RaiseRight] = new StubAsset(new DateOnly(2026, 3, 14), 20, "PAT.ANNUITY", "PAT.ANNUITY.PAID");
        return new IpCreatingActionRaiser(entities.Object, probe.Object,
            new IpCreatingActionWriter(entities.Object, new RecordOwnershipResolverDouble(), NullLogger<IpCreatingActionWriter>.Instance),
            _raiseEngine, NullLogger<IpCreatingActionRaiser>.Instance);
    }

    private HttpContext RaiseContext(IpCreatingActionRaiser raiser)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(_appOnly.Object).AddSingleton(raiser).BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim("oid", CallerOid.ToString()),
                new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", CallerOid.ToString()),
            }, "test")),
        };
        context.Request.Headers.Authorization = "Bearer " + RaiseToken;
        return context;
    }

    private Task<IResult> RaiseEdit(Dictionary<string, object?> body, IpCreatingActionRaiser raiser) =>
        ChildRecordEndpoints.UpdateAsync(
            "sprk_ipright", RaiseRight, Payload(body), _user, _world.Resolver(), Restamper(), Children(), RaiseContext(raiser),
            NullLogger<Program>.Instance, CancellationToken.None);

    [Fact(DisplayName = "062: an update that sets a right's filing date for the first time is 204 and raises CONFIRMED once, after the PATCH")]
    public async Task IpRightUpdate_SettingTheFilingDate_Is204_AndRaisesConfirmedOnce_AfterThePatch()
    {
        var result = await RaiseEdit(new() { ["sprk_filingdate"] = "2026-03-14" }, RaiserForUpdate());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.Patches.Should().ContainSingle();
        _raiseSteps.Should().ContainSingle().Which.Should().Be("action:1", "the Action is written after the caller's PATCH, never before");
        _raiseEngine.Calls.Should().ContainSingle().Which.Should().Be(new StubRaiseCall(
            IpCreatingActionWriter.ActionIdOf(RaiseRight, IpCreatingTrigger.Confirmed), RaiseRight, RaiseFamily, IpCreatingTrigger.Confirmed,
            RaiseActingUser));
    }

    [Fact(DisplayName = "062: a failing engine leaves the update's 204 as it is")]
    public async Task IpRightUpdate_WithAFailingEngine_IsStill204()
    {
        _raiseEngine.Fault = new HttpRequestException("down");

        var result = await RaiseEdit(new() { ["sprk_filingdate"] = "2026-03-14" }, RaiserForUpdate());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _user.Patches.Should().ContainSingle();
        _raiseActions.Should().ContainSingle("the Action stands; only the engine call failed");
    }

    [Fact(DisplayName = "062 (must not fire): a right whose filing date was already set raises nothing on an update of it")]
    public async Task IpRightUpdate_OfAFilingDateAlreadySet_RaisesNothing()
    {
        _user.RowValues[RaiseRight] = new() { ["sprk_filingdate"] = "2026-01-02" };

        var result = await RaiseEdit(new() { ["sprk_filingdate"] = "2026-03-14" }, RaiserForUpdate());

        Status(result).Should().Be(StatusCodes.Status204NoContent, Detail(result));
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "062 (must not fire): a refused update raises nothing")]
    public async Task IpRightUpdate_ThatIsRefused_RaisesNothing()
    {
        var result = await RaiseEdit(new() { ["sprk_filingdate"] = "2026-03-14", ["sprk_localfields"] = "" }, RaiserForUpdate());

        Status(result).Should().NotBe(StatusCodes.Status204NoContent);
        _user.Patches.Should().BeEmpty();
        _raiseActions.Should().BeEmpty();
        _raiseEngine.Calls.Should().BeEmpty();
    }
}
