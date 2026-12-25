using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Tests.Services.Rules.Admin;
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
}
