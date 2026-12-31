using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Nodes;

/// <summary>#4948: a task filed under a record runs the same after-create step, and the step's outcome never changes the answer.</summary>
public sealed class TaskActionCoreAfterCreateStepTests
{
    private static readonly Guid Communication = Guid.Parse("49480000-0000-4000-8000-0000000000c1");
    private static readonly Guid Matter = Guid.Parse("49480000-0000-4000-8000-0000000000a1");
    private static readonly Guid NewMatter = Guid.Parse("49480000-0000-4000-8000-0000000000a2");
    private static readonly Guid TaskId = Guid.Parse("49480000-0000-4000-8000-0000000000d2");
    private static readonly Guid Person = Guid.Parse("49480000-0000-4000-8000-0000000000e1");
    private static readonly Guid Assignee = Guid.Parse("49480000-0000-4000-8000-0000000000e3");

    private readonly StampWorld _world = new();
    private readonly CapturingLogger<TaskActionCore> _log = new();

    [Fact]
    public async Task ARecordRefiledDuringTheCreate_TheStampEndsOnItsNewRoot_AndOwnerCreatorAndAssignedToStay()
    {
        _world.Row("sprk_communication", Communication, [("sprk_regardingmatter", "sprk_matter", NewMatter)]);

        var id = await Core(_world.AfterWriteRestamp).CreateAsync(Filed(), CancellationToken.None);

        id.Should().Be(TaskId);
        var created = _world.Created.Single();
        created.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter, "the stamp as derived before the create");
        created.Attributes.Keys.Should().Contain(["ownerid", "sprk_createdbyperson", "sprk_assignedto"]);
        var stored = _world.RowOf("sprk_event", TaskId);
        stored.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(NewMatter);
        AfterCreateSteps.BesidesTheStamp(stored).Should().BeEquivalentTo(AfterCreateSteps.BesidesTheStamp(created));
    }

    [Theory]
    [InlineData(AfterCreateSteps.Throws, "InvalidOperationException")]
    [InlineData(AfterCreateSteps.Fails, "failures=1")]
    [InlineData(AfterCreateSteps.DoesNotEnd, "TimeoutException")]
    public async Task AStepThatDoesNotFinish_StillAnswersTheNewId_AndCreatesOnce(string state, string named)
    {
        var id = await Core(AfterCreateSteps.Of(state)).CreateAsync(Filed(), CancellationToken.None);

        id.Should().Be(TaskId);
        _world.Created.Should().ContainSingle();
        _log.Entries.Where(e => e.Message.Contains("core-ancestor stamp")).Should().ContainSingle().Which.Should().Match<LogEntry>(
            e => e.Level == LogLevel.Warning && e.Exception == null && e.Message.Contains(named) && e.Message.Contains(TaskId.ToString())
                && !e.Message.Contains(AfterCreateSteps.FaultText));
    }

    [Fact]
    public async Task AStepThatFaultsAfterTheTimeLimit_IsLoggedByItsTypeOnly_AndNeverUnobserved()
    {
        const string text = "the text of a late fault";
        var unobserved = new System.Collections.Concurrent.ConcurrentQueue<string>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.ToString().Contains(text)) unobserved.Enqueue(e.Exception.ToString());
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            (await CreateThenFaultAsync(text)).Should().Be(TaskId);
            _world.Created.Should().ContainSingle();

            // What the step left behind is collected: a fault nobody observed is raised here.
            for (var i = 0; i < 40 && Late().Count == 0; i++) await Task.Delay(50);
            for (var i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        unobserved.Should().BeEmpty();
        Late().Should().ContainSingle().Which.Should().Match<LogEntry>(e => e.Level == LogLevel.Warning && e.Exception == null
            && e.Message.Contains("InvalidOperationException") && e.Message.Contains(TaskId.ToString()));
        _log.Entries.Should().NotContain(e => e.Message.Contains(text));

        List<LogEntry> Late() => _log.Entries.Where(e => e.Message.Contains("after the time limit")).ToList();
    }

    /// <summary>In a method of its own, so nothing here still refers to the step when the caller collects.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private async Task<Guid> CreateThenFaultAsync(string text)
    {
        var (step, fault) = AfterCreateSteps.FaultsLate(text);
        var id = await Core(step).CreateAsync(Filed(), CancellationToken.None);
        _log.Entries.Should().ContainSingle(e => e.Message.Contains("TimeoutException"), "the create is answered at the time limit");
        fault();
        return id;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("systemuser")]
    public async Task AnUnfiledTask_IsCreated_AndNoStepRuns(string? regardingType)
    {
        var id = await Core(AfterCreateSteps.Of(AfterCreateSteps.Throws)).CreateAsync(
            Filed() with { RegardingObjectType = regardingType, RegardingObjectId = regardingType is null ? null : Person },
            CancellationToken.None);

        id.Should().Be(TaskId);
        _world.Created.Should().ContainSingle();
        _log.Entries.Should().NotContain(e => e.Message.Contains("core-ancestor stamp"));
    }

    [Fact]
    public async Task ARejectedCreate_IsAnsweredAsBefore_AndNoStepRuns()
    {
        var id = await Core(AfterCreateSteps.Of(AfterCreateSteps.Throws), rejected: true).CreateAsync(Filed(), CancellationToken.None);

        id.Should().Be(Guid.Empty);
        _log.Entries.Should().NotContain(e => e.Message.Contains("core-ancestor stamp"));
    }

    private static TaskActionInput Filed() => new(
        "Follow up", null, null, Communication, "sprk_communication", null,
        ActingUserId: Person, AssignedToContactId: Assignee, RequestedBySystemUserId: Person);

    private TaskActionCore Core(CoreAncestorAfterWriteRestamp restamp, bool rejected = false)
    {
        var entities = new Mock<IGenericEntityService>();
        var create = entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()));
        if (rejected)
            create.ThrowsAsync(new InvalidOperationException("rejected"));
        else
            create.Callback<Entity, CancellationToken>((e, _) => _world.Store(e, TaskId)).ReturnsAsync(TaskId);
        var ownership = new RecordOwnershipResolverDouble
        {
            AnswerFor = c => RecordOwnerResolution.Owned(RecordOwnershipResolverDouble.DefaultTeamId) with { CreatedByPerson = c.RequestedBy?.SystemUserId },
        };
        return new TaskActionCore(
            entities.Object, CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingmatter", Matter)), ownership,
            IdentityNormalizationFixtures.NoLinkedContact(), Mock.Of<ICommunicationDataverseService>(), _log, restamp);
    }
}
