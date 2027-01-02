using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// The job with IP's own fact source: the real <see cref="IpFactResolver"/>, <see cref="IpFactSource"/> and <see cref="IpReinstatementReader"/>, with
/// doubles only at the Dataverse boundary. A reinstatement that cannot be read now is a failed read, so the delivery is tried again and nothing of the
/// period is written; it is never an answer that finishes the run without its period.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Fact(DisplayName = "IP reinstatement: a query for the Decision Records that fails once fails the evaluation as retryable, with nothing raised, and the redelivery raises the period")]
    public async Task AReinstatementThatCannotBeReadForTheEvaluation_IsRetried()
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: facts.Resolver);
        facts.FailTheRead(1);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        path.State.ErrorCode.Should().Be("rules.facts.fault");
        path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Failed, "a retry follows").And.NotBe((int)ProcessingJobStatus.Completed);
        path.Executed.Should().BeNull("nothing was planned");
        (_world.Renewals, _world.Rows.Count).Should().Be((0, 0));

        await FinishesAsync(path);
    }

    [Fact(DisplayName = "IP reinstatement: a query for the Decision Records that fails when the facts are read again before the renewal write is retried, never recorded as superseded, and the retry writes the period once")]
    public async Task AReinstatementThatCannotBeReadAgain_IsRetried()
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, source: facts.Resolver);
        facts.FailTheRead(2);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        facts.Reads.Should().Be(2, "the test's premise: the evaluation read its facts, and the second read is the one before the write");
        path.State.Execution!.Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
        path.State.Execution.Intents!.Should().NotContain(i => i.Code == ExecutorCodes.RenewalSuperseded);
        path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Failed, "a retry follows").And.NotBe((int)ProcessingJobStatus.Completed);
        _world.Renewals.Should().Be(0);
        Members().Should().BeEmpty();

        await FinishesAsync(path);
    }

    [Fact(DisplayName = "IP reinstatement: with the renewal switch off, a query for the Decision Records that fails when the facts are read again before the period's Task is retried as well, and the last delivery leaves the run failed, never finished; the rest of the plan is done, and a repeat makes the period's Task once")]
    public async Task WhileTheSwitchIsOff_AReinstatementThatCannotBeReadAgain_IsRetried()
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: false, source: facts.Resolver);
        facts.FailFrom(2);

        for (var delivery = 1; delivery <= 5; delivery++)
        {
            var (outcome, final) = await path.DeliverAsync(delivery);

            (outcome.Status, final).Should().Be((JobStatus.Failed, delivery == 5));
            path.State.Execution!.Code.Should().Be(ExecutorCodes.RenewalInputsUnavailable);
            path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Completed);
            (path.RunStatus == (int)ProcessingJobStatus.Failed).Should().Be(final, "a retry follows every other one");
            Members().Should().BeEmpty();
        }

        path.State.Status.Should().Be(RulesRunStatus.Failed);
        OtherTasks().Should().Be(1, "the rest of the plan ran");

        facts.FailFrom(int.MaxValue);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Members().Should().Equal(DueMember);
        OtherTasks().Should().Be(1);
    }

    [Theory(DisplayName = "405ag: a run whose right moves to another family after its plan was stored reads the right's facts again before the renewal write, and finishes, whichever way the renewal switch stands")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARunWhoseRightChangedFamily_ReadsItsFacts(bool switchedOn)
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: facts.Resolver, family: Family);
        facts.FailTheRead(2);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed, "the test's premise: the plan is stored and its renewal not written");
        facts.MoveTheRight();

        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);

        path.State.FamilyId.Should().Be(Family, "the stored family is a record");
        path.State.Execution!.Intents!.Should().NotContain(i => i.Code == ExecutorCodes.RenewalSuperseded || i.Code == ExecutorCodes.RenewalInputsUnavailable);
        (path.State.Diagnostics ?? []).Should().NotContain(d => d.Kind == RunDiagnostics.RenewalInputsReviewKind, "the comparison could be made, and nothing had changed");
        Members().Should().Equal(DueMember);
    }

    [Theory(DisplayName = "405ag: a family that cannot be read when the facts are read again before the renewal write is retried, whichever way the renewal switch stands, and the retry finishes the period once")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AnUnreadableFamily_IsRetried(bool switchedOn, bool faults)
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: facts.Resolver, family: Family);
        facts.LoseTheFamily(2, faults);

        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Failed);

        facts.FamilyReads.Should().Be(2, "the test's premise: the evaluation read the family, and the second read is the one before the write");
        path.State.Execution!.Code.Should().Be("rules.facts.family_unreadable");
        path.RunStatus.Should().NotBe((int)ProcessingJobStatus.Failed, "a retry follows").And.NotBe((int)ProcessingJobStatus.Completed);
        Members().Should().BeEmpty();

        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);
        Members().Should().Equal(DueMember);
    }

    [Theory(DisplayName = "405ag: a family that stays unreadable before the renewal write is retried until the last delivery, which leaves the run Failed with the family's own code, whichever way the renewal switch stands; the rest of the plan is done, and a repeat makes the period's Task once")]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task AFamilyThatStaysUnreadable_FailsTheRunWithItsOwnCode(bool switchedOn, bool faults)
    {
        var facts = new IpFacts(_world);
        var path = await JobPath.CreateAsync(this, doNotRenew: false, realInputs: true, switchedOn: switchedOn, source: facts.Resolver, family: Family);
        facts.LoseTheFamily(2, faults, stays: true);

        for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount; delivery++)
        {
            var (outcome, final) = await path.DeliverAsync(delivery);

            (outcome.Status, outcome.ErrorMessage, final).Should().Be((JobStatus.Failed, "rules.facts.family_unreadable", delivery == JobContract.MaxDeliveryCount));
            (path.State.ErrorCode, path.State.Execution!.Code).Should().Be(("rules.facts.family_unreadable", "rules.facts.family_unreadable"));
            (path.RunStatus == (int)ProcessingJobStatus.Failed).Should().Be(final, "a retry follows every other one");
            Members().Should().BeEmpty();
        }

        path.State.Status.Should().Be(RulesRunStatus.Failed);
        OtherTasks().Should().Be(1, "the rest of the plan ran");

        facts.LoseTheFamily(0, faults: false);
        (await path.DeliverAsync(1)).Outcome.Status.Should().Be(JobStatus.Completed);
        Members().Should().Equal(DueMember);
        OtherTasks().Should().Be(1);
    }

    private async Task FinishesAsync(JobPath path)
    {
        (await path.DeliverAsync(2)).Outcome.Status.Should().Be(JobStatus.Completed);
        path.State.Status.Should().Be(RulesRunStatus.Completed);
        _world.Renewals.Should().Be(1);
        Members().Should().Equal(DueMember);
    }

    /// <summary>IP's stored rows of the plan's right, read by the real source. The renewal rows are the class's world's, so what W3 wrote is read again.</summary>
    private sealed class IpFacts
    {
        private readonly IpFactsScenario _scenario;
        private bool _hasParent;
        private int _failing;
        private int _failingFrom = int.MaxValue;
        private readonly InMemoryEntityWorld _rows;
        private int _familyLost;
        private bool _familyStaysLost;
        private bool _familyFaults;

        public IpFacts(World world)
        {
            var scenario = _scenario = new IpFactsScenario();
            var rows = _rows = scenario.World;
            var filingType = Guid.NewGuid();
            var stage = Guid.NewGuid();
            rows.Add("sprk_ipfilingtype_ref", filingType, ("sprk_code", "US-PAT-UTIL"), ("sprk_route", InMemoryEntityWorld.Opt(659490000)),
                ("sprk_filingkind", InMemoryEntityWorld.Opt(659490000)), ("sprk_subtype", InMemoryEntityWorld.Opt(659490000)),
                ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
            rows.Add("sprk_ipstage_ref", stage, ("sprk_code", "GRANTED"), ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)),
                ("sprk_st27state", InMemoryEntityWorld.Opt(659490000)), ("sprk_contentversion", "ip-ref-test.1"));
            rows.Add("sprk_ipfamily", Family, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)));
            scenario.AddRight(Right, Family, "2021-01-15",
                ("sprk_filingtypeid", InMemoryEntityWorld.Ref("sprk_ipfilingtype_ref", filingType)), ("sprk_stageid", InMemoryEntityWorld.Ref("sprk_ipstage_ref", stage)),
                ("sprk_lifecycle", InMemoryEntityWorld.Opt(659490002)), ("sprk_grantdate", new DateTime(Grant.Year, Grant.Month, Grant.Day)),
                ("sprk_entitysize", InMemoryEntityWorld.Opt(100000000)), ("sprk_renewalinstruction", InMemoryEntityWorld.Opt(Ask)));

            var entities = rows.Entities;
            entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(App);
            entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalPeriodWriter.Table), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken ct) => world.Entities.Object.RetrieveMultipleAsync(q, ct));
            entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == IpRenewalDecisionWriter.RecordTable), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) => ++Reads == _failing || Reads >= _failingFrom
                    ? Task.FromException<EntityCollection>(new TimeoutException("dataverse"))
                    : Task.FromResult(LapsedPeriod is { } lapsed && IpReinstatementSamples.IsSearch(q)
                        ? new EntityCollection([IpReinstatementSamples.Record(IpReinstatementSamples.Facts(Right, lapsed))])
                        : new EntityCollection()));
            entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipfamily" && ReadsTheFamily()), It.IsAny<CancellationToken>()))
                .Returns(() => _familyFaults ? Task.FromException<EntityCollection>(new TimeoutException("dataverse")) : Task.FromResult(new EntityCollection()));
            var runs = new IpWizardRunWriter(entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance);
            Resolver = new IpFactResolver(
                new IpFactSource(entities.Object, new CallerRecordAccessProbeDouble(), runs, IpReinstatementSamples.Reader(entities.Object), NullLogger<IpFactSource>.Instance),
                NullLogger<IpFactResolver>.Instance);
        }

        public IpFactResolver Resolver { get; }

        /// <summary>The right is reinstated, and this period is the one that had lapsed: the skip limit. Null: no reinstatement.</summary>
        public int? LapsedPeriod { get; init; }

        /// <summary>How often the right's Decision Records were asked for: once for each read of its facts.</summary>
        public int Reads { get; private set; }

        /// <summary>The query for the Decision Records fails the given time it is sent, and only then.</summary>
        public void FailTheRead(int which) => _failing = which;

        /// <summary>How often the right's family was asked for.</summary>
        public int FamilyReads { get; private set; }

        /// <summary>The family cannot be read the given time it is asked for, and only then, or with <paramref name="stays"/> from then on: the query fails, or its row does not come back.</summary>
        public void LoseTheFamily(int which, bool faults, bool stays = false) => (_familyLost, _familyFaults, _familyStaysLost) = (which, faults, stays);

        private bool ReadsTheFamily() => ++FamilyReads == _familyLost || (_familyStaysLost && FamilyReads > _familyLost);

        /// <summary>Whether the right names its family, and whether that family's row is there, from now on.</summary>
        public void SetFamily(bool named, bool found)
        {
            _rows.Row("sprk_ipright", Right)["sprk_familyid"] = named ? InMemoryEntityWorld.Ref("sprk_ipfamily", Family) : null;
            _rows.Remove("sprk_ipfamily", Family);
            if (found)
                _rows.Add("sprk_ipfamily", Family, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)));
        }

        /// <summary>The right is in another family from now on.</summary>
        public void MoveTheRight()
        {
            var family = Guid.NewGuid();
            _rows.Add("sprk_ipfamily", family, ("sprk_iptype", InMemoryEntityWorld.Opt(659490000)));
            _rows.Row("sprk_ipright", Right)["sprk_familyid"] = InMemoryEntityWorld.Ref("sprk_ipfamily", family);
        }

        /// <summary>The instruction and the scope of the right, its parent and its family are what <paramref name="world"/>'s rows hold now: the rows that IP's writers read.</summary>
        public void Follow(World world)
        {
            foreach (var row in world.InstructionRows)
            {
                if (row.Id == Parent && !_hasParent)
                {
                    _hasParent = true;
                    _scenario.AddRight(Parent, Family, "2020-01-15");
                }

                var stored = _rows.Row(row.LogicalName, row.Id);
                foreach (var column in new[] { IpRenewalDecisionWriter.InstructionColumn, IpRenewalDecisionWriter.FromPeriodColumn, IpRenewalDecisionWriter.ParentColumn, IpRenewalDecisionWriter.ScopeColumn })
                    stored[column] = row.GetAttributeValue<object>(column);
            }
        }

        /// <summary>The query fails from the given time it is sent on.</summary>
        public void FailFrom(int which) => _failingFrom = which;
    }
}
