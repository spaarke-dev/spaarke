using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a renewal row follows its right's family. After W3's create, outside its transaction and its lease, the core-ancestor
/// restamper's after-write step runs for the new row, here the real restamper over W3's own scripted rows. It writes the stamp column only and
/// never changes W3's answer. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private const string FamilyTable = "sprk_ipfamily";
    private static readonly Guid OtherFamily = Guid.Parse("06300000-0000-4000-8000-0000000000f2");
    private static readonly Guid ThirdFamily = Guid.Parse("06300000-0000-4000-8000-0000000000f3");

    /// <summary>What the step sent of a row: its table, the fields, and the row version it was conditional on.</summary>
    private readonly List<(string Table, Guid Id, string Version, IReadOnlyDictionary<string, object> Fields)> _stampWrites = [];

    /// <summary>The token of every call the step made.</summary>
    private readonly List<CancellationToken> _stampTokens = [];

    /// <summary>Runs when a write of the step arrives, before its row version is compared.</summary>
    private Action? _beforeStampWrite;

    private Exception? _stampReadFault;
    private Exception? _stampWriteFault;
    private Exception? _stampProbeFault;

    /// <summary>Puts the real restamper over W3's own rows and rights, through a Dataverse of its own, so its calls are told apart from W3's.</summary>
    private void StampOverTheRows(ILogger<CoreAncestorRestamper>? logger = null)
    {
        _rights[Right][IpRenewalPeriodWriter.FamilyStampColumn] = new EntityReference(FamilyTable, Family);
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(s => s.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] columns, CancellationToken ct) =>
            {
                _stampTokens.Add(ct);
                if (_stampReadFault is { } fault)
                    throw fault;
                return Shared.Ip.QueriedColumns.Of(columns, (table == IpRenewalPeriodWriter.Table ? _renewals : _rights)[id]);
            });
        dataverse.Setup(s => s.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken ct) =>
            {
                _stampTokens.Add(ct);
                _stampWrites.Add((table, id, version, fields));
                _beforeStampWrite?.Invoke();
                if (_stampWriteFault is { } fault)
                    throw fault;
                var row = _renewals[id];
                if (row.RowVersion != version)
                    throw new System.Data.DBConcurrencyException();
                foreach (var (column, value) in fields)
                    row[column] = value;
                row["modifiedby"] = new EntityReference("systemuser", Me);
                row.RowVersion = NextVersion(row.RowVersion);
                return Task.CompletedTask;
            });

        var resolver = new CoreAncestorResolver(
            dataverse.Object,
            (table, _) => _stampProbeFault is { } fault
                ? Task.FromException<IReadOnlySet<string>>(fault)
                : Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(table == IpRenewalPeriodWriter.Table
                    ? [IpRenewalPeriodWriter.RightColumn, IpRenewalPeriodWriter.FamilyStampColumn]
                    : [IpRenewalPeriodWriter.RightFamilyColumn, IpRenewalPeriodWriter.FamilyStampColumn])),
            NullLogger<CoreAncestorResolver>.Instance);
        _restamper = new CoreAncestorRestamper(dataverse.Object, resolver, logger ?? NullLogger<CoreAncestorRestamper>.Instance);
    }

    /// <summary>The right is re-filed: its family and its stamp, in the one write the key-field change makes.</summary>
    private void RefileRight(Guid family)
    {
        _rights[Right][IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference(FamilyTable, family);
        _rights[Right][IpRenewalPeriodWriter.FamilyStampColumn] = new EntityReference(FamilyTable, family);
        _families[family] = new Entity(FamilyTable, family);
    }

    /// <summary>The right is re-filed after W3 read it and before W3's create lands: the re-file's own cascade can't see the row.</summary>
    private void RefileDuringTheCreate(Guid family) => _beforeApply = _ =>
    {
        _beforeApply = null;
        RefileRight(family);
    };

    private Guid? FamilyOf(int period) => _renewals[IdOf(period)].GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.FamilyStampColumn)?.Id;

    private static IpRenewalWriteResult Result(IpRenewalWriteOutcome outcome, string code) => new(outcome, IdOf(4), code, IpRenewalPeriodStanding.Open);

    [Fact]
    public async Task ARightRefiledWhileItsRowIsCreated_TheRowEndsOnTheRightsCurrentFamily()
    {
        StampOverTheRows();
        RefileDuringTheCreate(OtherFamily);
        using var callers = new CancellationTokenSource();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), callers.Token);

        result.Should().Be(Result(IpRenewalWriteOutcome.Written, IpRenewalPeriodRules.WrittenCode));
        ((Entity)((CreateRequest)_transactions.Should().ContainSingle("one create, never a second").Subject[0]).Target)
            .GetAttributeValue<EntityReference>(IpRenewalPeriodWriter.FamilyStampColumn).Id.Should().Be(Family, "the family of the right as W3 judged it");
        FamilyOf(4).Should().Be(OtherFamily);
        var write = _stampWrites.Should().ContainSingle().Subject;
        (write.Table, write.Id, write.Version).Should().Be((IpRenewalPeriodWriter.Table, IdOf(4), "1"));
        write.Fields.Keys.Should().Equal([IpRenewalPeriodWriter.FamilyStampColumn], "the stamp column and no other");
        _stampTokens.Should().NotBeEmpty().And.OnlyContain(t => !t.CanBeCanceled, "the step doesn't take the caller's token");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task ARightRefiledAgainWhileTheStepWrites_TheRowStillEndsOnTheCurrentFamily()
    {
        StampOverTheRows();
        RefileDuringTheCreate(OtherFamily);
        _beforeStampWrite = () =>
        {
            _beforeStampWrite = null;
            RefileRight(ThirdFamily);
        };

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        FamilyOf(4).Should().Be(ThirdFamily);
        _stampWrites.Should().HaveCount(2);
    }

    /// <summary>Must-not-fire control: a right that stays where it is leaves nothing to write.</summary>
    [Fact]
    public async Task ARightThatStays_TheStepReadsTheRow_AndWritesNothing()
    {
        StampOverTheRows();

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);

        _stampTokens.Should().NotBeEmpty("the step ran");
        _stampWrites.Should().BeEmpty();
        FamilyOf(4).Should().Be(Family);
        _renewals[IdOf(4)].RowVersion.Should().Be("1");
    }

    [Fact]
    public async Task TheStep_RunsAfterTheLeaseIsReleased_AndBeforeTheStandingHandOff()
    {
        StampOverTheRows();
        InstructRight(PayAutoInstruction);
        RefileDuringTheCreate(OtherFamily);
        (int Transactions, int Records, ScheduledJobLeaseStatus Lease)? during = null;
        _beforeStampWrite = () =>
        {
            var lease = _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None).GetAwaiter().GetResult();
            during = (_transactions.Count, _records.Count, lease.Status);
            if (lease.Token is { } token)
                _lease.ReleaseAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), token, CancellationToken.None).GetAwaiter().GetResult();
        };

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        during.Should().Be((1, 0, ScheduledJobLeaseStatus.Granted), "the create is committed and the lease free; no standing decision yet");
        result.Should().Be(Result(IpRenewalWriteOutcome.Written, IpRenewalPeriodRules.WrittenCode), "the hand-off reads the row as the step left it");
        OptionOf(_renewals[IdOf(4)], IpRenewalDecisionRules.DecisionActorColumn).Should().Be(IpRenewalDecisionRules.ActorStanding);
        FamilyOf(4).Should().Be(OtherFamily);
    }

    private const string FaultText = "text of a fault";

    /// <summary>A failure of the step, and how W3 logs it: an unfinished report as a Warning, a throw as an Error.</summary>
    public static TheoryData<string, LogLevel> StepFailures() => new()
    {
        { "the row can't be read", LogLevel.Warning },
        { "the stamp can't be written", LogLevel.Warning },
        { "every write meets another version", LogLevel.Warning },
        { "the table's columns can't be read", LogLevel.Warning },
        { "the step throws", LogLevel.Error },
    };

    [Theory]
    [MemberData(nameof(StepFailures))]
    public async Task AStepThatFails_LeavesTheRowAndTheResult_CreatesNothingAgain_AndLogsIdsAndCodesOnly(string failure, LogLevel level)
    {
        StampOverTheRows(failure == "the step throws" ? new ThrowingLogger() : null);
        RefileDuringTheCreate(OtherFamily);
        switch (failure)
        {
            case "the row can't be read": _stampReadFault = new TimeoutException(FaultText); break;
            case "the stamp can't be written": _stampWriteFault = new InvalidOperationException(FaultText); break;
            case "every write meets another version": _stampWriteFault = new System.Data.DBConcurrencyException(FaultText); break;
            case "the table's columns can't be read": _stampProbeFault = new HttpRequestException(FaultText); break;
        }

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(Result(IpRenewalWriteOutcome.Written, IpRenewalPeriodRules.WrittenCode), "the row is created; the step changes no answer");
        _transactions.Should().ContainSingle("nothing is created again");
        _renewals.Should().ContainSingle().Which.Key.Should().Be(IdOf(4));
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2026, 6, 1));
        var line = _log.Entries.Should().ContainSingle(e => e.Level >= LogLevel.Warning).Subject;
        line.Level.Should().Be(level);
        line.Message.Should().Contain(IdOf(4).ToString()).And.NotContain(FaultText);

        // The next delivery finds the row W3 created: nothing to write, and no step.
        (_stampReadFault, _stampWriteFault, _stampProbeFault) = (null, null, null);
        _stampTokens.Clear();
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().ContainSingle();
        _stampTokens.Should().BeEmpty();
    }

    /// <summary>The step follows a create and nothing else: an update names no other right.</summary>
    [Theory]
    [InlineData("updated", nameof(IpRenewalWriteOutcome.Updated))]
    [InlineData("already written", nameof(IpRenewalWriteOutcome.AlreadyWritten))]
    [InlineData("foreign", nameof(IpRenewalWriteOutcome.Refused))]
    [InlineData("faulted", nameof(IpRenewalWriteOutcome.Unavailable))]
    public async Task WhereNoRowIsCreated_NoStepRuns(string stored, string outcome)
    {
        StampOverTheRows();
        if (stored == "faulted")
            _beforeApply = _ => throw new InvalidOperationException();
        else
            StoreRow(stored);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.ToString().Should().Be(outcome);

        _stampTokens.Should().BeEmpty();
    }

    [Fact]
    public async Task ARestampedRow_IsStillTheApplicationsOwn_ForTheEnginesReaderAndForW3()
    {
        StampOverTheRows();
        RefileDuringTheCreate(OtherFamily);
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        FamilyOf(4).Should().Be(OtherFamily, "the row was re-stamped");

        (await IpRenewalRowReader.ReadAsync(_entities.Object, Right, 4, Me, CancellationToken.None)).State.Should().Be(IpRenewalRowState.Found);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new NodaTime.LocalDate(2026, 5, 1)), CancellationToken.None)).Outcome
            .Should().Be(IpRenewalWriteOutcome.Updated);
        FamilyOf(4).Should().Be(OtherFamily, "an update leaves the stamp alone");
    }

    [Fact]
    public async Task ARestampBetweenW3sReadAndItsUpdate_IsChanged_AndTheNextDeliveryUpdatesTheRow()
    {
        StampOverTheRows();
        StoreRow("updated");
        _renewals[IdOf(4)][IpRenewalPeriodWriter.FamilyStampColumn] = new EntityReference(FamilyTable, Family);
        _beforeApply = _ =>
        {
            _beforeApply = null;
            RefileRight(OtherFamily);
            _restamper.RestampChildAsync(IpRenewalPeriodWriter.Table, IdOf(4)).GetAwaiter().GetResult().Complete.Should().BeTrue();
        };

        var first = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var next = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        first.Should().Be(Result(IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.ChangedCode));
        next.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        FamilyOf(4).Should().Be(OtherFamily);
    }

    [Fact]
    public async Task AW3UpdateBetweenTheRestampersReadAndItsWrite_IsKept_AndTheRowIsStampedOnTheSecondTry()
    {
        StampOverTheRows();
        StoreRow("updated");
        _renewals[IdOf(4)][IpRenewalPeriodWriter.FamilyStampColumn] = new EntityReference(FamilyTable, Family);
        RefileRight(OtherFamily);
        _beforeStampWrite = () =>
        {
            _beforeStampWrite = null;
            Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None).GetAwaiter().GetResult().Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        };

        var report = await _restamper.RestampChildAsync(IpRenewalPeriodWriter.Table, IdOf(4));

        report.Complete.Should().BeTrue();
        _stampWrites.Select(w => w.Version).Should().Equal("1", "2");
        FamilyOf(4).Should().Be(OtherFamily);
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1), "W3's update stands");
    }

    /// <summary>A logger that throws, so the step ends in a throw instead of a report.</summary>
    private sealed class ThrowingLogger : ILogger<CoreAncestorRestamper>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            throw new InvalidOperationException(FaultText);
    }
}
