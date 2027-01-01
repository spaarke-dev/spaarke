using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;
using Sprk.Bff.Api.Services.Rules.Interactive;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using EvaluationAction = Spaarke.Rules.Evaluation.EvaluationAction;
using ContentCompletionOutcome = Spaarke.Rules.Model.ContentCompletionOutcome;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 408b-2: a close with a list over the rows of <see cref="ClosureTestRig"/>. A completed Task records an Action the committed release plans Tasks for, and the closings' door
/// is open. Every call builds its services anew, so nothing but the rows goes from one to the next, as after an end of the process.
/// </summary>
internal sealed class ListCloseRig
{
    internal const string Reason = "agreed with the client";
    internal static readonly Guid Other = Guid.Parse("40900000-0000-4000-8000-000000000002");

    private ListCloseRig(OpenChoiceDoor door)
    {
        Door = door;
        Rows.Time = Clock;
        Rows.Catalog = EventOutcomeTestData.Catalog(moreRenewalOutcomes: null, Cand.Code);
        Rows.ServiceLogger = Log.For<ClosureService>();
        Rows.CompletionLogger = Log.For<CompletionActionEnqueuer>();
        Rows.Register = services => services.AddSingleton(Closing ?? door.Closing);
        Rows.Rows.Remove(ClosureTestRig.SiblingB, out _);
        Rows.Rows.Remove(ClosureTestRig.ClosedSiblingC, out _);
        Rows.Dataverse.Setup(d => d.GetColumnMetadataAsync(RunRecorder.RunEntity, It.IsAny<CancellationToken>())).ReturnsAsync(() => ReasonColumnSecured
            ? new Dictionary<string, ColumnMetadata> { [TaskChoiceReasons.Column] = new(TaskChoiceReasons.Column, "Memo", true, true, null) }
            : []);
    }

    internal static async Task<ListCloseRig> CreateAsync()
    {
        var rig = new ListCloseRig(await OpenChoiceDoor.CreateAsync());
        rig.Tasks = await rig.Door.TasksAsync(
            new EvaluationAction { ActionId = rig.Planned.ToString("D"), TypeCode = Cand.Code, BaseDate = LocalDate.FromDateOnly(ClosureTestRig.Today) }, ClosureTestRig.Right);
        rig.Tasks.Count.Should().BeGreaterThanOrEqualTo(2);
        return rig;
    }

    internal OpenChoiceDoor Door { get; }

    internal ClosureTestRig Rows { get; } = new();

    internal CapturedLog Log { get; } = new();

    internal FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2027, 1, 20, 9, 0, 0, TimeSpan.Zero));

    /// <summary>The door in place of the open one.</summary>
    internal TaskChoiceDoor? Closing { get; set; }

    internal bool ReasonColumnSecured { get; set; } = true;

    /// <summary>Whether the reads of a close record fault.</summary>
    internal bool RecordReadsFault { set => Rows.FaultRunRead = value ? id => Records.Any(r => RunRecorder.CloseChoiceRunIdFor(r.CloseId) == id) : null; }

    /// <summary>Leaves the mark of a completion Action that a person deleted.</summary>
    internal void DeletedByAPerson()
    {
        Rows.Claims.Rows.Clear();
        var mark = RunRecorder.DeletionMarkRequest(
            new ActionDeletionMark(Guid.NewGuid(), ClosureTestRig.Right, null, [], ClosureTestRig.Person, Instant.FromUtc(2027, 1, 20, 8, 0))
            { Outcome = new ActionDeletionOutcome(Key, ClosureTestRig.SourceAction, RunId: null) }, ofPeriod: false, Other).Target;
        mark["createdby"] = mark["modifiedby"] = new EntityReference("systemuser", ClosureTestRig.Engine);
        mark.RowVersion = "1";
        Rows.ConfirmRuns[mark.Id] = mark;
    }

    /// <summary>The Tasks of the completion Action's plan that can be left out.</summary>
    internal IReadOnlyList<CreateTaskIntent> Tasks { get; private set; } = [];

    /// <summary>The key of the completion Action of a close of <see cref="ClosureTestRig.TaskA"/> as Completed.</summary>
    internal string Key { get; } = Spaarke.Rules.Evaluation.CompletionActions.Decide(new()
    {
        TaskId = ClosureTestRig.TaskA.ToString("D"),
        TaskTypeCode = EventOutcomeTestData.RenewalTaskType,
        Outcome = ContentCompletionOutcome.Completed,
        CompletionDate = LocalDate.FromDateOnly(ClosureTestRig.Today),
        Cause = Spaarke.Rules.Evaluation.CompletionCause.Person,
    }, EventOutcomeTestData.Catalog(moreRenewalOutcomes: null, Cand.Code)).Action!.ActionId;

    /// <summary>The id the plan is made with.</summary>
    internal Guid Planned => CompletionActionKey.RunIdFor(Key, ClosureTestRig.TaskA.ToString("D"));

    /// <summary>The completion Action's row, when it is recorded.</summary>
    internal Guid? ActionId => Rows.Claims.Rows.TryGetValue(Key, out var claim) ? claim.Id : null;

    internal IReadOnlyList<LeaveOutRequest> TheFirst => [OpenChoiceDoor.Ask(Tasks[0], Reason)];

    internal ClosureCaller Caller(Guid? person = null) => Rows.Caller(person) with
    {
        User = Cand.User(),
        CanWriteRight = (right, _) =>
        {
            Asked.Add(right);
            return Task.FromResult(MayWriteRight);
        },
    };

    /// <summary>The rights the caller's Write was asked for.</summary>
    internal List<Guid> Asked { get; } = [];

    internal bool MayWriteRight { get; set; } = true;

    internal Task<ClosureResult> CloseAsync(IReadOnlyList<LeaveOutRequest>? leaveOut, Guid? person = null, bool bulk = false, DateOnly? on = null) =>
        Rows.Service().CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request(completedDate: on) with { LeaveOut = leaveOut }, Caller(person), bulk, "corr-408b", CancellationToken.None);

    /// <summary>What the preview of a close of <see cref="ClosureTestRig.TaskA"/> answers.</summary>
    internal Task<(ClosureRefusal? Refusal, TaskChoicePreview? Preview)> PreviewAsync(string? outcome = "Completed", DateOnly? on = null, Guid? right = null, ClosureCaller? caller = null) =>
        Rows.Service().PreviewAsync(ClosureTestRig.TaskA, new TaskClosePreviewRequest(outcome, right ?? ClosureTestRig.Right, on), caller ?? Caller(), CancellationToken.None);

    /// <summary>One run of the finisher, <see cref="TaskCloseFinisher.Pause"/> and a minute after now.</summary>
    internal Task<TaskCloseFinishRun> FinishAsync(params ITaskCloseSource[] sources)
    {
        Clock.Advance(TaskCloseFinisher.Pause + TimeSpan.FromMinutes(1));
        return new TaskCloseFinisher(sources.Length == 0 ? [new ListedCloseSource(Rows.Runs())] : sources, Rows.Service(), Clock, Log.For<TaskCloseFinisher>()).RunAsync("corr-finish", CancellationToken.None);
    }

    internal Entity Task_ => Rows.Rows[ClosureTestRig.TaskA];

    internal void Reopen()
    {
        Task_[EventStateColumns.StatusCode] = new OptionSetValue(EventStatusCode.Open);
        Task_[EventStateColumns.StateCode] = new OptionSetValue(EventStatusCode.GetStateCode(EventStatusCode.Open));
        Bump();
    }

    /// <summary>A person's edit of the Task's provenance.</summary>
    internal void Provenance(Func<string, string> edit)
    {
        Task_[EngineEventColumns.FieldProvenance] = edit((string)Task_[EngineEventColumns.FieldProvenance]);
        Bump();
    }

    private void Bump()
    {
        Task_["versionnumber"] = Task_.GetAttributeValue<long>("versionnumber") + 1;
        Task_.RowVersion = (long.Parse(Task_.RowVersion) + 1).ToString();
    }

    internal Guid? CloseIdOnTheTask => FieldProvenance.CloseIdOf(Task_.GetAttributeValue<string>(EngineEventColumns.FieldProvenance));

    /// <summary>The close records, oldest first.</summary>
    internal IReadOnlyList<RunCloseChoice> Records =>
        [.. Rows.ConfirmRuns.Values.Select(r => RulesRunState.TryParse(r.GetAttributeValue<string>("sprk_result"))?.CloseChoice).OfType<RunCloseChoice>()];

    internal Entity RowOf(RunCloseChoice close) => Rows.ConfirmRuns[RunRecorder.CloseChoiceRunIdFor(close.CloseId)];

    /// <summary>The choice row of the completion Action.</summary>
    internal async Task<RunTaskChoice?> ChoiceRowAsync() =>
        ActionId is { } action ? (await Rows.Runs().ReadTaskChoiceAsync(action, ClosureTestRig.Right, CancellationToken.None)).Found?.Choice : null;

    /// <summary>The block of the Task <paramref name="index"/> under <paramref name="action"/>.</summary>
    internal string BlockOf(Guid action, int index) => Spaarke.Rules.Evaluation.BlockKeys.BlockId(action.ToString("D"), Tasks[index].Rule.RuleKey, Tasks[index].Rule.Version);

    /// <summary>Whether the first Task, and nothing else, is left out of the recorded Action.</summary>
    internal async Task ShouldLeaveOutTheFirstAsync()
    {
        var choice = await ChoiceRowAsync();
        choice.Should().NotBeNull();
        choice!.Tasks.Should().ContainSingle().Which.Should().Match<RunLeftOutTask>(t => t.MemberKey == Tasks[0].MemberKey && t.RuleKey == Tasks[0].Rule.RuleKey && !t.NotCounted);
        choice.Tasks[0].BlockId.Should().Be(BlockOf(ActionId!.Value, 0), "the block id is the Action's own");
        Tasks[0].BlockId.Should().Be(BlockOf(Planned, 0));
    }
}
