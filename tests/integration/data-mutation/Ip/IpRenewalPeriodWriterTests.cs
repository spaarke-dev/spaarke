using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 063 (slice 063a; contract §3.3 W3, owner decisions and uac-r2 conditions 2026-12-17): the renewal period writer
/// (<see cref="IpRenewalPeriodWriter"/>) over a scripted application Dataverse that holds the rows as state, applies a transaction all or
/// nothing, and refuses a second create of one id (a create never overwrites). The per-right lease is the process-local one. KEEP path:
/// tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class IpRenewalPeriodWriterTests
{
    private static readonly Guid Right = IpRenewalSamples.Right;
    private static readonly Guid Family = IpRenewalSamples.Family;
    private static readonly Guid Me = IpRenewalSamples.Me;
    private static readonly Guid Person = IpRenewalSamples.Person;
    private static readonly DateTime OldNextRenewal = new(2025, 6, 1);

    private readonly Dictionary<Guid, Entity> _renewals = [];
    private readonly Dictionary<Guid, Entity> _rights = [];
    private readonly List<IReadOnlyList<OrganizationRequest>> _transactions = [];
    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);

    /// <summary>The person holds Write on the row at each write.</summary>
    private static Task<bool> MayWrite(CancellationToken ct) => Task.FromResult(true);
    private readonly RecordOwnershipResolverDouble _resolver = new();
    private readonly IpRenewalDecisionWriterTests.LosableLease _lease = new();
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalPeriodWriter> _log = new();

    /// <summary>W3's step after a create. Here over rows it doesn't hold, so it finds nothing to stamp; the step's own tests put W3's rows under it.</summary>
    private CoreAncestorRestamper _restamper = new CoreAncestorStamping.StampWorld().Restamper;

    // Task 064a: W5, for W3's post-commit standing hand-off, over the same scripted Dataverse.
    private static readonly Guid RecordWriter = Guid.Parse("06400000-0000-4000-8000-0000000000ab");
    private readonly Dictionary<Guid, Entity> _families = [];
    private readonly Dictionary<Guid, Entity> _records = [];
    private readonly IpRenewalDecisionWriterTests.StandingRecords _standing;
    private readonly IpCreatingActionRaiseTests.ListLogger<IpRenewalDecisionWriter> _decisionLog = new();

    /// <summary>Runs inside a transaction before it applies (a concurrent writer, or a fault).</summary>
    private Action<IReadOnlyList<OrganizationRequest>>? _beforeApply;

    /// <summary>Runs before each read answers (another writer, or a fault); null for the reads of the application's identity and of a user.</summary>
    private Action<QueryExpression?>? _beforeRead;

    public IpRenewalPeriodWriterTests()
    {
        _rights[Right] = new Entity(IpRenewalPeriodWriter.RightTable, Right)
        {
            [IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(0),
            [IpRenewalPeriodWriter.RightFamilyColumn] = new EntityReference("sprk_ipfamily", Family),
            [IpRenewalPeriodWriter.NextRenewalDateColumn] = OldNextRenewal,
        };
        _families[Family] = new Entity("sprk_ipfamily", Family);
        _standing = new IpRenewalDecisionWriterTests.StandingRecords(_records, RecordWriter);

        _entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() =>
        {
            _beforeRead?.Invoke(null);
            return Me;
        });
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                _beforeRead?.Invoke(q);
                return Shared.Ip.QueriedColumns.Of(q, Query(q));
            });
        _entities.Setup(e => e.RetrieveAsync("systemuser", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] columns, CancellationToken _) =>
            {
                _beforeRead?.Invoke(null);
                return Shared.Ip.QueriedColumns.Of(columns, IpRenewalSamples.UserRow(id));
            });
        _entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _transactions.Add(requests);
                _beforeApply?.Invoke(requests);
                Apply(requests);
                return Task.CompletedTask;
            });
    }

    private IpRenewalPeriodWriter Writer() => new(_entities.Object, _resolver, _lease, Decisions(), IpReinstatementSamples.Reader(_entities.Object), _restamper, _log);

    private IpRenewalDecisionWriter Decisions() => new(
        _entities.Object, _lease, new NoEngineRenewalTaskConfirmation(), _ => Task.FromResult(RecordWriter), _standing.WriteAsync,
        Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.Reader(_entities.Object), Shared.Ip.IpPeriodCloseSamples.MistakeReader(_entities.Object), _decisionLog);

    private static Guid IdOf(int period) => IpRenewalRowId.RowIdOf(Right, null, period);

    // =====================================================================================
    // Create, re-send, update
    // =====================================================================================

    [Fact]
    public async Task AFirstPeriod_IsWritten_WithTheRightsNextRenewalDate_InOneTransaction()
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, through: 5), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, IdOf(4), IpRenewalPeriodRules.WrittenCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle().Which.Should().HaveCount(2);
        _transactions[0][0].Should().BeOfType<CreateRequest>();

        var row = _renewals[IdOf(4)];
        row.GetAttributeValue<EntityReference>("sprk_rightid").Id.Should().Be(Right);
        row.GetAttributeValue<int>("sprk_periodnumber").Should().Be(4);
        row.GetAttributeValue<int>("sprk_periodscovered").Should().Be(2);
        row.GetAttributeValue<DateTime>("sprk_basisdate").Should().Be(new DateTime(2022, 6, 1));
        row.GetAttributeValue<OptionSetValue>("sprk_basiskind").Value.Should().Be(100000001, "GRANT is the Grant date option");
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
        row.GetAttributeValue<DateTime>("sprk_originalduedate").Should().Be(new DateTime(2026, 6, 1));
        row.GetAttributeValue<DateTime>("sprk_graceperiodend").Should().Be(new DateTime(2026, 12, 1));
        row.GetAttributeValue<DateTime>("sprk_instructiondeadline").Should().Be(new DateTime(2026, 4, 1));
        row.GetAttributeValue<string>("sprk_engineruleref").Should().Be("EP-PAT-ANNUITY");
        row.GetAttributeValue<string>("sprk_engineruleversion").Should().Be("3");
        row.GetAttributeValue<string>("sprk_name").Should().Be("Year 4-5");
        row.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(Family);
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        row.Contains("sprk_outcome").Should().BeFalse("an ordinary period is written open");

        // Never written: basis facts, decision, payer, money, pipeline, agent confirmation, the creator person.
        foreach (var never in new[]
                 {
                     "sprk_entitysizeapplied", "sprk_claimscount", "sprk_classordesigncount", "sprk_decision", "sprk_payerkind", "sprk_officialfee",
                     "sprk_pipeline", "sprk_agentconfirmation", "sprk_invoiceid", "sprk_createdbyperson", "sprk_sourcesystem",
                 })
            ((Entity)((CreateRequest)_transactions[0][0]).Target).Contains(never).Should().BeFalse(never);

        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(new DateTime(2026, 6, 1));

        // The owner was asked as a child of the right and its family, at write time; no requester (nobody asked).
        var asked = _resolver.Requests.Should().ContainSingle().Subject;
        asked.RequestedBy.Should().BeNull();
    }

    [Fact]
    public async Task TheSamePeriodAgain_IsAlreadyWritten_AndWritesNothing()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        var again = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        again.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.AlreadyWritten, IdOf(4), IpRenewalPeriodRules.AlreadyWrittenCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle();
    }

    [Fact]
    public async Task TheSameOpenPeriod_WithNewDates_UpdatesOnlyTheEngineColumns_AndTheNextRenewalDate()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        var update = _transactions[1][0].Should().BeOfType<UpdateRequest>().Subject.Target;
        update.Attributes.Keys.Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 7, 1));
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_originalduedate").Should().Be(new DateTime(2026, 6, 1), "set on create only");
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(new DateTime(2026, 7, 1));
        _log.Entries.Should().NotContain(e => e.Message.Contains(IpRenewalPeriodRules.EngineValueRestoredCode));
    }

    [Fact]
    public async Task AUsersBasisFactAndUserColumns_SurviveARerunWithNewDates_WhileTheEngineColumnsUpdate()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var row = _renewals[IdOf(4)];
        row["sprk_entitysizeapplied"] = new OptionSetValue(100000001);
        row["sprk_claimscount"] = 24;
        row["sprk_payerreference"] = "PAYER-1";
        row["modifiedby"] = new EntityReference("systemuser", Person);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 9, 1)), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        row = _renewals[IdOf(4)];
        row.GetAttributeValue<OptionSetValue>("sprk_entitysizeapplied").Value.Should().Be(100000001);
        row.GetAttributeValue<int>("sprk_claimscount").Should().Be(24);
        row.GetAttributeValue<string>("sprk_payerreference").Should().Be("PAYER-1");
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(RecordOwnershipResolverDouble.DefaultTeamId);
        row.GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 9, 1));
        _resolver.Requests.Should().ContainSingle("an update never asks for, or writes, an owner");
    }

    [Fact]
    public async Task AUsersNativeEditOfTheDueDate_IsRestored_WithAWarning_AndTheEnginesPeriodIsNotRefused()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var row = _renewals[IdOf(4)];
        row["sprk_duedate"] = new DateTime(2030, 1, 1);
        row["modifiedby"] = new EntityReference("systemuser", Person);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1));
        var warning = _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Subject.Message;
        warning.Should().Contain(IpRenewalPeriodRules.EngineValueRestoredCode).And.Contain(Right.ToString()).And.Contain(IdOf(4).ToString());
    }

    // =====================================================================================
    // uac-r2 pass 1 (task 063a): the right's next renewal date, paid by another channel, the restore Warning, a dead period
    // =====================================================================================

    [Fact]
    public async Task AUsersEditOfTheRightsNextRenewalDate_IsRestoredByAReSend_AsOneRightUpdate()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _rights[Right][IpRenewalPeriodWriter.NextRenewalDateColumn] = new DateTime(2031, 1, 1); // a native edit
        _rights[Right]["modifiedby"] = new EntityReference("systemuser", Person);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Updated, IdOf(4), IpRenewalPeriodRules.UpdatedCode, IpRenewalPeriodStanding.Open));
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2026, 6, 1));
        var update = _transactions[^1].Should().ContainSingle("the row needs nothing: one right update").Subject.Should().BeOfType<UpdateRequest>().Subject;
        update.Target.LogicalName.Should().Be(IpRenewalPeriodWriter.RightTable);
        update.Target.Attributes.Keys.Should().Equal(IpRenewalPeriodWriter.NextRenewalDateColumn);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.EngineValueRestoredCode));

        // Nothing differs now: the next re-send writes nothing.
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _transactions.Should().HaveCount(2);
    }

    [Fact]
    public async Task AReSendOfARecordedPeriod_NeverMovesTheRightsDateBack()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(3, due: new LocalDate(2025, 6, 1)), CancellationToken.None);
        _renewals[IdOf(3)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(3, due: new LocalDate(2025, 6, 1)), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2026, 6, 1));
        _transactions.Should().HaveCount(2);
    }

    [Fact]
    public async Task APeriodPaidByAnotherChannel_NeverWritesTheRightsNextRenewalDate()
    {
        // Its due date is before the renewal service start (in the past); task 064's completion raise moves the series on.
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(1, paidOtherChannel: true), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _transactions.Should().ContainSingle().Which.Should().ContainSingle().Which.Should().BeOfType<CreateRequest>();
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(OldNextRenewal);
    }

    [Fact]
    public async Task APaidOtherChannelReSend_ToAnOpenRow_NeverSetsTheOutcomeOnUpdate()
    {
        // U2: the outcome is W5's; W3 sets it at create only (K7). The re-send updates the engine columns only.
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1), paidOtherChannel: true), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        var update = _transactions[^1].Should().ContainSingle("no right update for a period paid by another channel").Subject
            .Should().BeOfType<UpdateRequest>().Subject.Target;
        update.Attributes.Keys.Should().BeEquivalentTo(IpRenewalPeriodWriter.EngineColumns);
        update.Contains(IpRenewalPeriodWriter.OutcomeColumn).Should().BeFalse();
        _renewals[IdOf(4)].Contains(IpRenewalPeriodWriter.OutcomeColumn).Should().BeFalse("the row stays open");
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(new DateTime(2026, 6, 1));
    }

    [Fact]
    public async Task TheRestoreWarning_FiresWhenOnlyModifiedOnBehalfOfIsSet()
    {
        // U1: modifiedby is the application, but the edit was on a person's behalf.
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_duedate"] = new DateTime(2030, 1, 1);
        _renewals[IdOf(4)]["modifiedonbehalfby"] = new EntityReference("systemuser", Person);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<EntityReference>("modifiedby").Id.Should().Be(Me);
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Warning).Which.Message.Should().Contain(IpRenewalPeriodRules.EngineValueRestoredCode);
    }

    [Fact]
    public async Task AReplannedCancelledPeriod_IsAlreadyWritten_WithAClosedPeriodWarning()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue(100000004); // Cancelled (an undo, contract §3.4 step 6)

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.ClosedPeriodReplannedCode));
        _transactions.Should().ContainSingle("nothing is written for a dead period, the right's date included");
    }

    // =====================================================================================
    // The invariant
    // =====================================================================================

    [Fact]
    public async Task ADifferentPeriod_WhileOneIsOpen_IsRefused_WithAWarning()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(3), CancellationToken.None);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.PeriodNotOpenCode, IpRenewalPeriodStanding.Open));
        _renewals.Should().NotContainKey(IdOf(4));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.PeriodNotOpenCode));
    }

    [Fact]
    public async Task APeriodAtOrBelowTheLastRecorded_IsRefused()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(3, through: 4), CancellationToken.None);
        _renewals[IdOf(3)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);

        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.PeriodRecordedCode);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task APeriodAfterAnAbandonedPeriod_IsRefusedAfterAbandon_AndNothingIsWritten()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomeAbandoned);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(5), IpRenewalPeriodRules.AfterAbandonCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _renewals.Should().NotContainKey(IdOf(5));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.AfterAbandonCode));
    }

    [Fact]
    public async Task APeriodAfterAPeriodDecidedAbandon_IsRefusedAfterAbandon_WhateverItsOutcome()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)]["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        _renewals[IdOf(4)]["sprk_decision"] = new OptionSetValue((int)IpRenewalDecisionRules.DecisionAbandon);
        _transactions.Clear();

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(5), CancellationToken.None);

        result.Code.Should().Be(IpRenewalPeriodRules.AfterAbandonCode, "W3 reads the prior period's decision, not only its outcome");
        _transactions.Should().BeEmpty();
    }

    [Theory]
    [InlineData("createdonbehalfby", "systemuser")]
    [InlineData("sprk_designitemid", "sprk_ipdesignitem")]
    public async Task ARowAtThePeriodsId_WrittenOnSomeonesBehalf_OrNamingADesignItem_IsRefused_NeverUpdated(string column, string table)
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _renewals[IdOf(4)][column] = new EntityReference(table, Person);

        await AssertUnreadable(IpRenewalSamples.Period(4));
    }

    [Fact]
    public async Task TheUpdate_IsConditionalOnTheVersionRead()
    {
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        var version = _renewals[IdOf(4)].RowVersion;

        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)), CancellationToken.None);

        var update = _transactions[^1].OfType<UpdateRequest>().Single(u => u.Target.LogicalName == IpRenewalPeriodWriter.Table);
        update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        update.Target.RowVersion.Should().Be(version);
    }

    [Fact]
    public async Task ARowChangedBetweenTheReadAndTheUpdate_IsUnavailableChanged_AndNothingIsOverwritten()
    {
        // uac-r2 U6: W3 races W5 on one row. W5 commits its decision after W3 read the row; W3's update meets another version.
        await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);
        _beforeApply = _ =>
        {
            _beforeApply = null;
            var row = _renewals[IdOf(4)];
            row["sprk_decision"] = new OptionSetValue(100000001);
            row.RowVersion = (long.Parse(row.RowVersion!, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        };

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.ChangedCode, IpRenewalPeriodStanding.Open));
        _renewals[IdOf(4)].GetAttributeValue<DateTime>("sprk_duedate").Should().Be(new DateTime(2026, 6, 1), "nothing was overwritten");
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be(100000001, "W5's decision stands");
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(new DateTime(2026, 6, 1), "the transaction wrote nothing");
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.ChangedCode));

        // The retry reads the row again and judges it: the engine's new dates land, conditional on the new version.
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, due: new LocalDate(2026, 7, 1)), CancellationToken.None)).Outcome
            .Should().Be(IpRenewalWriteOutcome.Updated);
        _renewals[IdOf(4)].GetAttributeValue<OptionSetValue>("sprk_decision").Value.Should().Be(100000001, "W3 never writes W5's columns");
    }

    [Fact]
    public async Task PaidByAnotherChannel_IsWrittenRecorded_SoTheNextPeriodIsNotBlocked()
    {
        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(1, paidOtherChannel: true), CancellationToken.None);

        result.Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        _renewals[IdOf(1)].GetAttributeValue<OptionSetValue>("sprk_outcome").Value.Should().Be((int)IpFactCodes.OutcomePaidOtherChannel);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(1, paidOtherChannel: true), CancellationToken.None)).Outcome
            .Should().Be(IpRenewalWriteOutcome.AlreadyWritten);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(2), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
    }

    [Fact]
    public async Task ARowAtTheIdThatAPersonCreated_IsRefusedAsForeign_AndLeftUntouched()
    {
        _renewals[IdOf(4)] = new Entity(IpRenewalPeriodWriter.Table, IdOf(4))
        {
            ["createdby"] = new EntityReference("systemuser", Person),
            ["modifiedby"] = new EntityReference("systemuser", Person),
            ["sprk_rightid"] = new EntityReference("sprk_ipright", Right),
            ["sprk_periodnumber"] = 4,
        }.Versioned("1");

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.IdForeignCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.IdForeignCode));
    }

    [Fact]
    public async Task AnUnknownOrInactiveRight_IsRefusedGenerically()
    {
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4, right: Guid.NewGuid()), CancellationToken.None)).Code
            .Should().Be(IpRenewalPeriodRules.RightUnavailableCode);

        _rights[Right][IpRenewalPeriodWriter.RightStateColumn] = new OptionSetValue(1);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.RightUnavailableCode);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ADesignItem_IsRefused_BeforeAnyRead()
    {
        var period = IpRenewalSamples.Period(4, designItem: "D-1");
        var expected = await StateOf(period);
        _entities.Invocations.Clear();

        var result = await Writer().WriteAsync(period, expected, CancellationToken.None);

        result.Code.Should().Be(IpRenewalPeriodRules.DesignItemUnsupportedCode);
        result.Outcome.Should().Be(IpRenewalWriteOutcome.Refused);
        _entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task AnOwnerTheResolverRefuses_IsRefused_AndNothingIsWritten()
    {
        _resolver.TeamId = null;

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.OwnerUnresolvedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().BeEmpty();
    }

    // =====================================================================================
    // The race and the transaction
    // =====================================================================================

    [Fact]
    public async Task ACreateThatMeetsTheApplicationsOwnRow_IsChanged_AfterOneAttempt_AndTheNextDeliveryJudgesTheRowItMet()
    {
        // Another writer takes the id between W3's own read and its create.
        var period = IpRenewalSamples.Period(4);
        _beforeApply = _ =>
        {
            _beforeApply = null;
            _renewals[IdOf(4)] = StoredRowFor(period, Me);
        };

        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.ChangedCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle("one attempt, which applied nothing");
        _rights[Right].GetAttributeValue<DateTime>(IpRenewalPeriodWriter.NextRenewalDateColumn).Should().Be(OldNextRenewal, "the right is untouched");
        _standing.Requests.Should().BeEmpty("nothing was written, so nothing is handed off");

        // The next delivery reads the state again and judges the row it met: only the right's date is still the engine's to set.
        (await Writer().WriteFreshAsync(period, CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Updated);
        _transactions.Should().HaveCount(2);
        _transactions[1].Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Which.Target.LogicalName.Should().Be(IpRenewalPeriodWriter.RightTable);
    }

    [Fact]
    public async Task ACreateThatMeetsARowAPersonCreated_IsChanged_AndTheNextDeliveryRefusesItAsForeign()
    {
        var period = IpRenewalSamples.Period(4);
        _beforeApply = _ => { _beforeApply = null; _renewals[IdOf(4)] = StoredRowFor(period, Person); };

        var result = await Writer().WriteFreshAsync(period, CancellationToken.None);
        var next = await Writer().WriteFreshAsync(period, CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.ChangedCode, IpRenewalPeriodStanding.Open));
        next.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, IdOf(4), IpRenewalPeriodRules.IdForeignCode, IpRenewalPeriodStanding.Open));
        _transactions.Should().ContainSingle();
        _renewals[IdOf(4)].GetAttributeValue<EntityReference>("createdby").Id.Should().Be(Person, "never adopted or overwritten");
    }

    [Fact]
    public async Task ACreateThatFaults_AndWhoseIdCannotBeReadAgain_IsUnavailable_NotChanged()
    {
        _beforeApply = _ =>
        {
            _beforeRead = _ => throw new TimeoutException();
            throw new TimeoutException();
        };

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        (result.Outcome, result.Code).Should().Be((IpRenewalWriteOutcome.Unavailable, IpRenewalPeriodRules.UnavailableCode));
        _transactions.Should().ContainSingle("one attempt");
    }

    [Fact]
    public async Task AHeldLease_IsUnavailableBusy_AndReadsNothing()
    {
        var held = await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None);
        held.Status.Should().Be(ScheduledJobLeaseStatus.Granted);

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.BusyCode, IpRenewalPeriodStanding.Open));
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(IpRenewalPeriodRules.BusyCode));
        _entities.Verify(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>()), Times.Never);

        // Released by its holder, the next delivery writes; and the writer releases its own lease.
        await _lease.ReleaseAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), held.Token!, CancellationToken.None);
        (await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None)).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        (await _lease.TryAcquireAsync(IpRenewalPeriodWriter.LeaseIdOf(Right), null, TimeSpan.FromMinutes(1), CancellationToken.None)).Status
            .Should().Be(ScheduledJobLeaseStatus.Granted);
    }

    [Fact]
    public async Task AFailedRowWrite_LeavesTheNextRenewalDateUnchanged_AndIsUnavailable()
    {
        _beforeApply = _ => throw new InvalidOperationException("transient fault");

        var result = await Writer().WriteFreshAsync(IpRenewalSamples.Period(4), CancellationToken.None);

        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Unavailable, IdOf(4), IpRenewalPeriodRules.UnavailableCode, IpRenewalPeriodStanding.Open));
        _renewals.Should().BeEmpty();
        _rights[Right].GetAttributeValue<DateTime>("sprk_nextrenewaldate").Should().Be(OldNextRenewal);
        _log.Entries.Should().NotContain(e => e.Message.Contains("transient fault"), "logs carry ids and codes only");
    }

    [Fact]
    public async Task AFaultedRead_IsUnavailable()
    {
        var expected = await StateOf(IpRenewalSamples.Period(4));
        _beforeRead = _ => throw new TimeoutException();

        (await Writer().WriteAsync(IpRenewalSamples.Period(4), expected, CancellationToken.None)).Code.Should().Be(IpRenewalPeriodRules.UnavailableCode);
    }

    // =====================================================================================
    // The scripted Dataverse
    // =====================================================================================

    private static Entity StoredRowFor(IpRenewalPeriod p, Guid creator) => new Entity(IpRenewalPeriodWriter.Table, IdOf(p.PeriodNumber))
    {
        ["createdby"] = new EntityReference("systemuser", creator),
        ["modifiedby"] = new EntityReference("systemuser", creator),
        ["sprk_rightid"] = new EntityReference("sprk_ipright", p.RightId),
        ["sprk_periodnumber"] = p.PeriodNumber,
        ["sprk_periodscovered"] = p.PeriodsCovered,
        ["sprk_basisdate"] = p.BasisDate.ToDateTime(TimeOnly.MinValue),
        ["sprk_basiskind"] = new OptionSetValue((int)IpRenewalPeriodRules.BasisKindOf(p.BasisDateKind)!.Value),
        ["sprk_duedate"] = p.DueDate.ToDateTime(TimeOnly.MinValue),
        ["sprk_graceperiodend"] = p.GraceEnd!.Value.ToDateTime(TimeOnly.MinValue),
        ["sprk_instructiondeadline"] = p.InstructionDeadline!.Value.ToDateTime(TimeOnly.MinValue),
        ["sprk_engineruleref"] = p.RuleKey,
        ["sprk_engineruleversion"] = IpRenewalPeriodRules.RuleVersionText(p.RuleVersion),
    }.Versioned("1");

    private Exception? _recordSearchFault;

    private EntityCollection Query(QueryExpression q)
    {
        // Task 064 slice R1b: the right's reinstatement records.
        if (IpReinstatementSamples.IsSearch(q))
            return new EntityCollection(_records.Values.Where(r => InMemoryEntityWorld.Matches(r, q.Criteria)).Select(Copy).ToList());

        // Task 064: the re-send's record search is the one query with several conditions.
        if (q.EntityName == IpRenewalDecisionWriter.RecordTable && q.Criteria.Conditions.Count > 1)
            return _recordSearchFault is { } fault ? throw fault : IpRenewalDecisionWriterTests.Matching(_records.Values.Select(Copy), q);

        // The right's renewal rows: by the right they name, or by their id.
        if (q.EntityName == IpRenewalPeriodWriter.Table && q.Criteria.Filters.Count > 0)
            return new EntityCollection(_renewals.Values.Where(r => InMemoryEntityWorld.Matches(r, q.Criteria)).Select(Copy).ToList());

        var condition = q.Criteria.Conditions.Single();
        var value = (Guid)condition.Values.Single();
        IEnumerable<Entity> rows = q.EntityName switch
        {
            IpRenewalPeriodWriter.RightTable when condition.AttributeName == IpRenewalPeriodWriter.RightIdColumn =>
                _rights.TryGetValue(value, out var r) ? [r] : [],
            IpRenewalPeriodWriter.Table when condition.AttributeName == IpRenewalPeriodWriter.IdColumn =>
                _renewals.TryGetValue(value, out var r) ? [r] : [],
            "sprk_ipfamily" => _families.TryGetValue(value, out var f) ? [f] : [],
            IpRenewalDecisionWriter.RecordTable => _records.TryGetValue(value, out var d) ? [d] : [],
            _ => throw new InvalidOperationException($"Unexpected query {q.EntityName}.{condition.AttributeName}"),
        };
        return new EntityCollection(rows.Select(Copy).ToList());
    }

    /// <summary>All or nothing: every request is checked against a copy of the state, and the copy replaces the state only at the end.</summary>
    private void Apply(IReadOnlyList<OrganizationRequest> requests)
    {
        var renewals = _renewals.ToDictionary(kv => kv.Key, kv => Copy(kv.Value));
        var rights = _rights.ToDictionary(kv => kv.Key, kv => Copy(kv.Value));
        foreach (var request in requests)
        {
            switch (request)
            {
                case CreateRequest { Target: var row } when row.LogicalName == IpRenewalPeriodWriter.Table:
                    if (row.Id == Guid.Empty || renewals.ContainsKey(row.Id))
                        throw new InvalidOperationException("Duplicate key: a record with that id already exists.");
                    var created = Copy(row);
                    created["createdon"] = IpPeriodCloseSamples.RowCreatedAt;
                    created["createdby"] = new EntityReference("systemuser", Me);
                    created["modifiedby"] = new EntityReference("systemuser", Me);
                    created.RowVersion = "1";
                    renewals[row.Id] = created;
                    break;
                case UpdateRequest { Target: var row } update:
                    var table = row.LogicalName == IpRenewalPeriodWriter.Table ? renewals : rights;
                    if (!table.TryGetValue(row.Id, out var stored))
                        throw new InvalidOperationException("Does not exist.");
                    // Task 064a: a version-conditional update of a row whose version moved is Dataverse's ConcurrencyVersionMismatch.
                    if (update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches && row.RowVersion != stored.RowVersion)
                        throw VersionMismatch(requests, requests.ToList().IndexOf(request));
                    foreach (var (k, v) in row.Attributes)
                        stored[k] = v;
                    stored["modifiedby"] = new EntityReference("systemuser", Me);
                    stored.RowVersion = NextVersion(stored.RowVersion);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request {request.GetType().Name}.");
            }
        }

        _renewals.Clear();
        foreach (var kv in renewals)
            _renewals[kv.Key] = kv.Value;
        _rights.Clear();
        foreach (var kv in rights)
            _rights[kv.Key] = kv.Value;
    }

    /// <summary>
    /// Dataverse's ConcurrencyVersionMismatch at request <paramref name="index"/> of a transaction, in the shape production throws it
    /// (uac-r2 review 2 of 064a, K): <c>ExecuteTransactionAsync</c> wraps the SDK's <c>ExecuteTransactionFault</c> (whose inner fault is the
    /// update's own) in <see cref="Spaarke.Dataverse.DataverseServiceClientImpl.MapTransactionFailure"/>'s exception.
    /// </summary>
    internal static Exception VersionMismatch(IReadOnlyList<OrganizationRequest> requests, int index)
    {
        var inner = new OrganizationServiceFault
        {
            ErrorCode = Spaarke.Dataverse.DataverseServiceClientImpl.ConcurrencyVersionMismatch,
            Message = "The version of the existing record doesn't match the RowVersion property provided.",
        };
        var fault = new ExecuteTransactionFault
        {
            FaultedRequestIndex = index,
            ErrorCode = unchecked((int)0x80040265),
            Message = "An error occured while processing the request at index " + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".",
            InnerFault = inner,
        };
        return Spaarke.Dataverse.DataverseServiceClientImpl.MapTransactionFailure(
            requests, new System.ServiceModel.FaultException<OrganizationServiceFault>(fault, new System.ServiceModel.FaultReason(fault.Message)));
    }

    internal static string NextVersion(string? version) =>
        ((version is null ? 0 : long.Parse(version, System.Globalization.CultureInfo.InvariantCulture)) + 1)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static Entity Copy(Entity e)
    {
        var copy = new Entity(e.LogicalName, e.Id) { RowVersion = e.RowVersion };
        foreach (var (k, v) in e.Attributes)
            copy[k] = v;
        return copy;
    }
}

internal static class IpRenewalEntityTestExtensions
{
    /// <summary>One delivery as the engine makes it: the row's state is read, then the period is written with it.</summary>
    internal static async Task<IpRenewalWriteResult> WriteFreshAsync(this IpRenewalPeriodWriter writer, IpRenewalPeriod period, CancellationToken ct) =>
        await writer.WriteAsync(period, await writer.ReadRowStateAsync(period.RightId, period.DesignItemId, period.PeriodNumber, ct), ct);

    /// <summary>The entity with <paramref name="version"/> as its row version (a stored row's <c>versionnumber</c>).</summary>
    internal static Entity Versioned(this Entity e, string version)
    {
        e.RowVersion = version;
        return e;
    }
}
