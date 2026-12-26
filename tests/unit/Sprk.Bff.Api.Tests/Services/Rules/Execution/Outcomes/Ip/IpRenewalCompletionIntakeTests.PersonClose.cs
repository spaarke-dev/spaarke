using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Closures;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405ad, slice 3 (rules 4 to 7): a renewal period a person closed at IP, as Paid by another channel (<c>COMPLETED</c>) or as Not
/// payable (<c>NOT_PAYABLE</c>). What closes, which Action is recorded and on which date, what a repeat does, and each refusal.
/// </summary>
public sealed partial class IpRenewalCompletionIntakeTests
{
    /// <summary>The Decision Record of the person's close.</summary>
    private static readonly Guid CloseRecord = Guid.Parse("405ad000-0000-4000-8000-0000000000d1");

    private const long PaidOtherChannel = IpFactCodes.OutcomePaidOtherChannel;
    private const long NotPayable = IpRenewalDecisionRules.OutcomeNotPayable;

    private static ReleaseContentRead NotPayableRelease(string releaseId) =>
        RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, RenewalReleaseTestData.CatalogWithNotPayable());

    /// <summary>The two closes of a person, by the raise's kind.</summary>
    public static TheoryData<string> PersonCloses() => new(nameof(IpRenewalOutcomeKind.Completed), nameof(IpRenewalOutcomeKind.NotPayable));

    private static TheoryData<string, string> EachCloseWith(IEnumerable<string> cases)
    {
        var data = new TheoryData<string, string>();
        foreach (var name in cases)
        {
            data.Add(nameof(IpRenewalOutcomeKind.Completed), name);
            data.Add(nameof(IpRenewalOutcomeKind.NotPayable), name);
        }

        return data;
    }

    /// <summary>
    /// IP's row of period N as a person's close leaves it (due 2027-01-31, decided 2027-01-20), a release whose Task type names the Not payable Action, and the raise
    /// IP sends after it.
    /// </summary>
    private IpRenewalCompletion ClosedByAPerson(string kindName)
    {
        var kind = Enum.Parse<IpRenewalOutcomeKind>(kindName);
        _world.ReleaseRead = NotPayableRelease;
        _ip.Row(N, kind == IpRenewalOutcomeKind.NotPayable ? NotPayable : PaidOtherChannel, null, "2027-01-20T14:30:00Z");
        return Raise(kind) with { DecisionRecordId = CloseRecord, OutcomeCode = kind == IpRenewalOutcomeKind.NotPayable ? "NOT_PAYABLE" : "PAID_OTHER_CHANNEL" };
    }

    /// <summary>As <see cref="ClosedByAPerson"/>, for a period the engine never raised: no rule key on the row, and claims of the periods beside it only.</summary>
    private IpRenewalCompletion ClosedAndNeverRaised(string kindName)
    {
        var raise = ClosedByAPerson(kindName);
        _ip[N].Attributes.Remove("sprk_engineruleref");
        OnlyClaim(period: N + 1);
        AddClaim(Guid.NewGuid(), N - 1);
        return raise;
    }

    private static string ActionOf(string kindName) =>
        kindName == nameof(IpRenewalOutcomeKind.NotPayable) ? RenewalReleaseTestData.NotPayableAction : RenewalReleaseTestData.PaidAction;

    private Guid OpenTask(string part = "due", int period = N) => _world.AddTask(Due, member: $"period:{period}/{part}").Id;

    private static IpRenewalCompletionResult RefusedWith(string code) => new(IpRenewalCompletionState.Refused, "rules." + code);

    // ── Rules 4 and 5: what is closed and what is recorded ──

    [Fact(DisplayName = "405ad rule 4 must-fire: Not payable closes the three open Tasks of the period, and of no other, as Not applicable by the system; then it records the Not payable Action, never the paid one, dated by the row's due date")]
    public async Task NotPayable_ClosesOnlyThatPeriodAsNotApplicable_ThenRecordsItsOwnAction()
    {
        var tasks = new[] { "instruction", "due", "grace" }.Select(part => OpenTask(part)).ToList();
        var others = new[] { OpenTask("grace", N - 1), OpenTask("instruction", N + 1), OpenTask("due", N + 1), _world.AddTask(Due, member: "respond/final").Id };
        var before = others.Select(Snapshot).ToList();
        var raise = ClosedByAPerson(nameof(IpRenewalOutcomeKind.NotPayable));

        var result = await RaiseAsync(raise);

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, result.ActionEventId, 3));
        foreach (var id in tasks)
        {
            (_world.Status(id), _world.Outcome(id)).Should().Be((EventStatusCode.Closed, CompletionOutcomeChoice.Of(ContentCompletionOutcome.NotApplicable)));
            _world.Rows[id].Contains(EventStateColumns.CompletedDate).Should().BeFalse("it was not completed");
            _world.Rows[id].GetAttributeValue<string>(EngineEventColumns.FieldProvenance).Should()
                .Contain("\"closedBy\":\"" + MissWorld.App.ToString("D")).And.Contain("\"source\":\"Engine\"").And.Contain("\"closedOn\":\"2027-01-31\"")
                .And.NotContain("\"source\":\"Human\"");
        }

        others.Select(Snapshot).Should().Equal(before);
        var action = _world.Rows[result.ActionEventId!.Value];
        action.GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(RenewalReleaseTestData.NotPayableAction);
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.NotPayableAction, N));
        DayOf(action).Should().Be("2027-01-31");
        action.GetAttributeValue<EntityReference>(EngineEventColumns.SourceAction).Id.Should().Be(MissWorld.SourceAction, "the Action whose run raised the period");
        action.GetAttributeValue<EntityReference>(EngineEventColumns.EngineRight).Id.Should().Be(Right);
        _world.Creator.Created.Should().Equal(action.Id);
        RenewalReleaseTestData.PayloadOf(_world.Submitted.Should().ContainSingle().Subject).ActionEventId.Should().Be(action.Id);
        _log.Text.Should().NotContain("2027-01", "no stored value leaves the intake");
    }

    [Fact(DisplayName = "405ad rule 5 must-fire: Paid by another channel closes the open Tasks of the period, and of no other, as Completed; then it records the paid Action, both dated by the row's due date")]
    public async Task PaidOtherChannel_ClosesAsCompleted_DatedByTheDueDate()
    {
        var tasks = new[] { OpenTask("instruction"), OpenTask() };
        var next = OpenTask("due", N + 1);

        var result = await RaiseAsync(ClosedByAPerson(nameof(IpRenewalOutcomeKind.Completed)));

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, result.ActionEventId, 2));
        foreach (var id in tasks)
        {
            (_world.Status(id), _world.Outcome(id)).Should().Be((EventStatusCode.Completed, CompletionOutcomeChoice.Of(ContentCompletionOutcome.Completed)));
            _world.Rows[id].GetAttributeValue<DateTime>(EventStateColumns.CompletedDate).Should().Be(new DateTime(2027, 1, 31));
        }

        _world.Status(next).Should().Be(EventStatusCode.Open);
        var action = _world.Rows[result.ActionEventId!.Value];
        action.GetAttributeValue<string>(EngineEventColumns.IntentKey).Should().Be(CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, N));
        DayOf(action).Should().Be("2027-01-31");
    }

    [Theory(DisplayName = "405ad: a person's close is raised under IP's key, renewal, kind and record; sent twice it leaves one Action, one evaluation and one set of closes; under another record it finds the Action recorded")]
    [MemberData(nameof(PersonCloses))]
    public async Task SentTwice_OneAction(string kind)
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(kind);
        raise.RaiseKey.Should().Be(new IpPeriodClosedRaise(raise.ContractVersion, raise.RenewalId, Right, null, N, raise.OutcomeCode, new DateOnly(2027, 1, 31), CloseRecord, default).RaiseKey);
        var first = await RaiseAsync(raise);
        var closed = Snapshot(task);

        var again = await RaiseAsync(raise);
        var otherRecord = await RaiseAsync(raise with { DecisionRecordId = Guid.NewGuid() });

        again.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Enqueued, null, first.ActionEventId, 0), "the same raise resumes its own Action");
        otherRecord.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.AlreadyRecorded, null, first.ActionEventId, 0));
        Snapshot(task).Should().Be(closed, "a closed Task is never written again");
        _world.Creator.Created.Should().ContainSingle();
        _world.Submitted.Select(j => j.IdempotencyKey).Distinct().Should().ContainSingle();
    }

    private static readonly Dictionary<string, (Action<IpRenewalCompletionIntakeTests, Guid> Stop, Action<IpRenewalCompletionIntakeTests> GoOn, int ClosedByTheFirst)> Stops = new()
    {
        ["before the second Task's close"] = ((t, second) => t._world.FaultOnWrite = second, t => t._world.FaultOnWrite = null, 1),
        ["the second Task changed meanwhile"] = ((t, second) => t._world.OnQuery = q =>
        {
            if (q.PageInfo is not { Count: > 0 } && q.Criteria.Conditions.Any(c => c.Values.Contains(second)))
                t._world.ChangeBeforeWrite = second;
        }, t => t._world.OnQuery = null, 1),
        ["before the Action"] = ((t, _) => t._world.Creator.Answer = EngineEventCreateOutcome.Unavailable, t => t._world.Creator.Answer = null, 2),
        ["before the evaluation"] = ((t, _) => t._world.FailSubmit = true, t => t._world.FailSubmit = false, 2),
    };

    public static TheoryData<string, string> EachCloseAndStop() => EachCloseWith(Stops.Keys);

    [Theory(DisplayName = "405ad: a person's close that stops after its first Task's close, or before its Action or its evaluation, is Unavailable; the Tasks come first, and the same raise finishes it once")]
    [MemberData(nameof(EachCloseAndStop))]
    public async Task AStop_IsFinishedByTheSameRaise(string kind, string where)
    {
        var tasks = new[] { OpenTask("instruction"), OpenTask() };
        var raise = ClosedByAPerson(kind);
        var (stop, goOn, closed) = Stops[where];
        stop(this, tasks[1]);

        var stopped = await RaiseAsync(raise);

        (stopped.State, stopped.TasksClosed).Should().Be((IpRenewalCompletionState.Unavailable, closed));
        tasks.Count(t => _world.Status(t) == EventStatusCode.Open).Should().Be(2 - closed);
        if (where != "before the evaluation")
            _world.Creator.Created.Should().BeEmpty("the Action comes after the last close");
        _world.Submitted.Should().BeEmpty();

        goOn(this);
        var again = await RaiseAsync(raise);

        (again.State, again.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 2 - closed));
        tasks.Should().OnlyContain(t => _world.Status(t) != EventStatusCode.Open);
        _world.Creator.Created.Should().Equal(again.ActionEventId!.Value);
        _world.Rows[again.ActionEventId.Value].GetAttributeValue<string>(CreateTaskHandler.TypeCodeColumn).Should().Be(ActionOf(kind));
        _world.Submitted.Should().ContainSingle();
    }

    [Theory(DisplayName = "405ad: a held item of the period stays held and is counted, for both closes; the period's Task closes and its Action is recorded")]
    [MemberData(nameof(PersonCloses))]
    public async Task HeldItems_StayAndAreCounted(string kind)
    {
        var held = With(_world.AddTask(Due, member: $"period:{N}/grace"), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)).Id;
        var before = Snapshot(held);
        OpenTask();

        var result = await RaiseAsync(ClosedByAPerson(kind));

        (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, 1));
        Snapshot(held).Should().Be(before);
        _log.ValuesOf("Left").Should().Equal("rules.ip_completion.row_pending=1");
    }

    // ── A Task whose own Action was moved (task 405ag, rule 10) ──

    private static readonly Guid OtherAction = Guid.Parse("405ad000-0000-4000-8000-0000000000a2");

    /// <summary>A person's Action, other than the claim's, that names <paramref name="right"/> now (null: none), and an open Task of the period made from it.</summary>
    private Guid TaskOfAnotherAction(Guid? right)
    {
        _world.Rows[OtherAction] = new Entity(EngineEventColumns.Table, OtherAction)
        {
            [EngineEventRegardingLock.RightColumn] = right is { } id ? new EntityReference("sprk_ipright", id) : null,
        };
        return _world.AddTask(Due, member: $"period:{N}/grace", source: OtherAction).Id;
    }

    [Theory(DisplayName = "405ad with 405ag rule 10: a Task of the period whose own Action is about another right now, or about none, is left open and counted under the close's own code; one whose Action is about the right, or is gone, closes")]
    [InlineData("another right", false)]
    [InlineData("no right", false)]
    [InlineData("its right", true)]
    [InlineData("gone", true)]
    public async Task ATaskOfAMovedAction_StaysOpen_AndIsCounted(string says, bool closes)
    {
        foreach (var kind in new[] { nameof(IpRenewalOutcomeKind.Completed), nameof(IpRenewalOutcomeKind.NotPayable) })
        {
            var test = new IpRenewalCompletionIntakeTests();
            var own = test.OpenTask();
            var task = test.TaskOfAnotherAction(says switch { "another right" => Guid.NewGuid(), "no right" => null, _ => Right });
            if (says == "gone")
            {
                test._world.OnRowRead = id =>
                {
                    if (id == OtherAction)
                        throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }, new System.ServiceModel.FaultReason("sprk_event Does Not Exist"));
                };
            }

            var result = await test.RaiseAsync(test.ClosedByAPerson(kind));

            (result.State, result.TasksClosed).Should().Be((IpRenewalCompletionState.Enqueued, closes ? 2 : 1), kind);
            test._world.Status(own).Should().NotBe(EventStatusCode.Open);
            (test._world.Status(task) != EventStatusCode.Open).Should().Be(closes, kind);
            test._log.ValuesOf("Left").Should().Equal(closes ? [] : [ClosureCodes.RightLinkMismatch + "=1"]);
        }
    }

    // ── Rule 6: a period the engine never raised ──

    [Theory(DisplayName = "405ad rule 6 must-fire: no engine row names the period and IP's row holds no rule key: period_never_raised, IP's own final code, logged as information; the claims and Tasks of the periods beside it say nothing, and nothing is written")]
    [MemberData(nameof(PersonCloses))]
    public async Task NoClaimAndNoRuleKey_NeverRaised(string kind)
    {
        var raise = ClosedAndNeverRaised(kind);
        var next = OpenTask("due", N + 1);

        var result = await RaiseAsync(raise);

        result.Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Refused, IpPeriodCloseRaise.PeriodNeverRaisedCode));
        NothingWritten(next);
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Information, "it is an ordinary answer");
    }

    [Theory(DisplayName = "405ad rule 6 must-not-fire: with a rule key on IP's row the engine raised the period, so a missing claim is no_period_claim; a value that is not empty counts, whatever it is")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed), "EP-PAT-ANNUITY")]
    [InlineData(nameof(IpRenewalOutcomeKind.NotPayable), "EP-PAT-ANNUITY")]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed), " ")]
    [InlineData(nameof(IpRenewalOutcomeKind.NotPayable), " ")]
    public async Task NoClaimWithRuleKey_NoPeriodClaim(string kind, string ruleKey)
    {
        var raise = ClosedAndNeverRaised(kind);
        _ip[N]["sprk_engineruleref"] = ruleKey;

        (await RaiseAsync(raise)).Should().Be(RefusedWith("ip_completion.no_period_claim"));
        NothingWritten(OpenTask());
    }

    private static readonly Dictionary<string, Action<IpRenewalCompletionIntakeTests>> Doubts = new()
    {
        ["a claim a person created"] = t => t.AddClaim(Guid.NewGuid(), N, creator: MissWorld.Person),
        ["a claim that does not match its seal"] = t => With(t.AddClaim(Guid.NewGuid(), N + 5), EngineEventColumns.MemberKey, $"period:{N}"),
        ["a claim its intent key does not bind"] = t => With(t.AddClaim(Guid.NewGuid(), N + 5), EngineEventColumns.MemberKey, $"period:{N}").Sealed(),
        ["a claim whose source Action was deleted"] = t => With(t.AddClaim(Guid.NewGuid(), N), EngineEventColumns.SourceAction, null),
        ["a claim that is inactive and not verified"] = t =>
            With(With(t.AddClaim(Guid.NewGuid(), N, creator: MissWorld.Person), EventStateColumns.StateCode, new OptionSetValue(1)),
                EventStateColumns.StatusCode, new OptionSetValue(EventStatusCode.Cancelled)),
        ["a Task of the period and no claim"] = t => t._world.AddTask(Due, member: $"period:{N}/due", status: EventStatusCode.Closed),
        ["a held item of the period and no claim"] = t =>
            With(t._world.AddTask(Due, member: $"period:{N}/due"), EngineEventColumns.ConfirmationState, new OptionSetValue((int)EngineConfirmationState.Pending)),
    };

    public static TheoryData<string, string> EachCloseAndDoubt() => EachCloseWith(Doubts.Keys);

    [Theory(DisplayName = "405ad rule 6 must-not-fire: an engine row that names the period, verified or not, open or not, is a doubt: no_period_claim also when IP's row holds no rule key, and nothing is written")]
    [MemberData(nameof(EachCloseAndDoubt))]
    public async Task UnverifiedClaim_NoPeriodClaim(string kind, string doubt)
    {
        var raise = ClosedAndNeverRaised(kind);
        Doubts[doubt](this);

        (await RaiseAsync(raise)).Should().Be(RefusedWith("ip_completion.no_period_claim"));
        NothingWritten(OpenTask("due", N + 1));
    }

    [Theory(DisplayName = "405ad rule 6 must-not-fire: a lapse of a period with neither a claim nor a rule key stays no_period_claim, because IP takes period_never_raised for a person's closes only")]
    [InlineData(nameof(IpRenewalOutcomeKind.LapseInstructed))]
    [InlineData(nameof(IpRenewalOutcomeKind.Lapsed))]
    public async Task ALapse_IsNeverAnsweredNeverRaised(string kind)
    {
        ClosedAndNeverRaised(nameof(IpRenewalOutcomeKind.Completed));
        _ip.Abandoned(N).Closed(true)[N].Attributes.Remove("sprk_engineruleref");

        (await RaiseAsync(Raise(Enum.Parse<IpRenewalOutcomeKind>(kind)))).Should().Be(RefusedWith("ip_completion.no_period_claim"));
    }

    private static readonly Dictionary<string, (Action<IpRows> Arrange, string Code)> NotFoundRows = new()
    {
        ["created by a person"] = (r => r[N]["createdby"] = new EntityReference("systemuser", MissWorld.Person), "renewal_untrusted"),
        ["of another right"] = (r => r[N]["sprk_rightid"] = new EntityReference("sprk_ipright", Guid.NewGuid()), "renewal_untrusted"),
        ["of a design item"] = (r => r[N]["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", Guid.NewGuid()), "renewal_untrusted"),
        ["with an outcome this build does not know"] = (r => r[N]["sprk_outcome"] = new OptionSetValue(100000009), "renewal_untrusted"),
        ["not there"] = (r => r.NoRow(N), "renewal_missing"),
        ["with no outcome yet"] = (r => r[N].Attributes.Remove("sprk_outcome"), "period_not_recorded"),
    };

    public static TheoryData<string, string> EachCloseAndRow() => EachCloseWith(NotFoundRows.Keys);

    [Theory(DisplayName = "405ad rule 6 must-not-fire: it is asked after the row is found: a row that is not trusted stays renewal_untrusted, one that is missing or has no outcome keeps its own code, also with neither a claim nor a rule key")]
    [MemberData(nameof(EachCloseAndRow))]
    public async Task UntrustedRow_StaysUntrusted(string kind, string row)
    {
        var raise = ClosedAndNeverRaised(kind);
        NotFoundRows[row].Arrange(_ip);

        (await RaiseAsync(raise)).Should().Be(RefusedWith("ip_completion." + NotFoundRows[row].Code));
        NothingWritten(OpenTask());
    }

    // ── Reads that fail ──

    private static void FailTheRowsRead(IpRenewalCompletionIntakeTests t, int page) => t._world.OnQuery = q =>
    {
        if (q.PageInfo is { Count: > 0 } asked && asked.PageNumber == page)
            throw new TimeoutException("secret-405");
    };

    private static readonly Dictionary<string, (Action<IpRenewalCompletionIntakeTests> Arrange, bool NeverRaised, string Code)> ReadFaults = new()
    {
        ["the application's id"] = (t => t._world.AppIdentity = Guid.Empty, true, "ip_completion.renewal_unavailable"),
        ["IP's row"] = (t => t._ip.RowFault = new TimeoutException("secret-405"), true, "ip_completion.renewal_unavailable"),
        ["the engine's rows"] = (t => FailTheRowsRead(t, 1), true, "ip_completion.unavailable"),
        ["the second page of the engine's rows"] = (t =>
        {
            for (var i = 0; i < IpRenewalCompletionIntake.PageSize; i++)
                t._world.AddTask(Due, member: "period:9/due", status: EventStatusCode.Closed);
            FailTheRowsRead(t, 2);
        }, true, "ip_completion.unavailable"),
        ["the claim's Action"] = (t => t._world.TrustedRight = (_, _) => throw new TimeoutException("secret-405"), false, "ip_completion.unavailable"),
        ["the claim's Action, not confirmed"] = (t => t._world.TrustedRight = (_, _) => Task.FromResult(ActionTrustedRight.None(ActionEvaluationCodes.RightRunUntrusted)),
            false, "ip_completion.claim_right_unconfirmed"),
        ["the release"] = (t => t._world.ReleaseRead = _ => throw new TimeoutException("secret-405"), false, "renewal_period.release_unavailable"),
        ["the release, still scanned"] = (t => t._world.ReleaseRead = _ => new ReleaseContentRead(ReleaseContentState.Pending), false, "renewal_period.release_unavailable"),
        ["a Task's own Action"] = (t =>
        {
            t.TaskOfAnotherAction(Right);
            t._world.OnRowRead = id =>
            {
                if (id == OtherAction)
                    throw new TimeoutException("secret-405");
            };
        }, false, "ip_completion.unavailable"),
    };

    public static TheoryData<string, string> EachCloseAndReadFault() => EachCloseWith(ReadFaults.Keys);

    [Theory(DisplayName = "405ad must-fire: each read before the first write that fails is Unavailable, never 'nothing there': not a refusal, not period_never_raised, and nothing is written")]
    [MemberData(nameof(EachCloseAndReadFault))]
    public async Task ReadFault_IsUnavailable(string kind, string read)
    {
        var (arrange, neverRaised, code) = ReadFaults[read];
        var raise = neverRaised ? ClosedAndNeverRaised(kind) : ClosedByAPerson(kind);
        var task = OpenTask("due", neverRaised ? N + 1 : N);
        arrange(this);

        (await RaiseAsync(raise)).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, "rules." + code));
        NothingWritten(task);
        _log.Text.Should().NotContain("secret-405");
    }

    // ── Rule 7, the release and the switch: refused before any write ──

    [Theory(DisplayName = "405ad rule 7: IP's row holds no due date: due_date_missing, nothing written; the paid and the decision date do not stand in for it")]
    [MemberData(nameof(PersonCloses))]
    public async Task NoDueDate_WritesNothing(string kind)
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(kind);
        _ip[N].Attributes.Remove("sprk_duedate");
        _ip[N]["sprk_paidon"] = new DateTime(2027, 1, 15);

        (await RaiseAsync(raise)).Should().Be(RefusedWith("ip_completion.due_date_missing"));
        NothingWritten(task);
    }

    [Theory(DisplayName = "405ad rule 7: a period of a design item: design_item_unsupported, before anything is read or written")]
    [MemberData(nameof(PersonCloses))]
    public async Task DesignItem_WritesNothing(string kind)
    {
        var task = OpenTask();

        (await RaiseAsync(WithDesignItem(ClosedByAPerson(kind), Guid.NewGuid()))).Should().Be(RefusedWith("ip_completion.design_item_unsupported"));
        NothingWritten(task);
        (_ip.Reads.Count, _world.Queries.Count).Should().Be((0, 0));
    }

    [Fact(DisplayName = "405ad: the claim's release names no Not payable Action: action_unresolved, logged as an error, nothing written; the same release still records the paid Action (control)")]
    public async Task ReleaseWithoutTheAction_Unresolved()
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(nameof(IpRenewalOutcomeKind.NotPayable));
        _world.ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3);

        (await RaiseAsync(raise)).Should().Be(RefusedWith("renewal_period.action_unresolved"));
        NothingWritten(task);
        _log.Entries.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Error);

        _ip.Row(N, PaidOtherChannel);
        (await RaiseAsync(Raise())).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Theory(DisplayName = "405ad: the renewals switch is off: Unavailable switched_off, nothing read and nothing written, also for a period the engine never raised; the same raise with the switch on goes through (control)")]
    [MemberData(nameof(PersonCloses))]
    public async Task SwitchOff_WritesNothing(string kind)
    {
        var task = OpenTask();
        var raise = ClosedByAPerson(kind);
        _enabled = false;

        (await RaiseAsync(raise)).Should().Be(new IpRenewalCompletionResult(IpRenewalCompletionState.Unavailable, "rules.ip_completion.switched_off"));
        NothingWritten(task);
        (_ip.Reads.Count, _world.Queries.Count).Should().Be((0, 0));

        _enabled = true;
        (await RaiseAsync(raise)).State.Should().Be(IpRenewalCompletionState.Enqueued);
    }

    [Theory(DisplayName = "405ad: a raise with an empty record id, and a Not payable raise with none, has no key of its own: invalid_request, nothing written")]
    [InlineData(nameof(IpRenewalOutcomeKind.NotPayable), true)]
    [InlineData(nameof(IpRenewalOutcomeKind.NotPayable), false)]
    [InlineData(nameof(IpRenewalOutcomeKind.Completed), true)]
    public async Task NoRecord_IsInvalid(string kind, bool empty)
    {
        var task = OpenTask();

        (await RaiseAsync(ClosedByAPerson(kind) with { DecisionRecordId = empty ? Guid.Empty : null })).Should().Be(RefusedWith("ip_completion.invalid_request"));
        NothingWritten(task);
    }

    [Fact(DisplayName = "405ad rule 4 must-not-fire: only the Not payable raise reads the Not payable Action: a person's close of an engine Task as Not applicable records no Action, and the outcome Not applicable has none, in a release that names one")]
    public async Task AnotherCloseAsNotApplicable_RecordsNoAction()
    {
        var actions = _world.Actions();
        _world.ReleaseRead = NotPayableRelease;
        (await actions.ResolvePeriodActionAsync(RulesReleaseFiles.ReleaseId, EventOutcomeTestData.RuleKey, 3, ContentCompletionOutcome.NotApplicable, CancellationToken.None))
            .Should().Be(new RenewalPeriodAction(null, RenewalPeriodCodes.ActionUnresolved, Retry: false));

        var rig = new RenewalClosureTestRig();
        var catalog = rig.Rig.CatalogOverride!;
        var documents = catalog.Documents.Select(d => new KeyValuePair<string, CatalogDocument>(d.CatalogId, d with
        {
            ActionTypes = [.. d.ActionTypes, .. d.ActionTypes.Select(a => a with { Code = "US.TM.RENEWAL.NOT_PAYABLE" })],
            TaskTypes = [.. d.TaskTypes.Select(t => t.Code == EventOutcomeTestData.RenewalTaskType ? t with { NotPayableActionCode = "US.TM.RENEWAL.NOT_PAYABLE" } : t)],
        })).ToList();
        rig.Rig.CatalogOverride = CatalogSet.Create(documents).Value ?? throw new InvalidOperationException("The test catalog did not load.");

        (await rig.CloseAsync(RenewalClosureTestRig.DueTask, "NotApplicable")).Refusal.Should().BeNull();

        rig.Rig.Status(RenewalClosureTestRig.DueTask).Should().Be(EventStatusCode.Closed);
        rig.Rig.Claims.Rows.Should().BeEmpty();
        rig.Rig.Submitted.Should().BeEmpty();
    }
}
