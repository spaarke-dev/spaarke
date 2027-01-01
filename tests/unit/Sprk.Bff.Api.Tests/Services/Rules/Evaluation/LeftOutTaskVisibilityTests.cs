using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Evaluation;

/// <summary>Task 408b-2: who may be shown that a Task was left out: a person who can read the Action and the right the Task would be on, and nobody else.</summary>
public class LeftOutTaskVisibilityTests
{
    private static readonly ClaimsPrincipal Person = new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "reader")], "test"));
    private static readonly Guid Action = Guid.Parse("a1000000-0000-4000-8000-0000000408b2");
    private static readonly Guid Right = RulesFactTestSupport.RightIdOf("patent-us-continuation");

    private readonly Mock<IDataverseUserClient> _user = new(MockBehavior.Strict);
    private readonly Mock<IFactResolver> _facts = new(MockBehavior.Strict);
    private readonly List<FactRequest> _asked = [];

    private LeftOutTaskVisibility Service() => Over(_facts.Object, _user.Object);

    /// <summary>The service with production's check of a right, over <paramref name="facts"/> and the caller's Dataverse client.</summary>
    internal static LeftOutTaskVisibility Over(IFactResolver facts, IDataverseUserClient user, RunRecorder? recorder = null)
    {
        var services = new Mock<IServiceProvider>(MockBehavior.Strict);
        services.Setup(s => s.GetService(typeof(IFactResolver))).Returns(facts);
        services.Setup(s => s.GetService(typeof(ICandidateAccess))).Returns(new FactResolverCandidateAccess(services.Object, TimeProvider.System));
        services.Setup(s => s.GetService(typeof(RunRecorder))).Returns(recorder!);
        return new LeftOutTaskVisibility(services.Object, user, NullLogger<LeftOutTaskVisibility>.Instance);
    }

    private void ActionAnswers(Func<DataverseUserResponse> answer) =>
        _user.Setup(u => u.GetAsync($"sprk_events({Action:D})?$select=sprk_eventid", It.IsAny<CancellationToken>())).ReturnsAsync(answer);

    private void ActionIsReadable() =>
        ActionAnswers(() => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["sprk_eventid"] = Action.ToString("D") })));

    private void RightAnswers(Func<FactRequest, Task<FactResolution>> answer) =>
        _facts.Setup(f => f.ResolveAsync(It.IsAny<FactRequest>(), It.IsAny<CancellationToken>()))
            .Returns((FactRequest request, CancellationToken _) =>
            {
                _asked.Add(request);
                return answer(request);
            });

    private void RightIsReadable() => RightAnswers(request => RulesFactTestSupport.FixtureReader().ResolveAsync(request));

    private void RightIsNotFound() => RightAnswers(request => RulesFactTestSupport.FixtureReader().ResolveAsync(request with { RightId = Guid.NewGuid() }));

    private Task<bool> AskAsync() => Service().MayShowAsync(Person, Action, Right, CancellationToken.None);

    [Fact(DisplayName = "A person who can read the Action and the right may see it; both are asked as that person")]
    public async Task MayShow_ReaderOfBoth_IsTrue()
    {
        ActionIsReadable();
        RightIsReadable();

        (await AskAsync()).Should().BeTrue();

        _asked.Should().ContainSingle().Which.RightId.Should().Be(Right);
        _asked[0].Caller.Should().BeEquivalentTo(FactCaller.ForUser(Person));
    }

    [Fact(DisplayName = "The Action only: no")]
    public async Task MayShow_ReaderOfTheActionOnly_IsFalse()
    {
        ActionIsReadable();
        RightIsNotFound();

        (await AskAsync()).Should().BeFalse();
    }

    [Theory(DisplayName = "The right only: no, whatever Dataverse says instead of the row")]
    [InlineData("denied")]
    [InlineData("another row")]
    [InlineData("no row")]
    public async Task MayShow_ReaderOfTheRightOnly_IsFalse(string answer)
    {
        RightIsReadable();
        ActionAnswers(() => answer switch
        {
            "denied" => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"),
            "another row" => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["sprk_eventid"] = Guid.NewGuid().ToString("D") })),
            _ => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = Array.Empty<object>() })),
        });

        (await AskAsync()).Should().BeFalse();
    }

    [Theory(DisplayName = "A question that is not answered is a no")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MayShow_AccessUnknown_IsFalse(bool rightFaults)
    {
        if (rightFaults)
        {
            ActionIsReadable();
            RightAnswers(_ => throw new TimeoutException("the read timed out"));
        }
        else
        {
            RightIsReadable();
            ActionAnswers(() => throw new TimeoutException("the read timed out"));
        }

        (await AskAsync()).Should().BeFalse();
    }

    [Fact(DisplayName = "Each record is asked for once in a request")]
    public async Task MayShow_AskedAgain_ReadsOnce()
    {
        ActionIsReadable();
        RightIsReadable();
        var service = Service();

        await service.MayShowAsync(Person, Action, Right, CancellationToken.None);
        (await service.MayShowAsync(Person, Action, Right, CancellationToken.None)).Should().BeTrue();

        _asked.Should().ContainSingle();
        _user.Verify(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory(DisplayName = "The reason is told to a person who can read the Action and the right, also when the Task was created after all; to nobody else, and then nothing is read for it")]
    [InlineData("reader", nameof(LeftOutReasonState.Shown))]
    [InlineData("the Task was created", nameof(LeftOutReasonState.Shown))]
    [InlineData("no reason given", nameof(LeftOutReasonState.None))]
    [InlineData("the text is gone", nameof(LeftOutReasonState.CannotBeShown))]
    [InlineData("not the Action", nameof(LeftOutReasonState.NotShown))]
    [InlineData("not the right", nameof(LeftOutReasonState.NotShown))]
    public async Task Reason_ForReadersOfBothOnly(string how, string expected)
    {
        ActionIsReadable();
        RightIsReadable();
        if (how == "not the Action")
            ActionAnswers(() => DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "denied"));
        if (how == "not the right")
            RightIsNotFound();
        var rows = new RunRowsFake();
        var recorder = new RunRecorder(rows.Service, Mock.Of<IRecordOwnershipResolver>(MockBehavior.Strict), TimeProvider.System, NullLogger<RunRecorder>.Instance);
        await recorder.RecordTaskChoiceAsync(Action, Right, "T", Guid.NewGuid(), [TaskChoiceRowTests.Entry(Action, Right, reason: how == "no reason given" ? null : "agreed")],
            RecordOwnerResolution.Owned(Guid.NewGuid()), CancellationToken.None);
        var row = rows.Runs.Single();
        if (how == "the Task was created")
        {
            var state = RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn))!;
            state.TaskChoice = state.TaskChoice! with { Tasks = [state.TaskChoice.Tasks[0] with { NotCounted = true }] };
            rows.ForeignWrite(row.Id, new() { [RunRecorder.ResultColumn] = state.Serialize() });
        }

        var stored = (await recorder.ReadTaskChoiceAsync(Action, Right, CancellationToken.None)).Found!;
        if (how == "the text is gone")
            row.Attributes.Remove(TaskChoiceReasons.Column);
        rows.Mock.Invocations.Clear();

        var reason = await Over(_facts.Object, _user.Object, recorder).ReasonAsync(Person, stored, stored.Choice.Tasks[0], CancellationToken.None);

        (reason.State.ToString(), reason.Text).Should().Be((expected, expected == nameof(LeftOutReasonState.Shown) ? "agreed" : null));
        reason.ToString().Should().NotContain("agreed");
        if (expected is nameof(LeftOutReasonState.NotShown) or nameof(LeftOutReasonState.None))
            rows.Mock.Invocations.Should().BeEmpty();
    }

    private static ActualEventsResult Read(Guid id, ActualEventKind kind = ActualEventKind.Action, ActualEventsOutcome outcome = ActualEventsOutcome.Ok, Guid? source = null) =>
        new(outcome, [new ActualEvent(id, Right, kind, null, null, null, null, null, null, null, true, null, null, null, null, source)]);

    [Fact(DisplayName = "An Action the timeline has just read as the person is not asked for again; the right is, and its answer decides")]
    public async Task ShownTo_AnActionOfTheRead_IsNotAskedAgain()
    {
        RightIsReadable();
        var service = Service();
        service.ShownTo(Person, Read(Action));

        (await service.MayShowAsync(Person, Action, Right, CancellationToken.None)).Should().BeTrue("the strict client has no answer for the Action");
        _asked.Should().ContainSingle("the right is asked, as always");
    }

    [Theory(DisplayName = "The right that cannot be read, or that does not answer, stays a no although the Action was read")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ShownTo_SavesNothingOfTheRight(bool faults)
    {
        if (faults)
            RightAnswers(_ => throw new TimeoutException("the read timed out"));
        else
            RightIsNotFound();
        var service = Service();
        service.ShownTo(Person, Read(Action));

        (await service.MayShowAsync(Person, Action, Right, CancellationToken.None)).Should().BeFalse();
    }

    [Theory(DisplayName = "Asked as before, and a no without an answer: a read that did not answer, a row that is a Task, an Action only named as a Task's source, another Action, another person")]
    [InlineData("refused")]
    [InlineData("a Task")]
    [InlineData("a source")]
    [InlineData("another Action")]
    [InlineData("another person")]
    public async Task ShownTo_AnythingElse_IsAsked(string what)
    {
        RightIsReadable();
        ActionAnswers(() => DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not found"));
        var service = Service();
        var other = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "another")], "test"));
        service.ShownTo(what == "another person" ? other : Person, what switch
        {
            "refused" => Read(Action, outcome: ActualEventsOutcome.Unavailable),
            "a Task" => Read(Action, ActualEventKind.Task),
            "a source" => Read(Guid.NewGuid(), ActualEventKind.Task, source: Action),
            "another Action" => Read(Guid.NewGuid()),
            _ => Read(Action),
        });

        (await service.MayShowAsync(Person, Action, Right, CancellationToken.None)).Should().BeFalse();
        _user.Verify(u => u.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }
}
