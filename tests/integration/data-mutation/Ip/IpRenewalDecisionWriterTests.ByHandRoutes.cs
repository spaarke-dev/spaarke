using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S5): what the route does for a person, over the real availability, Decision Record writer, W5 and
/// reader of statements. Doubles: Dataverse, the caller's rights, and the rules engine.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid TaskBeingClosed = Guid.Parse("06400000-0000-4000-8000-0000000000f1");
    private const string TaskName = "Pay the fee, taskname-zzyx";

    private readonly RecordingGateway _engine = new();
    private readonly CallerDouble _caller = new();
    private readonly InProgressDouble _closing = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalByHand> _handLog = new();
    private readonly IConfigurationRoot _configuration =
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [IpRenewalsOptions.EnabledKey] = "true" }).Build();
    private readonly IpRenewalCloseAvailabilityTests.Metadata _columns = new();

    /// <summary>Every read of the application, and every other step of a request that a test looks at, in order.</summary>
    private readonly List<string> _steps = [];

    private DecisionRecordWriterTests.Harness _recordStore = null!;
    private DecisionRecordWriter? _recordWriter;

    /// <summary>The columns of each read of a renewal row, in order.</summary>
    private readonly List<IReadOnlyList<string>> _rowReads = [];

    /// <summary>Runs before each read of the application.</summary>
    private Action<QueryExpression>? _beforeRead;

    /// <summary>The routes' own class for one request. The record writer keeps its store between requests; what it creates is in Dataverse at once.</summary>
    private IpRenewalByHand ByHand()
    {
        if (_recordWriter is null)
        {
            _caller.OnRenewals.On(_entities);
            (_recordStore, _recordWriter) = DecisionRecordWriterIpPeriodCloseTests.World(right: Right, clock: _time);
            _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    _steps.Add($"read {q.EntityName}");
                    if (q.EntityName == IpRenewalPeriodWriter.Table)
                        _rowReads.Add([.. q.ColumnSet.Columns]);
                    _beforeRead?.Invoke(q);
                    TakeWhatWasRecorded();
                    if (q.EntityName == "systemuser" && q.Criteria.Conditions.Any(c => c.AttributeName == "systemuserid"))
                        return new EntityCollection([new Entity("systemuser", Ben) { ["fullname"] = "Ben Clark" }]);
                    if (q.EntityName is "role" or "fieldpermission" && _caller.OnRenewals.Secured.Count + _caller.OnRenewals.SecuredAbove.Count > 0)
                        return new EntityCollection();
                    return QueriedColumns.Of(q, Query(q));
                });
        }

        var (reinstatements, mistakes, writer) = OverTheStoredRecords();
        _caller.Steps = _engine.Steps = _closing.Steps = _steps;
        _engine.RowOutcome = () => Option(Row, "sprk_outcome");
        return new IpRenewalByHand(
            _entities.Object, _caller, IpRenewalCloseAvailabilityTests.Met(_engine, _configuration, _columns), _closing, _recordWriter, writer, reinstatements,
            mistakes, _engine, _handLog, _time);
    }

    /// <summary>The two readers and W5 on a server that knows the record writer and the BFF's own applications.</summary>
    private (IpReinstatementReader Reinstatements, IpClosedByMistakeReader Mistakes, IpRenewalDecisionWriter Writer) OverTheStoredRecords()
    {
        var reinstatements = new IpReinstatementReader(
            _entities.Object, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser), _bffApplications, NullLogger<IpReinstatementReader>.Instance);
        var mistakes = IpPeriodCloseSamples.MistakeReader(_entities.Object, reinstatements);
        var writer = new IpRenewalDecisionWriter(
            _entities.Object, _lease, _confirmation, _ => Task.FromResult(DecisionRecordWriterTests.WriterUser), _standingRecords.WriteAsync,
            _recordWriter!.WriteIpPeriodDecisionChangeAsync, _time, reinstatements, mistakes, _log, _bffApplications);
        return (reinstatements, mistakes, writer);
    }

    private void TakeWhatWasRecorded()
    {
        foreach (var created in _recordStore.Created.Where(c => !_records.ContainsKey(c.Id)))
        {
            // What Dataverse sets itself.
            created["createdby"] = created["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
            created["createdon"] = _time.GetUtcNow().UtcDateTime;
            _records[created.Id] = Copy(created);
        }
    }

    /// <summary>For the test that goes through the host's own registrations: this class's Dataverse, records, caller, engine and columns.</summary>
    internal sealed record World(
        IGenericEntityService Entities, CallerDouble Caller, DecisionRecordWriter Records, RecordingGateway Engine, IIpRenewalCloseInProgress InProgress,
        IpRenewalCloseAvailabilityTests.Metadata Columns, Guid RenewalId, Guid RightId, Func<Entity> Row, IReadOnlyList<Entity> Written, List<string> Steps,
        Action<Guid> LosesItsFacts);

    internal World ForAHost()
    {
        ByHand();
        var profiles = IpRenewalCloseAvailabilityTests.Profiles();
        _entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "role" || q.EntityName == "fieldpermission" || (q.EntityName == "systemuser" && q.Criteria.Conditions.Any(c => c.AttributeName == "applicationid"))),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => q.EntityName == "systemuser"
                ? Task.FromResult(new EntityCollection([new Entity("systemuser", Me)]))
                : profiles.RetrieveMultipleAsync(q, ct));
        _caller.Token = "test-token";
        return new(_entities.Object, _caller, _recordWriter!, _engine, _closing, _columns, Renewal, Right, () => Row, _recordStore.Created, _steps,
            record => _records[record]["sprk_factsnapshot"] = "{}");
    }

    private static JsonElement Body(object body) => JsonSerializer.SerializeToElement(body);

    private Task<IResult> SendPeriodClose(string outcome = OtherChannel, string reason = Why, string? seen = null, CancellationToken ct = default) =>
        ByHand().CloseAsync(Renewal, Body(new { outcome, reason, rowVersion = seen ?? Row.RowVersion }), "caller-token", "trace-close", ct);

    /// <summary>The refusal in <paramref name="result"/>: its status and code. Its text has none of what must not leave the server.</summary>
    private (int Status, string Code, string Detail) RefusalIn(IResult result)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        var code = problem.ProblemDetails.Extensions["errorCode"].Should().BeOfType<string>().Subject;
        problem.ProblemDetails.Extensions["reasonCode"].Should().Be(code);
        var detail = problem.ProblemDetails.Detail!;
        detail.Should().NotContainAny("ip_renewal", "sprk_", "secret-qwop", "scripted", "Exception", IpPeriodCloseSamples.Reference);
        _handLog.Messages.Concat(_log.Messages).Should().NotContain(
            m => m.Contains("secret-qwop") || m.Contains("scripted") || m.Contains(TaskName) || m.Contains(IpPeriodCloseSamples.Reference));
        return (problem.StatusCode, code, detail);
    }

    private static T Answered<T>(IResult result) => result.Should().BeOfType<Ok<T>>().Subject.Value!;

    /// <summary>Runs <paramref name="call"/>, expects this refusal, and that no record, no row and no raise came of it.</summary>
    private async Task<string> IsRefusedWithNothingWritten(Func<Task<IResult>> call, int status, string code)
    {
        ByHand();
        var (records, sent, raises) = (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count);

        var refusal = RefusalIn(await call());

        (refusal.Status, refusal.Code).Should().Be((status, code), refusal.Detail);
        (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count).Should().Be((records, sent, raises));
        return refusal.Detail;
    }

    // ── The close ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, OtherChannel)]
    [InlineData(IpRenewalDecisionKey.Pay, OtherChannel)]
    [InlineData(IpRenewalDecisionKey.Hold, OtherChannel)]
    [InlineData(null, NotPayable)]
    public async Task ThePersonsClose_IsRecordedThenWrittenThenRaised(string? decision, string outcome)
    {
        if (decision is not null)
            await Decide(decision, SecretReason);
        _records.Clear(); // the engine's record of that decision, by another writer than the one here
        var due = new DateOnly(2026, 6, 1);
        var (stored, kind) = outcome == NotPayable
            ? (IpFactCodes.OutcomeNotPayable, IpPeriodClosedRaise.NotPayableKind) : (IpFactCodes.OutcomePaidOtherChannel, IpPeriodClosedRaise.CompletedKind);

        var closed = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(outcome));

        closed.Should().Be(new IpRenewalByHand.PeriodClosed(Renewal, outcome, AlreadyRecorded: false, FollowUp: null, PaymentNotice: null));
        Option(Row, "sprk_outcome").Should().Be(stored);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ann);
        var record = _recordStore.Created.Should().ContainSingle().Subject;
        record.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Ann);
        record.GetAttributeValue<string>("sprk_reason").Should().Be(Why);
        var raise = _engine.Raises.Should().ContainSingle().Which.Should().BeOfType<IpPeriodClosedRaise>().Subject;
        (raise.Kind, raise.RenewalId, raise.RightId, raise.PeriodNumber, raise.BaseDate, raise.DecisionRecordId)
            .Should().Be((kind, Renewal, Right, 4, due, record.Id));
        _engine.RowWhenRaised.Should().Equal(stored);
        _handLog.Messages.Should().NotContain(m => m.Contains("secret-qwop"));
    }

    [Fact]
    public async Task TheCaller_ThenTheAvailability_ThenTheRow_InThisOrder()
    {
        await SendPeriodClose();

        _steps.Take(3).Should().Equal("who", $"read {IpRenewalPeriodWriter.Table}", $"rights sprk_iprights {Right:D}");
        _rowReads[0].Should().Equal(IpRenewalPeriodWriter.RightColumn);
        _steps.IndexOf("capabilities").Should().Be(3);
        _steps.FindIndex(4, s => s.StartsWith("read ", StringComparison.Ordinal)).Should().BeGreaterThan(3);
        _steps.IndexOf("in progress").Should().BeLessThan(_steps.IndexOf("raise"));
    }

    [Theory]
    [InlineData("no such renewal")]
    [InlineData("no Read")]
    [InlineData("no Write")]
    [InlineData("nothing at all")]
    public async Task WithoutAccess_TheAnswerIsTheOneForARenewalThatIsNotThere_WhateverTheAvailability(string why)
    {
        _caller.Rights = why switch
        {
            "no Read" => AccessRights.Write,
            "no Write" => AccessRights.Read,
            "no such renewal" => AccessRights.Read | AccessRights.Write,
            _ => AccessRights.None,
        };
        var renewal = Renewal;
        if (why == "no such renewal")
        {
            renewal = Guid.NewGuid();
            _caller.Rights = AccessRights.None; // Dataverse's answer about a right that is not there
        }

        var texts = new List<string>();
        foreach (var takes in new[] { true, false })
        {
            _engine.Capabilities = _engine.Capabilities with { TakesClosedByMistake = takes };
            _steps.Clear();
            texts.Add(await IsRefusedWithNothingWritten(
                () => ByHand().CloseAsync(renewal, Body(new { outcome = OtherChannel, reason = Why, rowVersion = "1" }), "caller-token", "t", default),
                404, IpErrorCodes.RecordNotFound));
            _steps.Should().Equal("who", $"read {IpRenewalPeriodWriter.Table}", $"rights sprk_iprights {(renewal == Renewal ? Right : renewal):D}");
        }

        texts.Should().OnlyContain(t => t == "The renewal was not found, or you may not use it.");
    }

    [Theory]
    [InlineData("the caller is not known", IpRenewalByHand.CallerUnknownCode)]
    [InlineData("the row is not read", IpRenewalByHand.RightNotReadCode)]
    [InlineData("the rights are not answered", IpRenewalByHand.RightsNotAnsweredCode)]
    public async Task AnAccessCheckThatFails_IsARetry_AndNeverAYes(string why, string logged)
    {
        switch (why)
        {
            case "the caller is not known": _caller.Person = null; break;
            case "the row is not read": _beforeRead = _ => throw new TimeoutException("scripted"); break;
            default: _caller.Rights = null; break;
        }

        await IsRefusedWithNothingWritten(() => SendPeriodClose(), 503, IpErrorCodes.RenewalAccessNotChecked);

        _handLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains(logged));
        _steps.Should().NotContain("capabilities");
    }

    [Theory]
    [InlineData("the engine", OtherChannel)]
    [InlineData("the switch", OtherChannel)]
    [InlineData("a column", OtherChannel)]
    [InlineData("the engine for Not payable", NotPayable)]
    public async Task ACloseThatIsNotAvailable_IsRefused_BeforeTheRowIsRead(string missing, string outcome)
    {
        switch (missing)
        {
            case "the engine": _engine.Capabilities = _engine.Capabilities with { TakesClosedByMistake = false }; break;
            case "the switch": _configuration[IpRenewalsOptions.EnabledKey] = "false"; break;
            case "a column": _columns.Answers["sprk_outcome"] = """[{"IsSecured":false}]"""; break;
            default: _engine.Capabilities = _engine.Capabilities with { TakesNotPayable = false }; break;
        }

        await IsRefusedWithNothingWritten(() => SendPeriodClose(outcome), 503, IpErrorCodes.RenewalCloseNotAvailable);

        _steps.Count(s => s.StartsWith("read ", StringComparison.Ordinal)).Should().Be(1, "only the row's right was read, for the access check");
        if (missing == "the engine for Not payable")
            Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).Outcome.Should().Be(OtherChannel, "the other answer is still taken");
    }

    public static TheoryData<string, object, string> CloseBodiesThatAreRefused => new()
    {
        { "no object", new[] { 1 }, IpErrorCodes.RenewalCloseInvalid },
        { "no reason", new { outcome = OtherChannel, rowVersion = "1" }, IpErrorCodes.RenewalCloseInvalid },
        { "no version", new { outcome = OtherChannel, reason = "r" }, IpErrorCodes.RenewalCloseInvalid },
        { "one more property", new { outcome = OtherChannel, reason = "r", rowVersion = "1", sprk_outcome = 1 }, IpErrorCodes.RenewalCloseInvalid },
        { "cancelled", new { outcome = "CANCELLED", reason = "r", rowVersion = "1" }, IpErrorCodes.RenewalCloseInvalid },
        { "not paid", new { outcome = "NOT_PAID", reason = "r", rowVersion = "1" }, IpErrorCodes.RenewalCloseInvalid },
        { "paid", new { outcome = Paid, reason = "r", rowVersion = "1" }, IpErrorCodes.RenewalCloseInvalid },
        { "an etag", new { outcome = OtherChannel, reason = "r", rowVersion = "W/\"1\"" }, IpErrorCodes.RenewalCloseInvalid },
        { "a version that is a number", new { outcome = OtherChannel, reason = "r", rowVersion = 1 }, IpErrorCodes.RenewalCloseInvalid },
        { "a blank reason", new { outcome = OtherChannel, reason = " \n", rowVersion = "1" }, IpErrorCodes.RenewalCloseReasonRequired },
        { "a reason that is too long", new { outcome = OtherChannel, reason = new string('r', 2001), rowVersion = "1" }, IpErrorCodes.RenewalCloseReasonRequired },
    };

    [Theory]
    [MemberData(nameof(CloseBodiesThatAreRefused))]
    public async Task ARequestThatIsNotAClose_IsRefused_BeforeAnythingIsAsked(string what, object body, string code)
    {
        await IsRefusedWithNothingWritten(() => ByHand().CloseAsync(Renewal, Body(body), "caller-token", "t", default), 400, code);
        _steps.Should().BeEmpty(what);
    }

    [Fact]
    public async Task APropertyNamedTwice_IsRefused()
    {
        using var body = JsonDocument.Parse($$"""{"outcome":"{{OtherChannel}}","reason":"r","rowVersion":"1","reason":"other"}""");
        await IsRefusedWithNothingWritten(() => ByHand().CloseAsync(Renewal, body.RootElement, "caller-token", "t", default), 400, IpErrorCodes.RenewalCloseInvalid);
    }

    [Theory]
    [InlineData("paid", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("closed by another person", IpErrorCodes.RenewalAlreadyClosed, 409)]
    [InlineData("abandoned", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("cancelled", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("not paid", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("the pipeline is lapsed", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("a reinstatement leaves it behind", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("the reinstatement is not trusted", IpRenewalPeriodRules.ReinstatementNotTrustedCode, 409)]
    [InlineData("the reinstatement is not read", IpRenewalPeriodRules.ReinstatementUnavailableCode, 503)]
    [InlineData("the row does not count", IpRenewalPeriodRules.HistoryUnreadableCode, 409)]
    [InlineData("the right is inactive", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("the right is closed", IpErrorCodes.RenewalPeriodNotOpen, 409)]
    [InlineData("another version", IpErrorCodes.ChangeConflict, 409)]
    [InlineData("no due date", IpErrorCodes.RenewalCloseNoDueDate, 409)]
    public async Task APeriodThatCannotBeClosed_IsRefused_BeforeARecordIsWritten(string why, string code, int status)
    {
        void Outcome(long value) => Row["sprk_outcome"] = new OptionSetValue((int)value);
        switch (why)
        {
            case "paid": Outcome(IpFactCodes.OutcomePaid); break;
            case "closed by another person": await ClosePeriod(by: Ben); break;
            case "abandoned": Outcome(IpFactCodes.OutcomeAbandoned); break;
            case "cancelled": Outcome(IpFactCodes.OutcomeCancelled); break;
            case "not paid": Outcome(IpFactCodes.OutcomeNotPaid); break;
            case "the pipeline is lapsed": Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineLapsed); break;
            case "a reinstatement leaves it behind": OfThisWriter(Reinstated(4)); break;
            case "the reinstatement is not trusted": IpReinstatementSamples.ChangedForAPerson(OfThisWriter(Reinstated(4))); break;
            case "the reinstatement is not read": _reinstatementFault = new TimeoutException("scripted"); break;
            case "the row does not count": Row["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "the right is inactive": _rights[Right]["statecode"] = new OptionSetValue(1); break;
            case "the right is closed": CloseRight("SOLD"); break;
            case "no due date": Row.Attributes.Remove("sprk_duedate"); break;
        }

        var text = await IsRefusedWithNothingWritten(() => SendPeriodClose(seen: why == "another version" ? "99" : null), status, code);

        if (why.StartsWith("the right is", StringComparison.Ordinal))
            text.Should().Contain("must be made active again first").And.Contain("reinstatement");
        _steps.Should().NotContain("raise");
    }

    /// <summary>The form and the close say the same, with the answer that a change of the decision has. A grace end on the due date fits.</summary>
    [Fact]
    public async Task AGraceEndBeforeTheDueDate_IsShownByTheForm_AndIsTheAnswerOfTheClose()
    {
        Row["sprk_graceperiodend"] = new DateTime(2026, 5, 31);

        var shown = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());

        shown.Refusal.Should().Be(new IpRenewalByHand.PreviewRefusal(IpRenewalDecisionRules.DatesDoNotFitCode, DatesText));
        (await IsRefusedWithNothingWritten(() => SendPeriodClose(), 409, IpRenewalDecisionRules.DatesDoNotFitCode)).Should().Be(DatesText);

        Row["sprk_graceperiodend"] = new DateTime(2026, 6, 1);
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).Outcome.Should().Be(OtherChannel);
    }

    private static Entity OfThisWriter(Entity record)
    {
        record["createdby"] = record["modifiedby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        return record;
    }

    [Fact]
    public async Task TheRenewalOfADesignItem_IsNotClosedByHand()
    {
        var item = Guid.NewGuid();
        var renewal = IpRenewalRowId.RowIdOf(Right, item, 4);
        var row = RowAt(renewal, Right, Me);
        row[IpRenewalPeriodWriter.DesignItemColumn] = new EntityReference("sprk_ipdesignitem", item);
        _renewals[renewal] = row;

        await IsRefusedWithNothingWritten(
            () => ByHand().CloseAsync(renewal, Body(new { outcome = OtherChannel, reason = Why, rowVersion = "1" }), "caller-token", "t", default),
            409, IpErrorCodes.RenewalCloseDesignItem);
    }

    /// <summary>A period closed while the engine's renewals are off is a warning in the log; an answer that is a fault is an error.</summary>
    [Theory]
    [InlineData("rules.ip_completion.switched_off", LogLevel.Warning, IpRenewalByHand.FollowUps.SwitchedOff)]
    [InlineData("ip_engine.scripted", LogLevel.Error, IpRenewalByHand.FollowUps.NotTaken)]
    public async Task ACloseTheEngineDidNotTake_IsLoggedAsAWarningOnlyWhileTheSwitchIsOff(string code, LogLevel level, string followUp)
    {
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, code);

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).FollowUp.Should().Be(followUp);

        _handLog.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning)
            .Which.Should().Match<(LogLevel Level, string Message)>(e => e.Level == level && e.Message.Contains(IpPeriodCloseRaise.FailedCode) && e.Message.Contains(code));
    }

    // ── A repeat, and two people ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheSameRequestAgain_RecordsNothing_AndRaisesTheSameCloseAgain()
    {
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Unavailable, "ip_engine.scripted");
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).Should().Be(
            new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: false, FollowUp: IpRenewalByHand.FollowUps.NotTaken, PaymentNotice: null), "the period is closed whatever the engine says");
        _handLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains(IpPeriodCloseRaise.FailedCode));
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "ip_engine.enqueued");
        _time.Advance(TimeSpan.FromMinutes(5));
        var version = Row.RowVersion;

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).Should().Be(
            new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: true, FollowUp: null, PaymentNotice: null));

        Row.RowVersion.Should().Be(version);
        _recordStore.Created.Should().ContainSingle();
        _engine.Raises.Cast<IpPeriodClosedRaise>().Select(r => r.RaiseKey).Distinct().Should().ContainSingle();
        _engine.Raises.Should().HaveCount(2);
    }

    /// <summary>A period that is stated as closed by mistake is not settled, so the engine is not told once more that it is.</summary>
    [Theory]
    [InlineData("trusted")]
    [InlineData("not trusted")]
    [InlineData("with facts that cannot be read")]
    [InlineData("under another right")]
    public async Task TheSameRequestAgain_WhileAMistakeIsStated_RaisesNothing(string statementIs)
    {
        await SendPeriodClose(seen: "1");
        _time.Advance(TimeSpan.FromMinutes(1));
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        TakeWhatWasRecorded();
        switch (statementIs)
        {
            case "not trusted": SomebodyChanged(statement); break;
            case "with facts that cannot be read": _records[statement]["sprk_factsnapshot"] = "{\"facts\":{\"mistakenOutcome\":7}}"; break;
            case "under another right": _records[statement]["sprk_regardingipright"] = new EntityReference("sprk_ipright", Guid.NewGuid()); break;
        }

        var (raises, records) = (_engine.Raises.Count, _recordStore.Created.Count);

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).Should().Be(
            new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: true, FollowUp: null, PaymentNotice: null));

        (_engine.Raises.Count, _recordStore.Created.Count).Should().Be((raises, records));
    }

    [Fact]
    public async Task TheSameRequestAgain_WhenTheStatementsAreNotRead_RaisesNothing_AndSaysThatTheRestIsNotConfirmed()
    {
        await SendPeriodClose(seen: "1");
        // Only the reader of statements reads all the rows of a right here.
        _beforeRead = q =>
        {
            if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0 && !RenewalRowRights.IsWhichRows(q))
                throw new TimeoutException("scripted");
        };

        var again = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1"));

        again.Should().Be(new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: true, FollowUp: IpRenewalByHand.FollowUps.NotConfirmed, PaymentNotice: null));
        again.FollowsWithDailyCheck.Should().BeTrue("something is left to say");
        _engine.Raises.Should().ContainSingle();

        _beforeRead = null;
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).FollowUp.Should().BeNull();
        _engine.Raises.Cast<IpPeriodClosedRaise>().Select(r => r.RaiseKey).Should().HaveCount(2).And.OnlyContain(k => k == ((IpPeriodClosedRaise)_engine.Raises[0]).RaiseKey);
    }

    /// <summary>The first request changed the period: a repeat that cannot look at it says only that the change is not confirmed.</summary>
    [Theory]
    [MemberData(nameof(RowWrites))]
    public async Task ARepeatThatMeetsAHeldLease_IsNotConfirmed_AndNeverSaysThatThePeriodWasNotChanged(string write)
    {
        var send = await ReadyToSend(write);
        (await send()).Should().NotBeOfType<ProblemHttpResult>();
        var raises = _engine.Raises.Count;
        var held = await HoldTheLease();

        IsNotConfirmed(RefusalIn(await send()));

        _engine.Raises.Should().HaveCount(raises);
        await held.ReleaseAsync();
        (await send()).Should().NotBeOfType<ProblemHttpResult>("the same request again is answered");
    }

    [Theory]
    [InlineData("another person")]
    [InlineData("another reason")]
    public async Task AClosedPeriod_IsNotClosedAgain_ByAnotherPersonOrWithAnotherReason(string other)
    {
        await SendPeriodClose();
        if (other == "another person")
            _caller.Person = Ben;

        await IsRefusedWithNothingWritten(
            () => SendPeriodClose(reason: other == "another reason" ? "something else" : Why), 409, IpErrorCodes.RenewalAlreadyClosed);
    }

    [Fact]
    public async Task ARecordOfTheCloseThatIsNotTrusted_IsNoRepeat_AndOneThatCannotBeCheckedIsARetry()
    {
        await SendPeriodClose(seen: "1");
        var record = _records[_recordStore.Created[0].Id];
        record["modifiedby"] = new EntityReference("systemuser", Me);
        _bffLookUpFault = new TimeoutException("scripted");
        await IsRefusedWithNothingWritten(() => SendPeriodClose(seen: "1"), 500, IpErrorCodes.CheckFailed);

        _bffLookUpFault = null;
        record["modifiedby"] = new EntityReference("systemuser", Person);
        await IsRefusedWithNothingWritten(() => SendPeriodClose(seen: "1"), 409, IpErrorCodes.RenewalAlreadyClosed);
    }

    [Fact]
    public async Task TwoPeopleAtOnce_GiveOneClose_AndTheOtherHearsThatTheRowChanged()
    {
        // Ben's close reaches the row after Ann's request has read it and before W5 takes the lease for it.
        var bens = false;
        _lease.OnAcquire = _ =>
        {
            if (bens)
                return;
            bens = true;
            Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaidOtherChannel);
            Row["sprk_decidedbyid"] = new EntityReference("systemuser", Ben);
            Row["sprk_decidedon"] = _time.GetUtcNow().UtcDateTime;
            Row.RowVersion = "2";
        };

        var refusal = RefusalIn(await SendPeriodClose(seen: "1"));

        (refusal.Status, refusal.Code).Should().Be((409, IpErrorCodes.ChangeConflict));
        refusal.Detail.Should().Contain("so the period was not changed");
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Ben);
        _engine.Raises.Should().BeEmpty("Ann's close was not written");
        await IsRefusedWithNothingWritten(() => SendPeriodClose(), 409, IpErrorCodes.RenewalAlreadyClosed);
    }

    // ── The row write that does not follow the record ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("the lease is held", 503, IpRenewalDecisionRules.BusyCode)]
    [InlineData("the lease is lost", 503, IpRenewalDecisionRules.LeaseLostCode)]
    [InlineData("the write fails", 500, IpErrorCodes.RenewalCloseNotConfirmed)]
    [InlineData("the row was created again", 409, IpRenewalDecisionRules.RecordOfEarlierRowCode)]
    public async Task ARecordWhoseRowWriteDidNotFollow_IsSaidSo_AndTheSameRequestFinishesIt(string why, int status, string code)
    {
        HeldLease held = default;
        switch (why)
        {
            case "the lease is held":
                held = await HoldTheLease();
                break;
            case "the lease is lost": _lease.LoseOnRenew = 1; break;
            case "the write fails": _beforeApply = () => throw new TimeoutException("scripted"); break;
            default:
                _lease.OnAcquire = _ =>
                {
                    _lease.OnAcquire = null;
                    CreateTheRowAgain();
                };
                break;
        }

        var refusal = RefusalIn(await SendPeriodClose(seen: "1"));

        (refusal.Status, refusal.Code).Should().Be((status, code), refusal.Detail);
        _recordStore.Created.Should().ContainSingle();
        _engine.Raises.Should().BeEmpty();
        Row.Contains("sprk_outcome").Should().BeFalse();
        refusal.Detail.Should().NotContainEquivalentOf("nothing was changed", "the Decision Record is there");
        if (why == "the write fails")
            refusal.Detail.Should().Contain("Send the same request again").And.NotContain("was not changed");
        else
            refusal.Detail.Should().Contain("so the period was not changed");
        if (why.StartsWith("the lease", StringComparison.Ordinal))
            refusal.Detail.Should().EndWith("Send the same request again to finish it.");

        _beforeApply = null;
        await held.ReleaseAsync();
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).Outcome.Should().Be(OtherChannel);
        _recordStore.Created.Should().HaveCount(why == "the row was created again" ? 2 : 1, "a row created again takes a record of its own");
        _engine.Raises.Should().ContainSingle();
    }

    // ── The update that reaches Dataverse twice, and somebody else's change at the write ──────────────────────────────

    /// <summary>The client library sends an update again that had landed: Dataverse answers the second one with a version mismatch, which our own write made.</summary>
    private void TheUpdateIsSentAgainAfterItLanded() => _beforeApply = () =>
    {
        _beforeApply = null;
        Apply(_transactions[^1]);
    };

    public static TheoryData<string> RowWrites => new() { "close", "true outcome", "administrator" };

    [Theory]
    [MemberData(nameof(RowWrites))]
    public async Task AWriteThatLanded_AndIsAnsweredWithAVersionMismatch_IsWritten_AndRaisedOnce(string write)
    {
        var send = await ReadyToSend(write);
        var (sent, raises) = (_transactions.Count, _engine.Raises.Count);
        TheUpdateIsSentAgainAfterItLanded();

        var answer = await send();

        if (write == "close")
            Answered<IpRenewalByHand.PeriodClosed>(answer).Outcome.Should().Be(OtherChannel);
        else
            Answered<IpRenewalByHand.TrueOutcomeRecorded>(answer).Outcome.Should().Be(Paid);
        Option(Row, "sprk_outcome").Should().Be(write == "close" ? IpFactCodes.OutcomePaidOtherChannel : IpFactCodes.OutcomePaid);
        _transactions.Should().HaveCount(sent + 1, "the row holds the record already");
        _engine.Raises.Should().HaveCount(raises + 1);
    }

    /// <summary>The version that the person saw is gone. The row still takes the answer, and it is not written: they did not see that version.</summary>
    [Theory]
    [MemberData(nameof(RowWrites))]
    public async Task AVersionMismatchThatSomebodyElseMade_IsChanged_AndIsNotWrittenOnAnUnseenVersion(string write)
    {
        var send = await ReadyToSend(write);
        var (sent, raises, before) = (_transactions.Count, _engine.Raises.Count, Copy(Row));
        _beforeApply = () => Row.RowVersion = "99";

        var refusal = RefusalIn(await send());

        (refusal.Status, refusal.Code).Should().Be((409, IpErrorCodes.ChangeConflict), refusal.Detail);
        refusal.Detail.Should().Contain("so the period was not changed");
        _transactions.Should().HaveCount(sent + 1);
        Row.Attributes.Should().BeEquivalentTo(before.Attributes);
        _engine.Raises.Should().HaveCount(raises);
    }

    [Theory]
    [MemberData(nameof(RowWrites))]
    public async Task AVersionMismatchWithoutAChange_IsTriedOnceMore_AndNotAgain(string write)
    {
        var send = await ReadyToSend(write);
        var (sent, raises) = (_transactions.Count, _engine.Raises.Count);
        _beforeApply = () => throw IpRenewalPeriodWriterTests.VersionMismatch(_transactions[^1], 0);

        RefusalIn(await send()).Code.Should().Be(IpErrorCodes.ChangeConflict);

        _transactions.Should().HaveCount(sent + 2);
        _engine.Raises.Should().HaveCount(raises);
    }

    // ── A Task's close and this one at once ───────────────────────────────────────────────────────────────────────────

    /// <summary>A Task of the period is closed as completed after this request looked at the row and before it has the lease: the period has the Task's
    /// outcome, and only that.</summary>
    [Fact]
    public async Task ATaskCloseThatIsFirst_IsThePeriodsOneOutcome_AndThisCloseIsChanged()
    {
        _confirmation.Known.Add((Task4, Right, 4));
        IpRenewalWriteResult? task = null;
        _lease.OnAcquire = _ =>
        {
            _lease.OnAcquire = null;
            task = Pay().GetAwaiter().GetResult();
        };

        var refusal = RefusalIn(await SendPeriodClose(seen: "1"));

        task!.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (refusal.Status, refusal.Code).Should().Be((409, IpErrorCodes.ChangeConflict));
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Should().BeNull("this close wrote nothing of its own");
        _transactions.Should().ContainSingle();
        _engine.Raises.Should().BeEmpty("the engine records the completion of its own Task");
        await IsRefusedWithNothingWritten(() => SendPeriodClose(), 409, IpErrorCodes.RenewalPeriodNotOpen);
    }

    /// <summary>The other order: the Task's close meets this one's lease, then its outcome. The period keeps the one outcome, and it can still be corrected.</summary>
    [Fact]
    public async Task ThisCloseThatIsFirst_IsThePeriodsOneOutcome_AndItCanStillBeCorrected()
    {
        _confirmation.Known.Add((Task4, Right, 4));
        IpRenewalWriteResult? during = null;
        _beforeApply = () =>
        {
            _beforeApply = null;
            during = Pay().GetAwaiter().GetResult();
        };

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(seen: "1")).AlreadyRecorded.Should().BeFalse();

        (during!.Outcome, during.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.BusyCode));
        var after = await Pay();
        (after.Outcome, after.Code).Should().Be((IpRenewalWriteOutcome.Refused, IpRenewalDecisionRules.DecisionClosedCode));
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaidOtherChannel);
        _transactions.Should().ContainSingle();

        _time.Advance(TimeSpan.FromMinutes(1));
        var statement = Answered<IpRenewalByHand.MistakeStated>(await SendStatement()).StatementId;
        Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(statement, Paid)).Outcome.Should().Be(Paid);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
    }

    /// <summary>A lease somebody else holds on the right.</summary>
    private readonly record struct HeldLease(LosableLease? Lease, string? Token)
    {
        internal Task ReleaseAsync() => Lease is null ? Task.CompletedTask : Lease.ReleaseAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), Token!, default);
    }

    private async Task<HeldLease> HoldTheLease() =>
        new(_lease, (await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(5), default)).Token);

    [Fact]
    public async Task ARecordThatIsNotWritten_ChangesNothing()
    {
        ByHand();
        _recordStore.LookupFault = new TimeoutException("scripted");

        await IsRefusedWithNothingWritten(() => SendPeriodClose(), 500, IpErrorCodes.CheckFailed);

        _handLog.Entries.Should().Contain(e => e.Level == LogLevel.Error && e.Message.Contains(DecisionRecordRefusalReason.IpPeriodCloseLookupFailed));
    }

    [Fact]
    public async Task APersonWhoLeavesThePage_StopsNeitherTheWriteNorTheRaise()
    {
        using var left = new CancellationTokenSource();
        _closing.OnAsked = left.Cancel; // after the last read, before the record
        TheRecordIsNeverGivenUp();

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(ct: left.Token));

        left.IsCancellationRequested.Should().BeTrue();
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaidOtherChannel);
        _engine.Raises.Should().ContainSingle();
    }

    /// <summary>The record writer is not handed anything that a person who leaves can cancel.</summary>
    private void TheRecordIsNeverGivenUp()
    {
        ByHand();
        _recordStore.QueryFault = (_, ct) => ct.CanBeCanceled ? new OperationCanceledException(ct) : null;
    }

    [Theory]
    [InlineData("rules.ip_completion.period_never_raised", "never_planned")]
    [InlineData("rules.ip_completion.period_ended_not_paid", "ended_not_paid")]
    public async Task AFinalRefusalOfTheEngine_IsSaid_AndNoRaiseIsCalledLost(string code, string followUp)
    {
        _engine.Outcome = new IpRaiseOutcome(IpRaiseOutcomeKind.Refused, code);

        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).Should().Be(
            new IpRenewalByHand.PeriodClosed(Renewal, OtherChannel, AlreadyRecorded: false, FollowUp: followUp, PaymentNotice: null));
        _handLog.Entries.Should().NotContain(e => e.Level >= LogLevel.Error);

        // Of a statement or a true outcome it is a refusal as any other: they ask for more than closing a Task.
        _time.Advance(TimeSpan.FromMinutes(1));
        var stated = Answered<IpRenewalByHand.MistakeStated>(await SendStatement());
        var recorded = Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(stated.StatementId, Paid));
        (stated.FollowUp, recorded.FollowUp).Should().Be((IpRenewalByHand.FollowUps.NotTaken, IpRenewalByHand.FollowUps.NotTaken));
    }

    [Theory]
    [InlineData("Enqueued", "ip_engine.enqueued", false, null)]
    [InlineData("AlreadyEnqueued", "ip_engine.already_enqueued", false, null)]
    [InlineData("Enqueued", "rules.ip_correction.not_in_force", false, null)]
    [InlineData("Enqueued", "rules.ip_correction.period_skipped", false, null)]
    [InlineData("AlreadyEnqueued", "rules.ip_correction.right_closed", false, null)]
    [InlineData("Enqueued", "rules.ip_completion.period_never_raised", false, null)]
    [InlineData("Enqueued", "rules.ip_completion.switched_off", false, "switched_off")]
    [InlineData("AlreadyEnqueued", "rules.ip_completion.switched_off", false, "switched_off")]
    [InlineData("Unavailable", "rules.ip_completion.switched_off", false, "switched_off")]
    [InlineData("Enqueued", "rules.ip_correction.task_closed", false, "task_closed")]
    [InlineData("AlreadyEnqueued", "rules.ip_correction.task_closed", false, "task_closed")]
    [InlineData("Refused", "rules.ip_correction.task_closed", false, "not_taken")]
    [InlineData("Enqueued", "ip_engine.enqueued", true, "unassigned")]
    [InlineData("Refused", "ip_engine.refused", true, "not_taken")]
    [InlineData("Enqueued", "rules.ip_correction.something_new", false, "not_taken")]
    [InlineData("AlreadyEnqueued", "", false, "not_taken")]
    [InlineData("Unavailable", "ip_engine.enqueued", false, "not_taken")]
    [InlineData("NoEngine", IpRaiseOutcome.NoEngineCode, false, "not_taken")]
    public async Task TheFollowUp_IsReadFromTheEnginesAnswerAndItsCode_OnEveryRoute(string kind, string code, bool unassigned, string? followUp)
    {
        _engine.Outcome = new IpRaiseOutcome(Enum.Parse<IpRaiseOutcomeKind>(kind), code) { IsUnassigned = unassigned };

        var closed = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose());
        _time.Advance(TimeSpan.FromMinutes(1));
        var stated = Answered<IpRenewalByHand.MistakeStated>(await SendStatement());
        var recorded = Answered<IpRenewalByHand.TrueOutcomeRecorded>(await SendTrueOutcome(stated.StatementId, Paid));

        new[] { closed.FollowUp, stated.FollowUp, recorded.FollowUp }.Should().OnlyContain(f => f == followUp);
        new[] { closed.FollowsWithDailyCheck, stated.FollowsWithDailyCheck, recorded.FollowsWithDailyCheck }.Should().OnlyContain(f => f == (followUp != null));
    }

    // ── A Task that somebody is closing ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AccessRights.Read, true)]
    [InlineData(AccessRights.Write, false)]
    [InlineData(AccessRights.None, false)]
    [InlineData(null, false)]
    public async Task ATaskBeingClosed_StopsTheClose_AndIsNamedOnlyToACallerWhoMayReadIt(AccessRights? onTheTask, bool named)
    {
        _closing.Answer = new IpRenewalCloseInProgressAnswer.InProgress(TaskBeingClosed, TaskName, Ben, new DateTimeOffset(2026, 5, 2, 23, 0, 0, TimeSpan.Zero));
        _caller.OnTasks = onTheTask;

        var text = await IsRefusedWithNothingWritten(() => SendPeriodClose(), 409, IpErrorCodes.RenewalTaskCloseInProgress);

        text.Should().Be(named
            ? $"The close of the Task '{TaskName}' was started by Ben Clark on 2026-05-02 and is not finished, so the period was not changed. Finish closing that Task first."
            : "A close of this period was started and is not finished. Try again later.");
        _steps.Should().Contain($"rights sprk_events {TaskBeingClosed:D}");
        _steps.Contains("read systemuser").Should().Be(named, "the person is looked up only for a caller who may read the Task");
        _handLog.Messages.Should().Contain(m => m.Contains(TaskBeingClosed.ToString("D"))).And.NotContain(m => m.Contains("Ben Clark"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhetherATaskIsBeingClosed_ThatCannotBeTold_IsARetry(bool fault)
    {
        _closing.Answer = fault ? null : new IpRenewalCloseInProgressAnswer.Unavailable();

        await IsRefusedWithNothingWritten(() => SendPeriodClose(), 503, IpErrorCodes.RenewalTasksUnreadable);
    }

    // ── The preview ───────────────────────────────────────────────────────────────────────────────────────────────────

    private Task<IResult> Preview() => ByHand().PreviewCloseAsync(Renewal, "caller-token", "t", default);

    [Fact]
    public async Task ThePreview_ShowsThePeriodAndEachAnswer_ToACallerWhoMayOnlyRead_AndWritesNothing()
    {
        _caller.Rights = AccessRights.Read;
        var shown = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());

        shown.Should().BeEquivalentTo(new IpRenewalByHand.PeriodClosePreview(4, "2026-06-01", "2026-12-01", "NONE", "1",
            [new(OtherChannel, true), new(NotPayable, true)], null, true, null));
        (_recordStore.Created.Count, _transactions.Count, _engine.Raises.Count).Should().Be((0, 0, 0));
    }

    [Fact]
    public async Task ThePreview_SaysWhatStandsInTheWay_AsTheCloseWould()
    {
        _closing.Answer = new IpRenewalCloseInProgressAnswer.InProgress(TaskBeingClosed, TaskName, Ben, DateTimeOffset.UnixEpoch);
        _caller.OnTasks = AccessRights.None;
        Answered<IpRenewalByHand.PeriodClosePreview>(await Preview()).Refusal!.Code.Should().Be(IpErrorCodes.RenewalTaskCloseInProgress);

        _closing.Answer = new IpRenewalCloseInProgressAnswer.Unavailable();
        await IsRefusedWithNothingWritten(Preview, 503, IpErrorCodes.RenewalTasksUnreadable);

        _closing.Answer = new IpRenewalCloseInProgressAnswer.None();
        await SendPeriodClose();
        var closed = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());
        (closed.Outcome, closed.Refusal!.Code).Should().Be((OtherChannel, IpErrorCodes.RenewalAlreadyClosed));
    }

    [Fact]
    public async Task ThePreview_WithoutReadOrWithoutAnAvailableAnswer_SaysNothingOfThePeriod()
    {
        _engine.Capabilities = default;
        await IsRefusedWithNothingWritten(Preview, 503, IpErrorCodes.RenewalCloseNotAvailable);
        _steps.Count(s => s.StartsWith("read ", StringComparison.Ordinal)).Should().Be(1);

        _caller.Rights = AccessRights.Write;
        await IsRefusedWithNothingWritten(Preview, 404, IpErrorCodes.RecordNotFound);
    }

    // ── A payment under way ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The period's decision is Pay, and its pipeline is at <paramref name="step"/>.</summary>
    private async Task APaymentAt(long? step)
    {
        await Decide(IpRenewalDecisionKey.Pay);
        _records.Clear(); // the engine's record of that decision, by another writer than the one here
        Row["sprk_pipeline"] = step is { } value ? new OptionSetValue((int)value) : null;
        _log.Entries.Clear();
    }

    [Theory]
    [InlineData(OtherChannel, IpRenewalDecisionRules.PipelineReminderSent, "REMINDER_SENT")]
    [InlineData(NotPayable, IpRenewalDecisionRules.PipelinePaidAwaitingReceipt, "PAID_AWAITING_RECEIPT")]
    [InlineData(OtherChannel, null, "NOT_STATED")]
    public async Task APeriodWithAPaymentUnderWay_IsClosed_AndThePreviewTheAnswerARepeatAndTheRecordSayIt(string outcome, long? step, string stated)
    {
        await APaymentAt(step);
        var seen = Row.RowVersion;

        var shown = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());
        (shown.PaymentNotice, shown.Refusal).Should().Be(("A payment for this period is under way. Closing the period does not stop that payment.", null));
        var first = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(outcome, seen: seen));
        Option(Row, "sprk_pipeline").Should().BeNull();
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        var again = Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose(outcome, seen: seen));

        first.Should().Be(new IpRenewalByHand.PeriodClosed(Renewal, outcome, AlreadyRecorded: false, FollowUp: null,
            "A payment for this period was under way. Closing the period did not stop it."));
        again.Should().Be(first with { AlreadyRecorded = true }, "the record says it, the row no longer does");
        IpPeriodCloseRecords.StatedFactsOf(_recordStore.Created.Should().ContainSingle().Subject).Should().BeOfType<IpPeriodCloseFacts>()
            .Which.PriorPaymentStep.Should().Be(stated);
        _log.Entries.Count(e => e.Message.Contains(IpRenewalDecisionRules.PaymentStepMissingCode)).Should().Be(step is null ? 1 : 0);
        _log.Messages.Concat(_handLog.Messages).Should().NotContain(m => m.Contains("secret-qwop"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(IpRenewalDecisionKey.Pay)]
    [InlineData(IpRenewalDecisionKey.Hold)]
    public async Task WithoutAPaymentUnderWay_NothingIsSaidOfOne_AndTheRecordHasNoFactOfIt(string? decision)
    {
        if (decision is not null)
            await Decide(decision, SecretReason);
        _records.Clear();

        Answered<IpRenewalByHand.PeriodClosePreview>(await Preview()).PaymentNotice.Should().BeNull();
        Answered<IpRenewalByHand.PeriodClosed>(await SendPeriodClose()).PaymentNotice.Should().BeNull();

        _recordStore.Created.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_factsnapshot").Should().NotContain("priorPaymentStep");
    }

    [Fact]
    public async Task APaidPeriod_IsNotOpen_AndNothingIsSaidOfItsPayment()
    {
        await APaymentAt(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Row["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);

        var shown = Answered<IpRenewalByHand.PeriodClosePreview>(await Preview());

        shown.PaymentNotice.Should().BeNull();
        shown.Refusal.Should().NotBeNull();
        shown.Refusal!.Detail.Should().NotContain("under way");
        (await IsRefusedWithNothingWritten(() => SendPeriodClose(), 409, shown.Refusal.Code)).Should().NotContain("under way");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APaymentThatStartsAfterThePreview_IsAConflict(bool afterTheRequestReadTheRow)
    {
        await APaymentAt(IpRenewalDecisionRules.PipelineInstructedToPay);
        var seen = Row.RowVersion;
        Answered<IpRenewalByHand.PeriodClosePreview>(await Preview()).PaymentNotice.Should().BeNull();
        void Starts()
        {
            Row["sprk_pipeline"] = new OptionSetValue((int)IpRenewalDecisionRules.PipelineReminderSent);
            Row.RowVersion = "77";
        }

        if (afterTheRequestReadTheRow)
            _lease.OnAcquire = _ => Starts();
        else
            Starts();

        var refusal = RefusalIn(await SendPeriodClose(seen: seen));

        (refusal.Status, refusal.Code).Should().Be((409, IpErrorCodes.ChangeConflict));
        Option(Row, "sprk_outcome").Should().BeNull();
        _engine.Raises.Should().BeEmpty();
        _lease.OnAcquire = null;
        Answered<IpRenewalByHand.PeriodClosePreview>(await Preview()).PaymentNotice.Should().NotBeNull("the person looks again");
    }

    [Fact]
    public async Task WithoutAccess_NothingIsSaidOfAPaymentUnderWay()
    {
        await APaymentAt(IpRenewalDecisionRules.PipelineReminderSent);
        _caller.Rights = AccessRights.None;

        var details = new[]
        {
            await IsRefusedWithNothingWritten(Preview, 404, IpErrorCodes.RecordNotFound),
            await IsRefusedWithNothingWritten(() => SendPeriodClose(), 404, IpErrorCodes.RecordNotFound),
        };

        details.Should().NotContain(d => d.Contains("payment", StringComparison.OrdinalIgnoreCase));
    }

    // ── Doubles ───────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The engine's seam: it takes every raise, and keeps them with what the row held then.</summary>
    internal sealed class RecordingGateway : IIpRulesEngineGateway
    {
        private IpRulesEngineCapabilities _capabilities = new(TakesClosedByMistake: true, TakesNotPayable: true, TakesDecisionChange: true);

        public List<string> Steps { get; set; } = [];

        public List<object> Raises { get; } = [];

        public Func<long?>? RowOutcome { get; set; }

        public List<long?> RowWhenRaised { get; } = [];

        public IpRaiseOutcome Outcome { get; set; } = new(IpRaiseOutcomeKind.Enqueued, "ip_engine.enqueued");

        public IpRulesEngineCapabilities Capabilities
        {
            get
            {
                Steps.Add("capabilities");
                return _capabilities;
            }
            set => _capabilities = value;
        }

        private Task<IpRaiseOutcome> Take(object raise)
        {
            Steps.Add("raise");
            Raises.Add(raise);
            if (RowOutcome is { } outcome)
                RowWhenRaised.Add(outcome());
            return Task.FromResult(Outcome);
        }

        public Task<IpRaiseOutcome> RaisePeriodCompletedAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Take(raise);

        public Task<IpRaiseOutcome> RaisePeriodNotPayableAsync(IpPeriodClosedRaise raise, Guid actingUserId, CancellationToken ct) => Take(raise);

        public Task<IpRaiseOutcome> RaiseClosedByMistakeAsync(IpClosedByMistakeRaise raise, Guid actingUserId, CancellationToken ct) => Take(raise);

        public Task<IpFactsChangedOutcome> FactsChangedAsync(Guid rightId, Guid changeId, DateTimeOffset passStartedOn, Guid? actingUserId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IpRaiseOutcome> RaiseCreatingActionAsync(
            Guid actionEventId, Guid rightId, Guid? familyId, IpCreatingTrigger trigger, Guid actingUserId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IpRaiseOutcome> RaiseReinstatementAsync(Guid recordId, Guid rightId, Guid actingUserId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IpRaiseOutcome> RaiseReopenedAsync(Guid rightId, long movedFromVersion, Guid actingUserId, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, IpActionDeletedAnswer>> ReadDeletedByPersonAsync(IReadOnlyCollection<Guid> actionIds, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<IpLapseDateAnswer> LastPayableDateAsync(Guid rightId, Guid renewalId, int period, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>The caller as Dataverse knows them, and their rights on the right and on a Task; null: not answered.</summary>
    internal sealed class CallerDouble() : CallerRecordAccessProbe(
        new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance, null!, null!)
    {
        public List<string> Steps { get; set; } = [];

        public string Token { get; set; } = "caller-token";

        public Guid? Person { get; set; } = Ann;

        public AccessRights? Rights { get; set; } = AccessRights.Read | AccessRights.Write;

        public AccessRights? OnTasks { get; set; } = AccessRights.Read;

        /// <summary>When set, the gate's question is answered by this probe, with its own schedule.</summary>
        public CallerRecordAccessProbe? Gate { get; set; }

        /// <summary>Their rights on the renewal rows.</summary>
        public RenewalRowRights OnRenewals { get; } = new();

        public override Task<bool?> PrincipalHoldsPrivilegeAppOnlyOrUnknownAsync(Guid principalSystemUserId, string privilegeName, CancellationToken ct = default) =>
            OnRenewals.HoldsAsync(principalSystemUserId, privilegeName);

        public override Task<AccessRights?> GetPrincipalRightsAppOnlyOrUnknownAsync(
            Guid principalSystemUserId, string entitySet, Guid recordId, CancellationToken ct = default) =>
            OnRenewals.OnRowAsync(principalSystemUserId, entitySet, recordId);

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
        {
            Steps.Add("who");
            callerBearerToken.Should().Be(Token);
            return Task.FromResult(Person);
        }

        public override Task<AccessRights?> GetCallerRightsForAuthorizationGateOrUnknownAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            Steps.Add($"rights {entitySet} {recordId:D}");
            if (Gate is { } gate)
                return gate.GetCallerRightsForAuthorizationGateOrUnknownAsync(callerBearerToken, entitySet, recordId, ct);
            // Append on the right too: the check of the stage and reinstatement routes asks for it.
            return Task.FromResult(entitySet == "sprk_events" ? OnTasks : Rights | AccessRights.Append);
        }
    }

    /// <summary>What the engine says about a Task that is being closed; null: it throws.</summary>
    private sealed class InProgressDouble : IIpRenewalCloseInProgress
    {
        public List<string> Steps { get; set; } = [];

        public IpRenewalCloseInProgressAnswer? Answer { get; set; } = new IpRenewalCloseInProgressAnswer.None();

        public Action? OnAsked { get; set; }

        public Task<IpRenewalCloseInProgressAnswer> ReadAsync(Guid renewalId, Guid rightId, int periodNumber, CancellationToken ct)
        {
            (renewalId, rightId, periodNumber).Should().Be((Renewal, Right, 4));
            Steps.Add("in progress");
            OnAsked?.Invoke();
            return Task.FromResult(Answer ?? throw new TimeoutException("scripted"));
        }
    }
}
