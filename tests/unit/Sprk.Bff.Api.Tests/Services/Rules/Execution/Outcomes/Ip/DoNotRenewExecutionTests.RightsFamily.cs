using FluentAssertions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Events;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Checked = Sprk.Bff.Api.Tests.Services.Rules.Sweeps.RenewalCheck.RenewalCheckReaderWorld;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405o: a renewal decision needs the right's family, from end to end. The ticks of the real daily check, the evaluation job it starts, the fact source over the
/// right's stored rows, and IP's writers of the period and of its decision work on the same rows.
/// </summary>
public sealed partial class DoNotRenewExecutionTests
{
    [Theory(DisplayName = "405o: a renewal decision needs the right's family: the period is not written and the check shows one finding; once the family is known, and not before, the next day's check starts the period, whatever was refused, and the period, its decision and its Task are written")]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ARightWhoseFamilyIsNotKnown(bool named, bool doNotRenew)
    {
        var days = await FamilyDays.CreateAsync(this, doNotRenew);
        var passKeys = await days.KeysAsync(3);
        days.SetFamily(named, found: !named);
        var code = named ? EvaluateActionJobHandler.FamilyUnreadableCode : IpRenewalPeriodRules.FamilyUnknownCode;

        // Its evaluation and three check passes are refused, and the check of each day starts nothing.
        await days.SendAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(days.Action, Right), "corr-405o"), code);
        for (var day = 0; day < 4; day++)
        {
            await days.CheckAsync(day);
            (await days.FindingsAsync()).Should().Contain((RenewalOwnCodes.RightFamilyUnknown, null)).And.NotContain(f => f.Code == RenewalOwnCodes.StartNeedsPerson);
            days.Check.Submitted.Should().BeEmpty($"it is day {day}");
            if (day < 3)
                await days.SendAsync(EvaluateActionJobHandler.CreateCheckPassJob(days.Action, Right, null, passKeys[day], "corr-405o"), code);
        }

        (_world.Renewals, _world.Records.Count, Members().Count()).Should().Be((0, 0, 0));
        (await days.ShowsTheRightAsync()).Should().BeTrue();

        // The family is known: the last run is taken up again under its own key.
        days.SetFamily(named: true, found: true);
        await days.CheckAsync(4);

        var started = RenewalReleaseTestData.PayloadOf(days.Check.Submitted.Should().ContainSingle().Subject);
        (started.ActionEventId, started.RightId, started.PassKey).Should().Be((days.Action, Right, passKeys[2].ToString()));
        await days.SendAsync(days.Check.Submitted.Single(), refusedWith: null);

        _world.Renewals.Should().Be(1);
        _world.Records.Should().HaveCount(doNotRenew ? 1 : 0);
        Members().Should().Equal(doNotRenew ? RecordMember : DueMember);

        await days.CheckAsync(5);
        (await days.FindingsAsync()).Should().NotContain(f => f.Code == RenewalOwnCodes.RightFamilyUnknown);
        (await days.ShowsTheRightAsync()).Should().BeFalse();
        days.Check.Submitted.Should().ContainSingle("the period is there");
    }

    [Theory(DisplayName = "405o: a refusal for the family today leaves the right to the next day, also when the family is known by then")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusalOfToday(bool named)
    {
        var days = await FamilyDays.CreateAsync(this, doNotRenew: false);
        var key = (await days.KeysAsync(1)).Single();
        days.SetFamily(named, found: !named);
        days.At(0);
        await days.SendAsync(
            EvaluateActionJobHandler.CreateCheckPassJob(days.Action, Right, null, key, "corr-405o"), named ? EvaluateActionJobHandler.FamilyUnreadableCode : IpRenewalPeriodRules.FamilyUnknownCode);
        days.SetFamily(named: true, found: true);

        await days.CheckAsync(0);
        days.Check.Submitted.Should().BeEmpty();
        await days.CheckAsync(1);

        RenewalReleaseTestData.PayloadOf(days.Check.Submitted.Should().ContainSingle().Subject).PassKey.Should().Be(key.ToString());
    }

    /// <summary>The daily check and the evaluation job over the rows of <see cref="World"/>. What the job wrote is put into the check's tables before each of its ticks.</summary>
    private sealed class FamilyDays
    {
        private readonly World _world;
        private readonly JobPath _path;
        private readonly IpFacts _facts;
        private readonly FakeClocks _clocks;
        private readonly Dictionary<Guid, (long Version, DateTime On)> _written = [];

        private FamilyDays(World world, JobPath path, IpFacts facts, FakeClocks clocks, RenewalCheckJobWorld check, Guid action) =>
            (_world, _path, _facts, _clocks, Check, Action) = (world, path, facts, clocks, check, action);

        private sealed record FakeClocks(Microsoft.Extensions.Time.Testing.FakeTimeProvider Ip, Microsoft.Extensions.Time.Testing.FakeTimeProvider Job);

        public RenewalCheckJobWorld Check { get; }

        /// <summary>IP's rows of the right, as its facts are read.</summary>
        public IpFacts Facts => _facts;

        /// <summary>The Action that records the grant.</summary>
        public Guid Action { get; }

        public static async Task<FamilyDays> CreateAsync(DoNotRenewExecutionTests test, bool doNotRenew)
        {
            test._world.Clock = test._clock;
            var facts = new IpFacts(test._world);
            var path = await JobPath.CreateAsync(test, doNotRenew, realInputs: true, source: facts.Resolver);
            path.JobReadsTheRenewalRows();
            path.Keeps = i => i.Rule.RuleKey == RuleKey;
            facts.Follow(test._world);

            var check = await RenewalCheckStarterTests.RaisingAsync();
            foreach (var other in new[] { Checked.RightA, Checked.RightB })
            {
                check.Stored.Facts.Remove(other);
                check.Stored.Table(IpRenewalPeriodWriter.RightTable).Remove(other);
            }

            check.Release = await path.ReleaseAsync();
            check.Stored.AddRight(Right);
            check.Stored.Resolves[Right] = () => path.Rig.Facts.ResolveAsync(
                new FactRequest { RightId = Right, AsOf = Instant.FromDateTimeOffset(check.Clock.GetUtcNow()), Caller = FactCaller.ForBackgroundRun() }).GetAwaiter().GetResult();
            var action = check.Stored.AddCompletion(1, Checked.GrantCode, right: Right, change: r =>
            {
                r[EngineEventColumns.IntentKey] = Checked.KeyOf(Guid.NewGuid(), "none");
                r[EngineEventColumns.BaseDate] = Grant.ToDateTimeUnspecified();
            });
            path.Rig.Rows.Rows[action.Id] = CopyOf(action, App);
            path.Rig.Rows.Versions[action.Id] = 1;
            var days = new FamilyDays(test._world, path, facts, new FakeClocks(test._clock, path.Rig.Time), check, action.Id);
            days.At(0);
            return days;
        }

        public void SetFamily(bool named, bool found)
        {
            _facts.SetFamily(named, found);
            _world.NameFamily(named);
            _world.FamilyIsThere = found;
            Check.Stored.Table(IpRenewalPeriodWriter.RightTable)[Right]["sprk_familyid"] = named ? new EntityReference("sprk_ipfamily", Family) : null;
        }

        /// <summary>The pass keys of the right's period now, for attempts 1 to <paramref name="count"/>.</summary>
        public async Task<IReadOnlyList<RenewalCheckPassKey>> KeysAsync(int count)
        {
            var (period, fingerprint) = await _path.DailyCheckAsync();
            return [.. Enumerable.Range(1, count).Select(attempt => RenewalCheckPassKey.Of(RenewalInputsFingerprint.PlannerNumber, period, fingerprint, attempt)!)];
        }

        public void At(int day)
        {
            var now = RenewalCheckServiceWorld.Day1.AddDays(day);
            foreach (var clock in new[] { Check.Clock, _clocks.Ip, _clocks.Job })
            {
                if (clock.GetUtcNow() < now)
                    clock.SetUtcNow(now);
            }
        }

        /// <summary>Every delivery of <paramref name="job"/> until it is done, or the last one failed with <paramref name="refusedWith"/>. <paramref name="ended"/> null: done, with a diagnostic or without.</summary>
        public async Task SendAsync(JobContract job, string? refusedWith, RulesRunStatus? ended = RulesRunStatus.Completed)
        {
            var status = JobStatus.Failed;
            for (var delivery = 1; delivery <= JobContract.MaxDeliveryCount && status != JobStatus.Completed; delivery++)
            {
                var outcome = (await _path.DeliverAsync(delivery, job)).Outcome;
                status = outcome.Status;
                _path.Rig.Rows.Runs.Should().NotBeEmpty($"the job records its run, and did not: {outcome.ErrorMessage}");
            }

            (status, _path.State.Status, _path.State.ErrorCode).Should().Be(refusedWith is null
                ? (JobStatus.Completed, ended ?? _path.State.Status, null)
                : (JobStatus.Failed, RulesRunStatus.Failed, refusedWith));
            Copy();
        }

        /// <summary>The one job the check submitted since the last one, until it is done.</summary>
        public async Task SendTheOneAsync(RulesRunStatus? ended = RulesRunStatus.Completed)
        {
            var job = Check.Submitted.Should().ContainSingle().Subject;
            Check.Submitted.Clear();
            await SendAsync(job, refusedWith: null, ended);
        }

        /// <summary>How many runs there are.</summary>
        public int RunCount => _path.Rig.Rows.Runs.Count();

        /// <summary>A message that was done is delivered once more.</summary>
        public async Task SendAgainAsync(JobContract job)
        {
            (await _path.DeliverAsync(1, job)).Outcome.Status.Should().Be(JobStatus.Completed);
            Copy();
        }

        /// <summary>The reasons of the findings that an abandoned period has no record.</summary>
        public async Task<IReadOnlyList<string?>> WithoutRecordAsync() =>
            [.. (await Check.World.RowsAsync(Right)).Findings(RenewalCheckServiceWorld.Key(null, Right)).Where(f => f.Code == RenewalOwnCodes.AbandonedWithoutRecord).Select(f => f.Reason)];

        /// <summary>The findings about a start, as period and reason.</summary>
        public Task<IReadOnlyList<(int?, string?)>> StartFindingsAsync() => RenewalStartFindingTests.FoundAsync(Check, Right);

        /// <summary>The pass of the day, tick by tick, and one tick more.</summary>
        public async Task CheckAsync(int day)
        {
            At(day);
            Copy();
            await Check.PassAsync();
            await Check.NextTickAsync();
        }

        public async Task<IReadOnlyList<(string Code, int? Period)>> FindingsAsync() => await Check.World.FindingsAsync(Right);

        /// <summary>The right's finding Task has the line about the right as a whole.</summary>
        public async Task<bool> ShowsTheRightAsync() => (await Check.World.RowsAsync(Right)).FindingLines(Right).Any(l => l is { Period: null, Member: null });

        private void Copy()
        {
            foreach (var row in _path.Rig.Rows.Runs)
            {
                var version = _path.Rig.Rows.Versions[row.Id];
                if (!_written.TryGetValue(row.Id, out var last) || last.Version != version)
                    _written[row.Id] = last = (version, Check.Clock.GetUtcNow().UtcDateTime);
                Put(row, last.On);
            }

            foreach (var row in _world.Rows.Values.Concat(_world.TrustedRenewals().Select(r => _world.RenewalOf(r.Period))))
                Put(row, null);
        }

        private void Put(Entity source, DateTime? modifiedOn)
        {
            var copy = CopyOf(source, Checked.App);
            if (modifiedOn is { } on)
                copy["modifiedon"] = on;
            if (copy.GetAttributeValue<object>(EventStateColumns.DueDate) is string day) // Dataverse gives a date back, whatever form it was sent in
                copy[EventStateColumns.DueDate] = DateTime.ParseExact(day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (!copy.Contains("createdon"))
                copy["createdon"] = Check.Stored.Table(copy.LogicalName).GetValueOrDefault(copy.Id)?.GetAttributeValue<DateTime?>("createdon") ?? Check.Clock.GetUtcNow().UtcDateTime;
            Check.Stored.Table(copy.LogicalName)[copy.Id] = copy;
        }

        /// <summary>A copy of a row, which the application <paramref name="app"/> made: the job's world and the check's each have an application of their own.</summary>
        private static Entity CopyOf(Entity source, Guid app)
        {
            var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (column, value) in source.Attributes)
                copy[column] = value is EntityReference { LogicalName: "systemuser" } by && (by.Id == App || by.Id == Checked.App) ? new EntityReference("systemuser", app) : value;
            return copy;
        }
    }
}
