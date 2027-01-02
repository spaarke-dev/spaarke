using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Telemetry;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// #5101: the steps that follow a reinstatement's commit (the after-create step of its Decision Record, the owner read-back of a secure record, the log
/// line) run once per request that writes the record or finds it stored, and for no other. They never change the answer.
/// </summary>
public sealed partial class IpReinstatementTests
{
    private const string AtOnce = "committed at once", AsDuplicate = "refused as a duplicate, and stored", AsConflict = "refused as a version conflict, and stored",
        Repeated = "a repeat before the write", RepeatedOnClosed = "a repeat on a right that is closed again", AfterNoAnswer = "a repeat after a commit without an answer";

    private const string StampLine = "core-ancestor stamp", WrittenLine = "written with the reinstatement of IP right", StepsDidNotRun = "the steps after its commit did not run";

    /// <summary>The record's owner is a Secure Record Owners team.</summary>
    private void TheRecordIsSecure() =>
        _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                DecisionRecordWriterTests.SecureOwner with { CreatedByPerson = c.RequestedBy?.SystemUserId });

    private int OwnerReadBacks => _h.Org.Invocations.Count(i => i.Method.Name == nameof(_h.Org.Object.RetrieveAsync) && Equals(i.Arguments[0], "sprk_decisionrecord"));

    private DecisionRecordWriter? _counted;

    /// <summary>A request through a writer whose after-create step logs one line each time it runs, because it does not finish.</summary>
    private Task<IResult> Send(CancellationToken ct = default) =>
        Reinstate(ct: ct, writer: _counted ??= WriterOver(_h, AfterCreateSteps.Of(AfterCreateSteps.Fails)));

    /// <summary>How often each step ran: the after-create step's line (<see cref="Send"/>), the owner read-back, the log line.</summary>
    private (int Stamp, int OwnerReadBack, int Line) Steps => (
        _h.Log.Entries.Count(e => e.Message.Contains(StampLine)), OwnerReadBacks, _h.Log.Entries.Count(e => e.Message.Contains(WrittenLine)));

    private void ForgetWhatRan()
    {
        _h.Log.Entries.Clear();
        _h.Org.Invocations.Clear();
        _h.Ownership.Invocations.Clear();
        _transactions.Clear();
        _raises.Clear();
        _confirmedRaises = 0;
    }

    private void TheCommitHasNoAnswer() =>
        _h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((sent, _) => Committed((ExecuteTransactionRequest)sent))
            .ThrowsAsync(new TimeoutException("scripted"));

    [Theory]
    [InlineData(AtOnce)]
    [InlineData(AsDuplicate)]
    [InlineData(AsConflict)]
    [InlineData(Repeated)]
    [InlineData(RepeatedOnClosed)]
    [InlineData(AfterNoAnswer)]
    public async Task ARequestThatWritesOrFindsItsRecord_RunsEachStepOnce(string way)
    {
        Renewal(5);
        TheRecordIsSecure();
        switch (way)
        {
            case AtOnce: break;
            case AsDuplicate: TransactionFaults(DuplicateRecord, before: Committed); break;
            case AsConflict: TransactionFaults(VersionMismatch, before: Committed); break;
            case AfterNoAnswer:
                TheCommitHasNoAnswer();
                Problem(await Send(), StatusCodes.Status500InternalServerError, IpErrorCodes.ReinstatementNotConfirmed);
                Steps.Should().Be((0, 0, 0), "without an answer the record is not read");
                ForgetWhatRan();
                break;
            default:
                Done(await Send());
                ForgetWhatRan();
                if (way == RepeatedOnClosed)
                    StoreRight(ClosedStage, Closed, Lapsed, version: 20);
                break;
        }

        Done(await Send());

        Steps.Should().Be((1, 1, 1));
        _h.Ownership.Invocations.Should().ContainSingle("a request builds the record once, and uses the one it built");
        var record = _records.Should().ContainSingle().Subject;
        _h.Log.Entries.Where(e => e.Message.Contains(StampLine) || e.Message.Contains(WrittenLine))
            .Should().OnlyContain(e => e.Message.Contains(record.Id.ToString()));
        _h.Log.Entries.Should().NotContain(e => e.EventId == DecisionRecordEvents.SecureOwnerMismatch);
        _transactions.Should().HaveCount(way is AtOnce or AsDuplicate or AsConflict ? 1 : 0);
        _raises.Should().HaveCount(way == RepeatedOnClosed ? 0 : 1, "the steps concern the record, the raises the right");
        _confirmedRaises.Should().Be(way == RepeatedOnClosed ? 0 : 1);
    }

    [Theory]
    [InlineData(DuplicateRecord, "no record", IpErrorCodes.ChangeConflict)]
    [InlineData(VersionMismatch, "no record", IpErrorCodes.ChangeConflict)]
    [InlineData(DuplicateRecord, "another person", IpErrorCodes.AlreadyReinstated)]
    [InlineData(VersionMismatch, "another person", IpErrorCodes.AlreadyReinstated)]
    [InlineData(DuplicateRecord, "created by the application", IpErrorCodes.ReinstatementBlockedByExistingRecord)]
    [InlineData(VersionMismatch, "created by the application", IpErrorCodes.ChangeConflict)]
    [InlineData(DuplicateRecord, "other answers", IpErrorCodes.AlreadyReinstated)]
    [InlineData(VersionMismatch, "other answers", IpErrorCodes.AlreadyReinstated)]
    [InlineData(DuplicateRecord, CannotBeRead, IpErrorCodes.ReinstatementRecordUnreadable)]
    [InlineData(VersionMismatch, CannotBeRead, IpErrorCodes.ReinstatementRecordUnreadable)]
    public async Task ARefusedTransaction_WhoseRecordIsNotThisRequests_RunsNoStep_AndIsLoggedAndMeteredOnce(int fault, string held, string code)
    {
        Renewal(5);
        TheRecordIsSecure();
        var (listener, metered) = WriterFailures();
        using var _ = listener;
        TransactionFaults(fault, before: transaction =>
        {
            if (held == CannotBeRead)
                _faultedTable = "sprk_decisionrecord";
            else if (held != "no record")
                _records.Add(Held(AsStored(transaction.Requests.OfType<CreateRequest>().Single().Target), held));
        });

        Problem(await Send(), code switch
        {
            IpErrorCodes.ReinstatementBlockedByExistingRecord => StatusCodes.Status500InternalServerError,
            IpErrorCodes.ReinstatementRecordUnreadable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status409Conflict,
        }, code);

        Steps.Should().Be((0, 0, 0));
        NoOtherWriteOrRaise();
        RefusedOnce(metered, fault);
    }

    private const string CannotBeRead = "a record that cannot be read";

    private static readonly AsyncLocal<Guid> MeterScope = new();

    /// <summary>The reasons this test's own calls add to the writer's failure metric.</summary>
    private static (MeterListener Listener, List<string?> Reasons) WriterFailures()
    {
        var scope = MeterScope.Value = Guid.NewGuid();
        var reasons = new List<string?>();
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == OntologyWriterTelemetry.MeterName && instrument.Name == "ontology.writer.failures")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            if (MeterScope.Value != scope)
                return;
            foreach (var tag in tags)
            {
                if (tag.Key == "reason")
                    reasons.Add(tag.Value as string);
            }
        });
        listener.Start();
        return (listener, reasons);
    }

    /// <summary>The refusal is one Error and one count of the metric, and nothing says that the reinstatement is stored.</summary>
    private void RefusedOnce(List<string?> metered, int fault)
    {
        metered.Should().Equal(fault == DuplicateRecord
            ? DecisionRecordRefusalReason.IpReinstateAlreadyRecorded : DecisionRecordRefusalReason.IpReinstateRightChanged);
        var error = _h.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which;
        error.EventId.Should().Be(DecisionRecordEvents.WriteRefused);
        error.Message.Should().Contain(IpReinstateDecisionKey.RecordIdOf(RightId, FirstVersion).ToString());
        _h.Log.Entries.Should().NotContain(e => e.Message.Contains(IpProcessingJobStore.LandedAfterFaultCode));
    }

    [Theory]
    [InlineData(DuplicateRecord)]
    [InlineData(VersionMismatch)]
    public async Task ARefusedTransaction_WhoseRecordIsStored_IsOneWarning_WithNoErrorAndNoMetric(int fault)
    {
        Renewal(5);
        var (listener, metered) = WriterFailures();
        using var _ = listener;
        TransactionFaults(fault, before: Committed);

        Done(await Reinstate());

        var landed = _h.Log.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning).Which;
        landed.Level.Should().Be(LogLevel.Warning);
        landed.Message.Should().Contain(IpProcessingJobStore.LandedAfterFaultCode).And.Contain(_records.Single().Id.ToString())
            .And.Contain(RightId.ToString()).And.Contain("FaultException").And.NotContain("Test fault");
        metered.Should().BeEmpty();
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
        _log.Messages.Should().NotContain(m => m.Contains("nothing written"));
    }

    /// <summary>The read of the record after a refused transaction has a time limit, whether or not the call ends with its token.</summary>
    [Theory]
    [InlineData(DuplicateRecord, true)]
    [InlineData(VersionMismatch, false)]
    public async Task ARefusedTransaction_WhoseRecordIsNotReadInTime_IsARetryableRefusal_LoggedAndMeteredOnce(int fault, bool endsWithItsToken)
    {
        Renewal(5);
        var (listener, metered) = WriterFailures();
        using var _ = listener;
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        TransactionFaults(fault, before: transaction =>
        {
            Committed(transaction);
            _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression _, CancellationToken token) =>
                {
                    var read = new TaskCompletionSource<EntityCollection>(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (endsWithItsToken)
                        token.Register(() => read.TrySetCanceled(token));
                    entered.SetResult(token);
                    return read.Task;
                });
        });

        var running = Send();
        var readToken = await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        _clock.Advance(IpProcessingJobStore.MaxLandingRead - TimeSpan.FromSeconds(1));
        readToken.IsCancellationRequested.Should().BeFalse();
        running.IsCompleted.Should().BeFalse();
        _clock.Advance(TimeSpan.FromSeconds(1));

        NotReadNow(await running.WaitAsync(TimeSpan.FromSeconds(30)));
        readToken.IsCancellationRequested.Should().BeTrue();
        Steps.Should().Be((0, 0, 0));
        NoOtherWriteOrRaise();
        RefusedOnce(metered, fault);
    }

    [Theory]
    [InlineData(Repeated, true)]
    [InlineData(Repeated, false)]
    [InlineData(AsDuplicate, true)]
    [InlineData(AsDuplicate, false)]
    public async Task AnOwnerReadBackThatFaultsOrMismatches_ChangesNoAnswerAndNoRaise(string way, bool faults)
    {
        Renewal(5);
        TheRecordIsSecure();
        if (way == Repeated)
        {
            Done(await Send());
            ForgetWhatRan();
        }
        else
        {
            TransactionFaults(DuplicateRecord, before: Committed);
        }

        if (faults)
        {
            _h.Org.Setup(o => o.RetrieveAsync("sprk_decisionrecord", It.IsAny<Guid>(), It.IsAny<ColumnSet>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException("scripted"));
        }
        else
        {
            _h.ReadBackTeam = Guid.NewGuid();
        }

        Done(await Send());

        Steps.Should().Be((1, 1, 1));
        _h.Log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error).Which.EventId.Should().Be(DecisionRecordEvents.SecureOwnerMismatch);
        _raises.Should().Equal((_records.Single().Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
    }

    [Theory]
    [InlineData("another person", IpErrorCodes.AlreadyReinstated)]
    [InlineData("other answers", IpErrorCodes.AlreadyReinstated)]
    [InlineData("created by the application", IpErrorCodes.ChangeConflict)]
    public async Task ARepeat_WhoseRecordIsNotThisRequests_RunsNoStep(string held, string code)
    {
        Renewal(5);
        TheRecordIsSecure();
        Done(await Send());
        ForgetWhatRan();
        Held(_records.Single(), held);

        Problem(await Send(), StatusCodes.Status409Conflict, code);

        Steps.Should().Be((0, 0, 0));
        NothingWrittenOrRaised();
    }

    private static Entity Held(Entity record, string held)
    {
        if (held == "another person")
            record["sprk_confirmedby"] = new EntityReference("systemuser", AnotherUser);
        else if (held == "other answers")
            record["sprk_factsnapshot"] = record.GetAttributeValue<string>("sprk_factsnapshot").Replace("2026-11-20", "2026-11-19", StringComparison.Ordinal);
        else
            Spoil(record, held);
        return record;
    }

    [Theory]
    [InlineData(true, DecisionRecordRefusalReason.OwnerRefused)]
    [InlineData(false, DecisionRecordRefusalReason.OwnerResolutionFailed)]
    public async Task ARepeat_WhoseRecordCannotBeBuiltAgain_HasTheSameAnswerAndRaises_AndOneWarning(bool refused, string code)
    {
        Renewal(5);
        Done(await Send());
        ForgetWhatRan();
        var owner = _h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()));
        if (refused)
            owner.ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureOwnerTeamUnresolved, "scripted"));
        else
            owner.ThrowsAsync(new TimeoutException("scripted"));

        Done(await Send());

        Steps.Should().Be((0, 0, 0));
        var line = _h.Log.Entries.Should().ContainSingle().Which;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(StepsDidNotRun).And.Contain(code).And.Contain(_records.Single().Id.ToString()).And.NotContain("scripted");
        _transactions.Should().BeEmpty();
        _raises.Should().Equal((_records.Single().Id, RightId, ActingUser));
        _confirmedRaises.Should().Be(1);
    }

    /// <summary>The pair of <see cref="ACallerWhoDisconnectsDuringTheTransaction_StopsNothingThatFollowsIt"/>, for a transaction that is refused and stored.</summary>
    [Theory]
    [InlineData(DuplicateRecord)]
    [InlineData(VersionMismatch)]
    public async Task ACallerWhoDisconnectsDuringATransactionThatIsRefusedAndStored_StopsNothingThatFollowsIt(int fault)
    {
        Renewal(5);
        TheRecordIsSecure();
        using var request = new CancellationTokenSource();
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(Answer(query));
            });
        TransactionFaults(fault, before: transaction =>
        {
            Committed(transaction);
            request.Cancel();
        });

        Done(await Send(ct: request.Token));

        Steps.Should().Be((1, 1, 1));
        _raises.Should().ContainSingle();
        _confirmedRaises.Should().Be(1);
    }
}
