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
        private int _failing;
        private int _failingFrom = int.MaxValue;

        public IpFacts(World world)
        {
            var scenario = new IpFactsScenario();
            var rows = scenario.World;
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
                .Returns((QueryExpression _, CancellationToken _) => ++Reads == _failing || Reads >= _failingFrom
                    ? Task.FromException<EntityCollection>(new TimeoutException("dataverse"))
                    : Task.FromResult(new EntityCollection()));
            var runs = new IpWizardRunWriter(entities.Object, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<IpWizardRunWriter>.Instance);
            Resolver = new IpFactResolver(
                new IpFactSource(entities.Object, new CallerRecordAccessProbeDouble(), runs, IpReinstatementSamples.Reader(entities.Object), NullLogger<IpFactSource>.Instance),
                NullLogger<IpFactResolver>.Instance);
        }

        public IpFactResolver Resolver { get; }

        /// <summary>How often the right's Decision Records were asked for: once for each read of its facts.</summary>
        public int Reads { get; private set; }

        /// <summary>The query for the Decision Records fails the given time it is sent, and only then.</summary>
        public void FailTheRead(int which) => _failing = which;

        /// <summary>The query fails from the given time it is sent on.</summary>
        public void FailFrom(int which) => _failingFrom = which;
    }
}
