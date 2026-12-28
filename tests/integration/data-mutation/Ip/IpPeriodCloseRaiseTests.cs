using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Tests.Domain.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand (slice S4): what <see cref="IpPeriodCloseRaise"/> hands the rules engine after a person's close, a
/// statement of a mistake and its true outcome, and what it says about each answer.
/// </summary>
public sealed class IpPeriodCloseRaiseTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Due = new(2026, 6, 1);
    private static readonly DateOnly LastPayable = new(2026, 12, 1);

    private readonly Mock<IIpRulesEngineGateway> _gateway = new(MockBehavior.Strict);
    private readonly IpCreatingActionRaiseTests.ListLogger<IpPeriodCloseRaiseTests> _log = new();
    private readonly List<(string Method, IpPeriodClosedRaise? Closed, IpClosedByMistakeRaise? Mistake, Guid Person, CancellationToken Token)> _raised = [];
    private Func<Task<IpRaiseOutcome>> _answer = () => Task.FromResult(new IpRaiseOutcome(IpRaiseOutcomeKind.Enqueued, "test.enqueued"));

    public IpPeriodCloseRaiseTests()
    {
        _gateway.Setup(g => g.RaisePeriodCompletedAsync(It.IsAny<IpPeriodClosedRaise>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((IpPeriodClosedRaise r, Guid p, CancellationToken t) => Taken("completed", r, null, p, t));
        _gateway.Setup(g => g.RaisePeriodNotPayableAsync(It.IsAny<IpPeriodClosedRaise>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((IpPeriodClosedRaise r, Guid p, CancellationToken t) => Taken("not payable", r, null, p, t));
        _gateway.Setup(g => g.RaiseClosedByMistakeAsync(It.IsAny<IpClosedByMistakeRaise>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((IpClosedByMistakeRaise r, Guid p, CancellationToken t) => Taken("mistake", null, r, p, t));
    }

    private Task<IpRaiseOutcome> Taken(string method, IpPeriodClosedRaise? closed, IpClosedByMistakeRaise? mistake, Guid person, CancellationToken token)
    {
        _raised.Add((method, closed, mistake, person, token));
        return _answer();
    }

    private Task<IpRaiseOutcome> Close(IpPeriodCloseFacts facts, Func<IIpRulesEngineGateway?>? resolve = null) =>
        IpPeriodCloseRaise.AfterCloseAsync(resolve ?? (() => _gateway.Object), facts, At, _log);

    [Theory]
    [InlineData(IpRenewalDecisionKey.OutcomePaidOtherChannel, "completed", "COMPLETED")]
    [InlineData(IpRenewalDecisionKey.OutcomeNotPayable, "not payable", "NOT_PAYABLE")]
    public async Task AClose_IsRaisedByItsOutcome_DatedByTheDueDate_UnderItsRecordsKey(string outcome, string method, string kind)
    {
        var facts = IpPeriodCloseSamples.Close(outcome: outcome);

        (await Close(facts)).Kind.Should().Be(IpRaiseOutcomeKind.Enqueued);

        var raised = _raised.Should().ContainSingle().Which;
        (raised.Method, raised.Person, raised.Token).Should().Be((method, IpPeriodCloseSamples.Person, CancellationToken.None));
        raised.Closed.Should().Be(new IpPeriodClosedRaise(
            IpFactReadModel.ContractVersion, facts.RenewalId, facts.RightId, null, 4, outcome, Due, facts.RecordId, At));
        raised.Closed!.RaiseKey.Should().Be($"{facts.RenewalId:D}:{kind}:{facts.RecordId:D}");
    }

    [Fact]
    public async Task AStatement_AndItsTrueOutcome_AreRaisedUnderTheirOwnRecords_AndTheOutcomeNamesTheStatement()
    {
        var design = Guid.NewGuid();
        var statement = IpPeriodCloseSamples.Mistake(design: design);
        var answer = IpPeriodCloseSamples.TrueOutcome(statement, IpPeriodCloseSamples.OtherPerson, outcome: IpRenewalDecisionKey.OutcomePaidOtherChannel);

        await IpPeriodCloseRaise.AfterStatementAsync(() => _gateway.Object, statement, Due, LastPayable, At, IpPeriodCloseSamples.Person, _log);
        await IpPeriodCloseRaise.AfterTrueOutcomeAsync(() => _gateway.Object, answer, Due, LastPayable, At, _log);

        _raised.Select(r => (r.Method, r.Person, r.Token)).Should().Equal(
            ("mistake", IpPeriodCloseSamples.Person, CancellationToken.None), ("mistake", IpPeriodCloseSamples.OtherPerson, CancellationToken.None));
        _raised[0].Mistake.Should().Be(new IpClosedByMistakeRaise(
            IpFactReadModel.ContractVersion, statement.RenewalId, statement.RightId, design, 4, statement.RecordId, null, null, Due, LastPayable, At));
        _raised[1].Mistake.Should().Be(new IpClosedByMistakeRaise(
            IpFactReadModel.ContractVersion, statement.RenewalId, statement.RightId, design, 4, answer.RecordId, statement.RecordId,
            IpRenewalDecisionKey.OutcomePaidOtherChannel, Due, LastPayable, At));
        _raised.Select(r => r.Mistake!.RaiseKey).Should().Equal(
            $"{statement.RenewalId:D}:CLOSED_BY_MISTAKE:{statement.RecordId:D}", $"{statement.RenewalId:D}:CLOSED_BY_MISTAKE_SETTLED:{answer.RecordId:D}");
    }

    [Fact]
    public void TheKey_IsTheSameOnEveryDelivery_AndAnotherForEveryRecord()
    {
        IpPeriodClosedRaise Raise(IpPeriodCloseFacts f, DateTimeOffset at) => new("1", f.RenewalId, f.RightId, null, 4, f.Outcome, Due, f.RecordId, at);
        var first = IpPeriodCloseSamples.Close();
        var again = IpPeriodCloseSamples.Close(prior: IpPeriodCloseSamples.ClosedAt); // the same period, closed after it was opened again

        Raise(first, At).RaiseKey.Should().Be(Raise(first, At.AddDays(3)).RaiseKey).And.NotBe(Raise(again, At).RaiseKey);
    }

    public static TheoryData<string, string, string, bool, bool> Answers => new()
    {
        { "Enqueued", "test.enqueued", "test.enqueued", false, false },
        { "AlreadyEnqueued", "test.already", "test.already", false, false },
        { "Enqueued", "rules.ip_completion.switched_off", "rules.ip_completion.switched_off", false, false },
        { "NoEngine", IpRaiseOutcome.NoEngineCode, IpRaiseOutcome.NoEngineCode, false, false },
        { "NoEngine", RulesEngineIpGateway.PeriodCompletedNotTakenCode, RulesEngineIpGateway.PeriodCompletedNotTakenCode, false, false },
        { "Refused", "rules.ip_completion.period_never_raised", "rules.ip_completion.period_never_raised", false, true },
        { "Refused", "rules.ip_completion.period_ended_not_paid", "rules.ip_completion.period_ended_not_paid", false, true },
        { "Refused", "rules.ip_completion.no_period_claim", "rules.ip_completion.no_period_claim", true, true },
        { "Refused", "rules.ip_completion.renewal_untrusted", "rules.ip_completion.renewal_untrusted", true, true },
        { "Unavailable", "rules.ip_completion.period_never_raised", "rules.ip_completion.period_never_raised", true, true },
        { "Unavailable", "rules.ip_completion.switched_off", "rules.ip_completion.switched_off", true, true },
        { "it throws", "", IpPeriodCloseRaise.FaultCode, true, true },
        { "it is canceled", "", IpPeriodCloseRaise.FaultCode, true, true },
        { "it answers nothing", "", IpPeriodCloseRaise.FaultCode, true, true },
        { "it cannot be built", "", IpPeriodCloseRaise.FaultCode, true, true },
        { "it is not registered", "", IpPeriodCloseRaise.NotWiredCode, true, true },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task EveryAnswer_KeepsItsCode_NeverFailsTheCaller_AndOnlyALostRaiseIsAnError_AWarningWhileTheSwitchIsOff(
        string answer, string code, string expected, bool closeIsLost, bool statementIsLost)
    {
        _answer = answer switch
        {
            "it throws" => () => throw new InvalidOperationException("scripted fault text"),
            "it is canceled" => () => Task.FromException<IpRaiseOutcome>(new OperationCanceledException("scripted fault text")),
            "it answers nothing" => () => Task.FromResult<IpRaiseOutcome>(null!),
            _ => () => Task.FromResult(new IpRaiseOutcome(Enum.Parse<IpRaiseOutcomeKind>(answer), code)),
        };
        Func<IIpRulesEngineGateway?> resolve = answer switch
        {
            "it cannot be built" => () => throw new InvalidOperationException("scripted fault text"),
            "it is not registered" => () => null,
            _ => () => _gateway.Object,
        };
        var close = IpPeriodCloseSamples.Close();
        var statement = IpPeriodCloseSamples.Mistake();
        var settled = IpPeriodCloseSamples.TrueOutcome(statement);

        IpRaiseOutcome[] outcomes =
        [
            await Close(close, resolve),
            await IpPeriodCloseRaise.AfterStatementAsync(resolve, statement, Due, LastPayable, At, IpPeriodCloseSamples.Person, _log),
            await IpPeriodCloseRaise.AfterTrueOutcomeAsync(resolve, settled, Due, LastPayable, At, _log),
        ];

        bool[] lost = [closeIsLost, statementIsLost, statementIsLost];
        string[] kinds = [IpPeriodClosedRaise.CompletedKind, IpClosedByMistakeRaise.StatedKind, IpClosedByMistakeRaise.SettledKind];
        outcomes.Should().OnlyContain(o => o.Code == expected);
        outcomes.Zip(kinds, (o, kind) => IpPeriodCloseRaise.IsLost(kind, o)).Should().Equal(lost);
        IpPeriodCloseRaise.IsLost(IpPeriodClosedRaise.NotPayableKind, outcomes[0]).Should().Be(closeIsLost, "both closes are judged alike");
        _log.Entries.Select(e => e.Level).Should().Equal(lost.Select(l =>
            code == "rules.ip_completion.switched_off" ? LogLevel.Warning : l ? LogLevel.Error : LogLevel.Information));
        foreach (var ((entry, facts), isLost) in _log.Entries.Zip(new IpPeriodRecordFacts[] { close, statement, settled }).Zip(lost))
        {
            entry.Message.Should().Contain(expected).And.Contain(facts.RenewalId.ToString("D")).And.Contain(facts.RightId.ToString("D"))
                .And.Contain(facts.RecordId.ToString("D")).And.NotContain("scripted fault text");
            entry.Message.Contains(IpPeriodCloseRaise.FailedCode).Should().Be(isLost);
        }
    }

    [Fact]
    public async Task AHostWithNoGatewayAtAll_IsALostRaise() =>
        (await IpPeriodCloseRaise.AfterCloseAsync(null, IpPeriodCloseSamples.Close(), At, _log)).Code.Should().Be(IpPeriodCloseRaise.NotWiredCode);
}
