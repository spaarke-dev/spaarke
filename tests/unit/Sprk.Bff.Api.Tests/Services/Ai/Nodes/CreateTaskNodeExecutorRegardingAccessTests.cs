// spaarke-ip-module-r1 task 032 fix (uac-r2 review K): a playbook's Create Task node writes app-only, so the record a task is
// FILED under is checked for the person the run acts for: Dataverse's rights for the acting user (RetrievePrincipalAccess asked
// app-only, Principal = that user) must include AppendTo and Read, or nothing is written. A person's run whose user is
// unresolved is refused (uac-r2 review F1). A system run with no acting person keeps today's behaviour, except that it never
// files a task under an IP record (the IP family or right).

using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Nodes;

public class CreateTaskNodeExecutorRegardingAccessTests
{
    private static readonly Guid ActingUser = Guid.Parse("a0320000-0000-4000-8000-0000000000d1");
    private static readonly Guid Right = Guid.Parse("a0320000-0000-4000-8000-0000000000d2");
    private static readonly Guid Family = Guid.Parse("a0320000-0000-4000-8000-0000000000d3");
    private static readonly Guid Matter = Guid.Parse("a0320000-0000-4000-8000-0000000000d4");

    private readonly Mock<IGenericEntityService> _entities = new();
    private readonly List<Entity> _created = new();
    private readonly Mock<CallerRecordAccessProbe> _probe = new(
        MockBehavior.Strict, new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!);

    public CreateTaskNodeExecutorRegardingAccessTests()
    {
        _entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => _created.Add(e))
            .ReturnsAsync(Guid.NewGuid());
        _entities.Setup(e => e.GetEntitySetNameAsync("sprk_ipright", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_iprights");
        _entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
        _entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Entity(table, id) { ["sprk_name"] = "x" });
    }

    private void Rights(string entitySet, Guid record, AccessRights? rights) =>
        _probe.Setup(p => p.GetPrincipalRightsAppOnlyOrUnknownAsync(ActingUser, entitySet, record, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rights);

    private CreateTaskNodeExecutor Executor(Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver ancestors) => new(
        new TemplateEngine(NullLogger<TemplateEngine>.Instance),
        _entities.Object,
        ancestors,
        new RecordOwnershipResolverDouble(),
        IdentityNormalizationFixtures.WithContact(null).Object,
        Mock.Of<ICommunicationDataverseService>(),
        Mock.Of<ILogger<CreateTaskNodeExecutor>>(),
        new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp,
        new ServiceCollection().AddSingleton(_probe.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

    private static NodeExecutionContext Context(
        string regardingType, Guid regarding, Guid? actingUser, PlaybookRunStartedBy startedBy = PlaybookRunStartedBy.Person) =>
        ContextFor(
            $$"""{"subject":"Docket the response","regardingObjectId":"{{regarding}}","regardingObjectType":"{{regardingType}}"}""",
            actingUser, startedBy);

    private static NodeExecutionContext ContextFor(string configJson, Guid? actingUser, PlaybookRunStartedBy startedBy)
    {
        var actionId = Guid.NewGuid();
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            UserId = actingUser,
            StartedBy = startedBy,
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Create Task",
                ExecutionOrder = 1,
                OutputVariable = "task",
                ConfigJson = configJson,
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Create Task" },
            ExecutorType = ExecutorType.CreateTask,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "t",
        };
    }

    private static Sprk.Bff.Api.Services.Dataverse.CoreAncestorResolver RightsOfTheFamily() =>
        CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingipfamily", Family));

    [Theory]
    [InlineData(AccessRights.Read)]                        // may read it, may not file under it
    [InlineData(AccessRights.AppendTo)]                    // may file under it, may not read it
    [InlineData(AccessRights.None)]
    public async Task AnActingUserWithoutAppendToAndRead_OnARight_IsRefused_AndNothingIsWritten(AccessRights held)
    {
        Rights("sprk_iprights", Right, held);

        var result = await Executor(RightsOfTheFamily()).ExecuteAsync(Context("sprk_ipright", Right, ActingUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(NodeErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Contain(CreateTaskNodeExecutor.RegardingAccessDeniedCode);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task RightsThatCannotBeRead_AreRefused_FailClosed()
    {
        Rights("sprk_iprights", Right, null);

        var result = await Executor(RightsOfTheFamily()).ExecuteAsync(Context("sprk_ipright", Right, ActingUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(CreateTaskNodeExecutor.RegardingAccessUnverifiedCode);
        _created.Should().BeEmpty();
    }

    [Fact]
    public async Task AnActingUserWithAppendToAndRead_OnARight_GetsTheTask()
    {
        Rights("sprk_iprights", Right, AccessRights.Read | AccessRights.AppendTo);

        var result = await Executor(RightsOfTheFamily()).ExecuteAsync(Context("sprk_ipright", Right, ActingUser), CancellationToken.None);

        result.Success.Should().BeTrue();
        var task = _created.Should().ContainSingle().Subject;
        task.GetAttributeValue<EntityReference>("sprk_regardingipright").Id.Should().Be(Right);
        task.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(Family);
    }

    [Fact]
    public async Task AMatter_WithTheActingUsersRights_IsCreatedAsBefore()
    {
        Rights("sprk_matters", Matter, AccessRights.Read | AccessRights.AppendTo);

        var result = await Executor(CoreAncestorResolverFixtures.Inert()).ExecuteAsync(
            Context("sprk_matter", Matter, ActingUser), CancellationToken.None);

        result.Success.Should().BeTrue();
        _created.Should().ContainSingle().Which.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter);
    }

    [Fact]
    public async Task ASystemRunWithNoActingPerson_AMatter_IsCreatedAsBefore_WithNoRightsAsked()
    {
        var result = await Executor(CoreAncestorResolverFixtures.Inert()).ExecuteAsync(
            Context("sprk_matter", Matter, actingUser: null, PlaybookRunStartedBy.System), CancellationToken.None);

        result.Success.Should().BeTrue();
        _created.Should().ContainSingle();
        _probe.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("sprk_ipright")]
    [InlineData("sprk_ipfamily")]
    public async Task ASystemRunWithNoActingPerson_AnIpRegarding_IsRefused_AndNothingIsWritten(string table)
    {
        var result = await Executor(RightsOfTheFamily()).ExecuteAsync(
            Context(table, Right, actingUser: null, PlaybookRunStartedBy.System), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Contain(CreateTaskNodeExecutor.IpRegardingNeedsAPersonCode);
        _created.Should().BeEmpty();
        _probe.VerifyNoOtherCalls();
    }

    // uac-r2 review F1: an HTTP run is a person's run, and its UserId stays null when the caller's systemuserid cannot be
    // resolved (PlaybookOrchestrationService). That run is not a background run. Every create is app-only, so it writes
    // nothing at all — filed (a matter, a right) or unfiled (no regarding, or a non-parent type the task is not filed under, here the catalog row, with an
    // owner named in config) — and no rights are asked: the gate and the code are UpdateRecordNodeExecutor's
    // (PlaybookRunWriteIdentity.TryResolve, playbook.run_user_unresolved).
    public static TheoryData<string> EveryKindOfCreate => new()
    {
        $$"""{"subject":"Docket the response","regardingObjectId":"{{Matter}}","regardingObjectType":"sprk_matter"}""",
        $$"""{"subject":"Docket the response","regardingObjectId":"{{Right}}","regardingObjectType":"sprk_ipright"}""",
        $$"""{"subject":"Docket the response","ownerId":"{{ActingUser}}"}""",
        $$"""{"subject":"Docket the response","regardingObjectId":"{{Matter}}","regardingObjectType":"sprk_recordtype_ref","ownerId":"{{ActingUser}}"}""",
    };

    [Theory]
    [MemberData(nameof(EveryKindOfCreate))]
    public async Task APersonsRunWhoseUserIsUnresolved_WritesNothing_FiledOrUnfiled(string configJson)
    {
        var result = await Executor(CoreAncestorResolverFixtures.Inert()).ExecuteAsync(
            ContextFor(configJson, actingUser: null, PlaybookRunStartedBy.Person), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(PlaybookRunWriteIdentity.RunUserUnresolvedCode, "the node said: {0}", result.ErrorMessage);
        result.ErrorMessage.Should().Contain(PlaybookRunWriteIdentity.RunUserUnresolvedCode);
        _created.Should().BeEmpty();
        _probe.VerifyNoOtherCalls();
    }

    // Must not fire: a system run with no acting person still creates an unfiled task, as before.
    [Theory]
    [InlineData("""{"subject":"Docket the response"}""")]
    [InlineData("""{"subject":"Docket the response","regardingObjectId":"a0320000-0000-4000-8000-0000000000d4","regardingObjectType":"sprk_recordtype_ref"}""")]
    public async Task ASystemRunWithNoActingPerson_AnUnfiledTask_IsCreatedAsBefore(string configJson)
    {
        var result = await Executor(CoreAncestorResolverFixtures.Inert()).ExecuteAsync(
            ContextFor(configJson, actingUser: null, PlaybookRunStartedBy.System), CancellationToken.None);

        result.Success.Should().BeTrue();
        _created.Should().ContainSingle();
        _probe.VerifyNoOtherCalls();
    }
}
