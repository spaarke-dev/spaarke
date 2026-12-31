using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarke-ip-module-r1, uac-r2 pass 1 on the dateless active create: a caller's right raises its creating Action (CREATED) from the tail of
/// <see cref="RecordCreationService.CreateAsync"/>, after the commit, ONCE, on every create path. Before, only the child-record route called the
/// hook, so a right created by the chat create tool (which sends a mapped item to the same service) never raised it. The REAL service and right
/// rules, and the REAL raiser and writer over a scripted app-only Dataverse and a counting engine gateway; the raiser decides as before.
/// </summary>
public sealed partial class RecordCreationServicePipelineSeamTests
{
    private const string RaiseToken = "caller-token";
    /// <summary>The token's person: the caller the create authorised (its WhoAmI answers <see cref="Caller"/>; uac-r2 3a).</summary>
    private static readonly Guid RaiseActingUser = Guid.Parse("a0130000-0000-4000-8000-0000000000aa"); // = Caller (static order across partials is not defined)

    private readonly List<(Guid ActionId, Guid RightId, IpCreatingTrigger Trigger)> _engineCalls = [];
    private readonly List<Guid> _raiserRightReads = [];

    /// <summary>The request the create runs in: its services hold the raiser, its bearer token and its user (object id) are the caller's.</summary>
    private DefaultHttpContext RaiseRequest(Guid? requestOid = null)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(CreatedRaiser()).BuildServiceProvider(),
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim("oid", (requestOid ?? CallerOid).ToString("D"))], "test")),
        };
        context.Request.Headers.Authorization = "Bearer " + RaiseToken;
        _requests.HttpContext = context;
        return context;
    }

    /// <summary>The raiser as production builds it, over an app-only Dataverse that answers the right as the create wrote it.</summary>
    private IpCreatingActionRaiser CreatedRaiser()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Loose);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Parse("a0990000-0000-4000-8000-0000000000a2"));
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => RaiseRead(q));
        entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>())).ReturnsAsync((Entity row, CancellationToken _) => row.Id);

        var probe = new Mock<CallerRecordAccessProbe>(MockBehavior.Loose, new HttpClient(), new ConfigurationBuilder().Build(),
            NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);
        probe.Setup(p => p.GetCallerRightsAsync(RaiseToken, "sprk_iprights", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AccessRights.Read | AccessRights.AppendTo);
        probe.Setup(p => p.GetCallerSystemUserIdAsync(RaiseToken, It.IsAny<CancellationToken>())).ReturnsAsync(RaiseActingUser);

        var gateway = new Mock<IIpRulesEngineGateway>(MockBehavior.Strict);
        gateway.Setup(g => g.RaiseCreatingActionAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<IpCreatingTrigger>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid action, Guid right, Guid? _, IpCreatingTrigger trigger, Guid _, CancellationToken _) =>
            {
                _engineCalls.Add((action, right, trigger));
                return new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "rules.ip_entry.enqueued");
            });

        return new IpCreatingActionRaiser(entities.Object, probe.Object,
            new IpCreatingActionWriter(entities.Object, new RecordOwnershipResolverDouble(),
                new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp, NullLogger<IpCreatingActionWriter>.Instance),
            gateway.Object, NullLogger<IpCreatingActionRaiser>.Instance);
    }

    /// <summary>The app-only reads of the raiser and writer: the right as the create wrote it, the filing type's code, and no Action yet.</summary>
    private EntityCollection RaiseRead(QueryExpression q)
    {
        if (q.EntityName == IpCreatingActionWriter.Table)
            return new EntityCollection(); // no Action at the right's ids yet
        var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
        switch (q.EntityName)
        {
            case IpFamilyInvariant.RightTable:
                _raiserRightReads.Add(id);
                var created = _creates.Where(c => c.Table == IpFamilyInvariant.RightTable && c.Id == id).ToList();
                if (created.Count == 0)
                    return new EntityCollection();
                var fields = created.Single().Fields;
                var row = new Entity(IpFamilyInvariant.RightTable, id)
                {
                    [IpCreatingActionRaiser.FilingTypeColumn] = new EntityReference(IpIdentity.FilingTypeTable, IpFilingType),
                };
                if (Text(fields, "sprk_lifecycle") is { } lifecycle)
                    row["sprk_lifecycle"] = new OptionSetValue(int.Parse(lifecycle, System.Globalization.CultureInfo.InvariantCulture));
                if (Text(fields, IpCreatingActionRaiser.FilingDateColumn) is { } filed)
                    row[IpCreatingActionRaiser.FilingDateColumn] = DateTime.Parse(filed, System.Globalization.CultureInfo.InvariantCulture);
                return new EntityCollection([row]);
            case IpCreatingActionRaiser.FilingTypeTable:
                return new EntityCollection([new Entity(q.EntityName, id) { [IpCreatingActionRaiser.CreatingActionCodeColumn] = IpCreatingActionRaiser.FilingCode }]);
            default:
                throw new InvalidOperationException($"Unexpected read of {q.EntityName}");
        }
    }

    [Theory]
    [InlineData("named_family")]
    [InlineData("one_member_family")]
    public async Task AChatCreate_OfAnActiveRightWithItsFilingDate_RaisesItsCreatingActionExactlyOnce(string path)
    {
        ActiveCreateWorld();
        RaiseRequest();
        var item = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_applicationnumber"] = "EP 23 123 456.7",
            ["sprk_officeid"] = Lookup("sprk_countryregion_ref", IpOffice),
            ["sprk_filingtypeid"] = Lookup(IpIdentity.FilingTypeTable, IpFilingType),
            ["sprk_stageid"] = Lookup("sprk_ipstage_ref", IpStageFiled),
            [IpCreatingActionRaiser.FilingDateColumn] = "2024-03-01",
        };
        if (path == "named_family")
            item["sprk_familyid"] = Lookup(IpFamilyInvariant.FamilyTable, IpExistingFamily);

        // The chat create tool's request: a mapped item, as the caller (DataverseCreateRecordHandler -> RecordCreationService.CreateAsync).
        var outcome = await Service().CreateAsync(await MappedRequest(IpFamilyInvariant.RightTable, item), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var rightId = outcome.CreatedId!.Value;
        _engineCalls.Should().ContainSingle("the service's tail raises CREATED once for the created right")
            .Which.Should().Be((IpCreatingActionWriter.ActionIdOf(rightId, IpCreatingTrigger.Created, IpCreatingActionRaiser.FilingCode), rightId, IpCreatingTrigger.Created));
        _raiserRightReads.Should().Equal([rightId, rightId], "the one raise reads its right before the Action is written and once after; the family a one-member "
            + "create makes first is not a right and raises nothing");
    }

    [Fact]
    public async Task AChildRecordCreate_OfAnActiveRight_RaisesOnce_NotTwice()
    {
        ActiveCreateWorld();
        var context = RaiseRequest();
        var body = ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, FilingDate).Payload is RecordCreationPayload.WebApi web
            ? web.Body
            : throw new InvalidOperationException("a Web API body");

        var result = await Sprk.Bff.Api.Api.ChildRecordEndpoints.CreateAsync(
            IpFamilyInvariant.RightTable, body, _user, Service(), context, NullLogger<Program>.Instance, CancellationToken.None);

        result.Should().BeOfType<Microsoft.AspNetCore.Http.HttpResults.Created<object>>();
        var rightId = _creates.Single(c => c.Table == IpFamilyInvariant.RightTable).Id;
        _engineCalls.Should().ContainSingle("the route no longer raises; the service's tail does, once")
            .Which.RightId.Should().Be(rightId);
        _raiserRightReads.Should().HaveCount(2, "one raise reads its right before the Action is written and once after");
    }

    [Theory]
    [InlineData("planned")]
    [InlineData("refused")]
    [InlineData("no_request")]
    public async Task APlannedCreate_ARefusedCreate_OrACreateOutsideARequest_RaisesNothing(string shape)
    {
        ActiveCreateWorld();
        if (shape != "no_request")
            RaiseRequest();
        var request = shape switch
        {
            // The family wizard's members are Planned: the raiser runs and decides "planned" (no write, no engine call), as before.
            "planned" => ActiveRightRequest(IpStageDraftPlanned, IpFilingType, IpExistingFamily),
            // An active create without its date is refused before the write: the tail is never reached.
            "refused" => ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily),
            _ => ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, FilingDate),
        };

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().Be(shape != "refused", outcome.Refusal?.Detail);
        _engineCalls.Should().BeEmpty();
        _raiserRightReads.Should().HaveCount(shape == "planned" ? 1 : 0,
            "a Planned right is decided by the raiser (planned); a refused create or one with no request never reaches it");
    }

    [Fact]
    public async Task ACreate_RunInTheRequestOfAnotherPerson_RaisesNothing()
    {
        // uac-r2 (3a): the create authorised CallerOid; the request's user is someone else, so the raiser is never entered.
        ActiveCreateWorld();
        RaiseRequest(requestOid: Guid.Parse("a0990000-0000-4000-8000-0000000000b9"));

        var outcome = await Service().CreateAsync(ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, FilingDate), AsCaller(),
            CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _engineCalls.Should().BeEmpty();
        _raiserRightReads.Should().BeEmpty("a request that is not the create's caller never reaches the raiser");
    }

    [Theory]
    [InlineData("active")]
    [InlineData("planned")]
    public async Task ACallerCreateOutsideARequest_LogsNoRequest_OnlyForAnActiveRight(string stage)
    {
        // uac-r2 (3b): no silent miss. With no HttpContext the raise cannot run; an active right says so at Warning (ids only).
        ActiveCreateWorld();
        var request = stage == "active"
            ? ActiveRightRequest(IpStageFiled, IpFilingType, IpExistingFamily, null, FilingDate)
            : ActiveRightRequest(IpStageDraftPlanned, IpFilingType, IpExistingFamily);

        var outcome = await Service().CreateAsync(request, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _engineCalls.Should().BeEmpty();
        var missed = _logger.Entries.Where(e => e.Message.Contains(IpCreatingActionRaiser.NoRequestCode, StringComparison.Ordinal)).ToList();
        if (stage == "active")
        {
            missed.Should().ContainSingle().Which.Level.Should().Be(Microsoft.Extensions.Logging.LogLevel.Warning);
            missed.Single().Message.Should().Contain(outcome.CreatedId!.Value.ToString()).And.NotContain(RaiseToken);
        }
        else
        {
            missed.Should().BeEmpty("a Planned right raises nothing at create, request or not");
        }

        IpCreatingActionRaiser.NoRequestCode.Should().Be("ip_creating_action.no_request");
    }

    [Fact]
    public async Task ASystemCreateOfARight_OutsideARequest_LogsNoNoRequestWarning()
    {
        // A system principal never raises (and a right's pre-write rules refuse it): no Warning either.
        ActiveCreateWorld();

        var item = new Dictionary<string, object?>
        {
            ["sprk_name"] = "Widget",
            ["sprk_iptype"] = Patent,
            ["sprk_officeid"] = Lookup("sprk_countryregion_ref", IpOffice),
            ["sprk_filingtypeid"] = Lookup(IpIdentity.FilingTypeTable, IpFilingType),
            ["sprk_stageid"] = Lookup("sprk_ipstage_ref", IpStageFiled),
            ["sprk_familyid"] = Lookup(IpFamilyInvariant.FamilyTable, IpExistingFamily),
            [IpCreatingActionRaiser.FilingDateColumn] = "2024-03-01",
        };

        var outcome = await Service().CreateAsync(await MappedRequest(IpFamilyInvariant.RightTable, item),
            RecordCreationPrincipal.ForSystem(Sprk.Bff.Api.Services.Dataverse.RecordRequester.Of(Caller, CallerOid)), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        _logger.Entries.Should().NotContain(e => e.Message.Contains(IpCreatingActionRaiser.NoRequestCode, StringComparison.Ordinal));
        _engineCalls.Should().BeEmpty();
    }
}
