using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-1 (fact contract 1.13.0, §1.12): what the standing path writes for the shared cases
/// (<see cref="IpRenewalInstructionLevelCases"/>), and the renewal service start date, which belongs to the level that covers the period.
/// </summary>
public sealed partial class IpRenewalDecisionWriterTests
{
    private const string ServiceStartColumn = "sprk_renewalservicestartdate";

    public static TheoryData<string, int> InstructionLevelPeriods()
    {
        var data = new TheoryData<string, int>();
        foreach (var c in IpRenewalInstructionLevelCases.All)
            foreach (var p in c.Periods)
                data.Add(c.Id, p.Number);
        return data;
    }

    [Theory]
    [MemberData(nameof(InstructionLevelPeriods))]
    public async Task TheStandingPath_WritesTheCasesDecision_OrNothingWhenItIsUndecided(string id, int period)
    {
        var c = IpRenewalInstructionLevelCases.ById(id);
        var p = c.Periods.Single(x => x.Number == period);
        IpRenewalInstructionLevelCases.Store(_rights[Right], c.Right);
        IpRenewalInstructionLevelCases.Store(ParentRow(), c.Parent);
        IpRenewalInstructionLevelCases.Store(FamilyRow(), c.Family);
        var renewal = IpRenewalRowId.RowIdOf(Right, null, period);
        var row = _renewals[renewal] = RowAt(renewal, Right, Me);
        row["sprk_periodnumber"] = period;
        row["sprk_duedate"] = p.DueDate?.ToDateTime(TimeOnly.MinValue);

        var result = await Writer().RecordStandingDecisionAsync(IpRenewalDecisionInput.ForStanding(renewal), CancellationToken.None);

        // One line, only when the period's level holds an unknown value or a level ends the look-up for the period: the right, the code and the level's source.
        string[] warnings = p.Expected.Code == IpRenewalInstructionLevelCases.Unknown
            ? [$"[IP-RENEWAL-DECISION] renewal instruction | RightId: {Right} | Code: UNKNOWN | Source: {p.Expected.Source}"]
            : p.Expected.Source == "DEFAULT" && IpRenewalInstructionLevelCases.EndOf(c) is { } end
                ? [$"[IP-RENEWAL-DECISION] renewal instruction | RightId: {Right} | Code: LOOKUP_ENDED | Source: {end}"]
                : [];
        _log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should().Equal(warnings);

        if (p.Expected.Standing == IpRenewalInstructionLevelCases.Undecided)
        {
            result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.NotDecided, renewal, IpRenewalDecisionRules.NoStandingDecisionCode, IpRenewalPeriodStanding.Open));
            _standingRecords.Requests.Should().BeEmpty("an undecided period gets no record");
            _transactions.Should().BeEmpty();
            return;
        }

        var abandoned = p.Expected.Standing == "DO_NOT_RENEW";
        result.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Written, renewal, IpRenewalDecisionRules.WrittenCode,
            abandoned ? IpRenewalPeriodStanding.StandingAbandoned : IpRenewalPeriodStanding.Open, abandoned ? DecidedOnOfTheRecordIn(_records) : null));
        var request = _standingRecords.Requests.Should().ContainSingle().Subject;
        (request.StandingDecision, request.InstructionSource).Should().Be((p.Expected.Standing, p.Expected.Source));
        Option(row, "sprk_decision").Should()
            .Be(p.Expected.Standing == "PAY_AUTO" ? IpRenewalDecisionRules.DecisionPay : IpRenewalDecisionRules.DecisionAbandon);
    }

    [Theory]
    [InlineData(PayAuto, 3)]
    [InlineData(DoNotRenew, 3)]
    [InlineData(1L, 3)] // a value the BFF does not know
    [InlineData(PayAuto, 0)]
    public async Task AParentLevelThatEndsTheLookUp_WritesNothing_AndIsLoggedOnce(long instruction, int fromPeriod)
    {
        Instruct(ParentRow(), instruction, fromPeriod);
        Instruct(FamilyRow(), PayAuto);

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.NotDecided, Renewal, IpRenewalDecisionRules.NoStandingDecisionCode, IpRenewalPeriodStanding.Open));

        _standingRecords.Requests.Should().BeEmpty();
        _transactions.Should().BeEmpty();
        _log.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message).Should()
            .Equal($"[IP-RENEWAL-DECISION] renewal instruction | RightId: {Right} | Code: LOOKUP_ENDED | Source: PARENT");
    }

    [Fact]
    public async Task AReSend_WhenTheRowHoldsAStandingPay_AndTheServiceNowStartsLater_WritesNothing_AndLeavesTheRowAsItIs()
    {
        // Undoing a standing decision is the re-judge job's (064c-3). The re-send records nothing new, and does not change the row.
        Instruct(_rights[Right], PayAuto);
        (await Standing()).Outcome.Should().Be(IpRenewalWriteOutcome.Written);
        var version = Row.RowVersion;
        _rights[Right][ServiceStartColumn] = new DateTime(2026, 6, 2); // the period is due 2026-06-01

        var resent = await Standing();

        resent.Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.NotDecided, Renewal, IpRenewalDecisionRules.NoStandingDecisionCode, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().ContainSingle("only the first send's record");
        _transactions.Should().ContainSingle("only the first send's write");
        Row.RowVersion.Should().Be(version);
        Option(Row, "sprk_decision").Should().Be(IpRenewalDecisionRules.DecisionPay);
        Option(Row, "sprk_pipeline").Should().Be(IpRenewalDecisionRules.PipelineInstructedToPay);
    }

    [Fact]
    public async Task ARowWithNoDueDate_AndALevelWithNoServiceStart_IsRefusedBeforeAnyRecord()
    {
        Instruct(_rights[Right], PayAuto);
        Row["sprk_duedate"] = null;

        (await Standing()).Should().Be(new IpRenewalWriteResult(IpRenewalWriteOutcome.Refused, Renewal, IpRenewalDecisionRules.NotFoundCode, IpRenewalPeriodStanding.Open));
        _standingRecords.Requests.Should().BeEmpty();
        _transactions.Should().BeEmpty();
    }

    private Entity ParentRow()
    {
        _rights[Right][IpRenewalDecisionWriter.ParentColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, Parent);
        return _rights[Parent] = new Entity(IpRenewalPeriodWriter.RightTable, Parent) { ["statecode"] = new OptionSetValue(0) };
    }
}
