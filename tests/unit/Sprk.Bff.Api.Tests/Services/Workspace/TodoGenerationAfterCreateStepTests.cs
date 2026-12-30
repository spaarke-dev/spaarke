using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Workspace;

/// <summary>#4948: a generated to-do runs the same after-create step, and the step's outcome never changes the create.</summary>
public sealed class TodoGenerationAfterCreateStepTests
{
    private static readonly Guid Event = Guid.Parse("49480000-0000-4000-8000-000000000012");
    private static readonly Guid Matter = Guid.Parse("49480000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewMatter = Guid.Parse("49480000-0000-4000-8000-0000000000a2");
    private static readonly Guid Todo = Guid.Parse("49480000-0000-4000-8000-0000000000d1");

    private readonly StampWorld _world = new();
    private readonly CapturingLogger<TodoGenerationService> _log = new();

    [Fact]
    public async Task ARecordRefiledDuringTheCreate_TheStampEndsOnItsNewRoot_AndNothingElseIsWritten()
    {
        _world.Row("sprk_event", Event, [("sprk_regardingmatter", "sprk_matter", NewMatter)]);

        var id = await Service(_world.AfterWriteRestamp).CreateTodoAsync("Overdue: X", "sprk_event", Event, "X", ct: CancellationToken.None);

        id.Should().Be(Todo);
        var created = _world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter, "the stamp as derived before the create");
        var stored = _world.RowOf("sprk_todo", Todo);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(NewMatter);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created));
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws)]
    [InlineData(AfterCreateSteps.Fails)]
    [InlineData(AfterCreateSteps.DoesNotEnd)]
    public async Task AStepThatDoesNotFinish_LeavesTheCreateAsItIs_WithOneWarning(string state)
    {
        var id = await Service(AfterCreateSteps.Of(state)).CreateTodoAsync("Overdue: X", "sprk_event", Event, "X", ct: CancellationToken.None);

        id.Should().Be(Todo);
        _world.Created.Should().ContainSingle();
        _log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle().Which.Should().Match<LogEntry>(
            e => e.Level == LogLevel.Warning && e.Message.Contains(Todo.ToString()) && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    private TodoGenerationService Service(CoreAncestorAfterWriteRestamp restamp)
    {
        var dataverse = new Mock<IDataverseService>();
        dataverse.Setup(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback<Entity, CancellationToken>((e, _) => _world.Store(e, Todo)).ReturnsAsync(Todo);
        var service = new TodoGenerationService(
            new ServiceCollection().AddSingleton(restamp).BuildServiceProvider(), _log, Options.Create(new TodoGenerationOptions()));
        service.SetDataverseForTest(dataverse.Object, Mock.Of<IEventDataverseService>());
        service.SetRegardingBuilderForTest(new TodoRegardingBuilder(
            Mock.Of<ICommunicationDataverseService>(), CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter)),
            NullLogger<TodoRegardingBuilder>.Instance));
        service.SetOwnershipResolverForTest(new RecordOwnershipResolverDouble());
        service.TryEnsureDependencies().Should().BeTrue("a pass resolves the step with its other dependencies before it creates anything");
        return service;
    }
}
