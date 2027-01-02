using System.Reflection;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: <see cref="IpRenewalPeriodWriter.WouldCreateAsync"/> answers from the write's own checks. One case table is run through the
/// read and through the write, so the two give one answer. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    /// <summary>W3 and W5 over leases that fail on any call: the read takes none, and hands nothing off (the hand-off takes one).</summary>
    private Task<IpRenewalWouldCreate> WouldCreate(IpRenewalPeriod period, CancellationToken ct = default)
    {
        var noLease = new Mock<IScheduledJobLease>(MockBehavior.Strict).Object;
        var decisions = new IpRenewalDecisionWriter(
            _entities.Object, noLease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriter), _standing.WriteAsync,
            Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System,
            Shared.Ip.IpReinstatementSamples.Reader(_entities.Object), Shared.Ip.IpPeriodCloseSamples.MistakeReader(_entities.Object), _decisionLog);
        return new IpRenewalPeriodWriter(_entities.Object, _resolver, noLease, decisions, Shared.Ip.IpReinstatementSamples.Reader(_entities.Object), _restamper, _log).WouldCreateAsync(period, ct);
    }

    private void AssertOnlyRead()
    {
        _transactions.Should().BeEmpty();
        _standing.Requests.Should().BeEmpty();
        _resolver.Requests.Should().BeEmpty("the owner is resolved only at the write");
        _entities.Invocations.Select(i => i.Method.Name).Distinct().Should().BeSubsetOf(["RetrieveMultipleAsync", "RetrieveAsync", "GetCurrentIdentityIdAsync"]);
    }

    private sealed record RefusalCase(string Code, IpRenewalPeriod Period, Action<IpRenewalPeriodWriterTests> Arrange);

    /// <summary>THE case table: every final code W3 can answer before its write.</summary>
    private static readonly IReadOnlyDictionary<string, RefusalCase> Refusals = new Dictionary<string, RefusalCase>(StringComparer.Ordinal)
    {
        ["design item"] = new(IpRenewalPeriodRules.DesignItemUnsupportedCode, IpRenewalSamples.Period(4, designItem: "D-1"), _ => { }),
        ["payload"] = new(IpRenewalPeriodRules.PayloadInvalidCode, IpRenewalSamples.Period(4, kind: "NO_SUCH_KIND"), _ => { }),
        ["payload, before an inactive right"] = new(IpRenewalPeriodRules.PayloadInvalidCode, IpRenewalSamples.Period(4, kind: "NO_SUCH_KIND"),
            t => t._rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1)),
        ["right unavailable"] = new(IpRenewalPeriodRules.RightUnavailableCode, IpRenewalSamples.Period(4),
            t => t._rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1)),
        ["right closed"] = new(IpRenewalPeriodRules.RightClosedCode, IpRenewalSamples.Period(4), t => t.SetLifecycle(IpStatusRules.ClosedLifecycle)),
        ["right closed, before the scope"] = new(IpRenewalPeriodRules.RightClosedCode, IpRenewalSamples.Period(4), t =>
        {
            t.SetLifecycle(IpStatusRules.ClosedLifecycle);
            t.SetScope(IpFactCodes.RenewalScopeOff, null);
        }),
        ["scope off"] = new(IpRenewalPeriodRules.ScopeOffCode, IpRenewalSamples.Period(4), t => t.SetScope(null, IpFactCodes.RenewalScopeOff)),
        ["scope unknown"] = new(IpRenewalPeriodRules.ScopeUnknownCode, IpRenewalSamples.Period(4), t => t.SetScope(ScopeUnknown, null)),
        ["scope off, before a foreign row"] = new(IpRenewalPeriodRules.ScopeOffCode, IpRenewalSamples.Period(4), t =>
        {
            t.SetScope(IpFactCodes.RenewalScopeOff, null);
            t.StoreRow("foreign");
        }),
        ["scope off, before an unreadable history"] = new(IpRenewalPeriodRules.ScopeOffCode, IpRenewalSamples.Period(4), t =>
        {
            t.SetScope(IpFactCodes.RenewalScopeOff, null);
            t.StoreRow("unreadable");
        }),
        ["history unreadable, at the id"] = new(IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalSamples.Period(4), t => t.StoreRow("unreadable")),
        ["history unreadable, no row at the id"] = new(IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalSamples.Period(5), t => t.StoreRow("unreadable")),
        ["history unreadable, an intact row at the id"] = new(IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalSamples.Period(4), t =>
        {
            t.StoreRow("updated");
            t._renewals[IdOf(3)] = Renumbered(StoredRowFor(IpRenewalSamples.Period(3), Me), 9);
        }),
        ["history unreadable, before a foreign row"] = new(IpRenewalPeriodRules.HistoryUnreadableCode, IpRenewalSamples.Period(4), t =>
        {
            t.StoreRow("foreign");
            t._renewals[IdOf(3)] = Renumbered(StoredRowFor(IpRenewalSamples.Period(3), Me), 9);
        }),
        ["foreign row"] = new(IpRenewalPeriodRules.IdForeignCode, IpRenewalSamples.Period(4), t => t.StoreRow("foreign")),
        ["recorded, at the id"] = new(IpRenewalPeriodRules.PeriodRecordedCode, IpRenewalSamples.Period(4), t => t.StoreRow("paid, other values")),
        ["recorded, a later period"] = new(IpRenewalPeriodRules.PeriodRecordedCode, IpRenewalSamples.Period(3), t => t.StoreRow("paid, same values")),
        ["not open, at the id"] = new(IpRenewalPeriodRules.PeriodNotOpenCode, IpRenewalSamples.Period(4), t => t.StoreRow("cancelled, other values")),
        ["another period open"] = new(IpRenewalPeriodRules.PeriodNotOpenCode, IpRenewalSamples.Period(5), t => t.StoreRow("already written")),
        ["reinstatement not trusted, the row at the id"] = new(IpRenewalPeriodRules.ReinstatementNotTrustedCode, IpRenewalSamples.Period(4), t =>
        {
            t.StoreRow("updated");
            t.StoreUntrustedReinstatement();
        }),
        ["reinstatement not trusted, before an unreadable history"] = new(IpRenewalPeriodRules.ReinstatementNotTrustedCode, IpRenewalSamples.Period(4), t =>
        {
            t.StoreRow("unreadable");
            t.StoreUntrustedReinstatement();
        }),
        ["a period that lapsed"] = new(IpRenewalPeriodRules.PeriodNotOpenCode, IpRenewalSamples.Period(5), t => t.StoreReinstatement(5)),
        ["after an abandon"] = new(IpRenewalPeriodRules.AfterAbandonCode, IpRenewalSamples.Period(5),
            t => t._renewals[IdOf(4)] = WithOutcome(StoredRowFor(IpRenewalSamples.Period(4), Me), IpFactCodes.OutcomeAbandoned)),
    };

    public static TheoryData<string> RefusalNames() => new(Refusals.Keys);

    [Theory]
    [MemberData(nameof(RefusalNames))]
    public async Task ARefusal_IsTheSameCode_FromTheReadAndFromTheWrite(string name)
    {
        var refusal = Refusals[name];
        refusal.Arrange(this);

        (await WouldCreate(refusal.Period)).Should().Be(new IpRenewalWouldCreate.No(refusal.Code));
        AssertOnlyRead();

        var written = await Writer().WriteFreshAsync(refusal.Period, CancellationToken.None);
        (written.Outcome, written.Code).Should().Be((IpRenewalWriteOutcome.Refused, refusal.Code));
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public void TheCaseTable_HoldsEveryCodeOfW3_ButTheOnesItCannotAnswerBeforeItsWrite()
    {
        var elsewhere = new[]
        {
            // Not refusals: the write's results, its retryable codes and its warnings.
            IpRenewalPeriodRules.WrittenCode, IpRenewalPeriodRules.UpdatedCode, IpRenewalPeriodRules.AlreadyWrittenCode, IpRenewalPeriodRules.BusyCode,
            IpRenewalPeriodRules.UnavailableCode, IpRenewalPeriodRules.ChangedCode, IpRenewalPeriodRules.LeaseLostCode, IpRenewalPeriodRules.StandingPendingCode,
            IpRenewalPeriodRules.ReinstatementUnavailableCode, IpRenewalPeriodRules.FamilyUnknownCode,
            IpRenewalPeriodRules.EngineValueRestoredCode, IpRenewalPeriodRules.ClosedPeriodReplannedCode,
            // About the caller's state, which the read takes none of; and the owner, resolved only at the write.
            IpRenewalPeriodRules.RowStateMismatchCode, IpRenewalPeriodRules.OwnerUnresolvedCode,
        };
        var all = typeof(IpRenewalPeriodRules).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.IsLiteral && f.Name.EndsWith("Code", StringComparison.Ordinal)).Select(f => (string)f.GetRawConstantValue()!);

        Refusals.Values.Select(r => r.Code).Distinct().Should().BeEquivalentTo(all.Except(elsewhere));
    }

    [Fact]
    public async Task NoRow_AndNothingInTheWay_IsYes_AndTheWriteThenCreatesIt()
    {
        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Yes());
        AssertOnlyRead();

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Theory]
    [InlineData("updated", IpRenewalPeriodRules.UpdatedCode)]
    [InlineData("already written", IpRenewalPeriodRules.AlreadyWrittenCode)]
    [InlineData("paid, same values", IpRenewalPeriodRules.AlreadyWrittenCode)]
    [InlineData("cancelled, same values", IpRenewalPeriodRules.AlreadyWrittenCode)]
    public async Task ARowThatIsThere_IsNo_WithItsDecisionsCode(string row, string code)
    {
        StoreRow(row);

        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.No(code));
        AssertOnlyRead();
    }

    [Fact]
    public async Task AYes_PromisesNoOwner()
    {
        _resolver.TeamId = null;

        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Yes());
        AssertOnlyRead();

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.OwnerUnresolvedCode);
    }

    [Fact]
    public async Task AFaultAtAnyRead_IsUnavailable_NeverAYesOrANo()
    {
        SetScope(null, IpFactCodes.RenewalScopeEngineManaged);
        _renewals[IdOf(9)] = StoredRowFor(IpRenewalSamples.Period(9), Person);
        var reads = 0;
        var ofReinstatement = 0;
        _beforeRead = q =>
        {
            reads++;
            if (IsReinstatementSearch(q))
                ofReinstatement = reads;
        };
        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Yes(), "the control: every read answers");
        var total = reads;
        total.Should().BeGreaterThanOrEqualTo(7, "the identity, the right, the scope's right and family, the right's rows, their creator and its reinstatement");
        ofReinstatement.Should().BePositive();

        for (var faulted = 1; faulted <= total; faulted++)
        {
            reads = 0;
            var at = faulted;
            _beforeRead = _ =>
            {
                if (++reads == at)
                    throw new TimeoutException("a value that must not be logged");
            };

            (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(
                new IpRenewalWouldCreate.Unavailable(at == ofReinstatement ? IpRenewalPeriodRules.ReinstatementUnavailableCode : IpRenewalPeriodRules.UnavailableCode),
                $"read {at} of {total} faulted");
            reads.Should().Be(at, "nothing is read after a fault");
        }

        AssertOnlyRead();
        _log.Entries.Count(e => e.Message.Contains(IpRenewalPeriodRules.UnavailableCode)).Should().Be(total - 1);
        _log.Entries.Count(e => e.Message.Contains(IpRenewalPeriodRules.ReinstatementUnavailableCode)).Should().Be(1);
        _log.Entries.Should().NotContain(e => e.Message.Contains("must not be logged"));
    }

    [Fact]
    public async Task ARowWithoutAVersion_IsUnavailable_AsForTheWrite()
    {
        StoreRow("already written");
        _renewals[IdOf(4)].RowVersion = null;

        (await WouldCreate(IpRenewalSamples.Period(4))).Should().Be(new IpRenewalWouldCreate.Unavailable(IpRenewalPeriodRules.UnavailableCode));
        AssertOnlyRead();
    }

    [Fact]
    public async Task ACancelledRead_IsRethrown()
    {
        using var source = new CancellationTokenSource();
        _beforeRead = _ =>
        {
            source.Cancel();
            source.Token.ThrowIfCancellationRequested();
        };

        await FluentActions.Awaiting(() => WouldCreate(IpRenewalSamples.Period(4), source.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
