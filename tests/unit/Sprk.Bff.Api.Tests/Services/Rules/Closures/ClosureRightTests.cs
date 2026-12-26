using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 408b B1 (uac-r2 rulings of 2026-12-22): the right a close and a confirm are about, through the production source
/// (<see cref="ClosureRight"/>) and the writer's own check. The row's stamped right decides; its Action's must be the same; the request's is compared last.
/// </summary>
public sealed class ClosureRightTests
{
    private static readonly Guid OtherRight = Guid.Parse("40900000-0000-4000-8000-0000000000f8");

    private readonly ClosureTestRig _rig = new();

    private Task<ClosureResult> CloseAsync(Guid? right = null, ClosureRightSource? source = null, ClosureCaller? caller = null) =>
        _rig.Service(source).CloseAsync(ClosureTestRig.TaskA, ClosureTestRig.Request() with { RightId = right ?? ClosureTestRig.Right },
            caller ?? _rig.Caller(), bulk: false, "corr-408b", CancellationToken.None);

    private Task<ConfirmResult> ConfirmAsync(Guid? right = null) =>
        _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(right ?? ClosureTestRig.Right), _rig.Caller(), CancellationToken.None);

    /// <summary>The refusal of a close of TaskA, or of a confirm of the held item.</summary>
    private async Task<ClosureRefusal?> RefusalAsync(bool confirm, Guid? right = null) =>
        confirm ? (await ConfirmAsync(right)).Refusal : (await CloseAsync(right)).Refusal;

    private Entity RowOf(bool confirm) => _rig.Rows[confirm ? ClosureTestRig.HeldItem : ClosureTestRig.TaskA];

    private Entity SourceAction => _rig.Rows[ClosureTestRig.SourceAction];

    /// <summary>The row is about <paramref name="right"/>, and matches its seal (task 405h): what refuses it is the comparison, not the seal.</summary>
    private static void Stamp(Entity row, Guid right)
    {
        row[EngineEventColumns.EngineRight] = new EntityReference(EngineEventColumns.EngineRightTable, right);
        row.Sealed();
    }

    private static void Rewrite(Entity row, Guid right)
    {
        Stamp(row, right);
        var next = row.GetAttributeValue<long>("versionnumber") + 1;
        row["versionnumber"] = next;
        row.RowVersion = next.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The row keeps its right, and is no longer one this application created.</summary>
    private static void LoseTrust(Entity row)
    {
        Rewrite(row, ClosureTestRig.Right);
        row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
    }

    private void NothingWritten()
    {
        _rig.Writes.Should().BeEmpty();
        _rig.Submitted.Should().BeEmpty();
        _rig.Claims.Rows.Should().BeEmpty();
        _rig.ConfirmRuns.Should().BeEmpty();
    }

    // ── The registration ──

    [Fact(DisplayName = "408b B1: the closure service the rules module registers resolves, and its right source is the working one")]
    public async Task TheRegisteredService_HasTheRightSource()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRulesModule();
        services.AddSingleton(_rig.Dataverse.Object);
        services.AddScoped(_ => _rig.Writer());
        services.AddScoped(_ => _rig.Enqueuer());
        services.AddScoped(_ => _rig.Runs());
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var source = scope.ServiceProvider.GetRequiredService<ClosureService>().RightSource;
        Task<ClosureRightCheck> Ask(Guid right) =>
            source(_rig.Rows[ClosureTestRig.TaskA], ClosureTestRig.SourceAction, right, ClosureTestRig.Engine, CancellationToken.None);

        (await Ask(ClosureTestRig.Right)).Should().Be(ClosureRightCheck.Matches);
        (await Ask(OtherRight)).Should().Be(ClosureRightCheck.RequestMismatch);
    }

    // ── One right: works ──

    [Fact(DisplayName = "408b B1: the Task, its sibling, its Action and the request on one right: the close closes both and records the completion")]
    public async Task OneRight_Closes()
    {
        var result = await CloseAsync();

        result.Refusal.Should().BeNull();
        result.Value!.SiblingsClosed.Should().Be(1);
        _rig.Submitted.Should().ContainSingle();
    }

    [Fact(DisplayName = "408b B1: a held item, its Action and the request on one right: the confirm writes the Task")]
    public async Task OneRight_Confirms() => (await ConfirmAsync()).Refusal.Should().BeNull();

    [Fact(DisplayName = "408b B1: a held item under an Action a person recorded, its link the same right: the confirm writes the Task")]
    public async Task PersonsAction_Confirms()
    {
        _rig.PersonsAction();

        (await ConfirmAsync()).Refusal.Should().BeNull();
    }

    // ── (a) the row's own right cannot be trusted: 503 ──

    [Theory(DisplayName = "408b B1 must-fire: a row with no stamped right is 503 right_unavailable, whatever its person-writable link says; nothing written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoStamp_Is503(bool confirm)
    {
        RowOf(confirm).Attributes.Remove(EngineEventColumns.EngineRight);
        RowOf(confirm)[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, ClosureTestRig.Right);
        RowOf(confirm).Sealed();

        var refusal = await RefusalAsync(confirm);

        (refusal!.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.RightUnavailable));
        NothingWritten();
    }

    [Fact(DisplayName = "408b B1 must-fire: the source never reads a row's right from the link people set, even when the row carries it")]
    public async Task LinkWithoutAStamp_HasNoTrustedRight()
    {
        // Given to the source directly: the service does not select the link, so a fallback to it would not show there.
        var row = _rig.Rows[ClosureTestRig.TaskA];
        row.Attributes.Remove(EngineEventColumns.EngineRight);
        row[EngineEventRegardingLock.RightColumn] = new EntityReference(EngineEventColumns.EngineRightTable, ClosureTestRig.Right);

        (await ClosureRight.Over(_rig.Dataverse.Object, NullLogger.Instance)(row, ClosureTestRig.SourceAction, ClosureTestRig.Right, ClosureTestRig.Engine, CancellationToken.None))
            .Should().Be(ClosureRightCheck.NoTrustedRight);
    }

    [Fact(DisplayName = "408b B1 must-fire: the source itself answers NoTrustedRight for a row the engine did not create, before it reads the Action")]
    public async Task UntrustedRow_HasNoTrustedRight()
    {
        var row = _rig.Rows[ClosureTestRig.TaskA];
        row[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
        _rig.FaultingReads.Add(ClosureTestRig.SourceAction); // would throw if it were read

        (await ClosureRight.Over(_rig.Dataverse.Object, NullLogger.Instance)(row, ClosureTestRig.SourceAction, ClosureTestRig.Right, ClosureTestRig.Engine, CancellationToken.None))
            .Should().Be(ClosureRightCheck.NoTrustedRight);
    }

    [Theory(DisplayName = "408b B1: an Action whose read faults, or that is gone by then, is 503 unavailable; nothing written")]
    [InlineData("fault")]
    [InlineData("gone")]
    public async Task ActionNotRead_Is503(string how)
    {
        var production = ClosureRight.Over(_rig.Dataverse.Object, NullLogger.Instance);

        var result = await CloseAsync(source: (row, action, right, app, ct) =>
        {
            if (how == "fault")
                _rig.FaultingReads.Add(action);
            else
                _rig.Rows.TryRemove(action, out _);
            return production(row, action, right, app, ct);
        });

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        NothingWritten();
    }

    // ── (b) the row and its Action disagree: one 422 ──

    [Theory(DisplayName = "408b B1 must-fire: a row and an Action not about the same right are one 422 right_link_mismatch, the same whatever right the request names; no right is named, one warning per request, nothing written")]
    [InlineData("row rewritten", false)]
    [InlineData("row rewritten", true)]
    [InlineData("action rewritten", false)]
    [InlineData("action rewritten", true)]
    [InlineData("both, differently", false)]
    [InlineData("action without a stamp", false)]
    [InlineData("person's action on another right", false)]
    [InlineData("person's action on another right", true)]
    [InlineData("person's action with no right", false)]
    [InlineData("person's action with an engine mark", false)]
    [InlineData("engine action a person created", false)]
    [InlineData("engine action a person created", true)]
    public async Task RowAndActionDisagree_IsOne422(string how, bool confirm)
    {
        var log = new CapturingLogger<ClosureService>();
        _rig.ServiceLogger = log;
        switch (how)
        {
            case "row rewritten":
                Stamp(RowOf(confirm), OtherRight);
                break;
            case "action rewritten":
                Stamp(SourceAction, OtherRight);
                break;
            case "both, differently":
                Stamp(RowOf(confirm), OtherRight);
                Stamp(SourceAction, Guid.NewGuid());
                break;
            case "action without a stamp":
                SourceAction.Attributes.Remove(EngineEventColumns.EngineRight);
                SourceAction.Sealed();
                break;
            case "person's action on another right":
                _rig.PersonsAction(OtherRight);
                break;
            case "person's action with no right":
                _rig.PersonsAction().Attributes.Remove(EngineEventRegardingLock.RightColumn);
                break;
            case "person's action with an engine mark":
                _rig.PersonsAction()[EngineEventColumns.RuleKey] = "ANY";
                break;
            default:
                SourceAction[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
                break;
        }

        var answers = new List<ClosureRefusal>();
        foreach (var named in new[] { ClosureTestRig.Right, OtherRight, Guid.NewGuid() })
            answers.Add((await RefusalAsync(confirm, named))!);

        answers.Should().AllSatisfy(a => a.Should().BeEquivalentTo(answers[0]));
        (answers[0].Status, answers[0].ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
        answers[0].Detail.Should().NotContain(ClosureTestRig.Right.ToString("D")).And.NotContain(OtherRight.ToString("D"));
        log.Entries.Count(e => e.Message.Contains(ActionEvaluationCodes.RightLinkMismatch, StringComparison.Ordinal)).Should().Be(3, "one per request");
        NothingWritten();
    }

    [Fact(DisplayName = "408b B1 must-fire: closing again after a person rewrote the closed Task's right is the 422; nothing more is written or enqueued")]
    public async Task RepeatAfterAChangedRight_Is422()
    {
        (await CloseAsync()).Refusal.Should().BeNull();
        var (writes, submitted) = (_rig.Writes.Count, _rig.Submitted.Count);
        Stamp(_rig.Rows[ClosureTestRig.TaskA], OtherRight);

        (await CloseAsync()).Refusal!.ErrorCode.Should().Be(ClosureCodes.RightLinkMismatch);

        (_rig.Writes.Count, _rig.Submitted.Count).Should().Be((writes, submitted));
    }

    // ── (c) the request names another right: the uniform 404 ──

    [Theory(DisplayName = "408b B1 must-fire: the request naming another right than the row's and its Action's is the uniform 404; nothing written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequestNamesAnotherRight_IsTheUniform404(bool confirm)
    {
        (await RefusalAsync(confirm, OtherRight))!.UniformNotFound.Should().BeTrue();
        NothingWritten();
    }

    [Fact(DisplayName = "408b B1: a Task and an Action both rewritten to one other right still refuse a request that names the first")]
    public async Task BothRewrittenAlike_RefusesTheOldRight()
    {
        Stamp(_rig.Rows[ClosureTestRig.TaskA], OtherRight);
        Stamp(SourceAction, OtherRight);

        (await CloseAsync()).Refusal!.UniformNotFound.Should().BeTrue();
        NothingWritten();
    }

    // ── A sibling on another right ──

    [Theory(DisplayName = "408b B1 must-fire: a sibling not trusted to be about the Task's right is left open and reported; the Task still closes")]
    [InlineData("another right")]
    [InlineData("no stamp")]
    public async Task SiblingOnAnotherRight_IsLeftOpen(string how)
    {
        if (how == "another right")
            Stamp(_rig.Rows[ClosureTestRig.SiblingB], OtherRight);
        else
            _rig.Rows[ClosureTestRig.SiblingB].Attributes.Remove(EngineEventColumns.EngineRight);
        _rig.Rows[ClosureTestRig.SiblingB].Sealed();

        var result = await CloseAsync();

        result.Refusal.Should().BeNull();
        (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode).Should().Be((0, 1, ClosureCodes.SiblingRightMismatch));
        _rig.Writes.Should().ContainSingle().Which.Select(w => w.Id).Should().Equal(ClosureTestRig.TaskA);
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
    }

    // ── The writer's own check: a right that changes between the check and the write ──

    [Theory(DisplayName = "408b B1 must-fire: a right rewritten after the check, on the Task or its sibling, is 409 row_changed; neither row is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RightChangedBeforeTheWrite_Is409(bool sibling)
    {
        // The sibling's Write check is the last question before the write: both rows were read and passed by then.
        var caller = new ClosureCaller(ClosureTestRig.Person, ClosureTestRig.Today, (id, _) =>
        {
            if (id == ClosureTestRig.SiblingB)
                Rewrite(_rig.Rows[sibling ? ClosureTestRig.SiblingB : ClosureTestRig.TaskA], OtherRight);
            return Task.FromResult(true);
        });

        var result = await CloseAsync(caller: caller);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, ClosureCodes.RowChanged));
        NothingWritten();
        _rig.Status(ClosureTestRig.TaskA).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "408b B1 must-fire: a Task or its sibling that stops being the engine's own after the check, its right unchanged, is 409 row_changed; neither row is written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrustLostBeforeTheWrite_Is409(bool sibling)
    {
        var caller = new ClosureCaller(ClosureTestRig.Person, ClosureTestRig.Today, (id, _) =>
        {
            if (id == ClosureTestRig.SiblingB)
                LoseTrust(_rig.Rows[sibling ? ClosureTestRig.SiblingB : ClosureTestRig.TaskA]);
            return Task.FromResult(true);
        });

        var result = await CloseAsync(caller: caller);

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, ClosureCodes.RowChanged));
        NothingWritten();
    }

    [Fact(DisplayName = "408b B1 must-fire: a held item that stops being the engine's own after the check, its right unchanged, is 409 row_changed; nothing is written")]
    public async Task HeldItemTrustLostBeforeTheWrite_Is409()
    {
        _rig.OnWriterReadOfHeldItem = () => LoseTrust(_rig.Rows[ClosureTestRig.HeldItem]);

        var result = await ConfirmAsync();

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, ClosureCodes.RowChanged));
        _rig.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "408b B1 must-fire: a held item's right rewritten after the check is 409 row_changed; nothing is written")]
    public async Task HeldItemRightChangedBeforeTheWrite_Is409()
    {
        _rig.OnWriterReadOfHeldItem = () => Rewrite(_rig.Rows[ClosureTestRig.HeldItem], OtherRight);

        var result = await ConfirmAsync();

        (result.Refusal!.Status, result.Refusal.ErrorCode).Should().Be((StatusCodes.Status409Conflict, ClosureCodes.RowChanged));
        _rig.Writes.Should().BeEmpty();
    }

    // ── The Action names another right, or none any more (task 405ag) ──

    private static readonly Guid IpsAction = Guid.Parse("405e0000-0000-8000-8000-000000000003");

    [Theory(DisplayName = "405ag must-fire: the close of a Task whose Action is about another right now is refused in the words of the review entry of a run, open and closed, for a person's Action and for one of IP's own; nothing is written, whatever right the request names")]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ACloseOfAMovedActionsTask_SaysWhatTheReviewEntrySays(bool ips, bool closed)
    {
        var world = new RenewalWorld();
        var action = ActionOf(world, ips);
        var task = await MakeAsync(world, action, held: false, closed);
        world.Events[action][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        var before = task.RowVersion;
        var entry = (await RunAsync(world, held: false)).Reviews!.Single();
        entry.RowIds.Should().Equal(task.Id);

        foreach (var named in new[] { RenewalWorld.RightId, RenewalWorld.OtherRight })
        {
            var refusal = (await CloseAsync(world, task, named)).Refusal!;

            (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
            (entry.Code, refusal.Detail).Should().Be(ExecutorCodes.ActionMovedShown(item: false, ips, mayReadAction: true));
            refusal.Detail.Should().Be("The Action this Task was made from is about another right now. Move the Action back"
                + (ips ? "." : ", and record a new Action on the right it belongs to."));
        }

        task.RowVersion.Should().Be(before);
    }

    [Theory(DisplayName = "405ag must-fire: the confirmation of an item whose Action is about another right now is refused in the words of the review entry; the item is as it was")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AConfirmOfAMovedActionsItem_SaysWhatTheReviewEntrySays(bool ips)
    {
        var world = new RenewalWorld();
        var action = ActionOf(world, ips);
        var item = await MakeAsync(world, action, held: true);
        world.Events[action][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        var before = item.RowVersion;
        var entry = (await RunAsync(world, held: true)).Reviews!.Single();
        entry.RowIds.Should().Equal(item.Id);

        var refusal = (await ConfirmAsync(world, item)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
        (entry.Code, refusal.Detail).Should().Be(ExecutorCodes.ActionMovedShown(item: true, ips, mayReadAction: true));
        refusal.Detail.Should().StartWith("The Action this item was made from is now about another right, so this item was not updated and can't be confirmed. Move the Action back");
        item.RowVersion.Should().Be(before);
    }

    [Theory(DisplayName = "405ag must-fire: the close of a Task, and the confirmation of an item, whose Action has no right any more says so, as the review entry does, and nothing about moving it back; for a person's Action, one of IP's own and an engine Action")]
    [InlineData("a person's", false)]
    [InlineData("a person's", true)]
    [InlineData("IP's", false)]
    [InlineData("IP's", true)]
    public async Task ACloseOfATaskWhoseActionHasNoRight_SaysSo(string whose, bool confirm)
    {
        var world = new RenewalWorld();
        var action = ActionOf(world, whose == "IP's");
        var row = await MakeAsync(world, action, held: confirm);
        world.Events[action].Attributes.Remove(EngineEventRegardingLock.RightColumn);
        var before = row.RowVersion;
        var entry = (await RunAsync(world, held: confirm)).Reviews!.Single();

        var refusal = confirm ? (await ConfirmAsync(world, row)).Refusal! : (await CloseAsync(world, row, RenewalWorld.RightId)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
        (entry.Code, refusal.Detail).Should().Be(("rules.exec.action_without_right",
            "This Action has no right any more. Its Tasks were left as they are. Check whether they are still needed."));
        row.RowVersion.Should().Be(before);
    }

    [Theory(DisplayName = "405ag must-fire: an engine Action whose own right was emptied has no right any more, sealed again or not; one that is not verified and still names a right keeps the general words, which advise nothing")]
    [InlineData("emptied", false)]
    [InlineData("emptied", true)]
    [InlineData("emptied and sealed again", false)]
    [InlineData("not verified", false)]
    [InlineData("not verified", true)]
    public async Task AnEngineAction_WithoutARight_IsToldFromOneThatIsNotVerified(string how, bool confirm)
    {
        if (how == "not verified")
            SourceAction[ClosureService.CreatedByColumn] = new EntityReference("systemuser", ClosureTestRig.Forger);
        else
            SourceAction.Attributes.Remove(EngineEventColumns.EngineRight);
        if (how == "emptied and sealed again")
            SourceAction.Sealed();

        var refusal = (await RefusalAsync(confirm))!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status422UnprocessableEntity, ClosureCodes.RightLinkMismatch));
        if (how == "not verified")
            refusal.Detail.Should().Contain("do not agree on what they are about").And.NotContain("Move the Action back").And.NotContainEquivalentOf("delete");
        else
            refusal.Detail.Should().StartWith("This Action has no right any more.");
        NothingWritten();
    }

    [Theory(DisplayName = "405ag must-fire: a held item beside the period's Task whose Action moved is not confirmed: the period has its Task, in both positions of the renewal switch; also when that Task is of another type")]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task AConfirmBesideAMovedActionsTask_IsPeriodTaskExists(bool switchedOn, bool anotherType)
    {
        var world = new RenewalWorld { SwitchedOn = switchedOn };
        var task = await MakeAsync(world, RenewalWorld.OtherAction, held: false);
        if (anotherType)
        {
            task[EngineEventRegardingLock.TypeCodeColumn] = "PAT.ANOTHER";
            task.Sealed();
        }

        world.Events.Remove(task.Id);
        var item = await MakeAsync(world, RenewalWorld.ActionId, held: true);
        world.Events.Add(task.Id, task);
        world.Events[RenewalWorld.OtherAction][EngineEventRegardingLock.RightColumn] = new EntityReference("sprk_ipright", RenewalWorld.OtherRight);
        var before = item.RowVersion;

        var refusal = (await ConfirmAsync(world, item)).Refusal!;

        (refusal.Status, refusal.ErrorCode, refusal.Detail).Should().Be((StatusCodes.Status409Conflict, RenewalItemCodes.PeriodTaskExists, RenewalItemCodes.PeriodTaskExistsText));
        item.RowVersion.Should().Be(before);
    }

    [Theory(DisplayName = "405ag must-fire: the right of a Task's or an item's Action cannot be read: try again, never moved and never without a right; nothing written")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnreadableAction_IsTryAgain_NeverMoved(bool confirm)
    {
        _rig.PersonsAction(OtherRight);
        var production = ClosureRight.Over(_rig.Dataverse.Object, NullLogger.Instance);
        ClosureRightSource faulting = (row, action, right, app, ct) =>
        {
            _rig.FaultingReads.Add(action);
            return production(row, action, right, app, ct);
        };

        var refusal = confirm
            ? (await _rig.Service(faulting).ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), _rig.Caller(), CancellationToken.None)).Refusal!
            : (await CloseAsync(source: faulting)).Refusal!;

        (refusal.Status, refusal.ErrorCode).Should().Be((StatusCodes.Status503ServiceUnavailable, ClosureCodes.Unavailable));
        refusal.Detail.Should().Contain("Try again").And.NotContain("another right").And.NotContain("no right");
        NothingWritten();
    }

    [Fact(DisplayName = "405ag: a group close leaves a sibling that is about another right open and counts it as today; when the group's Action is about another right, nothing of the group is closed")]
    public async Task AGroupClose_LeavesAMovedSiblingOpen_AndCountsIt()
    {
        _rig.PersonsAction(OtherRight);
        (await CloseAsync()).Refusal!.Detail.Should().StartWith("The Action this Task was made from is about another right now.");
        NothingWritten();
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);

        _rig.PersonsAction(ClosureTestRig.Right);
        Stamp(_rig.Rows[ClosureTestRig.SiblingB], OtherRight);
        var result = await CloseAsync();

        result.Refusal.Should().BeNull();
        (result.Value!.SiblingsClosed, result.Value.SiblingsNotClosed, result.Value.SiblingsNotClosedCode).Should().Be((0, 1, ClosureCodes.SiblingRightMismatch));
        _rig.Status(ClosureTestRig.SiblingB).Should().Be(EventStatusCode.Open);
    }

    [Theory(DisplayName = "405ag must-fire: a caller who may not read or change the Action gets the usual answer, the same whether the Action is about the row's right, about another one or about none")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallerWhoMayNotReadTheAction_GetsTheNeutralText(bool confirm)
    {
        var answers = new List<ClosureRefusal>();
        foreach (var right in new Guid?[] { ClosureTestRig.Right, OtherRight, null })
        {
            var action = _rig.PersonsAction(right);
            if (right is null)
                action.Attributes.Remove(EngineEventRegardingLock.RightColumn);
            var caller = _rig.Caller() with { CanWrite = (id, _) => Task.FromResult(id != ClosureTestRig.SourceAction) };
            answers.Add(confirm
                ? (await _rig.Service().ConfirmAsync(ClosureTestRig.HeldItem, new TaskConfirmRequest(ClosureTestRig.Right), caller, CancellationToken.None)).Refusal!
                : (await CloseAsync(caller: caller)).Refusal!);
        }

        answers.Should().AllSatisfy(a => a.Should().BeEquivalentTo(answers[0]));
        (answers[0].Status, answers[0].ErrorCode).Should().Be((StatusCodes.Status403Forbidden, ClosureCodes.SourceActionNotWritable));
        answers[0].Detail.Should().NotContain("right");
        NothingWritten();
    }

    /// <summary>The Action the rows are made from: <see cref="RenewalWorld.OtherAction"/>, which a person recorded, or one of IP's own.</summary>
    private static Guid ActionOf(RenewalWorld world, bool ips)
    {
        if (!ips)
            return RenewalWorld.OtherAction;
        var action = new Entity(EngineEventColumns.Table, IpsAction) { RowVersion = "1" };
        action.Attributes.AddRange(world.Events[RenewalWorld.OtherAction].Attributes);
        action["createdby"] = new EntityReference("systemuser", RenewalWorld.App);
        world.Events[IpsAction] = action;
        return IpsAction;
    }

    /// <summary>The due Task of period 4 that a run of <paramref name="action"/> made, or its held item.</summary>
    private static async Task<Entity> MakeAsync(RenewalWorld world, Guid action, bool held, bool closed = false)
    {
        var there = world.Events.Keys.ToHashSet();
        (await RunAsync(world, held, action)).State.Should().Be(PlanExecutionState.Executed, "the test's premise");
        var row = world.Events.Values.Single(r => !there.Contains(r.Id));
        if (closed)
            world.Write(row, EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Completed), RenewalWorld.Person);
        return row;
    }

    private static Task<PlanExecutionResult> RunAsync(RenewalWorld world, bool held, Guid? action = null)
    {
        var plan = world.Make(action: action).Only("period:4/due");
        if (held)
            plan = plan with { Plan = plan.Plan with { Intents = plan.Plan.Intents.Select(i => (PlanIntent)((CreateTaskIntent)i with { Gate = ContentGate.Confirm })).ToList() } };
        return world.RunAsync(plan, world.Store(plan, "405ag"));
    }

    private static readonly ClosureCaller WorldCaller = new(RenewalWorld.Person, new DateOnly(2026, 1, 1), (_, _) => Task.FromResult(true));

    private static Task<ClosureResult> CloseAsync(RenewalWorld world, Entity task, Guid right) =>
        world.Closures().CloseAsync(task.Id, new TaskCloseRequest("Completed", right, null), WorldCaller, bulk: false, "corr-405ag", CancellationToken.None);

    private static Task<ConfirmResult> ConfirmAsync(RenewalWorld world, Entity item) =>
        world.Closures().ConfirmAsync(item.Id, new TaskConfirmRequest(RenewalWorld.RightId, item.RowVersion), WorldCaller, CancellationToken.None);
}
