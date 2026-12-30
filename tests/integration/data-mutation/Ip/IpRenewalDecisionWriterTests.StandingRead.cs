using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405n (uac-r2 2026-12-24): how a period stands, read without writing (<c>ReadPeriodStandingAsync</c>), beside the standing entry
/// over the same data. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private Task<IpRenewalStandingAnswer> ReadStanding(Guid? right = null, int period = 4, CancellationToken ct = default) =>
        Writer().ReadPeriodStandingAsync(Renewal, right ?? Right, period, ct);

    private static (IpRenewalPeriodStanding? Standing, string? Refused, string? Unavailable) Parts(IpRenewalStandingAnswer answer) =>
        (answer.Standing, answer.RefusedCode, answer.UnavailableCode);

    /// <summary>The right's lease can be taken again, and nothing was written since <paramref name="writes"/>.</summary>
    private async Task NothingWrittenAndTheLeaseIsFree((int Transactions, int Records) writes)
    {
        (_transactions.Count, _standingRecords.Requests.Count).Should().Be(writes);
        _lease.OnAcquire = null;
        var free = await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None);
        free.Token.Should().NotBeNull("the lease was given back");
        await _lease.ReleaseAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), free.Token!, CancellationToken.None);
    }

    public static TheoryData<string, string> StandingsOfNow => new()
    {
        { "confirmed", "StandingAbandoned" },
        { "no record", "Open" },
        { "two records", "Open" },
        { "a record a person changed", "Open" },
        { "a record of another decision", "Open" },
        { "the instruction was withdrawn", "Open" },
        { "ASK", "Open" },
        { "Monitor only", "Open" },
        { "scope Off", "Open" },
        { "scope unknown", "Open" },
        { "a person's Pay", "Open" },
        { "a person's Abandon", "Settled" },
        { "paid", "Settled" },
        { "the right is closed as lapsed", "Settled" },
        { "the pipeline says lapsed", "Settled" },
        { "the right is closed for another reason", "StandingAbandoned" },
        { "the closed reason cannot be read", "Open" },
    };

    [Theory(DisplayName = "IP renewal W5 (405n): over the same data the read and the standing entry, where that writes nothing, give one standing, also when the entry itself is refused or undecided; the read writes nothing, counts nothing and gives the lease back")]
    [MemberData(nameof(StandingsOfNow))]
    public async Task TheRead_AndTheStandingEntry_GiveOneStanding(string kind, string expected)
    {
        var record = await WrittenStandingAbandon();
        var decided = DecidedOnOfTheRecordIn(_records);
        switch (kind)
        {
            case "no record": _records.Clear(); break;
            case "two records": AnotherRecord(record, Renewal); break;
            case "a record a person changed": record["modifiedby"] = new EntityReference("systemuser", Person); break;
            case "a record of another decision": record["sprk_factsnapshot"] = FactsSnapshot(Renewal, IpRenewalDecisionRules.DecisionPay, null); break;
            case "the instruction was withdrawn": Instruct(_rights[Right], null); break;
            case "ASK": Instruct(_rights[Right], Ask); break;
            case "Monitor only": Instruct(_rights[Right], DoNotRenew, scope: IpFactCodes.RenewalScopeMonitorOnly); break;
            case "scope Off": Instruct(_rights[Right], DoNotRenew, scope: IpFactCodes.RenewalScopeOff); break;
            case "scope unknown": Instruct(_rights[Right], DoNotRenew, scope: 1); break;
            case "a person's Pay": Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionPay, IpRenewalDecisionRules.ActorUser); break;
            case "a person's Abandon": Stored(IpFactCodes.OutcomeAbandoned, IpRenewalDecisionRules.DecisionAbandon, IpRenewalDecisionRules.ActorUser); break;
            case "paid": Stored(outcome: IpFactCodes.OutcomePaid); break;
            case "the right is closed as lapsed": CloseRight("LAPSED"); break;
            case "the pipeline says lapsed": Stored(pipeline: IpRenewalDecisionRules.PipelineLapsed); break;
            case "the right is closed for another reason": CloseRight("EXPIRED"); break;
            case "the closed reason cannot be read": CloseRight(null); break;
        }

        var writes = (_transactions.Count, _standingRecords.Requests.Count);
        _log.Entries.Clear();

        var read = await ReadStanding();

        Parts(read).Should().Be((Enum.Parse<IpRenewalPeriodStanding>(expected), null, null));
        _log.Entries.Should().ContainSingle("no line of a skipped or unapplied decision").Which.Message.Should()
            .Contain(Right.ToString("D")).And.Contain(Renewal.ToString("D")).And.Contain(expected);
        await NothingWrittenAndTheLeaseIsFree(writes);
        DateTime? decidedOn = expected == "StandingAbandoned" ? decided : null;
        read.DecidedOn.Should().Be(decidedOn, "the moment belongs to a standing abandoned period and to no other");
        var entry = await Standing();
        (entry.PeriodStanding, entry.DecidedOn).Should().Be((read.Standing!.Value, decidedOn));
        (_transactions.Count, _standingRecords.Requests.Count).Should().Be(writes, "the test's premise: the entry writes nothing here");
    }

    [Theory(DisplayName = "IP renewal W5 (405n): a row that does not count, or a right that is not active, is refused with the standing entry's code, and is never an open period")]
    [MemberData(nameof(RowsThatTakeNoDecision))]
    public async Task ARowTheEntryRefuses_IsRefusedByTheRead(string kind, string code)
    {
        await ARowThatDoesNotCount_IsRefused_ByWhatItIs(kind, code);

        Parts(await ReadStanding()).Should().Be((null, code, null));

        await NothingWrittenAndTheLeaseIsFree((0, 0));
    }

    [Theory(DisplayName = "IP renewal W5 (405n): a sound row that is about another right or another period than the caller names is changed, never an answer")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARowOfAnotherRightOrPeriod_IsChanged(bool right)
    {
        _rights[OtherRight] = new Entity(IpRenewalPeriodWriter.RightTable, OtherRight) { ["statecode"] = new OptionSetValue(0) };

        Parts(await (right ? ReadStanding(OtherRight) : ReadStanding(period: 5))).Should().Be((null, null, IpRenewalDecisionRules.ChangedCode));

        await NothingWrittenAndTheLeaseIsFree((0, 0));
    }

    [Fact(DisplayName = "IP renewal W5 (405n): the right's lease is held by another: busy after one try, nothing is read")]
    public async Task TheLeaseIsHeld_IsBusy()
    {
        await WrittenStandingAbandon();
        var held = await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None);
        var tries = 0;
        _lease.OnAcquire = _ => tries++;
        _entities.Invocations.Clear();

        Parts(await ReadStanding()).Should().Be((null, null, IpRenewalDecisionRules.BusyCode));

        tries.Should().Be(1);
        _entities.Invocations.Should().BeEmpty();
        (await _lease.RenewAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), held.Token!, TimeSpan.FromMinutes(1), CancellationToken.None)).Should().BeTrue("the other keeps it");
    }

    [Theory(DisplayName = "IP renewal W5 (405n): the lease is renewed once before the answer; lost by then, or a fault of the lease store or of a read: unavailable, and the lease is given back")]
    [InlineData("nothing", null)]
    [InlineData("the lease is lost", IpRenewalDecisionRules.LeaseLostCode)]
    [InlineData("the lease store faults", IpRenewalDecisionRules.UnavailableCode)]
    [InlineData("the search for the record faults", IpRenewalDecisionRules.UnavailableCode)]
    [InlineData("the record writer is not known", IpRenewalDecisionRules.UnavailableCode)]
    public async Task AFault_IsUnavailable_AndTheLeaseIsGivenBack(string kind, string? code)
    {
        await WrittenStandingAbandon();
        var writes = (_transactions.Count, _standingRecords.Requests.Count);
        var renewals = _lease.Renewals;
        switch (kind)
        {
            case "the lease is lost": _lease.LoseOnRenew = renewals + 1; break;
            case "the lease store faults": _lease.RenewFault = new TimeoutException("scripted"); break;
            case "the search for the record faults": _recordSearchFault = new TimeoutException("scripted"); break;
            case "the record writer is not known": _identityFault = new TimeoutException("scripted"); break;
        }

        Parts(await ReadStanding()).Should().Be((code is null ? IpRenewalPeriodStanding.StandingAbandoned : null, null, code));

        (_lease.Renewals - renewals).Should().Be(kind is "nothing" or "the lease is lost" ? 1 : 0);
        await NothingWrittenAndTheLeaseIsFree(writes);
    }

    [Fact(DisplayName = "IP renewal W5 (405n): a cancellation is thrown, and the lease is given back")]
    public async Task ACancellation_IsThrown_AndTheLeaseIsGivenBack()
    {
        await WrittenStandingAbandon();
        var writes = (_transactions.Count, _standingRecords.Requests.Count);
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        _recordSearchFault = new OperationCanceledException(source.Token);

        await FluentActions.Awaiting(() => ReadStanding(ct: source.Token)).Should().ThrowAsync<OperationCanceledException>();

        await NothingWrittenAndTheLeaseIsFree(writes);
    }
}
