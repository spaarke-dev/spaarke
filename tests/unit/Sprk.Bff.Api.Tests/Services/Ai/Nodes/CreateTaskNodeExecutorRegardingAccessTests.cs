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
        new ServiceCollection().AddSingleton(_probe.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

    private static NodeExecutionContext Context(
        string regardingType, Guid regarding, Guid? actingUser, PlaybookRunStartedBy startedBy = PlaybookRunStartedBy.Person)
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
                ConfigJson = $$"""{"subject":"Docket the response","regardingObjectId":"{{regarding}}","regardingObjectType":"{{regardingType}}"}""",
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
    // resolved (PlaybookOrchestrationService). That run is not a background run: it is refused as unverified, nothing is
    // written and no rights are asked app-only — the gate UpdateRecordNodeExecutor uses (PlaybookRunWriteIdentity.TryResolve).
    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_ipright")]
    public async Task APersonsRunWhoseUserIsUnresolved_IsRefusedUnverified_AndNothingIsWritten(string table)
    {
        var regarding = table == "sprk_matter" ? Matter : Right;
        var ancestors = table == "sprk_matter" ? CoreAncestorResolverFixtures.Inert() : RightsOfTheFamily();

        var result = await Executor(ancestors).ExecuteAsync(
            Context(table, regarding, actingUser: null, PlaybookRunStartedBy.Person), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(NodeErrorCodes.ValidationFailed);
        result.ErrorMessage.Should().Contain(CreateTaskNodeExecutor.RegardingAccessUnverifiedCode);
        _created.Should().BeEmpty();
        _probe.VerifyNoOtherCalls();
    }
}
