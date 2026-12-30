using System.Diagnostics.Metrics;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a, the standing path (uac-r2 ruling on the 064a stop point: option (b), conditions 1-4). The keyed record is
/// written FIRST through the Decision Record writer's seam (here <see cref="StandingRecords"/>, which stores it as the writer identity would),
/// then READ BACK and checked as any record, then the row is written as the application. The writer entry itself
/// (<c>DecisionRecordWriter.WriteIpRenewalDecisionAsync</c>) is tested over the writer's own harness in
/// <c>DecisionRecordWriterIpRenewalTests</c>. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid Family = Guid.Parse("06400000-0000-4000-8000-0000000000f1");
    private static readonly Guid Parent = Guid.Parse("06400000-0000-4000-8000-0000000000a3");

    private const long PayAuto = 659490000;
    private const long Ask = 659490001;
    private const long DoNotRenew = 659490002;
    private const long PaidOtherChannel = 659490003;

    private Task<IpRenewalWriteResult> Standing() =>
        Writer().RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(Renewal), CancellationToken.None);

    private void Instruct(Entity holder, long? instruction, int? fromPeriod = null, long? scope = null)
    {
        holder[IpRenewalDecisionWriter.InstructionColumn] = instruction is { } i ? new OptionSetValue((int)i) : null;
        holder[IpRenewalDecisionWriter.FromPeriodColumn] = fromPeriod;
        holder[IpRenewalDecisionWriter.ScopeColumn] = scope is { } s ? new OptionSetValue((int)s) : null;
    }

    private Entity FamilyRow()
    {
        if (!_families.TryGetValue(Family, out var family))
        {
            family = new Entity("sprk_ipfamily", Family);
            _families[Family] = family;
            _rights[Right][IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family);
        }

        return family;
    }

    /// <summary>The standing record's id from an undecided row (the first transition); <see cref="StandingRecordNow"/> from the row as it stands.</summary>
    private Guid StandingRecordOf(string decision) => IpRenewalDecisionKey.StandingRecordIdOf(Renewal, null, null, decision);

    private Guid StandingRecordNow(string decision) =>
        IpRenewalDecisionKey.StandingRecordIdOf(Renewal, Option(Row, "sprk_decision"), Row.GetAttributeValue<DateTime?>("sprk_decidedon"), decision);

    // =====================================================================================
    // What the data decides (owner O1, O2, O5; uac-r2 condition 3)
    // =====================================================================================

    [Fact]
    public async Task APayAutoRight_RecordsItsKeyedRecordFirst_ThenWritesPay_ActorStanding_NoDecider_OutcomeUntouched()
    {
        Instruct(_rights[Right], PayAuto);

        var result = await Standing();

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));
        var request = _standingRecords.Requests.Should().ContainSingle().Subject;
        request.Should().Be(new IpRenewalDecisionRecordRequest(
            Renewal, Right, 4, IpRenewalDecisionKey.PayAuto, "RIGHT", new DateOnly(2026, 6, 1), new DateOnly(2026, 12, 1), _time.GetUtcNow()),
            "the record carries the period's due date and grace end as decided (064f)");
        _records.Should().ContainKey(StandingRecordOf(IpRenewalDecisionKey.PayAuto));
        _standingRecords.Order.Should().Equal("record", "row");

        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Option(Row, "sprk_decisionactor").Should().Be(IpRenewalDecisionRules.ActorStanding);
        Row.Contains("sprk_decidedbyid").Should().BeFalse("a standing instruction has no person (U3)");
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(_time.GetUtcNow().UtcDateTime);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineInstructedToPay);
        Row.Contains("sprk_outcome").Should().BeFalse("owner O1: pay automatically is a decision; the period is paid only on evidence");
        var update = _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.Attributes.Keys.Should().BeSubsetOf(IpRenewalDecisionRules.W5Columns);
    }

    [Fact]
    public async Task ADoNotRenewFamily_AbandonsThePeriod_WithTheDoNotRenewCode_AndTheFamilyAsSource()
    {
        Instruct(FamilyRow(), DoNotRenew);

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _standingRecords.Requests.Should().ContainSingle().Which.InstructionSource.Should().Be("FAMILY");
        _records[StandingRecordOf(IpRenewalDecisionKey.DoNotRenew)].GetAttributeValue<string>("sprk_actioncode")
            .Should().Be(Sprk.Bff.Api.Services.Signals.Actions.DecisionActionCatalog.IpRenewalDoNotRenewCode);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineAbandoned);
    }

    public static TheoryData<string> NothingDecided => new()
    {
        "no instruction anywhere", "ASK", "paid by another channel (O2)", "below the from-period", "monitor only on the right (O5)",
        "monitor only on the family (O5)",
    };

    [Theory]
    [MemberData(nameof(NothingDecided))]
    public async Task DataThatDecidesNothing_IsNotDecided_NoRecord_NoWrite(string data)
    {
        switch (data)
        {
            case "ASK": Instruct(_rights[Right], Ask); break;
            case "paid by another channel (O2)": Instruct(_rights[Right], PaidOtherChannel); break;
            case "below the from-period": Instruct(_rights[Right], PayAuto, fromPeriod: 5); break;
            case "monitor only on the right (O5)": Instruct(_rights[Right], PayAuto, scope: IpFactCodes.RenewalScopeMonitorOnly); break;
            case "monitor only on the family (O5)":
                Instruct(_rights[Right], DoNotRenew);
                Instruct(FamilyRow(), null, scope: IpFactCodes.RenewalScopeMonitorOnly);
                break;
        }

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.NotDecided, Renewal, IpRenewalDecisionRules.NoStandingDecisionCode, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().BeEmpty("a period the data does not decide gets no record");
        _transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData(IpFactCodes.RenewalScopeOff, "ip_renewal.scope_off")]
    [InlineData(123456789L, "ip_renewal.scope_unknown")]
    public async Task ScopeOffOrUnknown_IsRefused_NoRecord_AndTheRightsOwnScopeBeatsTheFamilys(long scope, string code)
    {
        Instruct(_rights[Right], PayAuto);
        Instruct(FamilyRow(), null, scope: scope);

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, code, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().BeEmpty();

        Instruct(_rights[Right], PayAuto, scope: IpFactCodes.RenewalScopeEngineManaged);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written, "the right's explicit scope wins over its family's");
    }

    [Fact]
    public async Task TheProceduralParentsInstruction_DecidesWhenTheRightHasNone()
    {
        _rights[Right][IpRenewalDecisionWriter.ParentColumn] = new EntityReference("sprk_ipright", Parent);
        _rights[Parent] = new Entity(IpRenewalPeriodWriter.RightTable, Parent) { ["statecode"] = new OptionSetValue(0) };
        Instruct(_rights[Parent], PayAuto, fromPeriod: 1);
        Instruct(FamilyRow(), DoNotRenew);

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _standingRecords.Requests.Should().ContainSingle().Which.Should().Match<IpRenewalDecisionRecordRequest>(
            r => r.StandingDecision == IpRenewalDecisionKey.PayAuto && r.InstructionSource == "PARENT");
    }

    // =====================================================================================
    // Condition 1: the record is checked exactly as any record; no shortcut
    // =====================================================================================

    public static TheoryData<string> BadStandingRecords => new()
    {
        "created by the BFF identity", "created by a person", "created on someone's behalf", "changed by a person", "regarding another right", "another action code",
        "names a person",
    };

    [Theory]
    [MemberData(nameof(BadStandingRecords))]
    public async Task ARecordAtTheKeyedIdThatIsNotThisDecisions_IsRefused_AndTheRowIsUntouched(string bad)
    {
        Instruct(_rights[Right], PayAuto);
        var id = StandingRecordOf(IpRenewalDecisionKey.PayAuto);
        var record = StandingRecords.RecordFor(id, Right, IpRenewalDecisionKey.PayAuto, RecordWriter);
        switch (bad)
        {
            case "created by the BFF identity": record["createdby"] = new EntityReference("systemuser", Me); break;
            case "created by a person": record["createdby"] = new EntityReference("systemuser", Person); break;
            case "created on someone's behalf": record["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "changed by a person": record["modifiedby"] = new EntityReference("systemuser", Person); break;
            case "regarding another right": record[IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", OtherRight); break;
            case "another action code": record["sprk_actioncode"] = "ip-close-abandoned"; break;
            case "names a person": record["sprk_confirmedby"] = new EntityReference("systemuser", Decider); break;
        }

        _records[id] = record; // the id is taken: the writer finds it and creates nothing

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionRecordInvalidCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        Row.Contains("sprk_decision").Should().BeFalse();
    }

    [Fact]
    public async Task TheWritersAnswerIsNotTrusted_AFaultWithNoRecordIsUnavailable_ATimeoutThatLandedIsWritten()
    {
        Instruct(_rights[Right], PayAuto);
        _standingRecords.FaultBeforeCreate = true;

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();

        _standingRecords.FaultBeforeCreate = false;
        _standingRecords.FaultAfterCreate = true; // the create landed, then the call timed out

        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written, "W5 reads the record back; what it finds decides");
    }

    // =====================================================================================
    // Condition 2: resume, and a repeated trigger
    // =====================================================================================

    [Fact]
    public async Task ACrashAfterTheRecord_FinishesOnTheNextTrigger_WithNoSecondRecord_AndARepeatIsIdempotent()
    {
        Instruct(_rights[Right], DoNotRenew);
        _beforeApply = () => throw new TimeoutException("the process went away after the record");

        var first = await Standing();

        first.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        _records.Should().ContainKey(StandingRecordOf(IpRenewalDecisionKey.DoNotRenew));
        Row.Contains("sprk_decision").Should().BeFalse();

        _beforeApply = null;
        var resumed = await Standing();

        resumed.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _standingRecords.Creates.Should().Be(1, "the resume finds the record at the keyed id: no second record");
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);

        var repeat = await Standing();
        repeat.Should().Be(new IpRenewalWriteResult(
            IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.StandingAbandoned,
            DecidedOnOfTheRecordIn(_records)));
        _standingRecords.Requests.Should().HaveCount(2, "the repeat judges the row first and writes no record");
        _standingRecords.Creates.Should().Be(1);
        _transactions.Should().HaveCount(2, "the crashed attempt and the resume; the repeat writes nothing");
    }

    // =====================================================================================
    // Condition 3: refused after the record: coded, counted, the row stays the truth, 064f ignores the record
    // =====================================================================================

    public static TheoryData<string> RefusedAfterTheRecord => new() { "changed after a retry", "scope turned Off", "the period closed" };

    [Theory]
    [MemberData(nameof(RefusedAfterTheRecord))]
    public async Task ARefusedStandingWrite_LogsACodedCountedWarning_AndLeavesARecord064fIgnores(string cause)
    {
        Instruct(_rights[Right], DoNotRenew);
        var expected = cause switch
        {
            "changed after a retry" => IpRenewalDecisionRules.ChangedCode,
            "scope turned Off" => IpRenewalDecisionRules.ScopeOffCode,
            _ => IpRenewalDecisionRules.DecisionClosedCode,
        };
        _beforeApply = () =>
        {
            // Something else lands between W5's read and its update; the retry re-reads and judges again.
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
            if (cause == "scope turned Off")
                Instruct(FamilyRow(), null, scope: IpFactCodes.RenewalScopeOff);
            if (cause == "the period closed")
                Row["sprk_outcome"] = new OptionSetValue(100000004); // Cancelled
            if (cause != "changed after a retry")
                _beforeApply = null;
        };
        var counted = new List<string>();
        using var listener = Listen(counted);

        var result = await Standing();

        result.Code.Should().Be(expected);
        var recordId = StandingRecordOf(IpRenewalDecisionKey.DoNotRenew);
        _records.Should().ContainKey(recordId, "the record is append-only and stays");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning
                                           && e.Message.Contains(IpRenewalDecisionRules.StandingRecordUnappliedCode)
                                           && e.Message.Contains(recordId.ToString()) && e.Message.Contains(Renewal.ToString())
                                           && e.Message.Contains(expected));
        counted.Should().Contain(expected, "the unapplied record is counted by its code");

        // The row's stored outcome is the only truth: it is not Abandoned, so 064f's selection (trusted rows with outcome Abandoned, then the
        // record at the recomputed id) never pairs this record with it.
        Option(Row, "sprk_decision").Should().BeNull();
        SweepWouldLapse(Row, _records.GetValueOrDefault(recordId)).Should().BeFalse();
    }

    /// <summary>064f's trust rule as its design states it (ip-will-lapse-sweep-design.md §3, items 1-2): a trusted row whose outcome is Abandoned
    /// AND the instruction record at the recomputed id, app-created, regarding the right, with the matching code. Neither alone is enough.</summary>
    private bool SweepWouldLapse(Entity row, Entity? record) =>
        Option(row, "sprk_outcome") == IpFactCodes.OutcomeAbandoned
        && record is not null
        && IpRenewalDecisionRules.StandingRecordProblem(Renewal, null, null, IpRenewalDecisionKey.DoNotRenew, Facts(record), Right) is null;

    private static IpRenewalDecisionRecordFacts Facts(Entity e) => new(
        e.Id,
        e.GetAttributeValue<EntityReference>("createdby")?.Id == RecordWriter && e.GetAttributeValue<EntityReference>("createdonbehalfby") is null
        && e.GetAttributeValue<EntityReference>("modifiedby")?.Id == RecordWriter && e.GetAttributeValue<EntityReference>("modifiedonbehalfby") is null,
        e.GetAttributeValue<EntityReference>(IpRenewalDecisionWriter.RecordRightColumn)?.Id, e.GetAttributeValue<string>("sprk_actioncode"),
        e.GetAttributeValue<EntityReference>("sprk_confirmedby")?.Id);

    [Fact]
    public async Task TheSweepRule_LapsesOnlyARowAndARecordTogether()
    {
        Instruct(_rights[Right], DoNotRenew);
        await Standing();

        SweepWouldLapse(Row, _records[StandingRecordOf(IpRenewalDecisionKey.DoNotRenew)]).Should().BeTrue("the control: both present");
        SweepWouldLapse(Row, null).Should().BeFalse();
    }

    private static MeterListener Listen(List<string> codes)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "ip.renewal.standing_record_unapplied")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "code" && tag.Value is string code)
                {
                    lock (codes)
                        codes.Add(code);
                }
            }
        });
        listener.Start();
        return listener;
    }

    // =====================================================================================
    // Condition 4 (task 064g, D-21a): no keyed record is reused, by the key's transition and a strictly increasing stamp
    // =====================================================================================

    [Fact]
    public async Task TheSameDecisionAgain_IsANoOp_NotRewrittenFromTheFirstsRecord()
    {
        await Decide(IpRenewalDecisionKey.Pay);

        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(3))).Should()
            .Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open));
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(At.UtcDateTime, "a no-op changes neither the time nor the decider");
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task AStandingPay_MayBecomeAnyUserDecision_AndThenTheInstructionNeverReDecidesIt_CodedAndCounted()
    {
        Instruct(_rights[Right], PayAuto);
        await Standing();

        // A person's Pay replaces the standing one (the actor becomes the person), then a Hold.
        (await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decisionactor").Should().Be(IpRenewalDecisionRules.ActorUser);
        (await Decide(IpRenewalDecisionKey.Hold, at: At.AddDays(2))).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        // The instruction meets the person's Hold: no record, no write; the skip is coded, logged and counted.
        var requests = _standingRecords.Requests.Count;
        var transactions = _transactions.Count;
        var skips = new List<string>();
        using var listener = ListenTo("ip.renewal.standing_skip", skips);

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.NotDecided, Renewal, IpRenewalDecisionRules.StandingSkipUserDecidedCode, IpRenewalPeriodStanding.Open));

        _standingRecords.Requests.Should().HaveCount(requests);
        _transactions.Should().HaveCount(transactions);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionHold);
        skips.Should().ContainSingle().Which.Should().Be(IpRenewalDecisionRules.StandingSkipUserDecidedCode);
        _log.Entries.Should().Contain(e => e.Message.Contains(IpRenewalDecisionRules.StandingSkipUserDecidedCode) && e.Message.Contains(Renewal.ToString()));

        // Nor a person's Abandon, in the other direction (the instruction is now DO_NOT_RENEW, the person's decision a Pay).
        await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(3));
        Instruct(_rights[Right], DoNotRenew);
        (await Standing()).Code.Should().Be(IpRenewalDecisionRules.StandingSkipUserDecidedCode);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        skips.Should().HaveCount(2);
    }

    private static MeterListener ListenTo(string name, List<string> codes)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == name)
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "code" && tag.Value is string code)
                {
                    lock (codes)
                        codes.Add(code);
                }
            }
        });
        listener.Start();
        return listener;
    }

    [Fact]
    public async Task TheStandingEntry_TakesOnlyAStandingPayload_AndTheOthersRefuseIt()
    {
        var standing = IpRenewalDecisionInput.ForStanding(Renewal);
        var closure = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, EngineRecord(IpRenewalDecisionKey.Pay), null, At);

        (await Writer().RecordStandingDecisionAsync(closure, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.PayloadInvalidCode);
        (await Writer().RecordClosureDecisionAsync(standing, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.PayloadInvalidCode);
        (await Writer().RecordOutcomeAsync(standing, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.PayloadInvalidCode);
        _transactions.Should().BeEmpty();
    }

    /// <summary>
    /// The Decision Record writer's standing entry, as seen from W5: it stores the record at the keyed id AS the writer identity, no person, and
    /// creates nothing when the id is taken (the real entry answers AlreadyRecorded). Faults can be injected before or after the create.
    /// </summary>
    internal sealed class StandingRecords(Dictionary<Guid, Entity> records, Guid writer)
    {
        public List<IpRenewalDecisionRecordRequest> Requests { get; } = [];
        public List<string> Order { get; } = [];
        public int Creates { get; private set; }
        public bool FaultBeforeCreate { get; set; }
        public bool FaultAfterCreate { get; set; }

        public Task WriteAsync(IpRenewalDecisionRecordRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (FaultBeforeCreate)
                throw new DecisionRecordRefusedException(DecisionRecordRefusalReason.CreateFailed, "fault");
            var id = request.StandingDecision is { } decision
                ? IpRenewalDecisionKey.StandingRecordIdOf(request.RenewalId, request.PriorDecision, request.PriorDecidedOn, decision)
                : IpRenewalDecisionKey.WithdrawalRecordIdOf(request.RenewalId, request.PriorDecision, request.PriorDecidedOn);
            if (!records.ContainsKey(id))
            {
                var record = request.StandingDecision is { } decided
                    ? RecordFor(id, request.RightId, decided, writer)
                    : WithdrawalRecordFor(id, request.RightId, writer);
                record["sprk_decidedon"] = StoredAsDataverse(request.DecidedOn.UtcDateTime);
                record["sprk_factsnapshot"] = FactsSnapshot(request.RenewalId, request.PriorDecision, request.PriorDecidedOn);
                records[id] = record;
                Creates++;
                Order.Add("record");
            }

            if (FaultAfterCreate)
                throw new TimeoutException("the create landed, the answer did not");
            return Task.CompletedTask;
        }

        public static Entity WithdrawalRecordFor(Guid id, Guid right, Guid writer)
        {
            var record = RecordFor(id, right, IpRenewalDecisionKey.DoNotRenew, writer);
            record["sprk_actioncode"] = IpRenewalDecisionKey.WithdrawalActionCode();
            return record;
        }

        public static Entity RecordFor(Guid id, Guid right, string decision, Guid writer) => new(IpRenewalDecisionWriter.RecordTable, id)
        {
            ["createdby"] = new EntityReference("systemuser", writer),
            ["modifiedby"] = new EntityReference("systemuser", writer),
            [IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", right),
            ["sprk_actioncode"] = IpRenewalDecisionKey.StandingActionCodeOf(decision),
        };
    }
}
