using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.Miss;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1, close a renewal period by hand: what the rules engine does with a settled statement that only its true outcome names. The engine's own
/// intake (<see cref="IpRenewalCorrectionIntake"/>) and its judge of corrected Actions, over IP's real reader. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class IpSettledStatementForTheEngineTests
{
    private const int Period = 4;
    private static readonly Guid Right = MissWorld.Right;
    private static readonly Guid Claim = Guid.Parse("c105e000-0000-4000-8000-0000000005c1");
    private static readonly DateTime Answered = IpPeriodCloseSamples.ClosedAt.AddHours(1);

    private readonly InMemoryEntityWorld _ip = new();
    private readonly MissWorld _engine = new()
    {
        ReleaseRead = _ => RenewalReleaseTestData.Holding(EventOutcomeTestData.RuleKey, 3, RenewalReleaseTestData.CatalogWithNotPayable()),
    };

    public IpSettledStatementForTheEngineTests()
    {
        _engine.Creator.Releases = true;
        _engine.TrustedRight = (_, _) => Task.FromResult(new ActionTrustedRight(Right, null, null, "ASSET.GRANT.RECORDED", null));
        _engine.Rows[Claim] = IpRenewalCompletionIntakeTests.ClaimRow(Claim, Period, Right, MissWorld.SourceAction, MissWorld.App);
        _engine.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken ct) => _ip.Entities.Object.RetrieveMultipleAsync(q, ct));
        _engine.Dataverse.Setup(d => d.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) =>
                new Entity(table, id) { [IpStatus.LifecycleColumn] = new OptionSetValue(659490002) });
    }

    /// <summary>The raise of the true outcome is taken: its completion Action is recorded. An Action of the mistaken outcome counts as corrected.</summary>
    [Theory]
    [InlineData("written by another identity")]
    [InlineData("written on behalf of somebody")]
    [InlineData("that names another right")]
    [InlineData("not there")]
    public async Task ASettledStatementThatOnlyItsTrueOutcomeNames_IsSettledForTheEngineToo(string how)
    {
        const string outcome = IpRenewalDecisionKey.OutcomeNotPayable;
        _ip.Add(IpRenewalPeriodWriter.Table, IpPeriodCloseSamples.RenewalOf(Right),
            ("createdby", new EntityReference("systemuser", MissWorld.App)), ("createdon", IpPeriodCloseSamples.RowCreatedAt),
            ("sprk_rightid", new EntityReference("sprk_ipright", Right)), ("sprk_periodnumber", Period),
            ("sprk_outcome", new OptionSetValue((int)IpRenewalDecisionRules.OutcomeNotPayable)), ("sprk_decidedon", Answered),
            ("sprk_duedate", InMemoryEntityWorld.Day("2027-01-31")), ("sprk_graceperiodend", InMemoryEntityWorld.Day("2027-07-31")),
            ("sprk_officetimezone", MissWorld.NewYork), ("sprk_engineruleref", EventOutcomeTestData.RuleKey));
        var facts = IpPeriodCloseSamples.Mistake(Right);
        if (how != "not there")
        {
            var statement = IpReinstatementSamples.Store(_ip, IpPeriodCloseSamples.Record(facts));
            var other = Guid.NewGuid();
            switch (how)
            {
                case "written by another identity": statement["createdby"] = new EntityReference("systemuser", other); break;
                case "written on behalf of somebody": statement["createdonbehalfby"] = new EntityReference("systemuser", other); break;
                default: statement["sprk_regardingipright"] = new EntityReference("sprk_ipright", other); break;
            }
        }

        var answer = IpReinstatementSamples.Store(_ip, IpPeriodCloseSamples.Record(IpPeriodCloseSamples.TrueOutcome(facts, outcome: outcome, toWrite: Answered)));
        var reader = IpPeriodCloseSamples.MistakeReader(_ip.Entities.Object);
        var statements = new RenewalMistakeStatements(reader, _ip.Entities.Object, NullLogger<RenewalMistakeStatements>.Instance);

        var result = await Intake(statements).RaiseAsync(
            new IpClosedByMistakeRaise("1.9.0", facts.RenewalId, Right, null, Period, answer.Id, facts.RecordId, outcome,
                new DateOnly(2027, 1, 31), new DateOnly(2027, 7, 31), new DateTimeOffset(2027, 1, 21, 9, 0, 0, TimeSpan.Zero)),
            "corr", default);

        (result.State, result.Code).Should().Be((IpRenewalCorrectionState.Taken, null));
        result.ActionEventId.Should().NotBeNull();
        (await statements.OfPeriodAsync(Right, Period, default)).Should().Be(RenewalMistake.NotStated);

        var mistaken = new RecordedAction(Guid.NewGuid(), Right, RenewalReleaseTestData.PaidAction, CompletionActionKey.For(Right, RenewalReleaseTestData.PaidAction, Period),
            EventOutcomeTestData.RuleKey, 3, "release-1");
        var judged = await new CorrectedCompletionActions(
            async (rights, ct) => await reader.ReadAsync(rights, ct), (_, _) => Task.FromResult(_engine.ReleaseRead("release-1")), Mock.Of<IEngineEventCreator>(),
            NullLogger<CorrectedCompletionActions>.Instance).JudgeAsync([mistaken], default);
        (judged[mistaken.EventId].State, judged[mistaken.EventId].AnsweringTypeCode).Should().Be(
            (ActionCorrectionState.Corrected, RenewalReleaseTestData.NotPayableAction));
    }

    private IpRenewalCorrectionIntake Intake(RenewalMistakeStatements statements)
    {
        var options = Options.Create(new IpRenewalsOptions { Enabled = true });
        var notices = _engine.Notice(kinds: RightNoticeKinds.Declared);
        var completions = new IpRenewalCompletionIntake(
            _engine.Dataverse.Object, _engine.Writer(), _engine.Actions(), statements, notices, options, NullLogger<IpRenewalCompletionIntake>.Instance);
        return new(_engine.Dataverse.Object, statements, notices, _engine.Actions(), completions, options,
            new FakeTimeProvider(new DateTimeOffset(2027, 1, 22, 12, 0, 0, TimeSpan.Zero)), NullLogger<IpRenewalCorrectionIntake>.Instance);
    }
}
