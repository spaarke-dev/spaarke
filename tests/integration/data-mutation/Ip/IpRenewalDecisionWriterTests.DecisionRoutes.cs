using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;
using Changed = Sprk.Bff.Api.Services.Ip.IpRenewalByHand.DecisionChanged;
using Option = Sprk.Bff.Api.Services.Ip.IpRenewalByHand.DecisionOption;
using Shown = Sprk.Bff.Api.Services.Ip.IpRenewalByHand.PeriodDecisionPreview;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a user may change the decision on a renewal period until it is paid or the right has lapsed. The two routes for it, over the real
/// availability, Decision Record writer, W5 and reader of statements. W5's own rules for the change are in the part DecisionChange.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string MissingTasks = "missing_tasks_daily_check", OpenTasks = "open_tasks_stay_open";
    private const string ChangedMeanwhile = "The period was changed in the meantime. Reload it to see its decision.";
    private const string NotFoundText = "The renewal was not found, or you may not use it.";
    private const string DatesText = "The dates of this renewal do not fit together, so the period was not changed.";
    private const string NoticeText = "The instruction says do not renew. Your decision applies to this period only.";

    private Task<IResult> ShowDecision() => ByHand().PreviewDecisionAsync(Renewal, "caller-token", "t", default);

    private Task<IResult> SendDecision(string decision, string? reason = Why, string? seen = null) =>
        ByHand().ChangeDecisionAsync(Renewal, Body(new { decision, reason, rowVersion = seen ?? Row.RowVersion }), "caller-token", "t", default);

    private async Task<Shown> DecisionShown() => Answered<Shown>(await ShowDecision());

    private void AnInstructionDecided()
    {
        Row["sprk_decisionactor"] = new OptionSetValue((int)IpRenewalDecisionRules.ActorStanding);
        Row.Attributes.Remove("sprk_decidedbyid");
    }

    // ── What the form shows ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheForm_ShowsThePeriodItsDecisionAndEachAnswer_AndWritesNothing()
    {
        var shown = await DecisionShown();

        shown.Should().BeEquivalentTo(new Shown(4, "2026-06-01", "2026-12-01", "UNDECIDED", null, "NONE", "1", false, null,
            [new("PAY", false, null, null), new("HOLD", false, null, null), new("ABANDON", true, OpenTasks, null)], null));
        (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count).Should().Be((0, 0, 0));
    }

    /// <summary>The decision that the period has is left out only when a person made it.</summary>
    [Theory]
    [InlineData(IpRenewalDecisionKey.Pay, false, "HOLD,ABANDON")]
    [InlineData(IpRenewalDecisionKey.Hold, false, "PAY,ABANDON")]
    [InlineData(IpRenewalDecisionKey.Abandon, false, "PAY,HOLD")]
    [InlineData(IpRenewalDecisionKey.Pay, true, "PAY,HOLD,ABANDON")]
    [InlineData(IpRenewalDecisionKey.Abandon, true, "PAY,HOLD,ABANDON")]
    public async Task TheForm_LeavesOutTheDecisionThatAPersonMade(string decision, bool instruction, string answers)
    {
        await TheRowIsAt(decision);
        if (instruction)
            AnInstructionDecided();

        var shown = await DecisionShown();

        (shown.Decision, shown.DecidedBy).Should().Be((decision, instruction ? "INSTRUCTION" : "PERSON"));
        shown.Answers.Select(a => a.Decision).Should().Equal(answers.Split(','));
        shown.Refusal.Should().BeNull();
        var abandoned = decision == IpRenewalDecisionKey.Abandon;
        foreach (var answer in shown.Answers)
        {
            answer.Should().Be(new Option(answer.Decision, abandoned || answer.Decision == "ABANDON",
                abandoned && answer.Decision != "ABANDON" ? MissingTasks : !abandoned && answer.Decision == "ABANDON" ? OpenTasks : null, null));
        }
    }

    // ── The change ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(ChangeCells))]
    public async Task AChange_IsAnsweredWithWhatFollows_AndTheSameRequestAgainRecordsNothing(string from, string to, string outcome, string pipeline)
    {
        _ = (outcome, pipeline); // the columns are W5's part (DecisionChange)
        await TheRowIsAt(from);
        var earlier = _records.Count;
        var seen = Row.RowVersion;
        var followUp = from == IpRenewalDecisionKey.Abandon ? MissingTasks : to == IpRenewalDecisionKey.Abandon ? OpenTasks : null;

        Answered<Changed>(await SendDecision(to, seen: seen)).Should().Be(new Changed(Renewal, to, AlreadyRecorded: false, followUp));
        _time.Advance(TimeSpan.FromMinutes(1));
        Answered<Changed>(await SendDecision(to, seen: seen)).Should().Be(new Changed(Renewal, to, AlreadyRecorded: true, followUp));

        _recordStore.Created.Should().ContainSingle();
        _records.Should().HaveCount(earlier + 1);
        _transactions.Should().ContainSingle();
        _engine.Raises.Should().BeEmpty("a changed decision raises nothing, in either direction");
        _handLog.Messages.Concat(_log.Messages).Should().NotContain(m => m.Contains("secret-qwop"));
        // The same decision with another reason is no repeat.
        (await IsRefusedWithNothingWritten(() => SendDecision(to, "another reason"), 409, IpErrorCodes.RenewalDecisionSame))
            .Should().Be("The period already has this decision, so the period was not changed.");
        await IsRefusedWithNothingWritten(() => SendDecision(to, "another reason", seen), 409, IpErrorCodes.ChangeConflict);
    }

    [Fact]
    public async Task TheReasonMayBeLeftOut_AndARepeatWithoutOneIsFound()
    {
        var seen = Row.RowVersion;
        foreach (var body in new object[]
                 {
                     new { decision = "PAY", rowVersion = seen }, new { decision = "PAY", rowVersion = seen, reason = (string?)null }, new { decision = "PAY", rowVersion = seen, reason = " " },
                 })
        {
            var answer = Answered<Changed>(await ByHand().ChangeDecisionAsync(Renewal, Body(body), "caller-token", "t", default));
            answer.AlreadyRecorded.Should().Be(_transactions.Count == 1 && _steps.Count(s => s == "who") > 1);
        }

        _recordStore.Created.Should().ContainSingle().Which.Contains("sprk_reason").Should().BeFalse();
        Row.Contains("sprk_decisionreason").Should().BeFalse();
    }

    public static TheoryData<string, string, string> DecisionBodiesThatAreRefused => new()
    {
        { "no object", "[1]", IpErrorCodes.RenewalCloseInvalid },
        { "no decision", """{"rowVersion":"1"}""", IpErrorCodes.RenewalCloseInvalid },
        { "no version", """{"decision":"PAY"}""", IpErrorCodes.RenewalCloseInvalid },
        { "one more property", """{"decision":"PAY","rowVersion":"1","outcome":"PAID"}""", IpErrorCodes.RenewalCloseInvalid },
        { "a property named twice", """{"decision":"PAY","rowVersion":"1","decision":"HOLD"}""", IpErrorCodes.RenewalCloseInvalid },
        { "undecided", """{"decision":"UNDECIDED","rowVersion":"1"}""", IpErrorCodes.RenewalCloseInvalid },
        { "small letters", """{"decision":"pay","rowVersion":"1"}""", IpErrorCodes.RenewalCloseInvalid },
        { "a decision that is a number", """{"decision":1,"rowVersion":"1"}""", IpErrorCodes.RenewalCloseInvalid },
        { "a version that is a number", """{"decision":"PAY","rowVersion":1}""", IpErrorCodes.RenewalCloseInvalid },
        { "an etag", """{"decision":"PAY","rowVersion":"W/\"1\""}""", IpErrorCodes.RenewalCloseInvalid },
        { "abandon without a reason", """{"decision":"ABANDON","rowVersion":"1"}""", IpErrorCodes.RenewalCloseReasonRequired },
        { "abandon with null", """{"decision":"ABANDON","rowVersion":"1","reason":null}""", IpErrorCodes.RenewalCloseReasonRequired },
        { "abandon with a blank reason", """{"decision":"ABANDON","rowVersion":"1","reason":" "}""", IpErrorCodes.RenewalCloseReasonRequired },
        { "a reason that is a number", """{"decision":"PAY","rowVersion":"1","reason":1}""", IpErrorCodes.RenewalCloseReasonRequired },
        { "a reason that is too long", $$"""{"decision":"PAY","rowVersion":"1","reason":"{{new string('r', 2001)}}"}""", IpErrorCodes.RenewalCloseReasonRequired },
    };

    [Theory]
    [MemberData(nameof(DecisionBodiesThatAreRefused))]
    public async Task ARequestThatIsNoChange_IsRefused_BeforeAnythingIsAsked(string what, string body, string code)
    {
        using var sent = JsonDocument.Parse(body);
        await IsRefusedWithNothingWritten(() => ByHand().ChangeDecisionAsync(Renewal, sent.RootElement, "caller-token", "t", default), 400, code);
        _steps.Should().BeEmpty(what);
    }

    [Fact]
    public async Task LeavingAbandonWithoutAReason_IsRefused_AndHasNoRecord()
    {
        await TheRowIsAt(IpRenewalDecisionKey.Abandon);

        await IsRefusedWithNothingWritten(() => SendDecision(IpRenewalDecisionKey.Pay, null), 400, IpErrorCodes.RenewalCloseReasonRequired);

        (await DecisionShown()).Answers.Should().HaveCount(2).And.OnlyContain(a => a.ReasonRequired && a.Refusal == null, "the form asks for the reason");
    }

    // ── Who may ───────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<Func<Task<IResult>>> DecisionRoute(bool change) => await ReadyFor(change ? DecisionChange : DecisionPreview);

    public static TheoryData<bool, string, string?> DecisionAccess()
    {
        var data = new TheoryData<bool, string, string?>();
        foreach (var change in new[] { false, true })
        {
            data.Add(change, "no Read on the right", null);
            data.Add(change, "no Write on the right", null);
            data.Add(change, "nothing at all", null);
            data.Add(change, "no such renewal", null);
            data.Add(change, "the caller is not known", IpRenewalByHand.CallerUnknownCode);
            data.Add(change, "the row's right is not read", IpRenewalByHand.RightNotReadCode);
            data.Add(change, "the rights are not answered", IpRenewalByHand.RightsNotAnsweredCode);
            data.Add(change, "the right's rows are not read", IpRenewalByHand.RightsNotAnsweredCode);
        }

        return data;
    }

    /// <summary>Each no and each question without an answer: the whole answer of a renewal that is not there, and nothing of a row is read. The log has the code.</summary>
    [Theory]
    [MemberData(nameof(DecisionAccess))]
    public async Task WithoutTheAccess_OrWithoutAnAnswerAboutIt_TheAnswerIsTheOneOfARenewalThatIsNotThere(bool change, string why, string? logged)
    {
        var send = await DecisionRoute(change);
        var unknown = await OfAnUnknownRight(send);
        var version = Row.RowVersion;
        _handLog.Entries.Clear();
        _steps.Clear();
        _rowReads.Clear();
        switch (why)
        {
            case "no Read on the right": _caller.Rights = AccessRights.Write; break;
            case "no Write on the right": _caller.Rights = AccessRights.Read; break;
            case "nothing at all": _caller.Rights = AccessRights.None; break;
            case "no such renewal": (_beforeRead, _caller.Rights) = (_ => _renewals.Remove(Renewal), AccessRights.None); break;
            case "the caller is not known": _caller.Person = null; break;
            case "the row's right is not read": _beforeRead = _ => throw new TimeoutException("scripted"); break;
            case "the rights are not answered": _caller.Rights = null; break;
            default: _beforeRead = q => { if (RenewalRowRights.IsWhichRows(q)) throw new TimeoutException("scripted"); }; break;
        }

        var answer = why == "no such renewal" && change
            ? await ByHand().ChangeDecisionAsync(Renewal, Body(new { decision = "HOLD", reason = Why, rowVersion = version }), "caller-token", "t", default)
            : await send();

        Whole(answer).Should().Be(unknown).And.StartWith("404 ").And.Contain(IpErrorCodes.RecordNotFound);
        RefusalIn(answer).Detail.Should().Be(NotFoundText);
        (_recordStore.Created.Count, _transactions.Count).Should().Be((0, 0));
        _rowReads.Where(columns => !columns.SequenceEqual(new[] { IpRenewalPeriodWriter.RightColumn })).Should().BeEmpty();
        _steps.Should().NotContain("in progress").And.NotContain("read sprk_decisionrecord");
        _handLog.Entries.Where(e => e.Level == LogLevel.Error).Should().HaveCount(logged is null ? 0 : 1);
        if (logged is not null)
        {
            _handLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains(logged));
            _steps[^1].Should().Be($"rights sprk_iprights {Renewal:D}", "the question of a renewal that is not there");
        }
    }

    /// <summary>The gate's schedule is the one of a renewal that is not there, also for a question without an answer.</summary>
    [Theory]
    [InlineData(false, "the caller is not known at first")]
    [InlineData(true, "the caller is not known at first")]
    [InlineData(false, "the row's right is not read")]
    [InlineData(true, "the row's right is not read")]
    [InlineData(false, "the right's rows are not read")]
    [InlineData(true, "the right's rows are not read")]
    public async Task WithoutAnAnswer_TheGatesScheduleIsTheOneOfARenewalThatIsNotThere(bool change, string why)
    {
        var send = await DecisionRoute(change);
        var gate = new GateOverTheWire(Right);
        _caller.Gate = gate;
        switch (why)
        {
            case "the caller is not known at first": _caller.Person = null; break;
            case "the row's right is not read": _beforeRead = _ => throw new TimeoutException("scripted"); break;
            default: _beforeRead = q => { if (RenewalRowRights.IsWhichRows(q)) throw new TimeoutException("scripted"); }; break;
        }

        RefusalIn(await send()).Status.Should().Be(404);

        gate.Waits.Should().Equal(Schedule());
        gate.Asked.Where(id => id != Right).Should().NotBeEmpty().And.OnlyContain(id => id == Renewal);
    }

    /// <summary>Dataverse does not say who the caller is, in either question of the request: no record is asked about, nothing is waited for and no row is read, for a
    /// renewal that is there as for one that is not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACallerWhoIsNotKnown_HearsTheSame_WhetherTheRenewalIsThereOrNot(bool change)
    {
        var unknown = await OfAnUnknownRight(await DecisionRoute(change));
        var body = Body(new { decision = "HOLD", reason = Why, rowVersion = Row.RowVersion });
        var gate = new GateOverTheWire(Right) { Who = null };
        _caller.Gate = gate;
        _caller.Person = await gate.GetCallerSystemUserIdAsync(_caller.Token);
        _caller.Person.Should().BeNull();
        var reads = 0;
        _beforeRead = _ => reads++;

        async Task<string> Send() => Whole(change
            ? await ByHand().ChangeDecisionAsync(Renewal, body, _caller.Token, "t", default)
            : await ByHand().PreviewDecisionAsync(Renewal, _caller.Token, "t", default));
        var there = await Send();
        _renewals.Remove(Renewal).Should().BeTrue();
        var gone = await Send();

        there.Should().Be(unknown);
        gone.Should().Be(unknown);
        (gate.Asked.Count, gate.Waits.Count, reads).Should().Be((0, 0, 0));
    }

    /// <summary>The rights are asked again under the lease, before the record and before the row. A no or no answer is the same 404, and the record without its change
    /// counts nowhere.</summary>
    [Theory]
    [InlineData("the right", "no", false)]
    [InlineData("the right", "no answer", false)]
    [InlineData("the right", "a fault", false)]
    [InlineData("the row", "no", false)]
    [InlineData("the right", "no", true)]
    [InlineData("the right", "no answer", true)]
    [InlineData("the right", "a fault", true)]
    [InlineData("the row", "no", true)]
    [InlineData("the row", "no answer", true)]
    public async Task ARightThatIsLostOnTheWay_IsTheSame404_AndTheRowIsAsItWas(string on, string how, bool afterTheRecord)
    {
        var send = await DecisionRoute(change: true);
        var unknown = await OfAnUnknownRight(send);
        var before = Copy(Row);
        void Lost()
        {
            _lease.OnAcquire = null;
            _caller.OnRenewals.AfterARow = null;
            if (on == "the row")
                _caller.OnRenewals.Rows[Renewal] = how == "no" ? AccessRights.Read : null;
            else if (how == "a fault")
                _caller.Person = Ann;
            else
                _caller.Rights = how == "no" ? AccessRights.Read : null;
        }

        // The rows' answers: for the route, before the record, before the row.
        var answers = 0;
        _caller.OnRenewals.AfterARow = _ =>
        {
            if (++answers == (afterTheRecord ? 2 : 1))
                Lost();
        };
        var broken = new FaultyGate(afterTheRecord ? 2 : 1);
        if (how == "a fault")
            _caller.Gate = broken;

        Whole(await send()).Should().Be(unknown);

        _steps.Last(s => s.StartsWith("rights ", StringComparison.Ordinal)).Should().Be($"rights sprk_iprights {Renewal:D}", "the question of a renewal that is not there");
        _recordStore.Created.Should().HaveCount(afterTheRecord ? 1 : 0);
        _transactions.Should().BeEmpty();
        (Row.RowVersion, Row.Attributes).Should().BeEquivalentTo((before.RowVersion, before.Attributes));
        (_caller.Gate, _caller.Rights, _caller.OnRenewals.Rows[Renewal]) = (null, AccessRights.Read | AccessRights.Write, AccessRights.Read | AccessRights.Write);
        _caller.OnRenewals.AfterARow = null;
        (await DecisionShown()).Decision.Should().Be("UNDECIDED");
        Answered<Changed>(await send()).AlreadyRecorded.Should().BeFalse();
        _recordStore.Created.Should().ContainSingle();
    }

    /// <summary>Read and Write on the right until the question with this number, then a fault.</summary>
    private sealed class FaultyGate(int yes) : Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe(
        new HttpClient(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
        Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>.Instance, null!, null!)
    {
        private int _asked;

        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default) =>
            recordId != Right ? Task.FromResult<AccessRights?>(AccessRights.None)
            : _asked++ < yes ? Task.FromResult<AccessRights?>(AccessRights.Read | AccessRights.Write)
            : throw new TimeoutException("scripted");
    }

    // ── The availability ──────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the engine")]
    [InlineData("the switch")]
    [InlineData("a column")]
    public async Task AChangeThatIsNotAvailable_IsRefused_BeforeARightOnARowIsAsked(string missing)
    {
        foreach (var change in new[] { false, true })
        {
            var send = await DecisionRoute(change);
            switch (missing)
            {
                // The raises of a closed period do not open it.
                case "the engine": _engine.Capabilities = new(TakesClosedByMistake: true, TakesNotPayable: true, TakesReinstatement: true); break;
                case "the switch": _configuration[IpRenewalsOptions.EnabledKey] = "false"; break;
                default: _columns.Answers["sprk_decision"] = """[{"IsSecured":false}]"""; break;
            }

            await IsRefusedWithNothingWritten(send, 503, IpErrorCodes.RenewalCloseNotAvailable);

            _caller.OnRenewals.Asked.Should().BeEmpty();
        }
    }

    // ── What stands in the way ────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, int, string, string?> DecisionRefusals => new()
    {
        { "a paid period", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "a payment that was made", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "closed by another way", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "not paid", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "the pipeline is lapsed", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "a closed right", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "left behind by a reinstatement", 409, IpErrorCodes.RenewalPeriodNotOpen, null },
        { "no due date", 409, IpErrorCodes.RenewalCloseNoDueDate, null },
        { "a grace end before the due date", 409, IpRenewalDecisionRules.DatesDoNotFitCode, DatesText },
        { "a decision that is not known", 409, IpRenewalDecisionRules.DecisionUnknownCode,
            "The decision on this period is not one that is known here, so the period was not changed. Ask an administrator to look at it." },
        { "a later period", 409, IpErrorCodes.RenewalDecisionLaterPeriod, "This right has a later renewal period, so the period was not changed." },
        { "a reinstatement that is not trusted", 409, IpRenewalPeriodRules.ReinstatementNotTrustedCode, null },
        { "stated as wrong", 409, IpErrorCodes.RenewalMistakeAlreadyStated, null },
        { "a Task being closed", 409, IpErrorCodes.RenewalTaskCloseInProgress, null },
    };

    /// <summary>What stands in the way of every decision: the form says it, and each change answers the same and records nothing.</summary>
    [Theory]
    [MemberData(nameof(DecisionRefusals))]
    public async Task WhatStandsInTheWay_IsShownByTheForm_AndIsTheAnswerOfEachChange(string why, int status, string code, string? text)
    {
        switch (why)
        {
            case "a paid period": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "a payment that was made":
                await APaymentAt(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
                Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
                break;
            case "closed by another way": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel); break;
            case "not paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
            case "the pipeline is lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            case "a closed right": CloseRight("SOLD"); break;
            case "left behind by a reinstatement": OfThisWriter(Reinstated(4)); break;
            case "no due date": Row.Attributes.Remove("sprk_duedate"); break;
            case "a grace end before the due date": Row["sprk_graceperiodend"] = new DateTime(2026, 5, 31); break;
            case "a decision that is not known": Row["sprk_decision"] = new OptionSetValue(7); break;
            case "a later period": APeriodAfterIt(); break;
            case "a reinstatement that is not trusted": IpReinstatementSamples.ChangedForAPerson(Reinstated(4)); break;
            case "stated as wrong": await AStatedMistake(); break;
            case "a Task being closed":
                _closing.Answer = new IpRenewalCloseInProgressAnswer.InProgress(TaskBeingClosed, TaskName, Ben, DateTimeOffset.UnixEpoch);
                _caller.OnTasks = AccessRights.None;
                break;
        }

        var shown = await DecisionShown();

        shown.Refusal.Should().NotBeNull();
        shown.Refusal!.Code.Should().Be(code);
        if (text is not null)
            shown.Refusal.Detail.Should().Be(text);
        shown.Refusal.Detail.Should().NotContain(TaskName);
        shown.Answers.Should().HaveCount(why == "a payment that was made" ? 2 : 3, "Pay is a person's there").And.OnlyContain(a => a.Refusal == shown.Refusal);
        foreach (var answer in shown.Answers)
            (await IsRefusedWithNothingWritten(() => SendDecision(answer.Decision), status, code)).Should().Be(shown.Refusal.Detail);
    }

    [Fact]
    public async Task ATaskBeingClosed_IsNamedOnlyToAReaderOfThatTask()
    {
        _closing.Answer = new IpRenewalCloseInProgressAnswer.InProgress(TaskBeingClosed, TaskName, Ben, DateTimeOffset.UnixEpoch);

        (await DecisionShown()).Refusal!.Detail.Should().Contain(TaskName);

        _caller.OnTasks = AccessRights.None;
        (await DecisionShown()).Refusal!.Detail.Should().NotContain(TaskName);
    }

    /// <summary>What cannot be read now is the answer itself, of the form too.</summary>
    [Theory]
    [InlineData("the statements", IpErrorCodes.RenewalMistakeUnreadable)]
    [InlineData("the reinstatement", IpRenewalPeriodRules.ReinstatementUnavailableCode)]
    [InlineData("the Tasks", IpErrorCodes.RenewalTasksUnreadable)]
    public async Task WhatCannotBeReadNow_IsARetry_OnBothRoutes(string what, string code)
    {
        foreach (var change in new[] { false, true })
        {
            var send = await DecisionRoute(change);
            var searches = 0;
            if (what == "the Tasks")
                _closing.Answer = new IpRenewalCloseInProgressAnswer.Unavailable();
            else
            {
                _beforeRead = q =>
                {
                    // The first search is the one for the statements.
                    if (q.EntityName == "sprk_decisionrecord" && ++searches == (what == "the statements" ? 1 : 2))
                        throw new TimeoutException("scripted");
                };
            }

            await IsRefusedWithNothingWritten(send, 503, code);
            _beforeRead = null;
        }
    }

    [Fact]
    public async Task AHistoryThatCannotBeUsed_IsRefused_OnBothRoutes()
    {
        Row["createdonbehalfby"] = new EntityReference("systemuser", Person);

        foreach (var change in new[] { false, true })
            await IsRefusedWithNothingWritten(await DecisionRoute(change), 409, IpRenewalPeriodRules.HistoryUnreadableCode);
    }

    [Fact]
    public async Task ARightThatIsNotActive_IsRefused_OnBothRoutes()
    {
        _rights[Right]["statecode"] = new OptionSetValue(1);

        foreach (var change in new[] { false, true })
            await IsRefusedWithNothingWritten(await DecisionRoute(change), 409, IpErrorCodes.RenewalPeriodNotOpen);
    }

    [Fact]
    public async Task TheDecisionOnTheRenewalOfADesignItem_IsNotChangedHere()
    {
        var item = Guid.NewGuid();
        var id = IpRenewalRowId.RowIdOf(Right, item, 4);
        _renewals[id] = RowAt(id, Right, Me);
        _renewals[id]["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", item);

        var shown = Answered<Shown>(await ByHand().PreviewDecisionAsync(id, "caller-token", "t", default));
        shown.Refusal!.Code.Should().Be(IpErrorCodes.RenewalCloseDesignItem);
        shown.Answers.Should().HaveCount(3).And.OnlyContain(a => a.Refusal == shown.Refusal);

        (await IsRefusedWithNothingWritten(
            () => ByHand().ChangeDecisionAsync(id, Body(new { decision = "PAY", rowVersion = "1" }), "caller-token", "t", default), 409, IpErrorCodes.RenewalCloseDesignItem))
            .Should().Be(shown.Refusal.Detail);
    }

    [Fact]
    public async Task ALeaseThatIsHeldOrLost_IsARetry_AndTheSameRequestFinishesIt()
    {
        ByHand();
        var held = await HoldTheLease();
        await IsRefusedWithNothingWritten(() => SendDecision("PAY", seen: "1"), 503, IpRenewalDecisionRules.BusyCode);
        await held.ReleaseAsync();
        _lease.LoseOnRenew = 2;
        RefusalIn(await SendDecision("PAY", seen: "1")).Code.Should().Be(IpRenewalDecisionRules.LeaseLostCode);
        _lease.LoseOnRenew = null;

        Answered<Changed>(await SendDecision("PAY", seen: "1")).AlreadyRecorded.Should().BeFalse();

        _recordStore.Created.Should().ContainSingle();
    }

    // ── A payment under way ───────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(IpRenewalDecisionRules.PipelineReminderSent, false)]
    [InlineData(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, true)]
    [InlineData(null, true)]
    public async Task WhileAPaymentIsUnderWay_OnlyPayCanBeDecided_AndThePaymentStaysAsItIs(long? step, bool instruction)
    {
        await APaymentAt(step);
        if (instruction)
            AnInstructionDecided();

        var shown = await DecisionShown();

        (shown.PaymentUnderWay, shown.Refusal).Should().Be((true, null));
        shown.Answers.Select(a => (a.Decision, a.Refusal?.Code)).Should().Equal(
            new[] { ("PAY", null), ("HOLD", IpErrorCodes.RenewalPaymentUnderWay), ("ABANDON", (string?)IpErrorCodes.RenewalPaymentUnderWay) }.Skip(instruction ? 0 : 1));
        foreach (var decision in new[] { "HOLD", "ABANDON" })
        {
            (await IsRefusedWithNothingWritten(() => SendDecision(decision), 409, IpErrorCodes.RenewalPaymentUnderWay))
                .Should().Be("A payment for this period is under way, so the period was not changed. This page cannot stop the payment.");
        }

        if (!instruction)
        {
            await IsRefusedWithNothingWritten(() => SendDecision("PAY"), 409, IpErrorCodes.RenewalDecisionSame);
            return;
        }

        Answered<Changed>(await SendDecision("PAY", null)).FollowUp.Should().BeNull();
        (Option(Row, "sprk_pipeline"), Option(Row, "sprk_decisionactor")).Should().Be((step, IpRenewalDecisionRules.ActorUser));
        (await DecisionShown()).PaymentUnderWay.Should().BeTrue();
        _log.Entries.Any(e => e.Message.Contains(IpRenewalDecisionRules.PaymentStepMissingCode)).Should().Be(step is null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APaymentThatStartsAfterTheForm_IsAConflict_AndTheDecisionStays(bool afterTheRequestReadTheRow)
    {
        await APaymentAt(IpRenewalDecisionRules.PipelineInstructedToPay);
        var shown = await DecisionShown();
        shown.PaymentUnderWay.Should().BeFalse();
        void Starts()
        {
            _lease.OnAcquire = null;
            Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineReminderSent);
            Row.RowVersion = "77";
        }

        if (afterTheRequestReadTheRow)
            _lease.OnAcquire = _ => Starts();
        else
            Starts();

        (await IsRefusedWithNothingWritten(() => SendDecision("HOLD", seen: shown.RowVersion), 409, IpErrorCodes.ChangeConflict)).Should().Be(ChangedMeanwhile);

        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    // ── The last day to pay ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>The day ends at the office's midnight: 2026-12-20 in New York is five hours behind UTC.</summary>
    [Theory]
    [InlineData("2026-12-21T04:30:00Z", "America/New_York", false)]
    [InlineData("2026-12-21T05:00:30Z", "America/New_York", true)]
    [InlineData("2026-12-21T05:00:30Z", null, false)]
    public async Task LeavingAbandon_EndsWithTheLastDayToPay_AtTheOffice(string now, string? zone, bool over)
    {
        await TheRowIsAt(IpRenewalDecisionKey.Abandon);
        Row["sprk_graceperiodend"] = new DateTime(2026, 12, 20);
        if (zone is not null)
            Row[IpRenewalPeriodWriter.OfficeZoneColumn] = zone;
        _time.SetUtcNow(DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture));
        var counted = new List<string>();
        using var listener = ListenTo("ip.renewal.lapse_date_no_zone", counted);

        var shown = await DecisionShown();

        (shown.LastPayableDate, shown.Refusal).Should().Be(("2026-12-20", null), "another decision than the one it has is what is refused");
        if (over)
        {
            const string text = "The last day to pay this period has passed, so \"Do not pay\" can no longer be changed.";
            shown.Answers.Should().HaveCount(2).And.OnlyContain(a => a.Refusal == new IpRenewalByHand.PreviewRefusal(IpErrorCodes.RenewalPeriodNotOpen, text));
            foreach (var decision in new[] { "PAY", "HOLD" })
                (await IsRefusedWithNothingWritten(() => SendDecision(decision), 409, IpErrorCodes.RenewalPeriodNotOpen)).Should().Be(text);
            return;
        }

        shown.Answers.Should().HaveCount(2).And.OnlyContain(a => a.Refusal == null);
        counted.Should().BeEmpty("the form changes nothing");
        Answered<Changed>(await SendDecision("PAY")).FollowUp.Should().Be(MissingTasks);
        counted.Should().HaveCount(zone is null ? 1 : 0);
    }

    /// <summary>The last day to pay ends between the look and the lease: the answer is the one of a request that came after it.</summary>
    [Fact]
    public async Task LeavingAbandon_WhenTheLastDayToPayEndsBeforeTheLease_IsToldTheSame()
    {
        await TheRowIsAt(IpRenewalDecisionKey.Abandon);
        Row["sprk_graceperiodend"] = new DateTime(2026, 12, 20);
        Row[IpRenewalPeriodWriter.OfficeZoneColumn] = "America/New_York";
        _time.SetUtcNow(DateTimeOffset.Parse("2026-12-21T04:59:59Z", System.Globalization.CultureInfo.InvariantCulture));
        (await DecisionShown()).Answers.Should().OnlyContain(a => a.Refusal == null);
        _lease.OnAcquire = _ => _time.Advance(TimeSpan.FromSeconds(1));

        (await IsRefusedWithNothingWritten(() => SendDecision("PAY"), 409, IpErrorCodes.RenewalPeriodNotOpen))
            .Should().Be("The last day to pay this period has passed, so \"Do not pay\" can no longer be changed.");
    }

    // ── A write whose end is not clear ────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("it landed, and no answer came", 200, null)]
    [InlineData("it landed, and a version mismatch came", 200, null)]
    [InlineData("it did not land", 500, IpErrorCodes.CheckFailed)]
    [InlineData("a version mismatch, and the version is the one sent", 500, IpErrorCodes.CheckFailed)]
    [InlineData("it did not land, and somebody changed the row", 409, IpErrorCodes.ChangeConflict)]
    [InlineData("a version mismatch that somebody made", 409, IpErrorCodes.ChangeConflict)]
    [InlineData("somebody made the same decision for another reason", 409, IpErrorCodes.ChangeConflict)]
    [InlineData("the row cannot be read", 500, IpErrorCodes.RenewalCloseNotConfirmed)]
    [InlineData("its record cannot be checked", 500, IpErrorCodes.RenewalCloseNotConfirmed)]
    public async Task AfterAWriteWhoseEndIsNotClear_TheRowSaysWhatHappened(string what, int status, string? code)
    {
        ByHand();
        void Land() => Apply(_transactions[^1]);
        void NothingCanBeRead(string table) => _beforeRead = q =>
        {
            if (q.EntityName == table)
                throw new TimeoutException("scripted");
        };
        _beforeApply = () =>
        {
            switch (what)
            {
                case "it landed, and no answer came": Land(); break;
                case "it landed, and a version mismatch came":
                    _beforeApply = null;
                    Land();
                    return;
                case "a version mismatch, and the version is the one sent": throw IpRenewalPeriodWriterTests.VersionMismatch(_transactions[^1], 0);
                case "it did not land, and somebody changed the row": Row.RowVersion = "99"; break;
                case "a version mismatch that somebody made":
                    Row.RowVersion = "99";
                    return;
                case "somebody made the same decision for another reason":
                    Land();
                    Row["sprk_decisionreason"] = "another reason";
                    break;
                case "the row cannot be read":
                    Land();
                    NothingCanBeRead(IpRenewalPeriodWriter.Table);
                    break;
                case "its record cannot be checked":
                    Land();
                    NothingCanBeRead("sprk_decisionrecord");
                    break;
            }

            throw new TimeoutException("scripted");
        };

        var answer = await SendDecision("HOLD", seen: "1");

        _recordStore.Created.Should().ContainSingle();
        if (code is null)
        {
            Answered<Changed>(answer).Should().Be(new Changed(Renewal, "HOLD", AlreadyRecorded: true, null));
            DecidedOn.Should().Be(ChangeIn(_recordStore.Created[0]).DecidedOnToWrite!.Value);
            return;
        }

        var refusal = RefusalIn(answer);
        (refusal.Status, refusal.Code).Should().Be((status, code), refusal.Detail);
        if (code == IpErrorCodes.RenewalCloseNotConfirmed)
            IsNotConfirmed(refusal);
        else
            refusal.Detail.Should().Be(code == IpErrorCodes.ChangeConflict ? ChangedMeanwhile : "The decision was not changed. Try again in a few minutes.");

        // Whatever it was, the same request again tells it.
        (_beforeApply, _beforeRead) = (null, null);
        var again = await SendDecision("HOLD", seen: "1");
        if (code == IpErrorCodes.ChangeConflict)
            RefusalIn(again).Code.Should().Be(IpErrorCodes.ChangeConflict);
        else
            Answered<Changed>(again).AlreadyRecorded.Should().Be(code == IpErrorCodes.RenewalCloseNotConfirmed);
        _recordStore.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task TheSameRequestAMinuteAfterAFailedWrite_HasOneRecord_AndTheRowGetsThatRecordsMoment()
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        RefusalIn(await SendDecision("PAY", seen: "1")).Code.Should().Be(IpErrorCodes.CheckFailed);
        _beforeApply = null;
        _time.Advance(TimeSpan.FromMinutes(1));

        Answered<Changed>(await SendDecision("PAY", seen: "1")).Should().Be(new Changed(Renewal, "PAY", AlreadyRecorded: false, null));

        DecidedOn.Should().Be(ChangeIn(_recordStore.Created.Should().ContainSingle().Subject).DecidedOnToWrite!.Value);
    }

    /// <summary>Ann's row write fails, and Ben makes the same decision: two records, the row names Ben, and Ann hears that the period was changed.</summary>
    [Fact]
    public async Task TwoPeople_OfWhomTheFirstOnesWriteFailed_HaveTwoRecords_AndTheRowNamesTheSecond()
    {
        _beforeApply = () => throw new TimeoutException("scripted");
        await SendDecision("PAY", seen: "1");
        _beforeApply = null;
        _caller.Person = Ben;

        Answered<Changed>(await SendDecision("PAY", seen: "1")).AlreadyRecorded.Should().BeFalse();

        _recordStore.Created.Should().HaveCount(2);
        var (anns, bens) = (ChangeIn(_recordStore.Created[0]), ChangeIn(_recordStore.Created[1]));
        bens.RecordId.Should().NotBe(anns.RecordId);
        bens.DecidedOnToWrite!.Value.Should().BeAfter(anns.DecidedOnToWrite!.Value);
        (Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id, DecidedOn).Should().Be((Ben, bens.DecidedOnToWrite.Value));
        _caller.Person = Ann;
        (await IsRefusedWithNothingWritten(() => SendDecision("PAY", seen: "1"), 409, IpErrorCodes.ChangeConflict)).Should().Be(ChangedMeanwhile);
    }

    /// <summary>A change that the row holds, whose record was changed by a person since: it is not taken as this person's repeat.</summary>
    [Fact]
    public async Task ARepeatWhoseRecordIsNotTrusted_IsNoRepeat()
    {
        Answered<Changed>(await SendDecision("PAY", seen: "1"));
        TakeWhatWasRecorded();
        SomebodyChanged(_recordStore.Created[0].Id);

        await IsRefusedWithNothingWritten(() => SendDecision("PAY", seen: "1"), 409, IpErrorCodes.ChangeConflict);
    }

    /// <summary>The reader of statements says the same with the record of a changed decision among the right's records, trusted or not.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheReaderOfStatements_SaysTheSame_WithTheRecordOfAChangedDecision(bool changedSince)
    {
        Answered<Changed>(await SendDecision("PAY"));
        var change = _recordStore.Created.Should().ContainSingle().Subject;
        var statement = await AStatedMistake();
        if (changedSince)
            SomebodyChanged(change.Id);

        var with = await StatementsNow();
        with.InForce.Should().ContainSingle().Which.StatementId.Should().Be(statement);
        (await OverTheStoredRecords().Mistakes.RightsWithRecordsAsync(10, default)).Rights.Should().Equal(Right);
        _recordStore.Created.Remove(change);
        _records.Remove(change.Id).Should().BeTrue();

        with.Should().BeEquivalentTo(await StatementsNow());
    }

    // ── The instruction's sentence ────────────────────────────────────────────────────────────────────────────

    /// <summary>"Do not renew" on the right, its parent or its family, with a parent between the right and the family or none.</summary>
    private void SaysDoNotRenew(string where)
    {
        if (where is "parent" or "family behind a parent")
            ParentRow();
        Instruct(where switch { "right" => _rights[Right], "parent" => _rights[Parent], _ => FamilyRow() }, DoNotRenew);
        if (where is "parent" or "family behind a parent")
            _caller.OnRenewals.Above[("sprk_iprights", Parent)] = AccessRights.Read;
        if (where.StartsWith("family", StringComparison.Ordinal))
            _caller.OnRenewals.Above[("sprk_ipfamilies", Family)] = AccessRights.Read;
    }

    [Theory]
    [InlineData("right")]
    [InlineData("parent")]
    [InlineData("family")]
    [InlineData("family behind a parent")]
    public async Task TheInstructionsSentence_IsShownToAReaderOfEveryRecordItComesFrom_InTheSameWords(string where)
    {
        SaysDoNotRenew(where);

        var shown = await DecisionShown();

        shown.InstructionNotice.Should().Be(NoticeText);
        shown.Should().BeEquivalentTo(await WithoutTheInstruction(), o => o.Excluding(s => s.InstructionNotice));
        NamesNoLevel(shown);
    }

    [Theory]
    [InlineData("right", "the column of the right")]
    [InlineData("right", "no answer about the columns of the right")]
    [InlineData("parent", "the parent")]
    [InlineData("parent", "no answer about the parent")]
    [InlineData("parent", "the column of the right")]
    [InlineData("family", "the family")]
    [InlineData("family", "no answer about the family")]
    [InlineData("family", "the column of the family")]
    [InlineData("family", "no answer about the columns of the family")]
    [InlineData("family behind a parent", "the parent")]
    [InlineData("family behind a parent", "the family")]
    public async Task TheInstructionsSentence_IsLeftOut_WhenOneOfThoseRecordsIsNotShown_AndNothingSaysSo(string where, string hidden)
    {
        SaysDoNotRenew(where);
        var rights = _caller.OnRenewals;
        switch (hidden)
        {
            case "the parent": rights.Above[("sprk_iprights", Parent)] = AccessRights.None; break;
            case "no answer about the parent": rights.Above[("sprk_iprights", Parent)] = null; break;
            case "the family": rights.Above[("sprk_ipfamilies", Family)] = AccessRights.Write; break;
            case "no answer about the family": rights.Above[("sprk_ipfamilies", Family)] = null; break;
            case "the column of the right": rights.SecuredAbove.Add(("sprk_ipright", IpRenewalDecisionWriter.InstructionColumn)); break;
            case "the column of the family": rights.SecuredAbove.Add(("sprk_ipfamily", IpRenewalDecisionWriter.InstructionColumn)); break;
            case "no answer about the columns of the right": rights.FaultAbove = "sprk_ipright"; break;
            case "no answer about the columns of the family": rights.FaultAbove = "sprk_ipfamily"; break;
            default: throw new ArgumentOutOfRangeException(nameof(hidden), hidden, null);
        }

        var shown = await DecisionShown();
        var logged = _handLog.Messages.Concat(_log.Messages).ToList();

        shown.InstructionNotice.Should().BeNull();
        JsonSerializer.Serialize(shown).Should().Be(JsonSerializer.Serialize(await WithoutTheInstruction()));
        logged.Should().BeEmpty();
        NamesNoLevel(shown);
    }

    /// <summary>What the preview asks and reads is the same with "do not renew" at each place, with another instruction there and with none, also when a question is
    /// answered with no or not at all.</summary>
    [Theory]
    [InlineData("right", "yes")]
    [InlineData("right", "no")]
    [InlineData("right", "no answer")]
    [InlineData("parent", "yes")]
    [InlineData("parent", "no")]
    [InlineData("parent", "no answer")]
    [InlineData("family", "yes")]
    [InlineData("family", "no")]
    [InlineData("family", "no answer")]
    [InlineData("family behind a parent", "yes")]
    [InlineData("family behind a parent", "no")]
    [InlineData("family behind a parent", "no answer")]
    public async Task WhatThePreviewAsks_IsTheSameForEveryInstruction(string where, string answered)
    {
        SaysDoNotRenew(where);
        var hasParent = where is "parent" or "family behind a parent";
        var rights = _caller.OnRenewals;
        rights.Above[("sprk_iprights", Parent)] = rights.Above[("sprk_ipfamilies", Family)] =
            answered switch { "yes" => AccessRights.Read, "no" => AccessRights.None, _ => null };
        rights.FaultAbove = answered == "no answer" ? "sprk_ipright" : null;
        if (answered == "no")
            rights.SecuredAbove.Add(("sprk_ipright", IpRenewalDecisionWriter.InstructionColumn));
        var holder = where switch { "right" => _rights[Right], "parent" => _rights[Parent], _ => FamilyRow() };

        async Task<(List<string> Above, List<string> Steps, string? Notice)> Asked()
        {
            rights.AskedAbove.Clear();
            _steps.Clear();
            var notice = (await DecisionShown()).InstructionNotice;
            return (rights.AskedAbove.ToList(), _steps.ToList(), notice);
        }

        var with = await Asked();
        Instruct(holder, PayAuto);
        var another = await Asked();
        Instruct(holder, null);
        var none = await Asked();

        string[] expected =
        [
            .. hasParent ? new[] { $"{Ann:D} sprk_iprights {Parent:D}" } : [], $"{Ann:D} sprk_ipfamilies {Family:D}", "columns sprk_ipright", "columns sprk_ipfamily",
        ];
        with.Above.Should().Equal(expected);
        another.Above.Should().Equal(expected);
        none.Above.Should().Equal(expected);
        another.Steps.Should().Equal(with.Steps);
        none.Steps.Should().Equal(with.Steps);
        (with.Notice, another.Notice, none.Notice).Should().Be((answered == "yes" ? NoticeText : null, null, null));
    }

    [Theory]
    [InlineData("pay")]
    [InlineData("ask")]
    [InlineData("monitor only")]
    [InlineData("nothing")]
    public async Task AnotherInstruction_HasNoSentence(string what)
    {
        Instruct(_rights[Right], what switch { "pay" => PayAuto, "ask" => Ask, "monitor only" => DoNotRenew, _ => null },
            scope: what == "monitor only" ? IpFactCodes.RenewalScopeMonitorOnly : null);

        (await DecisionShown()).InstructionNotice.Should().BeNull();
    }

    /// <summary>The same period without any instruction.</summary>
    private async Task<Shown> WithoutTheInstruction()
    {
        foreach (var holder in _rights.Values.Concat(_families.Values))
            Instruct(holder, null);
        return await DecisionShown();
    }

    private static void NamesNoLevel(object answer) => JsonSerializer.Serialize(answer).Should().NotContainAny("RIGHT", "PARENT", "FAMILY");
}
