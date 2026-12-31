using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Ip.IpLogLines;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a key-field change that sets, replaces or clears the right's parent. The application's transaction runs inside the ONE reparent, so the
/// right's owner follows in the same request. First over a reparent double (what is handed to it, and every answer), then over the real resolver and the real step
/// after a re-file, on one in-memory Dataverse.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string UnsettledText = "Who owns this IP right could not be settled after the change, so the change may or may not be saved. Reload the record and check it.";
    private const string SetTheDateAgainText =
        "The Action of this filing type runs from another date than the one on this record. Please set the date again, so that its Tasks can be checked.";
    private const string NoActionCreatedText = "No Action was created for the new filing type, so its Tasks are missing. Please check them.";
    private const string AskTheAdministratorText = "Please ask your administrator to check the IP rights filed under it.";

    /// <summary>The reparents of the changes sent through <see cref="Change"/>.</summary>
    private readonly List<RecordReparent> _parentMoves = [];

    private readonly IpCreatingActionRaiseTests.ListLogger<object> _moveLog = new();

    /// <summary>
    /// A reparent that settles the owner. Every one of them must name the parent alone as what moves, or the family with its stamp, and beside it exactly what the
    /// transaction writes on the right but the person.
    /// </summary>
    private IpKeyFieldChange.FamilyMove AnyParentMove(
        Func<Task<RecordOwnerResolution>>? answer = null, Func<Task>? before = null, Func<Task>? after = null, bool runsTheWrite = true)
    {
        var ownership = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
        ownership.Setup(o => o.ReparentAsync(It.IsAny<RecordReparent>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (RecordReparent request, Func<CancellationToken, Task> apply, CancellationToken token) =>
            {
                _parentMoves.Add(request);
                token.CanBeCanceled.Should().BeFalse("a reparent is not cut off by the request ending");
                (request.EntityLogicalName, request.RecordId, request.CallerSystemUserId).Should().Be(("sprk_ipright", RightId, Caller));
                request.SecureExitCaller.Should().NotBeNull();
                var ofFamily = request.ParentChanges.ContainsKey("sprk_familyid");
                request.ParentChanges.Keys.Should().BeEquivalentTo(ofFamily ? ["sprk_familyid", "sprk_regardingipfamily"] : ["sprk_parentrightid"]);
                if (before is not null)
                    await before();
                if (runsTheWrite)
                {
                    await apply(token);
                    var right = _transactions[^1].OfType<UpdateRequest>().Select(u => u.Target).Single(t => t.LogicalName == "sprk_ipright");
                    request.ParentChanges.Should().AllSatisfy(c => right.GetAttributeValue<EntityReference>(c.Key).Should().Be(c.Value));
                    right.Attributes.Keys.Should().BeEquivalentTo([.. request.ParentChanges.Keys, .. request.AttachColumns, IpKeyChangePerson.Column]);
                }

                if (after is not null)
                    await after();
                return answer is null ? RecordOwnerResolution.Unchanged("the family decides") : await answer();
            });
        return new(ownership.Object, _stamps.Restamper, Children(), null);
    }

    private Task<IResult> Move(object body, IpKeyFieldChange.FamilyMove? move, CancellationToken ct = default, IpKeyFieldChange.CreatingActionStep? step = null) =>
        IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, IpJobRows.Configuration,
            _moveLog, "trace-move", ct, move, step, _clock);

    private static ProblemHttpResult Unsettled(IResult result, params string[] more)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be("record_owner_unsettled");
        problem.ProblemDetails.Detail.Should().Be(string.Join(' ', [UnsettledText, .. more])).And.NotContain("othing was changed");
        return problem;
    }

    private void NoStepAfterIt()
    {
        AfterRefileIds().Should().NotContain(RightId);
        _jobs.Stored.Should().BeEmpty();
    }

    // ── What is handed to the reparent ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ParentMove_ANewAnotherOrNoParent_RunsTheTransactionInsideTheReparent_AndTheStepAfterARefile(bool had, bool gets)
    {
        PhaseWorld(onPhase: false, parent: had ? PctOne : null, filingDate: "2024-06-01");

        (await Move(Body(Parent(gets ? PctTwo : null)), AnyParentMove())).Should().BeOfType<NoContent>();

        var reparent = _parentMoves.Should().ContainSingle().Subject;
        reparent.ParentChanges["sprk_parentrightid"].Should().Be(gets ? new EntityReference("sprk_ipright", PctTwo) : null);
        reparent.AttachColumns.Should().BeEquivalentTo(IpIdentity.DerivedColumns, "the change writes nothing else on the right but the person");
        WrittenByTheApplication();
        AfterRefileIds().Should().Contain(RightId);
        EventRestamps().Should().BeEmpty("the family stays, so nothing is re-stamped");
        _jobs.Single().Change.Kinds.Should().Equal(IpFactsChangeKind.Parent);
    }

    [Fact]
    public async Task ParentMove_WithOtherFields_NamesEachOfThem_AsPutBackWithTheParent()
    {
        ValidationWithItsAction();
        ActionRows();

        (await Move(Body(Parent(PctTwo), ("sprk_applicationnumber", "12 345")), AnyParentMove())).Should().BeOfType<NoContent>();

        _parentMoves.Single().AttachColumns.Should().BeEquivalentTo([.. WrittenByTheApplication().Attributes.Keys.Except(["sprk_parentrightid", IpKeyChangePerson.Column])])
            .And.Contain(["sprk_filingdate", "sprk_applicationnumber"]);
    }

    /// <summary>The double has no reparent at all: a call of it throws.</summary>
    [Theory]
    [InlineData("type")]
    [InlineData("another field")]
    [InlineData("the parent it has")]
    public async Task ParentMove_AChangeWithoutAnotherParent_RunsNoReparent(string what)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2024-06-01");
        _caller.Rows[TypeRow(OtherFilingType)] = _caller.Rows[TypeRow(FilingType)];
        var move = new IpKeyFieldChange.FamilyMove(new Mock<IRecordOwnershipResolver>(MockBehavior.Strict).Object, _stamps.Restamper, Children(), null);

        (await Move(what switch
        {
            "type" => Body(Type(OtherFilingType)),
            "another field" => Body(("sprk_applicationnumber", "12 345")),
            _ => Body(Parent(PctOne), Type(OtherFilingType)),
        }, move)).Should().BeOfType<NoContent>();

        AfterRefileIds().Should().BeEmpty();
    }

    [Fact]
    public async Task ParentMove_WithoutAReparent_FailsClosed_AndWritesNothing()
    {
        PhaseWorld(onPhase: false, parent: null, filingDate: "2024-06-01");

        Problem(await Move(Body(Parent(PctOne)), null), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        NothingWritten();
        NoStepAfterIt();
    }

    // ── Refused before the write ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The reparent's own reason and code are in no answer: they may say something of a parent the caller can't open.</summary>
    [Theory]
    [InlineData("may not leave", 403, "record_creation.denied")]
    [InlineData("rights unreadable", 500, "ip_check_failed")]
    [InlineData("no owner", 500, "ip_check_failed")]
    [InlineData("a fault", 500, "ip_check_failed")]
    public async Task ParentMove_RefusedBeforeTheWrite_HasANeutralAnswer_AndNothingIsWritten(string what, int status, string code)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2024-06-01");
        var move = AnyParentMove(runsTheWrite: false, answer: () => what switch
        {
            "may not leave" => Task.FromResult(RecordOwnerResolution.SecureRemovalRefused(
                SecureRemovalDecision.Refused(SecureRemovalOutcome.NotPermitted, SecureRemovalBasis.NotFullAccessOrCreator, Caller), "IP right")),
            "rights unreadable" => Task.FromResult(RecordOwnerResolution.SecureRemovalRefused(
                SecureRemovalDecision.Refused(SecureRemovalOutcome.Unverifiable, SecureRemovalBasis.RightsUnreadable, Caller), "IP right")),
            "no owner" => Task.FromResult(RecordOwnerResolution.Refused("secure_owner_team_unavailable", "the parent is a secure record without an owner team")),
            _ => throw new TimeoutException("the secure parent was not read"),
        });

        var problem = Problem(await Move(Body(Parent(PctTwo)), move), status, code);

        problem.ProblemDetails.Detail.Should().Be(status == 403
            ? "You do not have permission to make this change, so nothing was changed."
            : "A check could not be completed, so nothing was changed.");
        JsonSerializer.Serialize(problem.ProblemDetails).Should().NotContainEquivalentOf("secure").And.NotContain(PctOne.ToString("D")).And.NotContain(PctTwo.ToString("D"));
        NothingWritten();
        NoStepAfterIt();
        _moveLog.Messages.Should().ContainSingle(m => m.Contains("ip_key_change.parent_not_moved", StringComparison.Ordinal));
    }

    /// <summary>The caller's own rights on the new parent come before the reparent reads anything of it.</summary>
    [Theory]
    [InlineData("append to")]
    [InlineData("read")]
    public async Task ParentMove_ToAParentTheCallerMayNotUse_IsAnsweredBeforeTheReparent(string lacks)
    {
        PhaseWorld(onPhase: false, parent: null, filingDate: "2024-06-01");
        if (lacks == "read")
            _caller.Rows.Remove(RightRow(PctOne));
        else
            _caller.NoAppendTo.Add(PctOne);
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", PctOne, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(new Entity("sprk_ipright", PctOne));

        (await Move(Body(Parent(PctOne)), AnyParentMove())).Should().BeOfType<ProblemHttpResult>();

        _parentMoves.Should().BeEmpty();
        NothingWritten();
    }

    /// <summary>The parent the right has must be one the caller can open, secure or not, and the answer is the one of a new parent they may not use.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task ParentMove_FromAParentTheCallerCannotOpen_HasOneAnswer_SecureOrNot_AndNothingIsWritten(bool secure, bool replaced, bool there)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: secure ? [PctOne] : []);
        MayLeaveSecure(true);
        _caller.NoAppendTo.Add(PctTwo);
        var mayNotUseTheNewOne = Denial(await Move(Body(Parent(PctTwo)), move));
        _caller.NoAppendTo.Clear();
        (there ? _caller.Denied : _caller.Missing).Add(RightRow(PctOne));

        var result = await Move(Body(Parent(replaced ? PctTwo : null)), move);

        Denial(result).Should().Be(mayNotUseTheNewOne);
        ParentNow().Should().Be(PctOne);
        _rows.OwnerWrites.Should().NotContain(w => w.Id == RightId);

        string Denial(IResult answer)
        {
            Denied(answer);
            return JsonSerializer.Serialize(((ProblemHttpResult)answer).ProblemDetails);
        }
    }

    /// <summary>The time the parent's date may be used still holds at the send, whatever the reparent takes before it.</summary>
    [Fact]
    public async Task ParentMove_ThatComesToItsSendTooLate_WritesNothing()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        var move = AnyParentMove(before: () =>
        {
            _clock.Advance(IpInternationalFilingDateRule.MaxParentAge);
            return Task.CompletedTask;
        });

        Problem(await Move(Body(Parent(PctTwo)), move), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");

        _parentMoves.Should().ContainSingle();
        _jobs.Reads.Should().BeEmpty("it was not sent");
        NothingWritten();
        NoStepAfterIt();
    }

    // ── The write itself ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(StatusCodes.Status412PreconditionFailed, 409, "ip_change_conflict")]
    [InlineData(StatusCodes.Status403Forbidden, 500, "ip_check_failed")]
    [InlineData(StatusCodes.Status503ServiceUnavailable, 503, "ip_save_not_confirmed")]
    public async Task ParentMove_WhoseWriteFails_HasTheAnswerOfItsOutcome_AndNoStepAfterIt(int sent, int status, string code)
    {
        PhaseWorld(onPhase: false, parent: null, filingDate: "2024-06-01");
        using var request = new CancellationTokenSource();
        _caller.OnSend = token =>
        {
            request.Cancel();
            token.IsCancellationRequested.Should().BeFalse("the write does not carry the request's token");
            return Task.FromResult(DataverseUserResponse.Fail(sent, "x", "scripted"));
        };

        var problem = Problem(await Move(Body(Parent(PctOne)), AnyParentMove(), request.Token), status, code);

        if (code == "ip_save_not_confirmed")
            problem.ProblemDetails.Detail.Should().NotContain("othing was changed");
        else
            problem.ProblemDetails.Detail.Should().ContainEquivalentOf("nothing was changed.");
        _transactions.Should().BeEmpty();
        NoStepAfterIt();
    }

    [Fact]
    public async Task ParentMove_ByACallerWhoIsGoneAtTheWrite_StillGetsTheOwnerSettled_AndTheStepAfterIt()
    {
        PhaseWorld(onPhase: false, parent: null, filingDate: "2024-06-01");
        using var request = new CancellationTokenSource();
        _caller.OnPatch = request.Cancel;

        (await Move(Body(Parent(PctOne)), AnyParentMove(), request.Token)).Should().BeOfType<NoContent>();

        AfterRefileIds().Should().Contain(RightId);
    }

    // ── The owner was not settled ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What the resolver leaves: the right as it stands after the write, put back or not.</summary>
    private void TheRightIsNow(Guid? parent, string? filingDate, Guid? type = null)
    {
        if (type is { } held)
            StoredRightRow["_sprk_filingtypeid_value"] = held.ToString("D");
        StoredRightRow["_sprk_parentrightid_value"] = parent?.ToString("D");
        StoredRightRow["sprk_filingdate"] = filingDate;
        StoredRightRow["versionnumber"] = Version + 2;
    }

    private Task<IResult> MoveUnsettled(object body, Guid? parentNow, string? dateNow, Exception? fault = null, IpKeyFieldChange.CreatingActionStep? step = null,
        Action? meanwhile = null) =>
        Move(body, AnyParentMove(after: () =>
        {
            TheRightIsNow(parentNow, dateNow);
            meanwhile?.Invoke();
            throw fault ?? new RecordOwnerUnsettledException("sprk_ipright", RightId, "Test: the owner kept changing.");
        }), step: step);

    /// <summary>The change requests in the order they were stored: the one of the transaction, then the others.</summary>
    private List<IpFactsChange> Requests() => [.. _jobs.Stored.Values.Select(row =>
    {
        IpFactsChange.TryRead((string)row["sprk_payload"], out var change).Should().BeTrue();
        return change!;
    })];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParentMove_WhoseOwnerIsNotSettled_AndIsPutBack_SetsTheActionToTheDateTheRightHolds_AndRecordsASecondRequest(bool unsettled)
    {
        var action = ValidationWithItsAction();

        var result = await MoveUnsettled(Body(Parent(PctTwo)), PctOne, "2023-06-01", unsettled ? null : new TimeoutException("the owner write got no answer"));

        Unsettled(result);
        action["sprk_basedate"].Should().Be(new DateTime(2023, 6, 1), "the right is back on its earlier date");
        _transactions.Should().HaveCount(2, "the change, and the Action on its own");
        _transactions[1].Should().NotContain(r => r is UpdateRequest && ((UpdateRequest)r).Target.LogicalName == "sprk_ipright");
        IReadOnlyList<IpFactsChangeKind> kinds = [IpFactsChangeKind.Parent, IpFactsChangeKind.FilingDate];
        Requests().Should().BeEquivalentTo(
        [
            new IpFactsChange(RightId, kinds, Caller, new DateOnly(2023, 6, 1)),
            new IpFactsChange(RightId, [IpFactsChangeKind.ActionDate], Caller),
            new IpFactsChange(RightId, kinds, Caller, new DateOnly(2023, 7, 1)),
        ], "the second request of the right names the date the change gave it as the one that was replaced");
        AfterRefileIds().Should().NotContain(RightId, "the right is under its earlier parent");
    }

    [Fact]
    public async Task ParentMove_WhoseOwnerIsNotSettled_AndThatStands_LeavesTheAction_AndRunsTheStepAfterARefile()
    {
        var action = ValidationWithItsAction();

        Unsettled(await MoveUnsettled(Body(Parent(PctTwo)), PctTwo, "2023-07-01"));

        action["sprk_basedate"].Should().Be(new DateTime(2023, 7, 1));
        _transactions.Should().ContainSingle();
        Requests().Should().HaveCount(2);
        AfterRefileIds().Should().Contain(RightId);
    }

    /// <summary>The step after a re-file runs unless the right is known to be back under the parent it had: under a third one, under none and where it was not read,
    /// it runs.</summary>
    [Theory]
    [InlineData("the new parent", true)]
    [InlineData("a third parent", true)]
    [InlineData("no parent", true)]
    [InlineData("not read", true)]
    [InlineData("the earlier parent", false)]
    public async Task ParentMove_WhoseOwnerIsNotSettled_RunsTheStepAfterARefile_UnlessTheRightIsBack(string now, bool runs)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2024-06-01");

        Unsettled(await MoveUnsettled(Body(Parent(PctTwo)), now switch
        {
            "the new parent" => PctTwo,
            "a third parent" => Guid.Parse("a0260000-0000-4000-8000-0000000000d3"),
            "no parent" => null,
            _ => PctOne,
        }, "2024-06-01", meanwhile: () =>
        {
            if (now == "not read")
                _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
        }));

        AfterRefileIds().Contains(RightId).Should().Be(runs);
    }

    /// <summary>Somebody else changed the right meanwhile, or the Action could not be set: the answer says to set the date again.</summary>
    [Theory]
    [InlineData("a third date")]
    [InlineData("the Action's write fails")]
    [InlineData("the right is not read")]
    public async Task ParentMove_WhoseActionCouldNotBeSet_SaysToSetTheDateAgain_AndStillRecordsTheSecondRequest(string what)
    {
        var action = ValidationWithItsAction();
        var body = Body(Parent(PctTwo));

        var result = await Move(body, AnyParentMove(after: () =>
        {
            TheRightIsNow(PctOne, what == "a third date" ? "2024-01-01" : "2023-06-01");
            if (what == "the Action's write fails")
                _caller.OnSend = _ => Task.FromResult(DataverseUserResponse.Fail(503, "x", "scripted"));
            if (what == "the right is not read")
                _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
            throw new RecordOwnerUnsettledException("sprk_ipright", RightId, "Test: the owner kept changing.");
        }));

        Unsettled(result, SetTheDateAgainText);
        action["sprk_basedate"].Should().Be(new DateTime(2023, 7, 1));
        Requests().Should().Contain(r => r.ReplacedDate == new DateOnly(2023, 7, 1));
    }

    /// <summary>The right is back on its earlier date, and what became of its Actions since the write is not this change's own: they are looked at once more.</summary>
    [Theory]
    [InlineData("its Action was moved by somebody else", true)]
    [InlineData("an Action was created from the new date", true)]
    [InlineData("an Action was created from the date it holds", false)]
    [InlineData("an Action of another filing type was created", false)]
    [InlineData("its Actions are not read", true)]
    public async Task ParentMove_WhoseOwnerIsNotSettled_LooksAtTheActionsOnceMore(string what, bool says)
    {
        var action = ValidationWithItsAction();
        if (what != "its Action was moved by somebody else")
            ActionRows();

        var result = await MoveUnsettled(Body(Parent(PctTwo)), PctOne, "2023-06-01", meanwhile: () =>
        {
            action["sprk_basedate"] = what switch
            {
                "an Action was created from the new date" => new DateTime(2023, 7, 1),
                "an Action was created from the date it holds" => new DateTime(2023, 6, 1),
                _ => new DateTime(2024, 1, 1),
            };
            if (what == "an Action of another filing type was created")
            {
                action.Id = IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Created, EntryActionCode);
                action["sprk_eventtypecode"] = EntryActionCode;
            }

            ActionRows(action);
            if (what == "its Actions are not read")
                _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
        });

        Unsettled(result, says ? [SetTheDateAgainText] : []);
        _transactions.Should().ContainSingle("the look writes nothing");
        _moveLog.Messages.Should().NotContain(m => NamesYear(m, "2023-") || NamesYear(m, "2024-"));
    }

    [Fact]
    public async Task ParentMove_WhoseSecondRequestIsNotRecorded_NamesTheAdministrator_AndLogsAnError_AndTheActionIsSetAllTheSame()
    {
        var action = ValidationWithItsAction();
        _jobs.CreateFault = new TimeoutException("down");

        Unsettled(await MoveUnsettled(Body(Parent(PctTwo)), PctOne, "2023-06-01"), AskTheAdministratorText);

        action["sprk_basedate"].Should().Be(new DateTime(2023, 6, 1));
        var line = _moveLog.Entries.Should().ContainSingle(e => e.Message.Contains("ip_key_change.second_request_not_recorded", StringComparison.Ordinal)).Subject;
        line.Level.Should().Be(LogLevel.Error);
        line.Message.Should().Contain(RightId.ToString("D"));
        NamesYear(line.Message, "2023-").Should().BeFalse("ids and codes only");
    }

    /// <summary>Where it is not raised, the answer says that the Action is missing, unless the right is back on its earlier filing type.</summary>
    [Theory]
    [InlineData("settled")]
    [InlineData("the change stands")]
    [InlineData("put back")]
    [InlineData("the right is not read")]
    public async Task ParentMove_ThatCallsForAnAction_RaisesItOnlyWhenTheOwnerIsSettled(string what)
    {
        var settled = what == "settled";
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2024-06-01", active: true);
        _caller.Rows[TypeRow(OtherFilingType)] = new(_caller.Rows[TypeRow(FilingType)]) { ["sprk_creatingactioncode"] = EntryActionCode };
        var asked = 0;
        var step = new IpKeyFieldChange.CreatingActionStep(new IpStageChange.ConfirmedRaise(() =>
        {
            asked++;
            return null;
        }, "token"));
        var body = Body(Parent(PctTwo), Type(OtherFilingType));

        if (settled)
            (await Move(body, AnyParentMove(), step: step)).Should().BeOfType<NoContent>();
        else
        {
            var result = await MoveUnsettled(body, PctTwo, "2024-06-01", step: step, meanwhile: () =>
            {
                TheRightIsNow(what == "put back" ? PctOne : PctTwo, "2024-06-01", what == "put back" ? FilingType : OtherFilingType);
                if (what == "the right is not read")
                    _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
            });
            Unsettled(result, what == "put back" ? [] : [NoActionCreatedText]);
        }

        asked.Should().Be(settled ? 1 : 0);
    }

    // ── The real resolver and the real step after a re-file, on one Dataverse ────────────────────────────────────────

    private static readonly Guid Below = Guid.Parse("a0260000-0000-4000-8000-0000000000e2");
    private static readonly Guid SecureTeam = SecureChildShareWorld.SecureTeam, IpTeam = Guid.Parse("a0260000-0000-4000-8000-0000000000e3");

    private static readonly Guid SecureFamily = Guid.Parse("a0260000-0000-4000-8000-0000000000f1"), OrdinaryFamily = Guid.Parse("a0260000-0000-4000-8000-0000000000f2");

    private SecureChildShareWorld _rows = null!;
    private Mock<IGenericEntityService> _rowsApp = null!;

    /// <summary>The right (its creating Action moves with its date), the two parents, and a link filed under the right. <paramref name="secureParents"/> are secure
    /// rights in a secure family; the right's own family is <paramref name="secureFamily"/>.</summary>
    private IpKeyFieldChange.FamilyMove RealMove(Guid parentNow, Guid[] secureParents, bool secureFamily = false)
    {
        var (secure, ordinary) = (SecureFamily, OrdinaryFamily);
        foreach (var family in new[] { secure, ordinary })
            _caller.Rows[FamilyRow(family)] = new Dictionary<string, object?> { ["sprk_iptype"] = Patent };
        var members = Guid.Parse("a0260000-0000-4000-8000-0000000000e4");
        _rows = SecureChildShareWorld.Standard()
            .Team(members, SecureChildShareWorld.CustomerBu, IpRecordOwnerTeam.DefaultMembersTeamName, isDefault: false, teamType: 0)
            .Add("teammembership", Guid.NewGuid(), ("teamid", members), ("systemuserid", SecureChildShareWorld.SomeUser))
            .Team(IpTeam, SecureChildShareWorld.CustomerBu, IpRecordOwnerTeam.DefaultOwnerTeamName, isDefault: false, teamType: 0)
            .SecureRoot("sprk_ipfamily", secure).OrdinaryRoot("sprk_ipfamily", ordinary);
        if (secureFamily)
            _rows.SecureRoot("sprk_ipfamily", Family);
        else
            _rows.OrdinaryRoot("sprk_ipfamily", Family);
        foreach (var parent in new[] { PctOne, PctTwo })
        {
            if (secureParents.Contains(parent))
                _rows.SecureChild("sprk_ipright", parent, ("sprk_familyid", "sprk_ipfamily", secure));
            else
                _rows.OrdinaryChild("sprk_ipright", parent, ("sprk_familyid", "sprk_ipfamily", ordinary));
        }

        (string, string, Guid)[] filed = [("sprk_familyid", "sprk_ipfamily", Family), ("sprk_parentrightid", "sprk_ipright", parentNow)];
        var isolated = secureFamily || secureParents.Contains(parentNow);
        if (isolated)
            _rows.SecureChild("sprk_ipright", RightId, filed).SecureChild("sprk_iprightlink", Below, ("sprk_fromrightid", "sprk_ipright", RightId));
        else
            _rows.OrdinaryChild("sprk_ipright", RightId, filed).OrdinaryChild("sprk_iprightlink", Below, ("sprk_fromrightid", "sprk_ipright", RightId));
        foreach (var (table, id) in new[] { ("sprk_ipfamily", ordinary), ("sprk_ipfamily", Family), ("sprk_ipright", PctOne), ("sprk_ipright", PctTwo), ("sprk_ipright", RightId), ("sprk_iprightlink", Below) })
        {
            if (Owner(table, id) != DataversePrincipalRef.Team(SecureTeam))
                _rows.MoveOwner(table, id, DataversePrincipalRef.Team(IpTeam));
        }

        _rows.Set("sprk_ipright", RightId, "versionnumber", Version);
        _rows.Set("sprk_ipright", RightId, "sprk_filingdate", new DateTime(2023, 6, 1));
        StoredRightRow["_owningteam_value"] = (isolated ? SecureTeam : IpTeam).ToString("D");

        _rowsApp = SecureChildShareWorld.EntitiesOver(() => _rows);
        _rowsApp.Setup(e => e.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(),
                It.Is<Dictionary<string, object>>(f => !f.ContainsKey("ownerid")), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (version != _rows.ValueOf<long>(table, id, "versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture))
                    throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
                StoreOnTheRight(fields.Select(f => KeyValuePair.Create(f.Key, f.Value is DBNull ? null : f.Value)));
                return Task.CompletedTask;
            });
        // What the transaction writes on the right is what the resolver and the application read afterwards.
        _committed = requests => StoreOnTheRight(requests.OfType<UpdateRequest>().Single(u => u.Target.Id == RightId).Target.Attributes!);
        var configuration = SecureChildShareWorld.Configuration();
        return new(new RecordOwnershipResolver(_rowsApp.Object, configuration, NullLogger<RecordOwnershipResolver>.Instance), _stamps.Restamper,
            SecureChildShareWorld.ReconcilerOver(() => _rows, new FakeRecordShareTable(), new Sprk.Bff.Api.Tests.Api.ExternalAccess.StubDataverseWebApiClient()), null);
    }

    private void StoreOnTheRight(IEnumerable<KeyValuePair<string, object?>> fields)
    {
        foreach (var (column, value) in fields)
        {
            _rows.Set("sprk_ipright", RightId, column, value);
            if (column == "sprk_parentrightid")
                StoredRightRow["_sprk_parentrightid_value"] = (value as EntityReference)?.Id.ToString("D");
            if (column == "sprk_familyid")
                StoredRightRow["_sprk_familyid_value"] = (value as EntityReference)?.Id.ToString("D");
            if (column == "sprk_filingtypeid")
                StoredRightRow["_sprk_filingtypeid_value"] = (value as EntityReference)?.Id.ToString("D");
            if (column == "sprk_filingdate")
                StoredRightRow["sprk_filingdate"] = (value as DateTime?)?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        var version = _rows.ValueOf<long>("sprk_ipright", RightId, "versionnumber") + 1;
        _rows.Set("sprk_ipright", RightId, "versionnumber", version);
        StoredRightRow["versionnumber"] = version;
    }

    private DataversePrincipalRef? Owner(string table = "sprk_ipright", Guid? id = null) => _rows.OwnerOf(table, id ?? RightId);

    private Guid? ParentNow() => _rows.ValueOf<EntityReference>("sprk_ipright", RightId, "sprk_parentrightid")?.Id;

    /// <summary>Whether the caller holds what a move out of a secure record asks for, on every family.</summary>
    private void MayLeaveSecure(bool may)
    {
        if (!may)
            return;
        _caller.OnGet = path => path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) && path.Contains("sprk_ipfamilies", StringComparison.Ordinal)
            ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = "ReadAccess, WriteAccess, AppendAccess, AppendToAccess, DeleteAccess, ShareAccess" }))
            : null;
    }

    [Fact]
    public async Task ParentMove_UnderASecureParent_IsolatesTheRightAndWhatIsFiledUnderIt_InTheSameRequest_AndTheActionMoves()
    {
        var action = ValidationWithItsAction();
        var move = RealMove(PctOne, secureParents: [PctTwo]);

        (await Move(Body(Parent(PctTwo)), move)).Should().BeOfType<NoContent>();

        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        Owner("sprk_iprightlink", Below).Should().Be(DataversePrincipalRef.Team(SecureTeam));
        action["sprk_basedate"].Should().Be(new DateTime(2023, 7, 1));
        _transactions.Should().ContainSingle();
    }

    /// <summary>The raise asks for the caller's rights on the right as it is owned after the move: where they are not enough, the saved answer says that the Action
    /// is missing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParentMove_UnderASecureParent_WithANewFilingType_SaysWhenItsActionWasNotCreatedForTheCaller(bool refused)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01", active: true);
        _caller.Rows[TypeRow(OtherFilingType)] = new(_caller.Rows[TypeRow(FilingType)]) { ["sprk_creatingactioncode"] = EntryActionCode };
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _rightsAtTheRaise = () => refused && Owner() == DataversePrincipalRef.Team(SecureTeam) ? AccessRights.None : AccessRights.Read | AccessRights.Write | AccessRights.AppendTo;

        var result = await Move(Body(Parent(PctTwo), Type(OtherFilingType)), move,
            step: new IpKeyFieldChange.CreatingActionStep(new IpStageChange.ConfirmedRaise(ActionRaiser, ActionToken)));

        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        if (refused)
            Says(result, ("ip_filing_type.action_not_created", NoActionCreatedText));
        else
            result.Should().BeOfType<NoContent>();
        _actions.Should().HaveCount(refused ? 0 : 1);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ParentMove_OutOfASecureParent_NeedsThePermissionToLeaveIt(bool permitted, bool cleared)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [PctOne]);
        MayLeaveSecure(permitted);

        var result = await Move(Body(Parent(cleared ? null : PctTwo)), move);

        if (permitted)
        {
            result.Should().BeOfType<NoContent>();
            ParentNow().Should().Be(cleared ? null : PctTwo);
            Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
            return;
        }

        var problem = Problem(result, StatusCodes.Status403Forbidden, "record_creation.denied");
        problem.ProblemDetails.Detail.Should().Be("You do not have permission to make this change, so nothing was changed.");
        ParentNow().Should().Be(PctOne);
        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        NothingWritten();
        _jobs.Stored.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParentMove_BetweenOrdinaryParents_LeavesTheOwnerOfTheRightsOwnFamily(bool secureFamily)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: [], secureFamily);

        (await Move(Body(Parent(PctTwo)), move)).Should().BeOfType<NoContent>();

        ParentNow().Should().Be(PctTwo);
        Owner().Should().Be(DataversePrincipalRef.Team(secureFamily ? SecureTeam : IpTeam));
        _rows.OwnerWrites.Should().NotContain(w => w.Id == RightId);
    }

    [Fact]
    public async Task ParentMove_WhoseOwnerCanNotBeAssigned_IsPutBackAsAWhole_WithTheActionOnItsEarlierDate()
    {
        var action = ValidationWithItsAction();
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _rows.RefusingOwnerWritesOf(RightId);

        Unsettled(await Move(Body(Parent(PctTwo)), move));

        ParentNow().Should().Be(PctOne);
        _rows.ValueOf<DateTime>("sprk_ipright", RightId, "sprk_filingdate").Should().Be(new DateTime(2023, 6, 1));
        _rows.ValueOf<EntityReference>("sprk_ipright", RightId, IpKeyChangePerson.Column).Should().Be(new EntityReference("systemuser", Caller), "it goes on naming who made the change");
        Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
        action["sprk_basedate"].Should().Be(new DateTime(2023, 6, 1));
        Requests().Where(r => r.Kinds.Contains(IpFactsChangeKind.Parent)).Select(r => r.ReplacedDate)
            .Should().BeEquivalentTo(new DateOnly?[] { new(2023, 6, 1), new(2023, 7, 1) });
    }

    /// <summary>Somebody else files the right elsewhere, with a third date, between the write and the put-back: theirs stays.</summary>
    [Fact]
    public async Task ParentMove_WhoseOwnerCanNotBeAssigned_LeavesANewerWritersRight()
    {
        ValidationWithItsAction();
        var move = RealMove(PctOne, secureParents: [PctTwo]);
        _rowsApp.Setup(e => e.UpdateIfRowVersionMatchesAsync("sprk_ipright", RightId, It.IsAny<string>(), It.Is<Dictionary<string, object>>(f => f.ContainsKey("ownerid")), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                StoreOnTheRight(
                [
                    new("sprk_familyid", new EntityReference("sprk_ipfamily", OrdinaryFamily)), new("sprk_parentrightid", null),
                    new("sprk_filingdate", new DateTime(2024, 1, 1)),
                ]);
                throw new InvalidOperationException("Test: Dataverse refused the re-own.");
            });

        Unsettled(await Move(Body(Parent(PctTwo)), move), SetTheDateAgainText);

        ParentNow().Should().BeNull();
        _rows.ValueOf<EntityReference>("sprk_ipright", RightId, "sprk_familyid")!.Id.Should().Be(OrdinaryFamily);
        _rows.ValueOf<DateTime>("sprk_ipright", RightId, "sprk_filingdate").Should().Be(new DateTime(2024, 1, 1));
        Owner().Should().Be(DataversePrincipalRef.Team(IpTeam));
    }

    /// <summary>The step after a re-file of a secure right settles the owner of a right filed under it, and of what is filed under that one.</summary>
    [Fact]
    public async Task TheStepAfterARefile_SettlesTheOwnerOfARightUnderASecureParent()
    {
        var move = RealMove(PctOne, secureParents: [PctOne]);
        _rows.MoveOwner("sprk_ipright", RightId, DataversePrincipalRef.Team(IpTeam));
        _rows.MoveOwner("sprk_iprightlink", Below, DataversePrincipalRef.Team(IpTeam));

        var report = await move.Children.AfterRefileAsync("sprk_ipright", PctOne, () => Task.FromResult(true), CancellationToken.None);

        report!.Status.Should().Be(SecureChildReconcileStatus.Completed, string.Join("; ", report.Changes.Select(c => c.Detail)));
        Owner().Should().Be(DataversePrincipalRef.Team(SecureTeam));
        Owner("sprk_iprightlink", Below).Should().Be(DataversePrincipalRef.Team(SecureTeam));
    }
}
