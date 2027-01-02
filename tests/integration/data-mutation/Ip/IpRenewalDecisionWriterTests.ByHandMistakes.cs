using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S6): what the routes for a period closed by mistake do for a person, over the same real parts as
/// slice S5's tests.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string NotSettled = "The mistake is still stated, so the period counts as not settled.";

    private Task<IResult> SendStatement(string reason = Why, string? seen = null) =>
        ByHand().StateMistakeAsync(Renewal, Body(new { reason, rowVersion = seen ?? Row.RowVersion }), "caller-token", "t", default);

    private static object OutcomeBody(Guid statementId, string outcome, string rowVersion, string reason = Why, string paidOn = "2026-05-01", string reference = IpPeriodCloseSamples.Reference) =>
        outcome == Paid ? new { statementId, outcome, paidOn, reference, reason, rowVersion } : new { statementId, outcome, reason, rowVersion };

    private Task<IResult> SendTrueOutcome(
        Guid statement, string outcome, string? seen = null, string reason = Why, string paidOn = "2026-05-01", string reference = IpPeriodCloseSamples.Reference) =>
        ByHand().RecordTrueOutcomeAsync(Renewal, Body(OutcomeBody(statement, outcome, seen ?? Row.RowVersion, reason, paidOn, reference)), "caller-token", "t", default);

    private Task<IResult> SendAdministratorsOutcome(Guid statement, string outcome, string? seen = null) =>
        ByHand().RecordTrueOutcomeOfUntrustedStatementAsync(Renewal, Body(OutcomeBody(statement, outcome, seen ?? Row.RowVersion)), "caller-token", "t", default);

    /// <summary>A period that Ann closed; a minute later.</summary>
    private async Task AClosedPeriod(string outcome = OtherChannel)
    {
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(outcome));
        _time.Advance(TimeSpan.FromMinutes(1));
        _steps.Clear();
    }

    /// <summary>The same, and Ann's statement that it was a mistake: its id.</summary>
    private async Task<Guid> AStatedMistake(string outcome = OtherChannel)
    {
        await AClosedPeriod(outcome);
        var stated = Answered<IpRenewalByHand.MistakeStated>(await SendStatement());
        _time.Advance(TimeSpan.FromMinutes(1));
        _steps.Clear();
        return stated.StatementId;
    }

    /// <summary>The lapsed period that a reinstatement on 1 July shows, by its own route over the real reader of statements and this class's Dataverse. The right
    /// that this request reads is closed as lapsed.</summary>
    private async Task<int?> LapsedPeriodShown()
    {
        var (lapsed, filingType, stage) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var user = new IpKeyFieldChangeTests.ScriptedCaller();
        user.Rows["WhoAmI()"] = new() { ["UserId"] = Ann.ToString("D") };
        user.Rows[$"sprk_iprights({Right:D})"] = new()
        {
            ["_sprk_filingtypeid_value"] = filingType.ToString("D"),
            ["_sprk_stageid_value"] = stage.ToString("D"),
            ["sprk_lifecycle"] = IpStatusRules.ClosedLifecycle,
            ["_sprk_closedreasonid_value"] = lapsed.ToString("D"),
            ["sprk_filingdate"] = "2020-03-01",
            ["versionnumber"] = 7L,
        };
        user.Rows["sprk_iprightlinks"] = new() { ["value"] = Array.Empty<object>() };
        user.Rows[$"sprk_ipfilingtype_refs({filingType:D})"] = IpKeyFieldChangeTests.FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        user.Rows[$"sprk_ipfilingtype_refs({filingType:D})"]["sprk_creatingactioncode"] = IpCreatingActionRaiser.FilingCode;
        user.Rows[$"sprk_ipclosedreason_refs({lapsed:D})"] = new() { ["sprk_code"] = "LAPSED", ["sprk_nonroutine"] = false };
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(_entities, user, Right);
        TakeWhatWasRecorded();
        var takesReinstatement = new RecordingGateway { Capabilities = new(false, false, TakesReinstatement: true) };

        return Answered<IpStageChange.ReinstatementPreview>(await IpStageChange.PreviewReinstatementAsync(
            Right, "2026-07-01", user, _entities.Object, new IpBaseDateChange.WriteAccess(_caller, "caller-token"), OverTheStoredRecords().Mistakes, _handLog,
            "t", default, new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 7, 2, 9, 0, 0, TimeSpan.Zero)),
            () => takesReinstatement)).LapsedPeriod;
    }

    /// <summary>The next period of the right.</summary>
    private Entity APeriodAfterIt()
    {
        var id = IpRenewalRowId.RowIdOf(Right, null, 5);
        var next = _renewals[id] = RowAt(id, Right, Me);
        next["sprk_periodnumber"] = 5;
        return next;
    }

    /// <summary>The statement's Decision Record, changed by a person since.</summary>
    private void SomebodyChanged(Guid record) => _records[record]["modifiedby"] = new EntityReference("systemuser", Person);

    private IpClosedByMistakeRaise LastMistakeRaise() => _engine.Raises[^1].Should().BeOfType<IpClosedByMistakeRaise>().Subject;

    private async Task<IReadOnlyList<IpClosedByMistake>> StillInForce() => (await StatementsNow()).InForce;

    private async Task<IpMistakeStatements> StatementsNow()
    {
        TakeWhatWasRecorded();
        return await OverTheStoredRecords().Mistakes.ReadAsync([Right], default);
    }

    // ── The statement ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(OtherChannel, false)]
    [InlineData(NotPayable, true)]
    public async Task AStatement_IsRecordedAndRaised_AndChangesNoRow(string closed, bool withALaterPeriod)
    {
        if (withALaterPeriod)
            APeriodAfterIt();
        await AClosedPeriod(closed);
        _caller.Person = Ben;
        var (before, writes) = (Copy(Row), _transactions.Count);

        var stated = Answered<IpRenewalByHand.MistakeStated>(await SendStatement());

        stated.Should().Be(new IpRenewalByHand.MistakeStated(Renewal, stated.StatementId, AlreadyRecorded: false, FollowUp: null));
        (Row.RowVersion, _transactions.Count).Should().Be((before.RowVersion, writes));
        var record = _recordStore.Created[^1];
        (record.Id, record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id).Should().Be((stated.StatementId, Ben), "whoever closed it, this person says so");
        (await StillInForce()).Should().ContainSingle().Which.StatementId.Should().Be(stated.StatementId);
        var raise = LastMistakeRaise();
        (raise.DecisionRecordId, raise.StatementId, raise.OutcomeCode, raise.DueDate, raise.LastPayableDate)
            .Should().Be((stated.StatementId, null, null, new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1)));
    }

    [Fact]
    public async Task TheSameStatementAgain_RecordsNothing_AndRaisesAgain_AndNobodyElseStatesIt()
    {
        var statement = await AStatedMistake();
        var raises = _engine.Raises.Count;

        Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).Should().Be(
            new IpRenewalByHand.MistakeStated(Renewal, statement, AlreadyRecorded: true, FollowUp: null));
        _engine.Raises.Should().HaveCount(raises + 1);
        ((IpClosedByMistakeRaise)_engine.Raises[^1]).RaiseKey.Should().Be(((IpClosedByMistakeRaise)_engine.Raises[^2]).RaiseKey);

        await IsRefusedWithNothingWritten(() => SendStatement("another reason"), 409, IpErrorCodes.RenewalMistakeAlreadyStated);
        _caller.Person = Ben;
        (await IsRefusedWithNothingWritten(() => SendStatement(), 409, IpErrorCodes.RenewalMistakeAlreadyStated)).Should().Contain("already stated as wrong");
    }

    [Theory]
    [InlineData("open")]
    [InlineData("on hold")]
    [InlineData("paid")]
    [InlineData("abandoned")]
    [InlineData("cancelled")]
    [InlineData("not paid")]
    [InlineData("lapsed")]
    public async Task APeriodThatNoPersonClosed_TakesNoStatement(string state)
    {
        switch (state)
        {
            case "on hold": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeOnHold); break;
            case "paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "abandoned": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned); break;
            case "cancelled": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeCancelled); break;
            case "not paid": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeNotPaid); break;
            case "lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
        }

        await IsRefusedWithNothingWritten(() => SendStatement(), 409, IpErrorCodes.RenewalMistakeNotApplicable);
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(Guid.NewGuid(), Paid), 409, IpErrorCodes.RenewalMistakeNotStated);
    }

    [Theory]
    [InlineData("another version", IpErrorCodes.ChangeConflict)]
    [InlineData("the right is closed", IpErrorCodes.RenewalPeriodNotOpen)]
    [InlineData("the right is inactive", IpErrorCodes.RenewalPeriodNotOpen)]
    public async Task AStatementOrATrueOutcome_OnAnotherVersionOrAClosedRight_IsRefused(string why, string code)
    {
        await AClosedPeriod();
        void Break()
        {
            if (why == "the right is closed")
                CloseRight("SOLD");
            else if (why == "the right is inactive")
                _rights[Right]["statecode"] = new OptionSetValue(1);
        }

        var right = Copy(_rights[Right]);
        Break();
        var seen = why == "another version" ? "99" : null;
        var text = await IsRefusedWithNothingWritten(() => SendStatement(seen: seen), 409, code);
        if (seen is null)
            text.Should().Contain("must be made active again first").And.Contain("reinstatement").And.Contain("change of its stage");

        _rights[Right] = right;
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        Break();
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid, seen), 409, code);
    }

    [Fact]
    public async Task AStatementThatIsNotTrusted_IsNeverASuccess_AndOneThatCannotBeCheckedIsARetry()
    {
        var statement = await AStatedMistake();
        SomebodyChanged(statement);

        // Its own person, with the very same request.
        (await IsRefusedWithNothingWritten(() => SendStatement(), 500, IpErrorCodes.RenewalMistakeNotTrusted)).Should().Contain("IP administrator");
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 500, IpErrorCodes.RenewalMistakeNotTrusted);
        // Another person hears the same, and not that the mistake is stated and in order.
        _caller.Person = Ben;
        await IsRefusedWithNothingWritten(() => SendStatement(), 500, IpErrorCodes.RenewalMistakeNotTrusted);
        _caller.Person = Ann;

        _records[statement]["modifiedby"] = new EntityReference("systemuser", Me);
        _bffLookUpFault = new TimeoutException("scripted");
        await IsRefusedWithNothingWritten(() => SendStatement(), 503, IpErrorCodes.RenewalMistakeUnreadable);
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 503, IpErrorCodes.RenewalMistakeUnreadable);
        await IsRefusedWithNothingWritten(() => ByHand().PreviewMistakeAsync(Renewal, "caller-token", "t", default), 503, IpErrorCodes.RenewalMistakeUnreadable);
    }

    [Fact]
    public async Task AStatementThatWasWrittenAndDoesNotReadBackAsTrusted_IsNotConfirmed_AndTheSameRequestHearsWhy()
    {
        await AClosedPeriod();
        var records = _recordStore.Created.Count;
        _beforeRead = _ =>
        {
            TakeWhatWasRecorded();
            if (_recordStore.Created.Count > records)
                SomebodyChanged(_recordStore.Created[^1].Id);
        };
        var raises = _engine.Raises.Count;

        var refusal = RefusalIn(await SendStatement());

        IsNotConfirmed(refusal);
        _recordStore.Created.Should().HaveCount(records + 1);
        _engine.Raises.Should().HaveCount(raises);
        await IsRefusedWithNothingWritten(() => SendStatement(), 500, IpErrorCodes.RenewalMistakeNotTrusted);
    }

    /// <summary>The statement is written; then the check of it fails, by the read of its record or by the look-up of who changed it.</summary>
    [Theory]
    [InlineData("its record is not read")]
    [InlineData("it cannot be checked")]
    public async Task AFaultAfterAStatementWasWritten_NeverSaysThatThePeriodWasNotChanged(string fault)
    {
        await AClosedPeriod();
        var records = _recordStore.Created.Count;
        _beforeRead = q =>
        {
            if (_recordStore.Created.Count == records || q.EntityName != "sprk_decisionrecord")
                return;
            if (fault == "its record is not read")
                throw new TimeoutException("scripted");
            TakeWhatWasRecorded();
            _records[_recordStore.Created[^1].Id]["modifiedby"] = new EntityReference("systemuser", Me);
            _bffLookUpFault = new TimeoutException("scripted");
        };
        var raises = _engine.Raises.Count;

        var refusal = RefusalIn(await SendStatement());

        refusal.Detail.Should().NotContain("was not changed").And.Contain("Send the same request again");
        (refusal.Status, refusal.Code).Should().Be(fault == "its record is not read"
            ? (500, IpErrorCodes.RenewalCloseNotConfirmed) : (503, IpErrorCodes.RenewalMistakeUnreadable));
        (_recordStore.Created.Count, _engine.Raises.Count).Should().Be((records + 1, raises));

        (_beforeRead, _bffLookUpFault) = (null, null);
        TakeWhatWasRecorded();
        _records[_recordStore.Created[^1].Id]["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).AlreadyRecorded.Should().BeTrue();
        _recordStore.Created.Should().HaveCount(records + 1);
    }

    private static void IsNotConfirmed((int Status, string Code, string Detail) refusal)
    {
        (refusal.Status, refusal.Code).Should().Be((500, IpErrorCodes.RenewalCloseNotConfirmed), refusal.Detail);
        refusal.Detail.Should().NotContain("was not changed").And.Contain("Send the same request again");
    }

    public static TheoryData<string, string> NotConfirmedRecords()
    {
        var data = new TheoryData<string, string>();
        foreach (var write in new[] { "close", "statement", "true outcome", "administrator" })
        {
            foreach (var fault in new[] { "the create times out and the record is there", "the create times out and no record is there", "its id is taken and it is not read", "its id is taken and it is not found" })
                data.Add(write, fault);
        }

        return data;
    }

    /// <summary>The create of each route's Decision Record was sent and its end is not known. The same request again finishes it, with one record.</summary>
    [Theory]
    [MemberData(nameof(NotConfirmedRecords))]
    public async Task ARecordWhoseCreateIsNotConfirmed_NeverSaysThatThePeriodWasNotChanged_AndTheSameRequestFinishesIt(string write, string fault)
    {
        var send = await ReadyToSend(write);
        var records = _recordStore.Created.Count;
        var raises = _engine.Raises.Count;
        string? hidden = null;
        void HiddenFromTheLookup(Entity record)
        {
            hidden = record.GetAttributeValue<string>("sprk_steps");
            record["sprk_steps"] = "[]";
        }

        _recordStore.BeforeCreate = created =>
        {
            _recordStore.BeforeCreate = null;
            if (fault != "the create times out and no record is there")
            {
                var landed = Copy(created);
                landed["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
                _recordStore.Created.Add(landed);
            }

            if (fault.StartsWith("the create", StringComparison.Ordinal))
                throw new TimeoutException("scripted");
            if (fault == "its id is taken and it is not read")
                _recordStore.LookupFault = new TimeoutException("scripted");
            else
                HiddenFromTheLookup(_recordStore.Created[^1]);
        };

        IsNotConfirmed(RefusalIn(await send()));
        _engine.Raises.Should().HaveCount(raises);

        _recordStore.LookupFault = null;
        if (hidden is { } steps)
            _recordStore.Created[^1]["sprk_steps"] = steps;
        (await send()).Should().NotBeOfType<Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult>();
        _recordStore.Created.Should().HaveCount(records + 1);
        _engine.Raises.Should().HaveCount(raises + 1);
    }

    /// <summary>Dataverse refused the create for a missing privilege: that wrote nothing, so the answer says so.</summary>
    [Theory]
    [InlineData("close")]
    [InlineData("statement")]
    [InlineData("true outcome")]
    [InlineData("administrator")]
    public async Task ARecordThatDataverseRefused_ChangesNothing(string write)
    {
        var send = await ReadyToSend(write);
        _recordStore.BeforeCreate = _ => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220) }, new System.ServiceModel.FaultReason("scripted"));

        (await IsRefusedWithNothingWritten(send, 500, IpErrorCodes.CheckFailed)).Should().Contain("so the period was not changed");
    }

    /// <summary>The request of one route, with everything there that it needs.</summary>
    private async Task<Func<Task<IResult>>> ReadyToSend(string write)
    {
        switch (write)
        {
            case "close":
                ByHand();
                return () => SendPeriodClose(seen: "1");
            case "statement":
                await AClosedPeriod();
                return () => SendStatement();
        }

        var statement = await AStatedMistake();
        if (write == "true outcome")
            return () => SendTrueOutcome(statement, Paid);
        SomebodyChanged(statement);
        return () => SendAdministratorsOutcome(statement, Paid);
    }

    // ── Who, whether, then the row ────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> CorrectionRequests => new() { "preview", "statement", "true outcome", "administrator" };

    private Func<Task<IResult>> CorrectionRequest(string which, Guid renewal, Guid statement) => which switch
    {
        "preview" => () => ByHand().PreviewMistakeAsync(renewal, "caller-token", "t", default),
        "statement" => () => ByHand().StateMistakeAsync(renewal, Body(new { reason = Why, rowVersion = "2" }), "caller-token", "t", default),
        "true outcome" => () => ByHand().RecordTrueOutcomeAsync(renewal, Body(OutcomeBody(statement, Paid, "2")), "caller-token", "t", default),
        _ => () => ByHand().RecordTrueOutcomeOfUntrustedStatementAsync(renewal, Body(OutcomeBody(statement, Paid, "2")), "caller-token", "t", default),
    };

    [Theory]
    [MemberData(nameof(CorrectionRequests))]
    public async Task ACorrection_WithoutAccess_AnswersAsForARenewalThatIsNotThere_WhateverTheAvailability(string which)
    {
        var statement = await AStatedMistake();
        var texts = new List<string>();
        foreach (var (renewal, rights) in new[] { (Renewal, AccessRights.None), (Renewal, AccessRights.Write), (Guid.NewGuid(), AccessRights.None) })
        {
            foreach (var takes in new[] { true, false })
            {
                _caller.Rights = rights;
                _engine.Capabilities = _engine.Capabilities with { TakesClosedByMistake = takes };
                _steps.Clear();
                texts.Add(await IsRefusedWithNothingWritten(CorrectionRequest(which, renewal, statement), 404, IpErrorCodes.RecordNotFound));
                _steps.Should().Equal("who", $"read {IpRenewalPeriodWriter.Table}", $"rights sprk_iprights {(renewal == Renewal ? Right : renewal):D}");
            }
        }

        texts.Distinct().Should().ContainSingle();
        _caller.Rights = AccessRights.Read;
        _engine.Capabilities = _engine.Capabilities with { TakesClosedByMistake = true };
        if (which == "preview")
            Answered<IpRenewalByHand.MistakePreview>(await CorrectionRequest(which, Renewal, statement)());
        else
            await IsRefusedWithNothingWritten(CorrectionRequest(which, Renewal, statement), 404, IpErrorCodes.RecordNotFound);
    }

    [Theory]
    [MemberData(nameof(CorrectionRequests))]
    public async Task ACorrectionThatIsNotAvailable_IsRefused_BeforeTheRowOrAStatementIsRead(string which)
    {
        var statement = await AStatedMistake();
        _engine.Capabilities = _engine.Capabilities with { TakesClosedByMistake = false };

        await IsRefusedWithNothingWritten(CorrectionRequest(which, Renewal, statement), 503, IpErrorCodes.RenewalCloseNotAvailable);

        _steps.Where(s => s != "capabilities").Should().Equal("who", $"read {IpRenewalPeriodWriter.Table}", $"rights sprk_iprights {Right:D}");
    }

    [Fact]
    public async Task WithTheRenewalsSwitchOff_NoMistakeIsStated_AndATrueOutcomeIsStillRecorded()
    {
        await AClosedPeriod();
        _configuration[IpRenewalsOptions.EnabledKey] = "false";
        await IsRefusedWithNothingWritten(() => SendStatement(), 503, IpErrorCodes.RenewalCloseNotAvailable);
        _configuration[IpRenewalsOptions.EnabledKey] = "true";
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;

        _configuration[IpRenewalsOptions.EnabledKey] = "false";

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid)).Outcome.Should().Be(Paid);
    }

    public static TheoryData<string, object, string> CorrectionBodiesThatAreRefused
    {
        get
        {
            var statementId = Guid.NewGuid();
            var (reason, rowVersion, paidOn, reference) = ("r", "1", "2026-05-01", "ref");
            return new()
            {
                { "no statement", new { outcome = OtherChannel, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "a statement that is no id", new { statementId = "x", outcome = OtherChannel, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "cancelled", new { statementId, outcome = "CANCELLED", reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "not paid", new { statementId, outcome = "NOT_PAID", reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "paid without a date", new { statementId, outcome = Paid, reference, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "paid without a reference", new { statementId, outcome = Paid, paidOn, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "a blank reference", new { statementId, outcome = Paid, paidOn, reference = " ", reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "a reference that is too long", new { statementId, outcome = Paid, paidOn, reference = new string('1', 101), reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "paid tomorrow, everywhere", new { statementId, outcome = Paid, paidOn = "2026-05-04", reference, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "paid the day before the first date that is taken", new { statementId, outcome = Paid, paidOn = "1899-12-31", reference, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "abandoned with a date", new { statementId, outcome = Abandoned, paidOn, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "not payable with a reference", new { statementId, outcome = NotPayable, reference, reason, rowVersion }, IpErrorCodes.RenewalCorrectionInvalid },
                { "one more property", new { statementId, outcome = OtherChannel, reason, rowVersion, notTrusted = true }, IpErrorCodes.RenewalCorrectionInvalid },
                { "a version that is an etag", new { statementId, outcome = OtherChannel, reason, rowVersion = "W/\"1\"" }, IpErrorCodes.RenewalCorrectionInvalid },
                { "a blank reason", new { statementId, outcome = OtherChannel, reason = " ", rowVersion }, IpErrorCodes.RenewalCloseReasonRequired },
            };
        }
    }

    [Theory]
    [MemberData(nameof(CorrectionBodiesThatAreRefused))]
    public async Task ARequestThatIsNotATrueOutcome_IsRefused_BeforeAnythingIsAsked(string what, object body, string code)
    {
        await IsRefusedWithNothingWritten(() => ByHand().RecordTrueOutcomeAsync(Renewal, Body(body), "caller-token", "t", default), 400, code);
        await IsRefusedWithNothingWritten(() => ByHand().RecordTrueOutcomeOfUntrustedStatementAsync(Renewal, Body(body), "caller-token", "t", default), 400, code);
        await IsRefusedWithNothingWritten(() => ByHand().StateMistakeAsync(Renewal, Body(body), "caller-token", "t", default), 400, IpErrorCodes.RenewalCorrectionInvalid);
        _steps.Should().BeEmpty(what);
    }

    /// <summary>The first date that is taken: the request goes on to the next question, who asks.</summary>
    [Fact]
    public async Task APaidDateOnTheFirstDateThatIsTaken_IsNoInvalidRequest()
    {
        var statement = await AStatedMistake();

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid, paidOn: "1900-01-01"));

        Row.GetAttributeValue<DateTime?>("sprk_paidon").Should().Be(new DateTime(1900, 1, 1));
    }

    /// <summary>
    /// The whole way (slice S7): closed, stated as a mistake, the right lapses and is reinstated, and the true outcome is recorded. While the statement stands, the
    /// period is not paid for the reinstatement; a right that closes keeps the statement, and it is still in force when the right is active again.
    /// </summary>
    [Theory]
    [InlineData(OtherChannel, Paid, null)]
    [InlineData(NotPayable, Paid, null)]
    [InlineData(OtherChannel, OtherChannel, null)]
    [InlineData(OtherChannel, NotPayable, null)]
    [InlineData(OtherChannel, Abandoned, 4)]
    public async Task AReinstatement_CountsAStatedPeriodAsNotPaid_UntilItsTrueOutcomeIsRecorded(string closed, string truth, int? lapsedAfter)
    {
        await AClosedPeriod(closed);
        (await LapsedPeriodShown()).Should().BeNull("the row says that nothing is owed");

        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        _time.Advance(TimeSpan.FromMinutes(1));
        (await LapsedPeriodShown()).Should().Be(4);

        CloseRight("LAPSED");
        (await StillInForce()).Should().ContainSingle("a closed right keeps its statement").Which.StatementId.Should().Be(statement);
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, truth), 409, IpErrorCodes.RenewalPeriodNotOpen);

        _rights[Right].Attributes.Remove(IpStatusRules.LifecycleColumn);
        _rights[Right].Attributes.Remove(IpStatusRules.ClosedReasonColumn);
        (await StillInForce()).Should().ContainSingle().Which.StatementId.Should().Be(statement);
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, truth)).Outcome.Should().Be(truth);

        (await LapsedPeriodShown()).Should().Be(lapsedAfter, truth);
    }

    // ── The true outcome ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(OtherChannel, Paid, IpFactCodes.OutcomePaid)]
    [InlineData(NotPayable, Paid, IpFactCodes.OutcomePaid)]
    [InlineData(OtherChannel, OtherChannel, IpFactCodes.OutcomePaidOtherChannel)]
    [InlineData(OtherChannel, NotPayable, IpFactCodes.OutcomeNotPayable)]
    [InlineData(NotPayable, NotPayable, IpFactCodes.OutcomeNotPayable)]
    [InlineData(NotPayable, Abandoned, IpFactCodes.OutcomeAbandoned)]
    public async Task ATrueOutcome_IsRecordedThenWrittenThenRaised_AndEndsTheStatement(string closed, string truth, long stored)
    {
        var next = truth == Abandoned ? null : APeriodAfterIt();
        var statement = await AStatedMistake(closed);
        _caller.Person = Ben;

        var recorded = Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, truth));

        recorded.Should().Be(new IpRenewalByHand.TrueOutcomeRecorded(Renewal, truth, AlreadyRecorded: false, FollowUp: null));
        Option(Row, "sprk_outcome").Should().Be(stored);
        Row.GetAttributeValue<DateTime?>("sprk_paidon").Should().Be(truth == Paid ? new DateTime(2026, 5, 1) : null);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ben);
        var record = _recordStore.Created[^1];
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Ben);
        record.GetAttributeValue<string>("sprk_factsnapshot").Should().NotContain("statementNotTrusted");
        var raise = LastMistakeRaise();
        (raise.DecisionRecordId, raise.StatementId, raise.OutcomeCode, raise.DueDate, raise.LastPayableDate)
            .Should().Be((record.Id, (Guid?)statement, truth, new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1)));
        _engine.RowWhenRaised[^1].Should().Be(stored);
        var statements = await StatementsNow();
        (statements.InForce.Count, statements.SettledNotTrusted.Count).Should().Be((0, 0));
        statements.Settled.Should().Equal(
            new IpSettledMistake(Right, statement, Renewal, null, 4) { MistakenOutcome = closed, TrueOutcome = truth, AnswerId = record.Id, SettledOn = Row.GetAttributeValue<DateTime>("sprk_decidedon") });
        next?.RowVersion.Should().Be("1", "the next period stays as it is");
        _handLog.Messages.Concat(_log.Messages).Should().NotContain(m => m.Contains("secret-qwop") || m.Contains(IpPeriodCloseSamples.Reference));
    }

    [Fact]
    public async Task ASettledPeriod_AnswersTheSameRequestAsBefore_AndTellsAnotherOnlyThatItIsPaidAndWhen()
    {
        var statement = await AStatedMistake();
        await SendTrueOutcome(statement, Paid, "2");
        var raises = _engine.Raises.Count;
        _time.Advance(TimeSpan.FromMinutes(3));

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid, "2")).AlreadyRecorded.Should().BeTrue();
        _engine.Raises.Should().HaveCount(raises + 1);
        ((IpClosedByMistakeRaise)_engine.Raises[^1]).RaiseKey.Should().Be(((IpClosedByMistakeRaise)_engine.Raises[^2]).RaiseKey);

        foreach (var (by, reference) in new[] { (Ben, "another-reference"), (Ben, IpPeriodCloseSamples.Reference), (Ann, "another-reference") })
        {
            _caller.Person = by;
            (await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid, reference: reference), 409, IpErrorCodes.RenewalTrueOutcomeRecorded))
                .Should().Be("The true outcome of this period is already recorded: paid on 2026-05-01. The period was not changed.");
        }

        await IsRefusedWithNothingWritten(() => SendTrueOutcome(Guid.NewGuid(), Paid), 409, IpErrorCodes.RenewalMistakeNotStated);
        await IsRefusedWithNothingWritten(() => SendStatement(), 409, IpErrorCodes.RenewalMistakeNotApplicable);
    }

    /// <summary>A true outcome that is itself a close by hand can be stated as a mistake too; the engine then never hears again that the period is settled.</summary>
    [Theory]
    [InlineData(NotPayable, OtherChannel, "trusted")]
    [InlineData(NotPayable, OtherChannel, "not trusted")]
    [InlineData(NotPayable, OtherChannel, "with facts that cannot be read")]
    [InlineData(OtherChannel, NotPayable, "trusted")]
    [InlineData(OtherChannel, NotPayable, "not trusted")]
    [InlineData(OtherChannel, NotPayable, "with facts that cannot be read")]
    public async Task TheSameTrueOutcomeAgain_WhileItIsStatedAsAMistakeToo_RaisesNothing(string closed, string truth, string second)
    {
        var first = await AStatedMistake(closed);
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "ip_engine.fault");
        var seen = Row.RowVersion;
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(first, truth, seen)).FollowUp.Should().Be(IpRenewalByHand.FollowUps.NotTaken);
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, string.Empty);
        _time.Advance(TimeSpan.FromMinutes(1));

        _caller.Person = Ben;
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        statement.Should().NotBe(first);
        TakeWhatWasRecorded();
        if (second == "not trusted")
            SomebodyChanged(statement);
        else if (second != "trusted")
            _records[statement]["sprk_factsnapshot"] = "{\"facts\":{\"mistakenOutcome\":7}}";
        _caller.Person = Ann;
        var (raises, records) = (_engine.Raises.Count, _recordStore.Created.Count);

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(first, truth, seen)).Should().Be(
            new IpRenewalByHand.TrueOutcomeRecorded(Renewal, truth, AlreadyRecorded: true, FollowUp: null));

        (_engine.Raises.Count, _recordStore.Created.Count).Should().Be((raises, records));
        (await StillInForce()).Should().ContainSingle().Which.StatementId.Should().Be(statement);
    }

    /// <summary>
    /// The same request twice at once: the other one wrote the row between this one's record and its lease, so W5 answers that the row already holds the outcome
    /// although this request did not start as a repeat. It raises only on a record that is trusted then, and only when no later statement is in force.
    /// </summary>
    [Theory]
    [InlineData(NotPayable, "trusted", 1, null)]
    [InlineData(OtherChannel, "trusted", 1, null)]
    [InlineData(Paid, "trusted", 1, null)]
    [InlineData(NotPayable, "trusted, and stated as a mistake since", 0, null)]
    [InlineData(OtherChannel, "trusted, and stated as a mistake since", 0, null)]
    [InlineData(NotPayable, "not trusted", 0, IpRenewalByHand.FollowUps.NotConfirmed)]
    [InlineData(NotPayable, "not there", 0, IpRenewalByHand.FollowUps.NotConfirmed)]
    public async Task AnOutcomeThatTheSameRequestWroteFirst_IsRaisedOnlyOnATrustedRecordWithoutALaterStatement(
        string truth, string record, int raisedAgain, string? followUp)
    {
        var statement = await AStatedMistake();
        var (seen, sent, raises) = (Row.RowVersion, _transactions.Count, 0);
        IResult? other = null;
        _lease.OnAcquire = _ =>
        {
            _lease.OnAcquire = null;
            other = SendTrueOutcome(statement, truth, seen).GetAwaiter().GetResult();
            if (record.EndsWith("since", StringComparison.Ordinal))
            {
                _time.Advance(TimeSpan.FromMinutes(1));
                Answered<IpRenewalByHand.MistakeStated>(SendStatement().GetAwaiter().GetResult());
            }

            raises = _engine.Raises.Count;
            _lease.OnRelease = () =>
            {
                _lease.OnRelease = null;
                TakeWhatWasRecorded();
                var answer = _recordStore.Created[^1].Id;
                if (record == "not trusted")
                {
                    SomebodyChanged(answer);
                }
                else if (record == "not there")
                {
                    _records.Remove(answer);
                    _recordStore.Created.RemoveAll(c => c.Id == answer);
                }
            };
        };

        var answered = Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, truth, seen));

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(other!).AlreadyRecorded.Should().BeFalse();
        answered.Should().Be(new IpRenewalByHand.TrueOutcomeRecorded(Renewal, truth, AlreadyRecorded: true, followUp));
        _transactions.Should().HaveCount(sent + 1, "the row is written once");
        _engine.Raises.Should().HaveCount(raises + raisedAgain);
        if (raisedAgain == 1)
            ((IpClosedByMistakeRaise)_engine.Raises[^1]).RaiseKey.Should().Be(((IpClosedByMistakeRaise)_engine.Raises[^2]).RaiseKey, "the engine takes a key once");
    }

    [Theory]
    [InlineData(OtherChannel)]
    [InlineData(Paid)]
    [InlineData(NotPayable)]
    public async Task TheSameTrueOutcomeAgain_WhenTheStatementsAreNotRead_RaisesNothing_AndSaysThatTheRestIsNotConfirmed(string truth)
    {
        var statement = await AStatedMistake(NotPayable);
        var seen = Row.RowVersion;
        await SendTrueOutcome(statement, truth, seen);
        var (raises, reads) = (_engine.Raises.Count, 0);
        // Only the reader of statements reads all the rows of a right here. It is asked by the route, by W5, and before the raise.
        _beforeRead = q =>
        {
            if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0 && !RenewalRowRights.IsWhichRows(q) && ++reads == 3)
                throw new TimeoutException("scripted");
        };

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, truth, seen)).Should().Be(
            new IpRenewalByHand.TrueOutcomeRecorded(Renewal, truth, AlreadyRecorded: true, FollowUp: IpRenewalByHand.FollowUps.NotConfirmed));
        _engine.Raises.Should().HaveCount(raises);

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, truth, seen)).FollowUp.Should().BeNull();
        _engine.Raises.Should().HaveCount(raises + 1, "the same request again raises again");
    }

    [Fact]
    public async Task ATrueOutcomeNotPayable_IsNotAvailable_WhileTheEngineDoesNotTakeIt()
    {
        var statement = await AStatedMistake();
        _engine.Capabilities = new(TakesClosedByMistake: true, TakesNotPayable: false);
        foreach (var send in new Func<Task<IResult>>[] { () => SendTrueOutcome(statement, NotPayable), () => SendAdministratorsOutcome(statement, NotPayable) })
            await IsRefusedWithNothingWritten(send, 503, IpErrorCodes.RenewalCloseNotAvailable);
    }

    [Fact]
    public async Task APersonWhoLeavesThePage_StopsNeitherTheRecordNorWhatFollows_AndALostRaiseIsAnErrorInTheLog()
    {
        await AClosedPeriod();
        TheRecordIsNeverGivenUp();
        var left = new CancellationTokenSource();
        _beforeRead = q =>
        {
            // The first read after the row: from here on the request is given up.
            if (q.EntityName == "sprk_decisionrecord")
                left.Cancel();
        };
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "ip_engine.fault");

        var stated = Answered<IpRenewalByHand.MistakeStated>(
            await ByHand().StateMistakeAsync(Renewal, Body(new { reason = Why, rowVersion = Row.RowVersion }), "caller-token", "t", left.Token));
        left.IsCancellationRequested.Should().BeTrue();
        left = new CancellationTokenSource();
        var recorded = Answered<IpRenewalByHand.TrueOutcomeRecorded>(await ByHand().RecordTrueOutcomeAsync(
            Renewal, Body(OutcomeBody(stated.StatementId, Paid, Row.RowVersion)), "caller-token", "t", left.Token));

        left.IsCancellationRequested.Should().BeTrue();
        (stated.FollowsWithDailyCheck, recorded.FollowsWithDailyCheck).Should().Be((true, true));
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        _handLog.Entries.Count(e => e.Level == LogLevel.Error).Should().Be(2, "nothing else repeats a raise");
    }

    [Fact]
    public async Task TwoPeopleSettleAtOnce_OneAnswerIsWritten_AndTheOtherHearsThatItIsRecorded()
    {
        var statement = await AStatedMistake();
        var seen = Row.RowVersion;
        IResult? bens = null;
        _lease.OnAcquire = _ =>
        {
            // Ben's whole request, between Ann's record and Ann's lease.
            _lease.OnAcquire = null;
            _caller.Person = Ben;
            bens = SendTrueOutcome(statement, Paid, seen, reference: "bens-reference").GetAwaiter().GetResult();
            _caller.Person = Ann;
        };

        var anns = RefusalIn(await SendTrueOutcome(statement, Paid, seen));

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(bens!).AlreadyRecorded.Should().BeFalse();
        anns.Should().Be((409, IpErrorCodes.RenewalTrueOutcomeRecorded, "The true outcome of this period is already recorded: paid on 2026-05-01. The period was not changed."));
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ben);
        _engine.Raises.OfType<IpClosedByMistakeRaise>().Count(r => r.StatementId is not null).Should().Be(1);
    }

    [Theory]
    [InlineData("the lease is held", 503, IpRenewalDecisionRules.BusyCode)]
    [InlineData("the row moved", 409, IpErrorCodes.ChangeConflict)]
    public async Task ATrueOutcomeWhoseRowWriteWasRefused_LeavesTheMistakeStated_AndAnotherAnswerIsTaken(string why, int status, string code)
    {
        var statement = await AStatedMistake();
        HeldLease held = default;
        if (why == "the lease is held")
        {
            held = await HoldTheLease();
        }
        else
        {
            _lease.OnAcquire = _ =>
            {
                _lease.OnAcquire = null;
                Row.RowVersion = "9";
            };
        }

        var refusal = RefusalIn(await SendTrueOutcome(statement, Abandoned));

        (refusal.Status, refusal.Code).Should().Be((status, code));
        refusal.Detail.Should().EndWith(NotSettled).And.Contain("so the period was not changed").And.NotContainEquivalentOf("nothing was changed");
        if (why == "the lease is held")
            refusal.Detail.Should().Contain("Send the same request again to finish it.");
        (await StillInForce()).Should().ContainSingle();
        await held.ReleaseAsync();
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, OtherChannel)).Outcome.Should().Be(OtherChannel);
    }

    [Fact]
    public async Task ATrueOutcomeThatIsNotConfirmed_SaysSo_AndTheSameRequestFinishesIt()
    {
        var statement = await AStatedMistake();
        _beforeApply = () => throw new TimeoutException("scripted");

        var refusal = RefusalIn(await SendTrueOutcome(statement, Paid));

        (refusal.Status, refusal.Code).Should().Be((500, IpErrorCodes.RenewalCloseNotConfirmed));
        _beforeApply = null;
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid)).Outcome.Should().Be(Paid);
        _recordStore.Created.Should().HaveCount(3, "the close, the statement and one true outcome");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abandoned_WithALaterPeriod_IsRefused_WithTheReason_AndTheMistakeStaysStated(bool administrator)
    {
        var statement = await AStatedMistake();
        APeriodAfterIt();
        if (administrator)
            SomebodyChanged(statement);

        var text = await IsRefusedWithNothingWritten(
            () => administrator ? SendAdministratorsOutcome(statement, Abandoned) : SendTrueOutcome(statement, Abandoned), 409, IpErrorCodes.RenewalAbandonLaterPeriod);

        text.Should().Be("This right has a later renewal period, so this one cannot be recorded as abandoned and the period was not changed. Its Task stays open.");
        (await StillInForce()).Should().ContainSingle();
    }

    [Fact]
    public async Task ARowThatWasCreatedAgain_HasNoStatement_AndTheOldOneIsNotAnswered()
    {
        var statement = await AStatedMistake();
        CreateTheRowAgain();
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);

        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 409, IpRenewalDecisionRules.RecordOfEarlierRowCode);
    }

    /// <summary>The same when the old statement's record is not trusted: neither route takes an answer to it, and the new row has no statement. Its own mistake can
    /// be stated and settled.</summary>
    [Fact]
    public async Task ARowThatWasCreatedAgain_IsNotHeldByAnOldStatementThatIsNotTrusted()
    {
        var statement = await AStatedMistake();
        SomebodyChanged(statement);
        CreateTheRowAgain();
        await AClosedPeriod();

        (await ShownNow()).Stated.Should().BeNull();
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 409, IpRenewalDecisionRules.RecordOfEarlierRowCode);
        await IsRefusedWithNothingWritten(() => SendAdministratorsOutcome(statement, Paid), 409, IpRenewalDecisionRules.RecordOfEarlierRowCode);

        var again = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        again.Should().NotBe(statement);
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(again, Paid)).Outcome.Should().Be(Paid);
        (await StillInForce()).Should().BeEmpty();
    }

    [Fact]
    public async Task AnswersThatDoNotAgree_HaveAMessageOfTheirOwn()
    {
        var statement = await AStatedMistake();
        await SendTrueOutcome(statement, Paid);
        // A second answer of the very second the row holds.
        var held = (IpTrueOutcomeFacts)IpPeriodCloseRecords.StatedFactsOf(_recordStore.Created[^1])!;
        RecordedByTheWriter(held with { PaidOn = held.PaidOn!.Value.AddDays(-1), RecordedBy = Ben });

        (await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 409, IpRenewalDecisionRules.StatementAnswersDifferCode))
            .Should().Contain("do not agree").And.Contain("Ask an administrator");
    }

    [Fact]
    public async Task PayThenCloseThenMistakeThenAbandonedThenPayAgain_IsTakenStepByStep()
    {
        await Decide(IpRenewalDecisionKey.Pay);
        var statement = await AStatedMistake();
        (await Decide(IpRenewalDecisionKey.Hold)).Outcome.Should().Be(IpRenewalWriteOutcome.Refused, "a closed period takes no decision");

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Abandoned));
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        _time.Advance(TimeSpan.FromMinutes(5));

        (await Decide(IpRenewalDecisionKey.Pay, at: _time.GetUtcNow())).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        IpFactCodes.IsOpenOutcome(Option(Row, "sprk_outcome")).Should().BeTrue("the period is open again");
        (await StillInForce()).Should().BeEmpty();

        // And it can be closed by hand again, with a record of its own.
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).AlreadyRecorded.Should().BeFalse();
    }

    [Fact]
    public async Task W5_RefusesAPaidDateInTheFuture_ByTheRuleOfAReinstatement()
    {
        var statement = await ClosedByMistake();
        var tomorrow = new DateOnly(2026, 5, 4);

        await IsRefused(() => Settle(Answer(statement, Paid, paidOn: tomorrow)), IpRenewalDecisionRules.PaidDateInFutureCode);

        // Two hours later it is that date at UTC+14.
        _time.Advance(TimeSpan.FromHours(2));
        (await Settle(Answer(statement, Paid, paidOn: tomorrow))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    // ── A statement that is not trusted ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("changed by a person", Paid)]
    [InlineData("changed by a person", OtherChannel)]
    [InlineData("changed by a person", Abandoned)]
    [InlineData("facts that cannot be read", OtherChannel)]
    [InlineData("facts that say another outcome", Paid)]
    public async Task AnAdministrator_SettlesAStatementThatIsNotTrusted_WhichStaysAsItIs(string damage, string truth)
    {
        var statement = await AStatedMistake();
        var record = _records[statement];
        switch (damage)
        {
            case "facts that cannot be read": record["sprk_factsnapshot"] = record.GetAttributeValue<string>("sprk_factsnapshot").Replace("rowCreatedOn", "gone"); break;
            case "facts that say another outcome": record["sprk_factsnapshot"] = record.GetAttributeValue<string>("sprk_factsnapshot").Replace(OtherChannel, NotPayable); break;
            default: SomebodyChanged(statement); break;
        }

        var before = Copy(record);
        var why = (await StillInForce()).Should().ContainSingle().Subject.NotTrustedCode;
        _caller.Person = Ben;
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, truth), 500, IpErrorCodes.RenewalMistakeNotTrusted);

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, truth, "2")).Should().Be(
            new IpRenewalByHand.TrueOutcomeRecorded(Renewal, truth, AlreadyRecorded: false, FollowUp: null));

        IpRenewalDecisionKey.OutcomeText(Option(Row, "sprk_outcome")).Should().Be(truth);
        var answer = _recordStore.Created[^1];
        ((IpTrueOutcomeFacts)IpPeriodCloseRecords.StatedFactsOf(answer)!).StatementNotTrustedCode.Should().Be(why);
        answer.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Ben);
        _records[statement].Attributes.Should().BeEquivalentTo(before.Attributes);
        // Settled, and never as a trusted statement: its own record is still the damaged one, so what it names as the mistake is not told.
        var statements = await StatementsNow();
        (statements.InForce.Count, statements.Settled.Count).Should().Be((0, 0));
        statements.SettledNotTrusted.Should().Equal(new IpSettledMistake(Right, statement, Renewal, null, 4)
        {
            TrueOutcome = truth,
            AnswerId = answer.Id,
            SettledOn = Row.GetAttributeValue<DateTime>("sprk_decidedon"),
            NotTrustedCode = why,
            NotTrustedId = statement,
        });
        LastMistakeRaise().StatementId.Should().Be(statement);

        // The same request again; and somebody else's.
        var (raises, records) = (_engine.Raises.Count, _recordStore.Created.Count);
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, truth, "2")).AlreadyRecorded.Should().BeTrue();
        (_engine.Raises.Count, _recordStore.Created.Count).Should().Be((raises + 1, records));
        _caller.Person = Ann;
        await IsRefusedWithNothingWritten(() => SendAdministratorsOutcome(statement, truth), 409, IpErrorCodes.RenewalTrueOutcomeRecorded);
    }

    [Theory]
    [InlineData("it is trusted", 409, IpErrorCodes.RenewalMistakeTrusted)]
    [InlineData("the row was decided again", 500, IpErrorCodes.RenewalMistakeNotTrusted)]
    [InlineData("the row has another outcome", 500, IpErrorCodes.RenewalMistakeNotTrusted)]
    [InlineData("the right is closed", 409, IpErrorCodes.RenewalPeriodNotOpen)]
    [InlineData("another version", 409, IpErrorCodes.ChangeConflict)]
    [InlineData("the statements are not read", 503, IpErrorCodes.RenewalMistakeUnreadable)]
    public async Task TheAdministratorsWay_IsRefused(string why, int status, string code)
    {
        var statement = await AStatedMistake();
        if (why != "it is trusted")
            SomebodyChanged(statement);
        switch (why)
        {
            case "the row was decided again": Row["sprk_decidedon"] = _time.GetUtcNow().UtcDateTime; break;
            case "the row has another outcome": Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid); break;
            case "the right is closed": CloseRight("SOLD"); break;
            case "the statements are not read":
                _records[statement]["modifiedby"] = new EntityReference("systemuser", Me);
                _bffLookUpFault = new TimeoutException("scripted");
                break;
        }

        await IsRefusedWithNothingWritten(() => SendAdministratorsOutcome(statement, Paid, why == "another version" ? "99" : null), status, code);
    }

    /// <summary>A statement's record that the right's own query does not find, because of who wrote it or of the right it names: every way in sees it at the id
    /// computed from the row. The period is not settled, nobody states it again, and an administrator settles it.</summary>
    [Theory]
    [InlineData("written by another identity", IpPeriodCloseRecords.NotTheWriterCode)]
    [InlineData("written on behalf of somebody", IpPeriodCloseRecords.OnBehalfCode)]
    [InlineData("that names another right", IpPeriodCloseRecords.OtherRightCode)]
    public async Task AStatementsRecord_FoundOnlyAtItsId_CountsAsInForceOnEveryWay(string how, string why)
    {
        var statement = await AStatedMistake();
        var record = _records[statement];
        switch (how)
        {
            case "written by another identity": record["createdby"] = new EntityReference("systemuser", Person); break;
            case "written on behalf of somebody": record["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            default: record["sprk_regardingipright"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
        }

        var shown = await ShownNow();
        (shown.Stated!.StatementId, shown.Stated.Trusted, shown.StatementRefusal!.Code).Should().Be((statement, false, IpErrorCodes.RenewalMistakeAlreadyStated));
        Reasons(shown).Should().Contain(Paid, IpErrorCodes.RenewalMistakeNotTrusted);
        (await LapsedPeriodShown()).Should().Be(4, "it counts as not settled");
        await IsRefusedWithNothingWritten(() => SendStatement(), 500, IpErrorCodes.RenewalMistakeNotTrusted);
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 500, IpErrorCodes.RenewalMistakeNotTrusted);

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, Paid, "2")).AlreadyRecorded.Should().BeFalse();

        ((IpTrueOutcomeFacts)IpPeriodCloseRecords.StatedFactsOf(_recordStore.Created[^1])!).StatementNotTrustedCode.Should().Be(why);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        (await ShownNow()).Stated.Should().BeNull();
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, Paid, "2")).AlreadyRecorded.Should().BeTrue();
    }

    /// <summary>The same three kinds once an administrator settled them: the row no longer gives the statement's id, and its true outcome names it. Every reader says
    /// that the period is settled: the form, the reinstatement, the same request again and another person's.</summary>
    [Theory]
    [InlineData("written by another identity", IpPeriodCloseRecords.NotTheWriterCode, Paid, null)]
    [InlineData("written on behalf of somebody", IpPeriodCloseRecords.OnBehalfCode, OtherChannel, null)]
    [InlineData("that names another right", IpPeriodCloseRecords.OtherRightCode, Paid, null)]
    [InlineData("that names another right", IpPeriodCloseRecords.OtherRightCode, Abandoned, 4)]
    public async Task AStatementsRecord_FoundOnlyByItsTrueOutcome_IsSettledOnEveryWay(string how, string why, string truth, int? lapsedAfter)
    {
        var statement = await AStatedMistake();
        var record = _records[statement];
        switch (how)
        {
            case "written by another identity": record["createdby"] = new EntityReference("systemuser", Person); break;
            case "written on behalf of somebody": record["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            default: record["sprk_regardingipright"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
        }

        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, truth, "2")).AlreadyRecorded.Should().BeFalse();
        LastMistakeRaise().StatementId.Should().Be(statement);

        var statements = await StatementsNow();
        (statements.InForce.Count, statements.Settled.Count, statements.Clashes.Count, statements.OfEarlierRows.Count).Should().Be((0, 0, 0, 0));
        statements.SettledNotTrusted.Should().Equal(new IpSettledMistake(Right, statement, Renewal, null, 4)
        {
            TrueOutcome = truth,
            AnswerId = _recordStore.Created[^1].Id,
            SettledOn = Row.GetAttributeValue<DateTime>("sprk_decidedon"),
            NotTrustedCode = why,
            NotTrustedId = statement,
        });
        (await ShownNow()).Stated.Should().BeNull();
        (await LapsedPeriodShown()).Should().Be(lapsedAfter);

        var raises = _engine.Raises.Count;
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, truth, "2")).AlreadyRecorded.Should().BeTrue();
        _engine.Raises.Count.Should().Be(raises + 1);
        _caller.Person = Ben;
        await IsRefusedWithNothingWritten(() => SendAdministratorsOutcome(statement, truth), 409, IpErrorCodes.RenewalTrueOutcomeRecorded);
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, truth), 409, IpErrorCodes.RenewalTrueOutcomeRecorded);
    }

    /// <summary>The statement's record is not there any more: the period stays settled with its true outcome.</summary>
    [Fact]
    public async Task ASettledStatementThatIsNotThere_StaysSettled()
    {
        var statement = await AStatedMistake();
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid));
        TakeWhatWasRecorded();
        _records.Remove(statement);
        _recordStore.Created.RemoveAll(r => r.Id == statement);

        var statements = await StatementsNow();
        (statements.InForce.Count, statements.Settled.Count).Should().Be((0, 0));
        var settled = statements.SettledNotTrusted.Should().ContainSingle().Subject;
        (settled.StatementId, settled.TrueOutcome, settled.NotTrustedCode).Should().Be((statement, Paid, IpClosedByMistakeReader.StatementNotFoundCode));
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid)).AlreadyRecorded.Should().BeTrue();
        _caller.Person = Ben;
        await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 409, IpErrorCodes.RenewalTrueOutcomeRecorded);
    }

    /// <summary>A known limit: the statement is not trusted, and neither is the record of its true outcome. An administrator is not sent to an administrator.</summary>
    [Fact]
    public async Task AStatementAndItsAnswerThatAreBothNotTrusted_HaveATextForAnAdministratorOfTheirOwn()
    {
        var statement = await AStatedMistake();
        SomebodyChanged(statement);
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendAdministratorsOutcome(statement, Paid));
        TakeWhatWasRecorded();
        SomebodyChanged(_recordStore.Created[^1].Id);
        (await StillInForce()).Should().ContainSingle();

        var toAnAdministrator = await IsRefusedWithNothingWritten(() => SendAdministratorsOutcome(statement, Paid), 500, IpErrorCodes.RenewalMistakeNotTrusted);
        var toAnyoneElse = await IsRefusedWithNothingWritten(() => SendTrueOutcome(statement, Paid), 500, IpErrorCodes.RenewalMistakeNotTrusted);

        toAnAdministrator.Should().Contain("was not changed").And.Contain("Contact support").And.NotContainEquivalentOf("administrator");
        toAnyoneElse.Should().Contain("Ask an IP administrator");
    }

    [Theory]
    [InlineData("trusted again", 409, IpErrorCodes.RenewalMistakeTrusted)]
    [InlineData("not trusted for another reason", 409, IpErrorCodes.ChangeConflict)]
    [InlineData("not to be checked", 500, IpErrorCodes.RenewalCloseNotConfirmed)]
    public async Task AStatementThatChangesBetweenTheRecordAndTheLease_IsNotSettledByIt(string becomes, int status, string code)
    {
        var statement = await AStatedMistake();
        SomebodyChanged(statement);
        var writes = _transactions.Count;
        _lease.OnAcquire = _ =>
        {
            _lease.OnAcquire = null;
            var record = _records[statement];
            switch (becomes)
            {
                case "trusted again": record["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser); break;
                case "not trusted for another reason": record["sprk_factsnapshot"] = "{}"; break;
                default:
                    record["modifiedby"] = new EntityReference("systemuser", Me);
                    _bffLookUpFault = new TimeoutException("scripted");
                    break;
            }
        };

        var refusal = RefusalIn(await SendAdministratorsOutcome(statement, Paid));

        (refusal.Status, refusal.Code).Should().Be((status, code), refusal.Detail);
        _transactions.Should().HaveCount(writes);
        _bffLookUpFault = null;
        (await StillInForce()).Should().ContainSingle();
    }

    [Fact]
    public async Task TheTwoEntriesOfW5_NeverTakeEachOthersRecord()
    {
        var statement = await AStatedMistake();
        SomebodyChanged(statement);
        var row = IpRenewalDecisionWriter.RowOf(Row);
        var ordinary = new IpTrueOutcomeFacts(
            Renewal, Right, null, 4, statement, OtherChannel, null, null, Ann, IpPeriodCloseRecords.HashOf(Why))
        { DecidedOnToWrite = IpRenewalDecisionKey.NextDecidedOn(_time.GetUtcNow().UtcDateTime, row.DecidedOn) };
        var administrators = ordinary with { StatementNotTrustedCode = IpPeriodCloseRecords.ChangedCode };
        administrators.RecordId.Should().NotBe(ordinary.RecordId);
        RecordedByTheWriter(ordinary);
        RecordedByTheWriter(administrators);
        var writer = OverTheStoredRecords().Writer;

        var viaOrdinary = await writer.RecordCorrectedOutcomeAsync(
            IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, statement, administrators.RecordId, Why, Row.RowVersion), MayWrite, default);
        var viaAdministrators = await writer.RecordOutcomeOfUntrustedStatementAsync(
            IpRenewalDecisionInput.ForUntrustedStatement(Renewal, OtherChannel, statement, ordinary.RecordId, Why, Row.RowVersion), MayWrite, default);
        var ofTheOrdinaryKind = await writer.RecordCorrectedOutcomeAsync(
            IpRenewalDecisionInput.ForCorrection(Renewal, OtherChannel, statement, ordinary.RecordId, Why, Row.RowVersion), MayWrite, default);

        viaOrdinary.Code.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        viaAdministrators.Code.Should().Be(IpRenewalDecisionRules.DecisionRecordInvalidCode);
        ofTheOrdinaryKind.Code.Should().Be(IpRenewalDecisionRules.StatementNotTrustedCode);
    }

    /// <summary>A record of <paramref name="facts"/> as the Ontology writer creates one.</summary>
    private void RecordedByTheWriter(IpTrueOutcomeFacts facts)
    {
        var writer = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        var record = IpPeriodCloseSamples.Record(facts, facts.RecordedBy);
        record["createdby"] = record["modifiedby"] = writer;
        _records[record.Id] = record;
    }

    // ── What the form shows ───────────────────────────────────────────────────────────────────────────────────────────

    private async Task<IpRenewalByHand.MistakePreview> ShownNow()
    {
        var (records, writes, raises) = (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count);
        var shown = Answered<IpRenewalByHand.MistakePreview>(await ByHand().PreviewMistakeAsync(Renewal, "caller-token", "t", default));
        (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count).Should().Be((records, writes, raises));
        return shown;
    }

    private static Dictionary<string, string?> Reasons(IpRenewalByHand.MistakePreview shown) => shown.Answers.ToDictionary(a => a.Outcome, a => a.Refusal?.Code);

    [Fact]
    public async Task ThePreview_ShowsTheMistakeAndWhatCanBeRecorded_AtEachStep()
    {
        ByHand();
        var open = await ShownNow();
        (open.Outcome, open.Stated, open.StatementRefusal!.Code).Should().Be(("NONE", null, IpErrorCodes.RenewalMistakeNotApplicable));
        Reasons(open).Values.Should().OnlyContain(c => c == IpErrorCodes.RenewalMistakeNotStated || c == IpErrorCodes.RenewalCloseNotAvailable);

        await AClosedPeriod();
        (await ShownNow()).StatementRefusal.Should().BeNull("the mistake can be stated");

        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        var stated = await ShownNow();
        stated.Stated.Should().Be(new IpRenewalByHand.StatedMistake(statement, _time.GetUtcNow().UtcDateTime, Trusted: true));
        (stated.Period, stated.DueDate, stated.LastPayableDate, stated.Outcome, stated.PaidOn, stated.RowVersion, stated.StatementRefusal!.Code)
            .Should().Be((4, "2026-06-01", "2026-12-01", OtherChannel, null, Row.RowVersion, IpErrorCodes.RenewalMistakeAlreadyStated));
        Reasons(stated).Should().Contain(Paid, null).And.Contain(OtherChannel, null).And.Contain(Abandoned, null);

        APeriodAfterIt();
        Reasons(await ShownNow()).Should().Contain(Abandoned, IpErrorCodes.RenewalAbandonLaterPeriod).And.Contain(Paid, null);

        SomebodyChanged(statement);
        var damaged = await ShownNow();
        damaged.Stated!.Trusted.Should().BeFalse();
        Reasons(damaged).Should().Contain(Paid, IpErrorCodes.RenewalMistakeNotTrusted);
        await SendAdministratorsOutcome(statement, Paid);
        var settled = await ShownNow();
        (settled.Stated, settled.Outcome, settled.PaidOn).Should().Be((null, Paid, "2026-05-01"));
    }
}
