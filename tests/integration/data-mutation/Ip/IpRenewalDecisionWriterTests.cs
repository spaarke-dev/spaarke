using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064a (contract §3.6 W5; uac-r2 AGREE U1-U8; rules-engine R1/R2): the renewal decision writer
/// (<see cref="IpRenewalDecisionWriter"/>) over a scripted application Dataverse holding the renewal rows, the rights and the Decision Records
/// as state. Its update is version-conditional (a moved version is Dataverse's ConcurrencyVersionMismatch). Both entry points are reached here
/// through the test seam: their production caller pins are empty. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private static readonly Guid Right = IpRenewalSamples.Right;
    private static readonly Guid OtherRight = Guid.Parse("06400000-0000-4000-8000-0000000000a2");
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;
    private static readonly Guid RecordWriter = Guid.Parse("06400000-0000-4000-8000-0000000000aa");
    private static readonly Guid Decider = Guid.Parse("06400000-0000-4000-8000-0000000000d2");
    private static readonly Guid Task4 = Guid.Parse("06400000-0000-4000-8000-0000000000e4");
    private static readonly Guid Renewal = IpRenewalRowId.RowIdOf(Right, null, 4);
    private static readonly DateTimeOffset At = new(2026, 5, 2, 9, 30, 0, TimeSpan.Zero);
    private const string SecretReason = "client-asked-to-stop-xyzzy";

    private readonly Dictionary<Guid, Entity> _renewals = [];
    private readonly Dictionary<Guid, Entity> _rights = [];
    private readonly Dictionary<Guid, Entity> _records = [];
    private readonly Dictionary<Guid, Entity> _families = [];
    private readonly Dictionary<Guid, Entity> _closedReasons = [];
    private readonly StandingRecords _standingRecords;
    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _time = new(new DateTimeOffset(2026, 5, 3, 8, 0, 0, TimeSpan.Zero));
    private readonly List<IReadOnlyList<OrganizationRequest>> _transactions = [];
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

    /// <summary>The person holds Write on the row at each write.</summary>
    private static Task<bool> MayWrite(CancellationToken ct) => Task.FromResult(true);
    private readonly LosableLease _lease = new();
    private static readonly Guid BffApplication = Guid.Parse("06400000-0000-4000-8000-0000000000ac");
    private Exception? _identityFault;
    private Exception? _bffLookUpFault;
    private Exception? _historyFault;
    private bool _bffUserIsAbsent;
    private HashSet<Guid> _bffApplications = [BffApplication];
    private readonly StubConfirmation _confirmation = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalDecisionWriter> _log = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpReinstatementReader> _readerLog = new();
    private Action? _beforeApply;

    public IpRenewalDecisionWriterTests()
    {
        _rights[Right] = new Entity(IpRenewalPeriodWriter.RightTable, Right)
        {
            ["statecode"] = new OptionSetValue(0),
            [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
        };
        _families[Family] = new Entity("sprk_ipfamily", Family);
        _renewals[Renewal] = RowAt(Renewal, Right, Me);
        _standingRecords = new StandingRecords(_records, RecordWriter);

        _entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Me);
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => Shared.Ip.QueriedColumns.Of(q, Query(q)));
        _entities.Setup(e => e.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] columns, CancellationToken _) => Shared.Ip.QueriedColumns.Of(columns, IpRenewalSamples.UserRow(id)));
        _entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _transactions.Add(requests);
                _beforeApply?.Invoke();
                Apply(requests);
                _standingRecords.Order.Add("row");
                return Task.CompletedTask;
            });
    }

    private IpRenewalDecisionWriter Writer(IIpRenewalTaskConfirmation? confirmation = null) =>
        new(_entities.Object, _lease, confirmation ?? _confirmation,
            _ => _identityFault is { } fault ? Task.FromException<Guid>(fault) : Task.FromResult(RecordWriter), _standingRecords.WriteAsync,
            Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, _time,
            Shared.Ip.IpReinstatementSamples.Reader(_entities.Object, logger: _readerLog), Shared.Ip.IpPeriodCloseSamples.MistakeReader(_entities.Object), _log, _bffApplications);

    /// <summary>The engine's keyed record of <paramref name="decision"/> on <paramref name="renewal"/>, as rules task 410 writes it.</summary>
    /// <summary>The engine record's id as rules task 410 computes it: from the row's decision and decided-on as they stand now (review 2, F1).</summary>
    private Guid EngineIdNow(string decision, Guid? renewal = null)
    {
        var target = renewal ?? Renewal;
        var row = _renewals.GetValueOrDefault(target);
        return IpRenewalDecisionKey.EngineRecordIdOf(
            target, row?.GetAttributeValue<OptionSetValue>("sprk_decision")?.Value, row?.GetAttributeValue<DateTime?>("sprk_decidedon"), decision);
    }

    /// <summary>The transition facts a record keyed on the row as it stands now carries (as rules task 410's engine record states them).</summary>
    internal static string FactsSnapshot(Guid renewal, long? prior, DateTime? priorOn) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            facts = new Dictionary<string, object?>
            {
                ["renewalId"] = renewal.ToString("D"),
                ["priorDecision"] = IpRenewalDecisionKey.PriorText(prior),
                ["priorDecidedOn"] = IpRenewalDecisionKey.PriorDecidedOnFact(priorOn),
            },
        });

    /// <summary>The engine's record, as rules task 410 writes it (task 064g): keyed on the row as it stands, its <c>sprk_decidedon</c>
    /// <see cref="IpRenewalDecisionKey.NextDecidedOn"/> of the decision's time <paramref name="at"/> (default <see cref="At"/>) and the row's
    /// decided-on.</summary>
    private Guid EngineRecord(string decision, Guid? renewal = null, Action<Entity>? change = null, DateTimeOffset? at = null)
    {
        var id = EngineIdNow(decision, renewal);
        var row = _renewals.GetValueOrDefault(renewal ?? Renewal);
        var record = new Entity(IpRenewalDecisionWriter.RecordTable, id)
        {
            ["createdby"] = new EntityReference("systemuser", RecordWriter),
            ["modifiedby"] = new EntityReference("systemuser", RecordWriter),
            [IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", Right),
            ["sprk_actioncode"] = IpRenewalDecisionKey.EngineActionCodeOf(decision),
            ["sprk_confirmedby"] = new EntityReference("systemuser", Decider),
            ["sprk_decidedon"] = IpRenewalDecisionKey.NextDecidedOn((at ?? At).UtcDateTime, row?.GetAttributeValue<DateTime?>("sprk_decidedon")),
            ["sprk_factsnapshot"] = FactsSnapshot(renewal ?? Renewal, row?.GetAttributeValue<OptionSetValue>("sprk_decision")?.Value,
                row?.GetAttributeValue<DateTime?>("sprk_decidedon")),
        };
        change?.Invoke(record);
        _records[id] = record;
        return id;
    }

    private Task<IpRenewalWriteResult> Decide(string decision, string? reason = null, Guid? recordId = null, DateTimeOffset? at = null) =>
        Writer().RecordClosureDecisionAsync(
            IpRenewalDecisionInput.ForClosure(Renewal, decision, recordId ?? EngineRecord(decision, at: at), reason, at ?? At), CancellationToken.None);

    private Entity Row => _renewals[Renewal];

    private static long? Option(Entity e, string column) => e.GetAttributeValue<OptionSetValue>(column)?.Value;

    // =====================================================================================
    // The closure entry: PAY, ABANDON, HOLD
    // =====================================================================================

    [Fact]
    public async Task APay_IsWritten_WithTheDeciderFromTheRecord_ConditionalOnTheVersionRead()
    {
        var result = await Decide(IpRenewalDecisionKey.Pay);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, Renewal, IpRenewalDecisionRules.WrittenCode, IpRenewalPeriodStanding.Open));
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Option(Row, "sprk_decisionactor").Should().Be(IpRenewalDecisionRules.ActorUser);
        Row.GetAttributeValue<EntityReference>("sprk_decidedbyid").Id.Should().Be(Decider, "the decider is the record's confirmed-by");
        Row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(At.UtcDateTime);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineInstructedToPay);
        Row.Contains("sprk_outcome").Should().BeFalse("a Pay records the decision; the period is paid only on evidence (owner O1)");

        var update = _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject;
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().Be("1");
        update.Target.Attributes.Keys.Should().BeSubsetOf(IpRenewalDecisionRules.W5Columns, "W5 writes its own columns only");
    }

    [Fact]
    public async Task APayMayBecomeAnAbandon_AndTheAbandonMayBecomeAPayAgain_ReopeningThePeriod()
    {
        // Owner D-21a (task 064g; supersedes O8's "Abandon is final"): each change is its own decision with its own record.
        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        var abandon = await Decide(IpRenewalDecisionKey.Abandon, SecretReason, at: At.AddDays(1));

        abandon.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionAbandon);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineAbandoned);
        Row.GetAttributeValue<string>("sprk_decisionreason").Should().Be(SecretReason, "the reason is stored");

        var pay = await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(2));

        pay.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Row.Contains("sprk_outcome").Should().BeFalse("leaving Abandon clears the outcome: the period is open again");
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineInstructedToPay);
        Row.Contains("sprk_decisionreason").Should().BeFalse("a Pay with no reason clears the Abandon's");
        _records.Should().HaveCount(3, "Pay, Abandon, Pay: three records");

        _log.Messages.Should().NotContain(m => m.Contains(SecretReason), "a reason is stored, never logged (ADR-015)");
    }

    [Fact]
    public async Task AnAbandonWithNoReason_IsRefused_AndNothingIsWritten()
    {
        (await Decide(IpRenewalDecisionKey.Abandon, "   ")).Code.Should().Be(IpRenewalDecisionRules.ReasonRequiredCode);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task AHold_PutsThePeriodOnHold_AndAPayClearsIt()
    {
        await Decide(IpRenewalDecisionKey.Hold);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeOnHold);
        Row.Contains("sprk_pipeline").Should().BeFalse();

        await Decide(IpRenewalDecisionKey.Pay, at: At.AddDays(1));
        Option(Row, "sprk_outcome").Should().BeNull("On hold is cleared by a Pay");
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    [Fact]
    public async Task ARepeat_IsAlreadyWritten_AndWritesNothing()
    {
        await Decide(IpRenewalDecisionKey.Pay);

        (await Decide(IpRenewalDecisionKey.Pay)).Should()
            .Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, Renewal, IpRenewalDecisionRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle();
    }

    // =====================================================================================
    // The Decision Record (closure): bound by the RECOMPUTED id
    // =====================================================================================

    public static TheoryData<string> BadRecords => new()
    {
        "another period's record",
        "no record",
        "created by the BFF identity",
        "created by a person",
        "created on someone's behalf",
        "changed by a person",
        "changed on someone's behalf",
        "regarding another right",
        "another action code",
        "no decider",
        "the HOLD record for a PAY",
    };

    [Theory]
    [MemberData(nameof(BadRecords))]
    public async Task ARecordThatIsNotThisDecisions_IsRefused_AndNothingIsWritten(string bad)
    {
        Guid recordId = bad switch
        {
            // A Pay record for period 3 cannot pass for period 4 of the same right (rules-engine TRUST flag).
            "another period's record" => EngineRecord(IpRenewalDecisionKey.Pay, IpRenewalRowId.RowIdOf(Right, null, 3)),
            "no record" => EngineIdNow(IpRenewalDecisionKey.Pay),
            "created by the BFF identity" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["createdby"] = new EntityReference("systemuser", Me)),
            "created by a person" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["createdby"] = new EntityReference("systemuser", Person)),
            "created on someone's behalf" => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r["createdonbehalfby"] = new EntityReference("systemuser", Person)),
            "changed by a person" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["modifiedby"] = new EntityReference("systemuser", Person)),
            "changed on someone's behalf" => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r["modifiedonbehalfby"] = new EntityReference("systemuser", Person)),
            "regarding another right" => EngineRecord(IpRenewalDecisionKey.Pay,
                change: r => r[IpRenewalDecisionWriter.RecordRightColumn] = new EntityReference("sprk_ipright", OtherRight)),
            "another action code" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["sprk_actioncode"] = "ip-close-abandoned"),
            "no decider" => EngineRecord(IpRenewalDecisionKey.Pay, change: r => r.Attributes.Remove("sprk_confirmedby")),
            "the HOLD record for a PAY" => EngineRecord(IpRenewalDecisionKey.Hold),
            _ => throw new ArgumentOutOfRangeException(nameof(bad)),
        };

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: recordId);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.DecisionRecordInvalidCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalDecisionRules.DecisionRecordInvalidCode));
    }

    /// <summary>The BFF changes the record's owner when the family is made secure or opened again.</summary>
    [Fact]
    public async Task ARecordTheBffChangedLast_IsStillThisDecisions()
    {
        var recordId = EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["modifiedby"] = new EntityReference("systemuser", Me));

        (await Decide(IpRenewalDecisionKey.Pay, recordId: recordId)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("the writer")]
    [InlineData("the BFF")]
    public async Task ARecordWhoseIdentitiesCannotBeLookedUpNow_IsUnavailable_AndNothingIsWritten(string unknown)
    {
        var recordId = EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["modifiedby"] = new EntityReference("systemuser", Me));
        if (unknown == "the writer")
            _identityFault = new TimeoutException("scripted");
        else
            _bffLookUpFault = new TimeoutException("scripted");

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: recordId);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.UnavailableCode));
        _transactions.Should().BeEmpty();
    }

    /// <summary>No BFF identity in the configuration or the environment has a log code of its own, once; a look-up that failed does not carry it. The
    /// answer is the same for all three.</summary>
    [Theory]
    [InlineData("none is configured", 1)]
    [InlineData("none has a user in the environment", 1)]
    [InlineData("the look-up fails", 0)]
    public async Task ARecordTheWriterDidNotChangeLast_WhenNoBffIdentityIsKnown_IsUnavailable_AndLogsItsOwnCodeOnce(string why, int times)
    {
        var recordId = EngineRecord(IpRenewalDecisionKey.Pay, change: r => r["modifiedby"] = new EntityReference("systemuser", Me));
        switch (why)
        {
            case "none is configured": _bffApplications = []; break;
            case "none has a user in the environment": _bffUserIsAbsent = true; break;
            default: _bffLookUpFault = new TimeoutException("scripted"); break;
        }

        var result = await Decide(IpRenewalDecisionKey.Pay, recordId: recordId);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalDecisionRules.UnavailableCode));
        _transactions.Should().BeEmpty();
        var logged = _log.Entries.Where(e => e.Message.Contains("application_decision_record.no_bff_identity")).ToList();
        logged.Should().HaveCount(times);
        logged.Count(e => e.Level == LogLevel.Error && e.Message.Contains(recordId.ToString("D"))).Should().Be(times);
    }

    // =====================================================================================
    // The row (uac-r2 condition 2; the history's per-row check)
    // =====================================================================================

    public static TheoryData<string, string> RowsThatTakeNoDecision => new()
    {
        { "no row", IpRenewalDecisionRules.NotFoundCode },
        { "a person created it", IpRenewalDecisionRules.NotFoundCode },
        { "a person created it, by an application", IpRenewalDecisionRules.NotFoundCode },
        { "the right is inactive", IpRenewalDecisionRules.NotFoundCode },
        { "on someone's behalf", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "another application created it", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "it names another right", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "it names no right", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "it names a design item", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "it names another period", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "its outcome is not a known value", IpRenewalPeriodRules.HistoryUnreadableCode },
        { "its creator is not found", IpRenewalPeriodRules.HistoryUnreadableCode },
    };

    [Theory]
    [MemberData(nameof(RowsThatTakeNoDecision))]
    public async Task ARowThatDoesNotCount_IsRefused_ByWhatItIs(string kind, string code)
    {
        switch (kind)
        {
            case "no row": _renewals.Clear(); break;
            case "a person created it": Row["createdby"] = new EntityReference("systemuser", Person); break;
            case "a person created it, by an application":
                Row["createdby"] = new EntityReference("systemuser", Person);
                Row["createdonbehalfby"] = new EntityReference("systemuser", IpRenewalSamples.OtherApplication);
                break;
            case "on someone's behalf": Row["createdonbehalfby"] = new EntityReference("systemuser", Person); break;
            case "another application created it": Row["createdby"] = new EntityReference("systemuser", IpRenewalSamples.OtherApplication); break;
            case "it names no right": Row.Attributes.Remove("sprk_rightid"); break;
            case "it names a design item": Row["sprk_designitemid"] = new EntityReference("sprk_ipdesignitem", Guid.NewGuid()); break;
            case "it names another period": Row["sprk_periodnumber"] = 9; break;
            case "its outcome is not a known value": Row["sprk_outcome"] = new OptionSetValue(100000006); break;
            case "its creator is not found": Row["createdby"] = new EntityReference("systemuser", IpRenewalSamples.MissingUser); break;
            case "it names another right":
                Row["sprk_rightid"] = new EntityReference("sprk_ipright", OtherRight);
                _rights[OtherRight] = new Entity(IpRenewalPeriodWriter.RightTable, OtherRight) { ["statecode"] = new OptionSetValue(0) };
                break;
            case "the right is inactive": _rights[Right]["statecode"] = new OptionSetValue(1); break;
        }

        var result = await Decide(IpRenewalDecisionKey.Pay);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, code, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        var standing = await Standing();
        (standing.Outcome, standing.Code, standing.PeriodStanding).Should().Be((IpRenewalWriteOutcome.Refused, code, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task ACreatorThatCannotBeRead_IsUnavailable_AndTheRetryDecides()
    {
        // A failed read is no answer about the row.
        EngineRecord(IpRenewalDecisionKey.Pay);
        Row["createdby"] = new EntityReference("systemuser", IpRenewalSamples.UnknownUser);

        (await Decide(IpRenewalDecisionKey.Pay)).Should().Be(
            new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalPeriodRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();

        Row["createdby"] = new EntityReference("systemuser", Me);
        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("standing")]
    [InlineData("closure")]
    public async Task ARowPutBackBetweenTheTwoReads_IsChanged_AndTheSameCallAgainWritesUnderItsOwnRightsLease(string entry)
    {
        // The first read names another right, whose lease is taken; the second finds the row at its own right again.
        _rights[OtherRight] = new Entity(IpRenewalPeriodWriter.RightTable, OtherRight) { ["statecode"] = new OptionSetValue(0) };
        Instruct(_rights[Right], PayAuto);
        Row["sprk_rightid"] = new EntityReference("sprk_ipright", OtherRight);
        var leases = new List<string>();
        _lease.OnAcquire = id =>
        {
            leases.Add(id);
            Row["sprk_rightid"] = new EntityReference("sprk_ipright", Right);
        };
        Task<IpRenewalWriteResult> Call() => entry == "standing" ? Standing() : Decide(IpRenewalDecisionKey.Pay);

        var first = await Call();

        first.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _standingRecords.Requests.Should().BeEmpty("no record is written either");
        Row.Contains("sprk_decision").Should().BeFalse();

        (await Call()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        leases.Should().Equal(IpRenewalPeriodWriter.LeaseIdOf(OtherRight), IpRenewalPeriodWriter.LeaseIdOf(Right));
    }

    [Fact]
    public async Task ASoundRow_IsDecided_WhileAnotherRowOfItsRightIsUnreadable()
    {
        var other = IpRenewalRowId.RowIdOf(Right, null, 3);
        _renewals[other] = RowAt(other, Right, IpRenewalSamples.OtherApplication);

        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
    }

    // =====================================================================================
    // Race, lease, entry binding
    // =====================================================================================

    [Fact]
    public async Task ARowChangedAfterTheRead_IsUnavailableChanged_NeverOverwritten_AndTheRetryJudgesAgain()
    {
        // uac-r2 U6: W3 and W5 race on one row; W3's update lands between W5's read and W5's update.
        _beforeApply = () =>
        {
            _beforeApply = null;
            Row["sprk_duedate"] = new DateTime(2026, 7, 1);
            Row.RowVersion = IpRenewalPeriodWriterTests.NextVersion(Row.RowVersion);
        };

        var first = await Decide(IpRenewalDecisionKey.Pay);

        first.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, Renewal, IpRenewalDecisionRules.ChangedCode, IpRenewalPeriodStanding.Open));
        Row.Contains("sprk_decision").Should().BeFalse("nothing was written");
        (await Decide(IpRenewalDecisionKey.Pay)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 7, 1), "W3's dates stand");
    }

    [Fact]
    public async Task AHeldLease_IsUnavailableBusy()
    {
        var held = await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None);
        held.Status.Should().Be(ScheduledJobLeaseStatus.Granted);

        (await Decide(IpRenewalDecisionKey.Pay)).Code.Should().Be(IpRenewalDecisionRules.BusyCode);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public void TheRecordsRightLookup_IsTheSharedRegardingMapsColumn() =>
        Sprk.Bff.Api.Services.Workspace.TodoRegardingBuilder.RegardingLookupsByHostTable[IpRenewalDecisionWriter.RecordTable]["sprk_ipright"]
            .Should().Be(IpRenewalDecisionWriter.RecordRightColumn);

    [Fact]
    public async Task APayloadBuiltForOneEntry_IsRefusedByTheOther()
    {
        var closure = IpRenewalDecisionInput.ForClosure(Renewal, IpRenewalDecisionKey.Pay, EngineRecord(IpRenewalDecisionKey.Pay), null, At);
        var outcome = IpRenewalDecisionInput.ForOutcome(Renewal, new DateOnly(2026, 5, 20), Task4, At);

        (await Writer().RecordOutcomeAsync(closure, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.PayloadInvalidCode);
        (await Writer().RecordClosureDecisionAsync(outcome, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.PayloadInvalidCode);
        _transactions.Should().BeEmpty();
    }

    // =====================================================================================
    // The outcome entry: the due-date Task Completed, confirmed by the engine
    // =====================================================================================

    [Fact]
    public async Task AConfirmedDueTask_SetsPaid_PaidOn_AndThePipeline_AndARepeatIsAlreadyWritten()
    {
        _confirmation.Known.Add((Task4, Right, 4));
        var input = IpRenewalDecisionInput.ForOutcome(Renewal, new DateOnly(2026, 5, 20), Task4, At);

        (await Writer().RecordOutcomeAsync(input, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomePaid);
        Row.GetAttributeValue<DateTime>("sprk_paidon").Should().Be(new DateTime(2026, 5, 20));
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelinePaidAwaitingReceipt);
        Row.Contains("sprk_decision").Should().BeFalse("the outcome entry writes no decision");
        _confirmation.Asked.Should().ContainSingle().Which.Should().Be((Task4, Right, 4), "the period comes from the trusted row's W3 id");

        (await Writer().RecordOutcomeAsync(input, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task AnUnconfirmedTask_IsRefused_AndTheProductionStubConfirmsNothing()
    {
        var input = IpRenewalDecisionInput.ForOutcome(Renewal, new DateOnly(2026, 5, 20), Task4, At);

        (await Writer().RecordOutcomeAsync(input, CancellationToken.None)).Code.Should().Be(IpRenewalDecisionRules.TaskUnconfirmedCode);
        (await Writer(new NoEngineRenewalTaskConfirmation()).RecordOutcomeAsync(input, CancellationToken.None)).Code
            .Should().Be(IpRenewalDecisionRules.TaskUnconfirmedCode);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOutcomeAfterAnAbandon_IsDecisionClosed()
    {
        await Decide(IpRenewalDecisionKey.Abandon, SecretReason);
        _confirmation.Known.Add((Task4, Right, 4));

        var result = await Writer().RecordOutcomeAsync(
            IpRenewalDecisionInput.ForOutcome(Renewal, new DateOnly(2026, 5, 20), Task4, At), CancellationToken.None);

        result.Code.Should().Be(IpRenewalDecisionRules.DecisionClosedCode);
        Option(Row, "sprk_outcome").Should().Be(IpFactCodes.OutcomeAbandoned);
    }

    // =====================================================================================
    // The scripted Dataverse
    // =====================================================================================

    private static Entity RowAt(Guid id, Guid right, Guid creator, DateTime? created = null) => new Entity(IpRenewalPeriodWriter.Table, id)
    {
        ["createdon"] = created ?? Shared.Ip.IpPeriodCloseSamples.RowCreatedAt,
        ["createdby"] = new EntityReference("systemuser", creator),
        ["sprk_rightid"] = new EntityReference("sprk_ipright", right),
        ["sprk_periodnumber"] = 4,
        ["sprk_duedate"] = new DateTime(2026, 6, 1),
        ["sprk_graceperiodend"] = new DateTime(2026, 12, 1),
    }.Versioned("1");

    private EntityCollection Query(QueryExpression q)
    {
        if (Shared.Ip.IpReinstatementSamples.IsSearch(q))
            return Reinstatements(q);

        // The right's renewal rows, or those at given ids.
        if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0 && _historyFault is { } historyFault)
            throw historyFault;
        if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0)
            return new EntityCollection(_renewals.Values.Where(r => Shared.Ip.InMemoryEntityWorld.Matches(r, q.Criteria)).Select(r => Selected(r, q)).ToList());

        // The re-send's record search (task 064) is the one query with several conditions.
        if (q.EntityName == IpRenewalDecisionWriter.RecordTable && q.Criteria.Conditions.Count > 1)
        {
            _recordSearches.Add(q);
            return _recordSearchFault is { } fault ? throw fault : Matching(_records.Values.Select(Copy), q);
        }

        // The records at a set of ids, whoever wrote them.
        if (q.EntityName == IpRenewalDecisionWriter.RecordTable && q.Criteria.Conditions[0].Operator == ConditionOperator.In)
            return new EntityCollection(_records.Values.Where(r => Shared.Ip.InMemoryEntityWorld.Matches(r, q.Criteria)).Select(Copy).ToList());

        var condition = q.Criteria.Conditions.Single();
        var value = (Guid)condition.Values.Single();
        if (q.EntityName == "systemuser" && condition.AttributeName == "applicationid" && value == BffApplication)
            return _bffLookUpFault is { } bffFault ? throw bffFault : new EntityCollection(_bffUserIsAbsent ? [] : [new Entity("systemuser", Me)]);
        var table = q.EntityName switch
        {
            IpRenewalPeriodWriter.Table => _renewals,
            IpRenewalPeriodWriter.RightTable => _rights,
            IpRenewalDecisionWriter.RecordTable => _records,
            "sprk_ipfamily" => _families,
            "sprk_ipclosedreason_ref" => _closedReasons,
            _ => throw new InvalidOperationException($"Unexpected query {q.EntityName}."),
        };
        return new EntityCollection(table.TryGetValue(value, out var row) ? [q.EntityName == IpRenewalPeriodWriter.Table ? Selected(row, q) : Copy(row)] : []);
    }

    /// <summary>Dataverse keeps a date-time to the whole second (uac-r2 review 2 of 064a, F4): the double stores what Dataverse would.</summary>
    internal static DateTime StoredAsDataverse(DateTime t) => new(t.Ticks - (t.Ticks % TimeSpan.TicksPerSecond), t.Kind);

    private void Apply(IReadOnlyList<OrganizationRequest> requests)
    {
        foreach (var request in requests)
        {
            if (request is not UpdateRequest { Target: { LogicalName: IpRenewalPeriodWriter.Table } row } update)
                throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
            var stored = _renewals[row.Id];
            if (update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches && row.RowVersion != stored.RowVersion)
                throw IpRenewalPeriodWriterTests.VersionMismatch(requests, requests.ToList().IndexOf(request));
            foreach (var (k, v) in row.Attributes)
            {
                if (v is null)
                    stored.Attributes.Remove(k);
                else
                    stored[k] = v is DateTime t ? StoredAsDataverse(t) : v;
            }

            stored.RowVersion = IpRenewalPeriodWriterTests.NextVersion(stored.RowVersion);
        }
    }

    private static Entity Copy(Entity e)
    {
        var copy = new Entity(e.LogicalName, e.Id) { RowVersion = e.RowVersion };
        foreach (var (k, v) in e.Attributes)
            copy[k] = v;
        return copy;
    }

    /// <summary>A renewal row as Dataverse answers it: only the columns the query names.</summary>
    private static Entity Selected(Entity row, QueryExpression query)
    {
        var copy = Copy(row);
        foreach (var column in row.Attributes.Keys.Where(c => !query.ColumnSet.AllColumns && !query.ColumnSet.Columns.Contains(c)))
            copy.Attributes.Remove(column);
        return copy;
    }

    /// <summary>The process-local lease, with a lease that can be lost (review 2, K): <see cref="LoseOnRenew"/> makes the n-th renewal answer
    /// false, as an expired or taken lease does.</summary>
    internal sealed class LosableLease : IScheduledJobLease
    {
        private readonly ProcessLocalScheduledJobLease _inner = new();

        public int Renewals { get; private set; }

        public int? LoseOnRenew { get; set; }

        /// <summary>Runs with the lease's id before each acquire: after W5's first read of the row, before its second.</summary>
        public Action<string>? OnAcquire { get; set; }

        /// <summary>Runs after each release: W5 has given its answer, and the request goes on without the lease.</summary>
        public Action? OnRelease { get; set; }

        /// <summary>What a renewal throws instead of answering (the lease store can't be reached); null: it answers.</summary>
        public Exception? RenewFault { get; set; }

        public bool IsDistributed => _inner.IsDistributed;

        public Task<ScheduledJobLeaseGrant> TryAcquireAsync(string jobId, DateTimeOffset? occurrenceUtc, TimeSpan duration, CancellationToken cancellationToken)
        {
            OnAcquire?.Invoke(jobId);
            return _inner.TryAcquireAsync(jobId, occurrenceUtc, duration, cancellationToken);
        }

        public Task<bool> RenewAsync(string jobId, string token, TimeSpan duration, CancellationToken cancellationToken) =>
            RenewFault is { } fault ? Task.FromException<bool>(fault)
            : ++Renewals == LoseOnRenew ? Task.FromResult(false) : _inner.RenewAsync(jobId, token, duration, cancellationToken);

        public async Task ReleaseAsync(string jobId, string token, CancellationToken cancellationToken)
        {
            await _inner.ReleaseAsync(jobId, token, cancellationToken);
            OnRelease?.Invoke();
        }
    }

    private sealed class StubConfirmation : IIpRenewalTaskConfirmation
    {
        public HashSet<(Guid Task, Guid Right, int Period)> Known { get; } = [];
        public List<(Guid Task, Guid Right, int Period)> Asked { get; } = [];

        public Task<IpRenewalTaskConfirmationAnswer> VerifyAsync(Guid taskEventId, Guid rightId, int periodNumber, CancellationToken ct)
        {
            Asked.Add((taskEventId, rightId, periodNumber));
            return Task.FromResult(Known.Contains((taskEventId, rightId, periodNumber))
                ? IpRenewalTaskConfirmationAnswer.Known
                : IpRenewalTaskConfirmationAnswer.NotKnown);
        }
    }
}
