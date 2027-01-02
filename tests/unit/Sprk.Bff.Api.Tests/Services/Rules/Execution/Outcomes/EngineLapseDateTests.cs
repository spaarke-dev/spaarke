using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Spaarke.Rules.Tests.Validation;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Release;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Tests.Services.Rules.Recalculation;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;
using EngineFacts = Spaarke.Rules.Evaluation.FactSnapshot;
using NotKnown = Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.EngineLapseDateAnswer.NotKnown;
using ServedFacts = Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes;

/// <summary>
/// spaarke-rules-engine-r1 task 405ah: the engine's answer to "what was the last day on which this renewal period could be paid", by the rules in force
/// now. The real answer, reader, planner, rule store and release content; the right's rows and the release rows are in memory, and the facts are the test's.
/// </summary>
public sealed class EngineLapseDateTests
{
    private const string FeeRule = "US-PAT-MAINT-FEE";
    private const string DiscountedRule = "US-PAT-MAINT-FEE-DISCOUNTED";
    private const string RecordedFact = "asset.renewal.lastRecordedPeriod";
    private const string PaidFact = "asset.renewal.lastPaidPeriod";
    private const string OpenFact = "asset.renewal.openPeriodNumber";
    private const string FilingFact = "asset.dates.filing";
    private const string PctFilingFact = "asset.parent.dates.filing";
    private const string ClaimFact = "asset.priorityClaim.code";
    private const string FilingTypeFact = "asset.filingType.code";
    private const string LimitFact = "asset.renewal.reinstatement.skippedThroughPeriod";

    private static readonly Guid RightId = RenewalWorld.RightId;

    /// <summary>A right, its rows, its facts and the release in force; every one of them can be changed between two calls. IP's gateway tests ask over it too.</summary>
    internal sealed class Rig
    {
        public RenewalWorld World { get; } = new();

        public RulesStoreRig Store { get; init; } = new();

        public Dictionary<string, FactValue> Facts { get; set; } = Patent("2023-08-15");

        public FactSource Source { get; set; } = FactSource.Ip;

        /// <summary>What the fact source does instead of answering with <see cref="Facts"/>.</summary>
        public Func<FactResolution>? Resolves { get; set; }

        public bool SwitchedOn { get; set; }

        public List<FactRequest> Asked { get; } = [];

        public CapturedLog Log { get; } = new();

        /// <summary>The committed release, or the one given, in force.</summary>
        public static async Task<Rig> WithAsync((byte[] Bundle, byte[] Manifest)? release = null)
        {
            var rig = new Rig();
            await rig.ImportAsync();
            if (release is { } other)
                rig.Store.ReplaceStored(other);
            return rig;
        }

        public async Task ImportAsync() => (await Store.ImportAsync()).Outcome.Should().Be(ReleaseImportOutcome.Applied, "the test's premise");

        /// <summary>A row of this application's own for <paramref name="period"/>.</summary>
        public Entity Row(int period, long? outcome = null, int? covered = null)
        {
            var row = new Entity(IpRenewalPeriodWriter.Table, IdOf(period))
            {
                [IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, RightId),
                [IpRenewalPeriodWriter.PeriodColumn] = period,
                [IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", RenewalWorld.App),
                RowVersion = "1",
            };
            if (covered is { } periods)
                row[IpRenewalPeriodWriter.PeriodsCoveredColumn] = periods;
            if (outcome is { } value)
                row[IpRenewalPeriodWriter.OutcomeColumn] = new OptionSetValue((int)value);
            return World.Renewals[row.Id] = row;
        }

        /// <summary>What the facts state of the right's rows.</summary>
        public Rig States(int? recorded, int? paid, int? open)
        {
            (Facts[RecordedFact], Facts[PaidFact], Facts[OpenFact]) = (Whole(recorded), Whole(paid), Whole(open));
            return this;
        }

        public EngineLapseDate Date() => new(
            new RenewalInputsReader(
                World.Entities.Object,
                new ServiceCollection().AddSingleton(Store.Store).AddSingleton<IFactResolver>(new StubFactResolver(Answer)).BuildServiceProvider(),
                Store.Time, RenewalGuards.Switch(SwitchedOn), NullLogger<RenewalInputsReader>.Instance),
            Log.For<EngineLapseDate>());

        public Task<EngineLapseDateAnswer> AskAsync(int period = 1, Guid? renewal = null, FactCaller? caller = null) =>
            Date().LastPayableDateAsync(RightId, renewal ?? IdOf(period), period, caller ?? FactCaller.ForBackgroundRun(), CancellationToken.None);

        private FactResolution Answer(FactRequest request)
        {
            Asked.Add(request);
            return Resolves is { } instead ? instead() : FactResolution.Found(new ServedFacts
            {
                RightId = request.RightId,
                ContractVersion = "1.10.0",
                AsOf = request.AsOf,
                Source = Source,
                Facts = EngineFacts.Create(Facts),
                NullFacts = [],
            });
        }
    }

    private static Guid IdOf(int period) => IpRenewalRowId.RowIdOf(RightId, null, period);

    private static FactValue Whole(int? value) => value is { } number ? FactValue.OfInteger(number) : FactValue.Null;

    private static FactValue Day(string iso) => FactValue.OfDate(LocalDatePattern.Iso.Parse(iso).Value);

    /// <summary>A US utility patent in force that the engine manages, with its first period open.</summary>
    private static Dictionary<string, FactValue> Patent(string grant)
    {
        var counted = RenewalInputsDouble.Facts();
        var facts = counted.Names.ToDictionary(n => n, n => counted.TryGet(n, out var value) ? value : FactValue.Null, StringComparer.Ordinal);
        facts["asset.office.st3Code"] = FactValue.OfText("US");
        facts["asset.ipType"] = FactValue.OfText("PATENT");
        facts["asset.filingType.code"] = FactValue.OfText("US-PAT-UTIL");
        facts["asset.filingType.routeCode"] = FactValue.OfText("NATIONAL");
        facts["asset.status.lifecycle"] = FactValue.OfText("IN_FORCE");
        facts["asset.status.stageCode"] = FactValue.OfText("GRANTED");
        facts["asset.dates.grant"] = Day(grant);
        facts["asset.renewalScope.code"] = FactValue.OfText("ENGINE_MANAGED");
        facts["asset.renewalInstruction.code"] = FactValue.OfText("ASK");
        facts["asset.renewalInstruction.source"] = FactValue.OfText("DEFAULT");
        facts[RecordedFact] = FactValue.Null;
        facts[PaidFact] = FactValue.Null;
        facts[OpenFact] = Whole(1);
        return facts;
    }

    private static (byte[] Bundle, byte[] Manifest) FeeRuleWith(Action<JsonObject> cycle) => RulesReleaseFiles.WithRule(FeeRule, rule => cycle(rule["cycle"]!.AsObject()));

    private static EngineLapseDateAnswer.Known Known(EngineLapseDateAnswer answer) => answer.Should().BeOfType<EngineLapseDateAnswer.Known>().Subject;

    private static string Text(EngineLapseDateAnswer answer) => answer switch
    {
        EngineLapseDateAnswer.Known k => $"{k.Date:yyyy-MM-dd} {k.RollStated} {k.ReleaseId} {k.RuleKey} {k.RuleVersion} {k.ContentHash}",
        NotKnown n => n.Code,
        _ => throw new InvalidOperationException(),
    };

    // ── The date (T1 to T4) ──

    [Fact(DisplayName = "405ah: a period with grace could be paid until the last day of grace, and the answer names the release, the rule, its version and its content")]
    public async Task WithGrace_GivesTheLastDayOfGrace()
    {
        var rig = await Rig.WithAsync();
        rig.Row(1);

        var known = Known(await rig.AskAsync());

        known.Date.Should().Be(new DateOnly(2027, 8, 16), "the grace ends on Sunday 2027-08-15");
        known.RollStated.Should().BeTrue();
        (known.ReleaseId, known.RuleKey, known.RuleVersion).Should().Be((RulesReleaseFiles.ReleaseId, FeeRule, 1));
        known.ContentHash.Should().Be(HashOf(RulesReleaseFiles.Manifest, FeeRule));
    }

    [Fact(DisplayName = "405ah: a period of a rule without grace could be paid until its due date")]
    public async Task WithoutGrace_GivesTheDueDate()
    {
        var rig = await Rig.WithAsync(FeeRuleWith(cycle => cycle.Remove("grace")));
        rig.Row(1);

        Known(await rig.AskAsync()).Date.Should().Be(new DateOnly(2027, 2, 16), "2027-02-15 is a federal holiday");
    }

    [Theory(DisplayName = "405ah: a row of several periods gets the final date the rule gives that row, never the one its first period would have by itself")]
    [InlineData(1, "2027-06-01")] // the two fees that fell due before the grant, payable together two months after it, and six months of grace
    [InlineData(3, "2029-09-04")] // the third fee, by itself: 11 years and 6 months from the filing, and six months of grace
    public async Task ARowOfTwoPeriods_GivesItsOwnFinalDate(int period, string last)
    {
        var rig = await Rig.WithAsync(FeeRuleWith(cycle =>
        {
            cycle["base"]!["fact"] = "asset.dates.filing";
            cycle["accumulatedAtGrant"] = new JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P2M" };
        }));
        rig.Facts = Patent("2026-10-01");
        rig.Facts["asset.dates.filing"] = Day("2017-09-02");
        rig.Row(1, period == 1 ? null : IpFactCodes.OutcomePaid, covered: 2);
        if (period == 3)
        {
            rig.Row(3);
            rig.States(recorded: 2, paid: 2, open: 3);
        }

        Known(await rig.AskAsync(period)).Date.Should().Be(DateOnly.Parse(last, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact(DisplayName = "405am: a row of the last of the fees paid together after the grant, beside a recorded row of the first one, gets their final date")]
    public async Task ARowOfTheRest_GivesTheFinalDateOfThePayment()
    {
        var rig = await Rig.WithAsync(FeeRuleWith(cycle =>
        {
            cycle["base"]!["fact"] = "asset.dates.filing";
            cycle["accumulatedAtGrant"] = new JsonObject { ["mode"] = "toGrantDate", ["dueOffset"] = "P2M" };
        }));
        rig.Facts = Patent("2026-10-01");
        rig.Facts["asset.dates.filing"] = Day("2017-09-02");
        rig.Row(1, IpFactCodes.OutcomePaid);
        rig.Row(2);
        rig.States(recorded: 1, paid: 1, open: 2);

        Known(await rig.AskAsync(2)).Date.Should().Be(new DateOnly(2027, 6, 1));
    }

    [Theory(DisplayName = "405ah: a rule whose last step names a calendar states what a closed day does to the date, in either direction")]
    [InlineData("forward", "2027-08-16")]
    [InlineData("backward", "2027-08-13")]
    public async Task ACalendarOnTheLastStep_IsStated(string mode, string last)
    {
        var rig = await Rig.WithAsync(FeeRuleWith(cycle => cycle["roll"]!["mode"] = mode));
        rig.Row(1);

        var known = Known(await rig.AskAsync());

        (known.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), known.RollStated).Should().Be((last, true));
    }

    [Fact(DisplayName = "405ah must-not-fire: a rule whose last step moves no date states nothing about a closed day; the date is the computed one, a Sunday")]
    public async Task ModeNone_IsNotStated()
    {
        var rig = await Rig.WithAsync(FeeRuleWith(cycle => cycle["roll"] = new JsonObject { ["mode"] = "none" }));
        rig.Row(1);

        var known = Known(await rig.AskAsync());

        (known.Date, known.RollStated).Should().Be((new DateOnly(2027, 8, 15), false));
    }

    [Fact(DisplayName = "405ah: the dates stored on the period's row are not read, whatever they are, and do not change the answer")]
    public async Task TheStoredDate_IsNeverRead()
    {
        var rig = await Rig.WithAsync();
        var row = rig.Row(1);
        string[] dates =
        [
            IpRenewalPeriodWriter.DueDateColumn, IpRenewalPeriodWriter.GraceEndColumn, IpRenewalPeriodWriter.OriginalDueDateColumn,
            IpRenewalPeriodWriter.InstructionDeadlineColumn, IpRenewalPeriodWriter.BasisDateColumn, IpRenewalPeriodWriter.NextRenewalDateColumn,
        ];
        foreach (var column in dates)
            row[column] = new DateTime(2031, 1, 7);
        rig.Facts["asset.dates.nextRenewal"] = Day("2031-01-07");

        Known(await rig.AskAsync()).Date.Should().Be(new DateOnly(2027, 8, 16));

        var queries = rig.World.Entities.Invocations.Select(i => i.Arguments.OfType<QueryExpression>().FirstOrDefault()).OfType<QueryExpression>().ToList();
        queries.Should().NotBeEmpty().And.OnlyContain(q => q.EntityName == IpRenewalPeriodWriter.Table, "no Task is read");
        queries.SelectMany(q => q.ColumnSet.Columns).Should().NotIntersectWith(dates);
        queries.Should().OnlyContain(q => !q.ColumnSet.AllColumns);
    }

    [Fact(DisplayName = "405ah: the answer is the one of the release in force at the call, with that release's rule version and content, and the one of the facts at the call")]
    public async Task AReleaseChangedSincePlanning_GivesTheNewDate()
    {
        var rig = await Rig.WithAsync();
        rig.Row(1);
        var date = rig.Date();
        Task<EngineLapseDateAnswer> Ask() => date.LastPayableDateAsync(RightId, IdOf(1), 1, FactCaller.ForBackgroundRun(), CancellationToken.None);
        var before = Known(await Ask());

        var changed = RulesReleaseFiles.WithRule(FeeRule, rule =>
        {
            rule["version"] = 2;
            rule["cycle"]!["grace"]!["period"] = "P4M";
        });
        rig.Store.ReplaceStored(changed);
        var after = Known(await Ask());

        before.Date.Should().Be(new DateOnly(2027, 8, 16));
        (after.Date, after.RuleVersion).Should().Be((new DateOnly(2027, 6, 15), 2));
        after.ContentHash.Should().Be(HashOf(changed.Manifest, FeeRule)).And.NotBe(before.ContentHash);

        rig.Facts["asset.dates.grant"] = Day("2023-09-15");
        Known(await Ask()).Date.Should().Be(new DateOnly(2027, 7, 15));
    }

    [Theory(DisplayName = "405ah: the period's own outcome is left out of its history, so the answer is the same however the row stands")]
    [InlineData(null, null, null, 1)]
    [InlineData(IpFactCodes.OutcomeOnHold, null, null, 1)]
    [InlineData(IpFactCodes.OutcomePaid, 1, 1, null)]
    [InlineData(IpFactCodes.OutcomeAbandoned, 1, null, null)]
    [InlineData(IpFactCodes.OutcomeCancelled, null, null, null)]
    public async Task TheRowsOwnOutcome_IsLeftOut(long? outcome, int? recorded, int? paid, int? open)
    {
        var rig = await Rig.WithAsync();
        rig.Row(1, outcome);
        rig.States(recorded, paid, open);

        Known(await rig.AskAsync()).Date.Should().Be(new DateOnly(2027, 8, 16));
    }

    [Fact(DisplayName = "405ah: a period whose last day is long past keeps that day, also with later periods of the right recorded")]
    public async Task APastPeriod_KeepsItsDay()
    {
        var rig = await Rig.WithAsync();
        rig.Facts = Patent("2013-06-04");
        rig.Row(1);
        Known(await rig.AskAsync()).Date.Should().Be(new DateOnly(2017, 6, 5), "2017-06-04 is a Sunday");

        rig.Row(2, IpFactCodes.OutcomePaid);
        rig.States(recorded: 2, paid: 2, open: 1);
        Known(await rig.AskAsync()).Date.Should().Be(new DateOnly(2017, 6, 5));
    }

    // ── Not known (T5, T6) ──

    /// <summary>One way to reach a code: what is changed about a right that has an answer, and the period asked about.</summary>
    private sealed record Case(NotKnown Code, Func<Rig, Task> Change, (byte[] Bundle, byte[] Manifest)? Release = null, int Period = 1, bool Imported = true, Guid? Renewal = null)
    {
        public Case(NotKnown code, Action<Rig> change, (byte[] Bundle, byte[] Manifest)? release = null, int period = 1, Guid? renewal = null)
            : this(code, rig => { change(rig); return Task.CompletedTask; }, release, period, true, renewal)
        {
        }
    }

    /// <summary>The renewal rules of the drafts, in force.</summary>
    private static readonly Lazy<(byte[] Bundle, byte[] Manifest)> Drafts = new(() => RulesReleaseFiles.Of(FilesOf("drafts")));

    private static readonly Lazy<IReadOnlyDictionary<string, Case>> Cases = new(() => new Dictionary<string, Case>(StringComparer.Ordinal)
    {
        ["no release in force"] = new(NotKnown.NoRelease, _ => Task.CompletedTask, Imported: false),

        ["a country no rule covers"] = new(NotKnown.NoRule, rig => rig.Facts["asset.office.st3Code"] = FactValue.OfText("FR")),
        ["a filing type no rule matches"] = new(NotKnown.NoRule, rig => rig.Facts["asset.filingType.code"] = FactValue.OfText("US-PAT-PLANT")),

        ["two rules of one slot"] = new(NotKnown.MoreThanOneRule, _ => { }, DiscountedForAll()),
        ["two rules of two slots"] = new(NotKnown.MoreThanOneRule, _ => { }, DiscountedForAll(slot: "ANOTHER-SLOT")),

        ["a date outside the calendar"] = new(NotKnown.OutsideCalendar, rig => rig.Facts["asset.dates.grant"] = Day("2090-08-15")),

        ["a right that cannot be found"] = new(NotKnown.FactsIncomplete, rig => rig.Resolves = () => FactResolution.NotFound),
        ["facts of a fixture"] = new(NotKnown.FactsIncomplete, rig => rig.Source = FactSource.Fixture),
        ["synthetic facts"] = new(NotKnown.FactsIncomplete, rig => rig.Source = FactSource.Synthetic),
        ["a missing stage"] = new(NotKnown.FactsIncomplete, rig => rig.Facts.Remove("asset.status.stageCode")),
        ["no grant date for a right in force"] = new(NotKnown.FactsIncomplete, rig => rig.Facts["asset.dates.grant"] = FactValue.Null),
        ["a scope that is not known"] = new(NotKnown.FactsIncomplete, rig => rig.Facts["asset.renewalScope.code"] = FactValue.OfText("ANOTHER")),
        ["a European divisional that states no filing date"] = new(NotKnown.FactsIncomplete, rig => Divisional(rig, 5).Facts.Remove(FilingFact), Drafts.Value, period: 5),
        ["a European divisional whose filing date is empty"] = new(NotKnown.FactsIncomplete, rig => Divisional(rig, 5).Facts[FilingFact] = FactValue.Null, Drafts.Value, period: 5),
        ["a history that cannot be used"] = new(NotKnown.FactsIncomplete, rig => rig.Facts["asset.unavailableFacts"] = FactValue.OfCodes(["renewal"])),
        ["a reinstatement that is not trusted"] = new(NotKnown.FactsIncomplete, rig => rig.Facts["asset.unavailableFacts"] = FactValue.OfCodes(["renewal.reinstatement"])),
        ["no last recorded period stated"] = new(NotKnown.FactsIncomplete, rig => rig.Facts.Remove(RecordedFact)),
        ["no last paid period stated"] = new(NotKnown.FactsIncomplete, rig => rig.Facts.Remove(PaidFact)),
        ["no open period stated"] = new(NotKnown.FactsIncomplete, rig => rig.Facts.Remove(OpenFact)),
        ["facts of another history than the rows"] = new(NotKnown.FactsIncomplete, rig => rig.States(recorded: 1, paid: 1, open: null)),
        ["another period with an outcome this build does not know"] = new(NotKnown.FactsIncomplete, rig => rig.Row(2, outcome: 1)),
        ["another slot of the right that could not be decided"] = new(NotKnown.FactsIncomplete, _ => { }, RulesReleaseFiles.WithRule(DiscountedRule, rule =>
        {
            rule["slot"] = "ANOTHER-SLOT";
            rule["match"]!["tests"]!.AsArray().RemoveAt(1);
            rule["match"]!["tests"]!.AsArray().Add(new JsonObject { ["attr"] = "asset.notServed", ["test"] = "in", ["values"] = new JsonArray("A") });
        })),

        ["a period the series does not have"] = new(NotKnown.PeriodNotPlanned, rig => { rig.Row(4); rig.World.Renewals.Remove(IdOf(1)); rig.States(null, null, 4); }, period: 4),
        ["a right whose renewals are not planned"] = new(NotKnown.PeriodNotPlanned, rig => rig.Facts["asset.renewalScope.code"] = FactValue.OfText("OFF")),
        ["a right that is not at a start stage"] = new(NotKnown.PeriodNotPlanned, rig => rig.Facts["asset.status.stageCode"] = FactValue.OfText("CLOSED_LAPSED")),
        ["a row of two periods where the rule plans one"] = new(NotKnown.PeriodNotPlanned, rig => rig.Row(1, covered: 2)),
        ["a row of one period where the rule plans two"] = new(NotKnown.PeriodNotPlanned, _ => { }, FeeRuleWith(cycle => cycle["termsPerBlock"] = 2)),
        ["an earlier period that was abandoned"] = new(NotKnown.PeriodNotPlanned,
            rig => { rig.Row(1, IpFactCodes.OutcomeAbandoned); rig.Row(2); rig.States(1, null, 2); }, period: 2),
        ["an earlier period that is open"] = new(NotKnown.PeriodNotPlanned, rig => rig.Row(2), period: 2),
        ["a period a reinstatement leaves behind"] = new(NotKnown.PeriodNotPlanned, rig =>
        {
            rig.States(null, null, null);
            rig.Facts[LimitFact] = Whole(1);
            rig.Facts["asset.renewal.reinstatement.reinstatedOn"] = Day("2026-12-01");
            rig.Facts["asset.renewal.reinstatement.hasDesignItemRows"] = FactValue.OfBoolean(false);
        }),
        ["a rule for another range of dates"] = new(NotKnown.PeriodNotPlanned, _ => { }, FeeRuleWith(cycle => cycle["appliesWhenCycleDate"] = new JsonObject { ["to"] = "2020-01-01" })),

        ["a period a European divisional can pay later than its series says"] = new(NotKnown.PeriodPayableLater, rig => Divisional(rig, 4), Drafts.Value, period: 4),
        ["year 3 of a European entry from a PCT application that claims no priority"] = new(NotKnown.PeriodPayableLater, rig => PctEntry(rig, 3), Drafts.Value, period: 3),

        ["no row"] = new(NotKnown.RowNotUsable, rig => rig.World.Renewals.Clear()),
        ["the row of another period"] = new(NotKnown.RowNotUsable, rig => rig.Row(2), renewal: IdOf(2)),
        ["a period that is not the row's"] = new(NotKnown.RowNotUsable, _ => { }, period: 2, renewal: IdOf(1)),
        ["an outcome this build does not know"] = new(NotKnown.RowNotUsable, rig => rig.Row(1, outcome: 1)),
        ["a row a person made"] = new(NotKnown.RowNotUsable, rig => rig.World.Renewals[IdOf(1)][IpRenewalPeriodWriter.CreatedByColumn] = new EntityReference("systemuser", RenewalWorld.Person)),
        ["a row of another right"] = new(NotKnown.RowNotUsable,
            rig => rig.World.Renewals[IdOf(1)][IpRenewalPeriodWriter.RightColumn] = new EntityReference(IpRenewalPeriodWriter.RightTable, RenewalWorld.OtherRight)),
    });

    public static TheoryData<string> CaseNames() => new(Cases.Value.Keys);

    [Theory(DisplayName = "405ah: whatever gives no one date gives its code, and the log says the ids and the code only; the renewal switch changes no answer")]
    [MemberData(nameof(CaseNames))]
    public async Task ADoubt_GivesItsCode(string name)
    {
        var it = Cases.Value[name];
        foreach (var on in new[] { false, true })
        {
            var rig = it.Imported ? await Rig.WithAsync(it.Release) : new Rig();
            rig.SwitchedOn = on;
            rig.Row(1);
            await it.Change(rig);

            var answer = await rig.AskAsync(it.Period, it.Renewal);

            answer.Should().BeSameAs(it.Code, $"{name} is {it.Code.Code}");
            rig.Log.Text.Should().Be($"[RULES-RENEWAL] right {RightId}, renewal {it.Renewal ?? IdOf(it.Period)}: the last payable day is not known ({it.Code.Code}).");
        }
    }

    [Fact(DisplayName = "405ah: every code has a case, the codes are the eight of the closed list, and no other value can be made")]
    public void EachCode_HasACase()
    {
        Cases.Value.Values.Select(c => c.Code.Code).Distinct().Should().BeEquivalentTo(NotKnown.All.Select(c => c.Code));
        NotKnown.All.Select(c => c.Code).Should().Equal(
            "rules.lapse_date.no_release", "rules.lapse_date.no_rule", "rules.lapse_date.more_than_one_rule", "rules.lapse_date.outside_calendar",
            "rules.lapse_date.facts_incomplete", "rules.lapse_date.period_not_planned", "rules.lapse_date.period_payable_later",
            "rules.lapse_date.row_not_usable");

        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        typeof(NotKnown).GetConstructors(Any).Should().ContainSingle().Which.IsPrivate.Should().BeTrue();
        typeof(EngineLapseDateAnswer).GetConstructors(Any).Should().ContainSingle().Which.IsPrivate.Should().BeTrue();
    }

    // ── The fees already due when a European divisional is filed (task 405am, slice S5b) ──

    /// <summary>The right becomes a pending European divisional, with <paramref name="period"/> as its one row.</summary>
    private static Rig Divisional(Rig rig, int period, string first = "2018-09-20", string filed = "2022-03-10")
    {
        rig.World.Renewals.Clear();
        rig.Row(period);
        rig.States(null, null, period);
        rig.Facts["asset.office.st3Code"] = FactValue.OfText("EP");
        rig.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-DIV");
        rig.Facts["asset.status.lifecycle"] = FactValue.OfText("PENDING");
        rig.Facts["asset.status.stageCode"] = FactValue.OfText("EXAMINATION");
        rig.Facts["asset.dates.grant"] = FactValue.Null;
        rig.Facts["asset.parentChain.firstApplication.filingTypeCode"] = FactValue.OfText("WO-PAT-PCT");
        rig.Facts["asset.parentChain.firstApplication.filingDate"] = Day(first);
        rig.Facts[FilingFact] = Day(filed);
        return rig;
    }

    private static string DayOrCode(EngineLapseDateAnswer answer) => answer is EngineLapseDateAnswer.Known { Date: var day }
        ? day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
        : Text(answer);

    [Theory(DisplayName = "405am S5b-1: a period of a European divisional whose last day is before its own filing date plus six months has no last day and a code of its own; on that day or later it keeps its day")]
    [InlineData(4, "2018-09-20", "2022-03-10", "rules.lapse_date.period_payable_later")] // last day of the series 2022-03-31; payable until 2022-09-10
    [InlineData(5, "2018-09-20", "2022-03-10", "2023-03-31")]
    [InlineData(4, "2018-08-20", "2021-08-31", "2022-02-28")] // six months after 31 August is 28 February: the same day
    [InlineData(4, "2018-08-20", "2021-09-01", "rules.lapse_date.period_payable_later")] // one day later
    [InlineData(3, "2019-01-15", "2021-01-31", "2021-07-31")] // both are Saturday 2021-07-31
    [InlineData(3, "2019-01-15", "2021-02-01", "rules.lapse_date.period_payable_later")] // Saturday 2021-07-31 and Sunday 2021-08-01: closed days move neither
    public async Task AFeeAlreadyDueAtADivisionalsFiling_HasNoLastDay(int period, string first, string filed, string expected)
    {
        var rig = Divisional(await Rig.WithAsync(Drafts.Value), period, first, filed);

        DayOrCode(await rig.AskAsync(period)).Should().Be(expected);
        rig.Asked.Should().ContainSingle("the filing date is of the read the period is planned from");
    }

    [Fact(DisplayName = "405am S5b-1 must-not-fire: the same facts under another filing type keep the day of the series")]
    public async Task AnotherFilingType_KeepsItsDay()
    {
        var rig = Divisional(await Rig.WithAsync(DivisionalSeriesForBoth()), 4);
        DayOrCode(await rig.AskAsync(4)).Should().Be(NotKnown.PeriodPayableLater.Code, "the test's premise");

        rig.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-APP");
        DayOrCode(await rig.AskAsync(4)).Should().Be("2022-03-31");

        // The rule of a direct application counts from its own filing date.
        var direct = Divisional(await Rig.WithAsync(Drafts.Value), 4);
        direct.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-APP");
        DayOrCode(await direct.AskAsync(4)).Should().Be("2025-09-30");
    }

    [Theory(DisplayName = "405am S5b-1: a European divisional with no filing date to read has no last day, also where its series starts from another date; another filing type keeps its day")]
    [InlineData("EP-PAT-DIV", false, "rules.lapse_date.facts_incomplete")]
    [InlineData("EP-PAT-DIV", true, "rules.lapse_date.facts_incomplete")]
    [InlineData("EP-PAT-APP", false, "2022-03-31")]
    [InlineData("EP-PAT-APP", true, "2022-03-31")]
    public async Task WithoutAFilingDate_ADivisionalHasNoLastDay(string filingType, bool stated, string expected)
    {
        var rig = Divisional(await Rig.WithAsync(DivisionalSeriesForBoth(startedBy: "ASSET.GRANT.RECORDED")), 4);
        rig.Facts["asset.dates.grant"] = Day("2024-05-02");
        rig.Facts[FilingTypeFact] = FactValue.OfText(filingType);
        rig.Facts.Remove(FilingFact);
        if (stated)
            rig.Facts[FilingFact] = FactValue.Null;

        DayOrCode(await rig.AskAsync(4)).Should().Be(expected);
    }

    /// <summary>The series of a European divisional alone, made to cover a direct application too, so that nothing but the filing type differs between the two.</summary>
    private static (byte[] Bundle, byte[] Manifest) DivisionalSeriesForBoth(string startedBy = "ASSET.FILING.RECORDED") => RulesReleaseFiles.Of(
        FilesOf("drafts").Where(f => f.Kind != "rule" || f.Json.Contains("\"EP-PAT-ANNUITY-PENDING-DIV", StringComparison.Ordinal))
            .Select(f => f.Kind != "rule" ? f : f with
            {
                Json = f.Json.Replace("[\"EP-PAT-DIV\"]", "[\"EP-PAT-DIV\", \"EP-PAT-APP\"]", StringComparison.Ordinal)
                    .Replace("\"ASSET.FILING.RECORDED\"", $"\"{startedBy}\"", StringComparison.Ordinal),
            }));

    [Theory(DisplayName = "405am S5b: the day the periods are compared with is the day of the last Task of the rule for the fees already due")]
    [InlineData("2022-03-10", "2022-09-10")] // a Saturday
    [InlineData("2021-08-31", "2022-02-28")]
    [InlineData("2023-08-31", "2024-02-29")]
    [InlineData("2022-02-28", "2022-08-28")] // a Sunday
    public async Task TheComparedDay_IsTheOneOfTheRulesTask(string filed, string expected)
    {
        var rig = Divisional(await WithOneRuleAsync("EP-PAT-ANNUITY-DIV-PASSED"), 4, filed: filed);
        var day = LocalDatePattern.Iso.Parse(filed).Value;

        var last = await LateDayAsync(rig, "ASSET.FILING.RECORDED", day);

        last.Should().Be(LocalDatePattern.Iso.Parse(expected).Value);
        RenewalInputsReader.PassedFeesEnd(day).Should().Be(last);
    }

    /// <summary>A release of one rule of the European yearly fees as drafted, beside the newest release's catalogs, calendars and parameters.</summary>
    private static async Task<Rig> WithOneRuleAsync(string key)
    {
        var folder = Path.Combine(Path.GetDirectoryName(RulesReleaseFiles.ReleasesFolder)!, "drafts", "authored", "rules", "EP", "PAT-ANNUITY");
        var files = FilesOf("drafts").Where(f => f.Kind != "rule").Append(new ReleaseFile("rule", File.ReadAllText(Path.Combine(folder, key + ".json"))));
        return await Rig.WithAsync(RulesReleaseFiles.Of(files));
    }

    /// <summary>The day of the last of the two Tasks the release gives the right for an Action on <paramref name="day"/>.</summary>
    private static async Task<LocalDate> LateDayAsync(Rig rig, string action, LocalDate day)
    {
        var load = await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var content = load.Index!.Content;
        var tasks = Evaluator.Evaluate(new EvaluationContext
        {
            Action = new EvaluationAction { ActionId = "test", TypeCode = action, BaseDate = day },
            Facts = EngineFacts.Create(rig.Facts),
            Rules = content.Rules,
            Calendars = content.Calendars,
            Parameters = content.Parameters,
            Catalog = content.Catalog,
            Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
            AsOf = day,
            CalendarKnownAt = Instant.FromDateTimeOffset(rig.Store.Time.GetUtcNow()),
        }).Intents.OfType<CreateTaskIntent>().ToList();

        return tasks.Single(t => t.MemberKey == "late").DueDate!.Value;
    }

    // ── Year 3 of a European entry from a PCT application that claims no priority (task 405am, slice S6) ──

    /// <summary>The right becomes a pending European entry from a PCT application, with <paramref name="period"/> as its one row.</summary>
    private static Rig PctEntry(Rig rig, int period, string claim = "NONE", string filed = "2018-09-20", string entered = "2020-12-01")
    {
        rig.World.Renewals.Clear();
        rig.Row(period);
        rig.States(null, null, period);
        rig.Facts["asset.office.st3Code"] = FactValue.OfText("EP");
        rig.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-EPCT");
        rig.Facts["asset.status.lifecycle"] = FactValue.OfText("PENDING");
        rig.Facts["asset.status.stageCode"] = FactValue.OfText("EXAMINATION");
        rig.Facts["asset.dates.grant"] = FactValue.Null;
        rig.Facts["asset.parent.filingTypeCode"] = FactValue.OfText("WO-PAT-PCT");
        rig.Facts[PctFilingFact] = Day(filed);
        rig.Facts[FilingFact] = Day(filed);
        rig.Facts["asset.dates.nationalPhaseEntry"] = Day(entered);
        rig.Facts[ClaimFact] = FactValue.OfText(claim);
        return rig;
    }

    [Theory(DisplayName = "405am S6: year 3 of a European entry from a PCT application that claims no priority has no last day while the series ends before the 31 months and six months after them; with priority claimed, and for year 4, the day of the series stays")]
    [InlineData(3, "NONE", "2018-09-20", "2020-12-01", "rules.lapse_date.period_payable_later")] // the series ends 2021-03-31; payable until 2021-10-20
    [InlineData(3, "NONE", "2018-09-20", "2020-05-01", "rules.lapse_date.period_payable_later")] // whatever day the entry was: whether it was with early processing is no fact
    [InlineData(3, "CLAIMED", "2018-09-20", "2020-12-01", "2021-03-31")]
    [InlineData(4, "NONE", "2018-09-20", "2020-12-01", "2022-03-31")]
    [InlineData(4, "NONE", "2018-07-31", "2021-02-28", "2022-01-31")]
    [InlineData(4, "CLAIMED", "2018-09-20", "2020-12-01", "2022-03-31")]
    public async Task YearThreeOfAnEntryWithoutPriority_HasNoLastDay(int period, string claim, string filed, string entered, string expected)
    {
        var rig = PctEntry(await Rig.WithAsync(Drafts.Value), period, claim, filed, entered);

        DayOrCode(await rig.AskAsync(period)).Should().Be(expected);
        rig.Asked.Should().ContainSingle("the filing date and the claim are of the read the period is planned from");
    }

    [Fact(DisplayName = "405am S6 must-not-fire: the same facts under another filing type keep the day of the series")]
    public async Task AnotherFilingTypeWithoutPriority_KeepsItsDay()
    {
        var rig = PctEntry(await Rig.WithAsync(PctSeriesForBoth()), 3);
        DayOrCode(await rig.AskAsync(3)).Should().Be(NotKnown.PeriodPayableLater.Code, "the test's premise");

        rig.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-APP");
        DayOrCode(await rig.AskAsync(3)).Should().Be("2021-03-31");
    }

    [Theory(DisplayName = "405am S6: with no priority claimed and no filing date of the PCT application to read there is no last day, also where the series counts from another date")]
    [InlineData("NONE", false, "rules.lapse_date.facts_incomplete")]
    [InlineData("NONE", true, "rules.lapse_date.facts_incomplete")]
    [InlineData("CLAIMED", false, "2021-03-31")]
    [InlineData("CLAIMED", true, "2021-03-31")]
    public async Task WithoutAPctFilingDate_AnEntryWithoutPriorityHasNoLastDay(string claim, bool stated, string expected)
    {
        var rig = PctEntry(await Rig.WithAsync(PctSeriesForBoth(countsFrom: FilingFact)), 3, claim);
        rig.Facts.Remove(PctFilingFact);
        if (stated)
            rig.Facts[PctFilingFact] = FactValue.Null;

        DayOrCode(await rig.AskAsync(3)).Should().Be(expected);
    }

    // ── Year 3 of such an entry needs to know whether priority is claimed, also under a rule that does not test it ──

    /// <summary>The claim as the facts can fail to state it: empty, left out, empty and named unavailable, and a code this build does not know.</summary>
    private static Rig ClaimNotKnown(Rig rig, string how)
    {
        switch (how)
        {
            case "empty": rig.Facts[ClaimFact] = FactValue.Null; break;
            case "left out": rig.Facts.Remove(ClaimFact); break;
            case "unavailable":
                rig.Facts[ClaimFact] = FactValue.Null;
                rig.Facts["asset.unavailableFacts"] = FactValue.OfCodes(["priorityClaim"]);
                break;
            case "another code": rig.Facts[ClaimFact] = FactValue.OfText("ANOTHER"); break;
            default: throw new ArgumentOutOfRangeException(nameof(how));
        }

        return rig;
    }

    [Theory(DisplayName = "405ah: year 3 of a European entry from a PCT application has no last day while nothing says whether priority is claimed, whatever the rule in force tests; year 4 keeps its day")]
    [InlineData("empty", false, 3, "rules.lapse_date.facts_incomplete")]
    [InlineData("left out", false, 3, "rules.lapse_date.facts_incomplete")]
    [InlineData("unavailable", false, 3, "rules.lapse_date.facts_incomplete")]
    [InlineData("another code", false, 3, "rules.lapse_date.facts_incomplete")]
    [InlineData("empty", false, 4, "2022-03-31")]
    [InlineData("left out", false, 4, "2022-03-31")]
    [InlineData("unavailable", false, 4, "2022-03-31")]
    [InlineData("another code", false, 4, "2022-03-31")]
    [InlineData("another code", true, 3, "rules.lapse_date.facts_incomplete")] // the drafted rules test the claim: without this condition, no rule
    public async Task YearThreeWithoutAStatedClaim_HasNoLastDay(string how, bool ruleTestsTheClaim, int period, string expected)
    {
        var rig = ClaimNotKnown(PctEntry(await Rig.WithAsync(PctSeries(testsClaim: ruleTestsTheClaim)), period), how);

        DayOrCode(await rig.AskAsync(period)).Should().Be(expected);
    }

    [Theory(DisplayName = "405ah twins: with priority claimed, or none claimed, the same rules answer as before")]
    [InlineData("CLAIMED", 3, "2021-03-31")]
    [InlineData("NONE", 3, "rules.lapse_date.period_payable_later")]
    [InlineData("CLAIMED", 4, "2022-03-31")]
    [InlineData("NONE", 4, "2022-03-31")]
    public async Task YearThreeWithAStatedClaim_IsAsBefore(string claim, int period, string expected)
    {
        var rig = PctEntry(await Rig.WithAsync(PctSeries(testsClaim: false)), period, claim);

        DayOrCode(await rig.AskAsync(period)).Should().Be(expected);
    }

    [Theory(DisplayName = "405ah: a row that covers year 3 needs the claim too; a row that ends before year 3 or starts after it does not")]
    [InlineData(1, 3, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 2, true)]
    [InlineData(1, 2, false)]
    [InlineData(4, 2, false)]
    public async Task ARowThatCoversYearThree_NeedsTheClaim(int period, int covered, bool needsTheClaim)
    {
        var rig = PctEntry(await Rig.WithAsync(PctSeries(testsClaim: false)), period, "CLAIMED");
        rig.Row(period, covered: covered);
        var claimed = DayOrCode(await rig.AskAsync(period));
        claimed.Should().NotBe(NotKnown.FactsIncomplete.Code, "the test's premise");

        ClaimNotKnown(rig, "empty");

        DayOrCode(await rig.AskAsync(period)).Should().Be(needsTheClaim ? NotKnown.FactsIncomplete.Code : claimed);
    }

    [Fact(DisplayName = "405ah must-not-fire: year 3 of another filing type keeps its day while nothing says whether priority is claimed")]
    public async Task AnotherFilingTypeWithoutAStatedClaim_KeepsItsDay()
    {
        var rig = ClaimNotKnown(PctEntry(await Rig.WithAsync(PctSeries(bothTypes: true, testsClaim: false)), 3), "empty");
        DayOrCode(await rig.AskAsync(3)).Should().Be(NotKnown.FactsIncomplete.Code, "the test's premise");

        rig.Facts[FilingTypeFact] = FactValue.OfText("EP-PAT-APP");

        DayOrCode(await rig.AskAsync(3)).Should().Be("2021-03-31");
    }

    /// <summary>The yearly series of a European entry from the PCT alone, made to cover a direct application too, or to count from another date.</summary>
    private static (byte[] Bundle, byte[] Manifest) PctSeriesForBoth(string countsFrom = PctFilingFact) => PctSeries(bothTypes: true, countsFrom: countsFrom);

    /// <summary>The same series, as drafted unless an argument says otherwise; <paramref name="testsClaim"/> false takes the rules' test of the priority claim away.</summary>
    private static (byte[] Bundle, byte[] Manifest) PctSeries(bool bothTypes = false, string countsFrom = PctFilingFact, bool testsClaim = true) => RulesReleaseFiles.Of(
        FilesOf("drafts").Where(f => f.Kind != "rule" || f.Json.Contains("\"EP-PAT-ANNUITY-PENDING-PCT", StringComparison.Ordinal))
            .Select(f =>
            {
                if (f.Kind != "rule")
                    return f;

                var rule = JsonNode.Parse(f.Json)!.AsObject();
                if (!testsClaim)
                {
                    var tests = rule["match"]!["tests"]!.AsArray();
                    tests.Remove(tests.Single(t => t!["attr"]!.GetValue<string>() == ClaimFact));
                }

                var json = rule.ToJsonString().Replace($"\"{PctFilingFact}\"", $"\"{countsFrom}\"", StringComparison.Ordinal);
                return f with { Json = bothTypes ? json.Replace("[\"EP-PAT-EPCT\"]", "[\"EP-PAT-EPCT\",\"EP-PAT-APP\"]", StringComparison.Ordinal) : json };
            }));

    [Theory(DisplayName = "405am S6: the day year 3 is compared with is the day of the last Task of its own rule, for an entry on the last day of the 31 months")]
    [InlineData("2018-09-20", "2021-04-20", "2021-10-20")]
    [InlineData("2018-07-31", "2021-02-28", "2021-08-28")]
    [InlineData("2021-07-31", "2024-02-29", "2024-08-29")]
    [InlineData("2018-07-28", "2021-02-28", "2021-08-28")]
    public async Task TheComparedDayOfYearThree_IsTheOneOfTheRulesTask(string filed, string entered, string expected)
    {
        var rig = PctEntry(await WithOneRuleAsync("EP-PAT-ANNUITY-PCT-YEAR3"), 3, filed: filed, entered: entered);

        var last = await LateDayAsync(rig, "ASSET.NATIONAL_PHASE_ENTRY.RECORDED", LocalDatePattern.Iso.Parse(entered).Value);

        last.Should().Be(LocalDatePattern.Iso.Parse(expected).Value);
        RenewalInputsReader.PctYearThreeEnd(LocalDatePattern.Iso.Parse(filed).Value).Should().Be(last);
    }

    // ── Faults (T7), writes (T8), the switch ──

    [Theory(DisplayName = "405ah: a read that faults reaches the caller as it is, whichever read it is; it is never a code and never a date")]
    [InlineData("the right's rows", typeof(TimeoutException))]
    [InlineData("the application's identity", typeof(TimeoutException))]
    [InlineData("the facts", typeof(TimeoutException))]
    [InlineData("the right's family", typeof(IpFamilyUnreadException))]
    [InlineData("the facts' contract version", typeof(FactContractVersionException))]
    [InlineData("the release row", typeof(TimeoutException))]
    [InlineData("the content of the release", typeof(InvalidOperationException))]
    public async Task AFault_Throws(string read, Type fault)
    {
        var rig = await Rig.WithAsync();
        rig.Row(1);
        Known(await rig.AskAsync());
        switch (read)
        {
            case "the right's rows": rig.World.BeforeRead = _ => throw new TimeoutException(); break;
            case "the application's identity":
                rig.World.Entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
                break;
            case "the facts": rig.Resolves = () => throw new TimeoutException(); break;
            case "the right's family": rig.Resolves = () => throw new IpFamilyUnreadException(); break;
            case "the facts' contract version": rig.Resolves = () => throw new FactContractVersionException("2.0.0"); break;
            case "the release row":
                rig.Store.RuleSets.Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
                break;
            case "the content of the release":
                rig.Store.RuleSets.Rows[RulesStoreRig.RuleSetId][ReleaseManifestRow.ContentHashColumn] = "sha256:" + new string('0', 64);
                break;
        }

        var ask = () => rig.AskAsync();

        (await ask.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(fault);
        rig.Log.Text.Should().BeEmpty("a fault has no code");
    }

    [Fact(DisplayName = "405ah: the facts are read for the right alone, as the background run the caller names; a user is refused and nothing is read")]
    public async Task OnlyABackgroundRun_IsAnswered()
    {
        var rig = await Rig.WithAsync();
        rig.Row(1);
        var caller = FactCaller.ForBackgroundRun();

        await rig.AskAsync(caller: caller);

        var asked = rig.Asked.Should().ContainSingle().Subject;
        asked.Caller.Should().BeSameAs(caller);
        (asked.RightId, asked.FamilyId, asked.AsOf).Should().Be((RightId, null, Instant.FromDateTimeOffset(rig.Store.Time.GetUtcNow())));

        rig.World.Entities.Invocations.Clear();
        var user = () => rig.AskAsync(caller: FactCaller.ForUser(new System.Security.Claims.ClaimsPrincipal()));
        await user.Should().ThrowAsync<InvalidOperationException>();
        rig.World.Entities.Invocations.Should().BeEmpty();
        rig.Asked.Should().HaveCount(1);
    }

    [Theory(DisplayName = "405ah: a call writes nothing, with an answer and without one, and its answer does not depend on the renewal switch")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItWritesNothing(bool planned)
    {
        var rig = await Rig.WithAsync();
        rig.Row(1, covered: planned ? null : 2);
        rig.World.Entities.Invocations.Clear();
        rig.Store.RuleSets.Mock.Invocations.Clear();
        var files = rig.Store.StoredFileRows().Count;

        rig.SwitchedOn = true;
        var on = Text(await rig.AskAsync());
        rig.SwitchedOn = false;
        var off = Text(await rig.AskAsync());

        off.Should().Be(on);
        on.StartsWith("2027-08-16", StringComparison.Ordinal).Should().Be(planned);
        rig.World.Entities.Invocations.Select(i => i.Method.Name).Distinct().Should().BeEquivalentTo(
            nameof(Spaarke.Dataverse.IGenericEntityService.RetrieveMultipleAsync), nameof(Spaarke.Dataverse.IGenericEntityService.GetCurrentIdentityIdAsync));
        rig.Store.RuleSets.Mock.Invocations.Select(i => i.Method.Name).Distinct().Should().Equal(nameof(Spaarke.Dataverse.IGenericEntityService.RetrieveMultipleAsync));
        rig.Store.StoredFileRows().Should().HaveCount(files);
    }

    // ── Every committed renewal rule (T-1) ──

    /// <summary>The rules that start from an Action whose date the right's facts do not hold: nothing is given for them.</summary>
    private static readonly IReadOnlySet<string> StartedByAnotherAction = new HashSet<string>(StringComparer.Ordinal) { "US-TM-MADRID-S71", "US-TM-RENEWAL-S8-S9" };

    /// <summary>
    /// The rules of a country with two renewal slots that match one and the same right, so two rules plan the period (T5): each has its date only in a release without the other.
    /// </summary>
    private static readonly IReadOnlySet<string> OneOfTwo = new HashSet<string>(StringComparer.Ordinal)
    {
        "CL-TM-C2293", "CL-TM-C3638", "PH-TM-C1238", "PH-TM-C3418", "TZ-TM-C1134", "TZ-TM-C4007",
    };

    /// <summary>Where committed renewal rules are: each release, the rule folder and the folders of drafts.</summary>
    public static TheoryData<string> Sources() =>
        new(RulesReleaseFiles.CommittedVersionLabels().Select(label => "releases/" + label).Order(StringComparer.Ordinal).Concat(["rules", "drafts"]));

    [Theory(DisplayName = "405ah T-1: for every committed renewal rule and its first two periods, the answer is the final date the planner gives for the same inputs, with that release's rule content")]
    [MemberData(nameof(Sources))]
    public async Task EveryCommittedRule_GivesThePlannersOwnFinalDate(string source)
    {
        var files = FilesOf(source);
        var release = RulesReleaseFiles.Of(files);
        var rig = await Rig.WithAsync(release);
        var load = await rig.Store.Store.LoadCurrentAsync(EvaluateActionJobHandler.TenantKey, EvaluateActionJobHandler.UnversionedSettings, CancellationToken.None);
        var content = load.Index!.Content;
        var rules = files.Where(f => f.Kind == "rule").Select(f => JsonNode.Parse(f.Json)!.AsObject()).Where(r => r["ruleType"]!.GetValue<string>() == "CycleSchedule").ToList();
        rules.Should().HaveCountGreaterThan(source == "rules" ? 5 : 10, "the test's premise");
        var wrong = new List<string>();

        foreach (var rule in rules)
        {
            var key = rule["ruleKey"]!.GetValue<string>();
            var version = rule["version"]!.GetValue<int>();
            var first = FirstTerm(rule);
            foreach (var period in new[] { first, first + 1 })
            {
                rig.World.Renewals.Clear();
                rig.Row(period);
                rig.Facts = FactsFor(rule, period);
                rig.States(null, null, period);
                if (period != first)
                {
                    rig.Row(first, IpFactCodes.OutcomePaid);
                    rig.States(first, first, period);
                }

                var own = content.Rules.Single(r => r.Document.RuleKey == key && r.Document.Version == version);
                var raise = Evaluator.Evaluate(new EvaluationContext
                {
                    Action = new EvaluationAction { ActionId = "test", TypeCode = FirstTrigger(rule), BaseDate = rig.Facts["asset.dates.registration"].Date!.Value },
                    Facts = EngineFacts.Create(rig.Facts),
                    Rules = [own],
                    Calendars = content.Calendars,
                    Parameters = content.Parameters,
                    Catalog = content.Catalog,
                    Settings = new EvaluationSettings { EngineVersion = "test", Release = content.ReleaseId },
                    AsOf = new LocalDate(2026, 12, 9),
                    CalendarKnownAt = Instant.FromDateTimeOffset(rig.Store.Time.GetUtcNow()),
                }).Intents.OfType<RaiseRenewalIntent>().SingleOrDefault();
                raise.Should().NotBeNull("the test's premise: {0} plans period {1}", key, period);
                raise!.PeriodNumber.Should().Be(period, key);

                var answer = await rig.AskAsync(period);
                if (OneOfTwo.Contains(key))
                {
                    answer.Should().BeSameAs(NotKnown.MoreThanOneRule, key);
                    var alone = await Rig.WithAsync(RulesReleaseFiles.Of(files.Where(f => f.Kind != "rule" || JsonNode.Parse(f.Json)!["ruleKey"]!.GetValue<string>() == key)));
                    foreach (var (id, row) in rig.World.Renewals)
                        alone.World.Renewals[id] = row;
                    alone.Facts = rig.Facts;
                    answer = await alone.AskAsync(period);
                }

                if (StartedByAnotherAction.Contains(key))
                {
                    answer.Should().BeSameAs(NotKnown.NoRule, key);
                    continue;
                }

                var (mode, calendar) = (rule["cycle"]!["roll"]!["mode"]!.GetValue<string>(), rule["cycle"]!["roll"]!["calendar"]?.GetValue<string>());
                var expected = $"{key} {period}: {(raise.GraceEnd ?? raise.DueDate).ToDateOnly():yyyy-MM-dd} {mode != "none" && calendar is not null}";
                if (answer is not EngineLapseDateAnswer.Known known)
                {
                    wrong.Add($"{expected}, answered {Text(answer)}");
                    continue;
                }

                if ($"{key} {period}: {known.Date:yyyy-MM-dd} {known.RollStated}" != expected)
                    wrong.Add($"{expected}, answered {Text(answer)}");

                // The rule that is named is the one of the period's series: this one, or the first rule of the same slot.
                var named = content.Rules.Single(r => r.Document.RuleKey == known.RuleKey && r.Document.Version == known.RuleVersion);
                if (named.Document.Slot != own.Document.Slot || known.ContentHash != HashOf(release.Manifest, release.Bundle, known.RuleKey, known.RuleVersion) || known.ReleaseId != content.ReleaseId)
                    wrong.Add($"{key} {period} names {Text(answer)}");
            }
        }

        wrong.Should().BeEmpty();
    }

    [Theory(DisplayName = "405ah: a right with a filing, a grant and a national phase entry date has one plan for the period, the one of the rule that matches it: one date, never two")]
    [InlineData("XX-PAT-NP", "AU-PAT-ANNUITY-PCT", "2027-09-10")] // from the filing of the international application
    [InlineData("XX-PAT-APP", "AU-PAT-ANNUITY", "2028-09-10")] // from its own filing, whatever entry date is stored
    public async Task SeveralMilestoneDates_GiveOnePlan(string filingType, string rule, string last)
    {
        const int First = 4; // the first fee of this series is the one of the fourth anniversary
        var rig = await Rig.WithAsync(RulesReleaseFiles.Of(FilesOf("drafts")));
        rig.Row(First);
        rig.States(null, null, First);
        rig.Facts["asset.office.st3Code"] = FactValue.OfText("AU");
        rig.Facts["asset.filingType.code"] = FactValue.OfText(filingType);
        rig.Facts["asset.parent.filingTypeCode"] = FactValue.OfText("WO-PAT-PCT");
        rig.Facts["asset.parent.dates.filing"] = Day("2023-03-10");
        rig.Facts["asset.dates.filing"] = Day("2024-03-10");
        rig.Facts["asset.dates.nationalPhaseEntry"] = Day("2025-09-10");
        rig.Facts["asset.dates.grant"] = Day("2026-02-10");

        var known = Known(await rig.AskAsync(First));

        (known.RuleKey, known.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)).Should().Be((rule, last));
    }

    private static string FirstTrigger(JsonObject rule) => rule["match"]!["trigger"] is JsonArray list ? list[0]!.GetValue<string>() : rule["match"]!["trigger"]!.GetValue<string>();

    /// <summary>The number of the rule's first period: an annuity may be counted from a later year (task 405al).</summary>
    private static int FirstTerm(JsonObject rule) => rule["cycle"]!["firstTermNumber"]?.GetValue<int>() ?? 1;

    /// <summary>A right the rule covers and matches, whose <paramref name="period"/> is due on 2027-03-10; every date the rule may count from is the same day.</summary>
    private static Dictionary<string, FactValue> FactsFor(JsonObject rule, int period)
    {
        var cycle = rule["cycle"]!;
        LocalDate Before(LocalDate day, JsonNode offset) => day.Minus(PeriodPattern.NormalizingIso.Parse(offset.GetValue<string>()).Value);
        var due = new LocalDate(2027, 3, 10);
        var day = period == FirstTerm(rule) ? Before(due, cycle["firstPeriod"]!)
            : cycle["period"] is { } recurring ? Before(Before(due, recurring), cycle["firstPeriod"]!)
            : Before(due, cycle["instalments"]!.AsArray().Single(i => i!["term"]!.GetValue<int>() == 2)!["offset"]!);
        var facts = Patent("2000-01-01");
        string[] dates =
        [
            "asset.dates.grant", "asset.dates.registration", "asset.dates.filing", "asset.dates.earliestPriority", "asset.dates.nationalPhaseEntry",
            "asset.parent.dates.grant", "asset.parent.dates.filing", "asset.parentChain.firstApplication.filingDate",
        ];
        foreach (var date in dates)
            facts[date] = FactValue.OfDate(day);
        facts["asset.office.st3Code"] = FactValue.OfText(rule["scope"]!["offices"]![0]!.GetValue<string>());
        facts["asset.ipType"] = FactValue.OfText(rule["scope"]!["ipTypes"]![0]!.GetValue<string>());
        var stages = (cycle["startStageCodes"] as JsonArray)?.Select(s => s!.GetValue<string>()).ToList() ?? ["GRANTED"];
        facts["asset.status.stageCode"] = FactValue.OfText(new[] { "GRANTED", "REGISTERED" }.FirstOrDefault(stages.Contains) ?? stages[0]);
        foreach (var test in rule["match"]!["tests"]!.AsArray().Where(t => t!["test"]!.GetValue<string>() == "in"))
            facts[test!["attr"]!.GetValue<string>()] = FactValue.OfText(test["values"]![0]!.GetValue<string>());
        return facts;
    }

    /// <summary>The content files of a source: a committed release as it is, or a folder's renewal rules beside the newest release's catalogs, calendars and parameters.</summary>
    private static List<ReleaseFile> FilesOf(string source)
    {
        List<ReleaseFile> Release(string label) => JsonNode.Parse(RulesReleaseFiles.Committed(label).Bundle)!["artifacts"]!.AsArray()
            .Select(a => new ReleaseFile(a!["kind"]!.GetValue<string>(), a["content"]!.ToJsonString())).ToList();
        if (source.StartsWith("releases/", StringComparison.Ordinal))
            return Release(source["releases/".Length..]);

        var folder = Path.Combine(Path.GetDirectoryName(RulesReleaseFiles.ReleasesFolder)!, source);
        return Release("2027.Q1-full-draft2").Where(f => f.Kind != "rule")
            .Concat(Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(File.ReadAllText)
                .Where(json => JsonNode.Parse(json) is JsonObject file && file["ruleType"]?.GetValue<string>() == "CycleSchedule").Select(json => new ReleaseFile("rule", json)))
            .ToList();
    }

    /// <summary>The release with the discounted fee rule made to match a right that is not discounted too, in its own slot or in another one.</summary>
    private static (byte[] Bundle, byte[] Manifest) DiscountedForAll(string? slot = null) => RulesReleaseFiles.WithRule(DiscountedRule, rule =>
    {
        rule["match"]!["tests"]!.AsArray().RemoveAt(1);
        if (slot is not null)
            rule["slot"] = slot;
    });

    private static string HashOf(byte[] manifest, string ruleKey) => HashOf(manifest, RulesReleaseFiles.OnDiskBundle, ruleKey, null);

    /// <summary>The content hash the release's manifest gives a rule of its bundle.</summary>
    private static string HashOf(byte[] manifest, byte[] bundle, string ruleKey, int? version)
    {
        var path = JsonNode.Parse(bundle)!["artifacts"]!.AsArray().Single(a => a!["kind"]!.GetValue<string>() == "rule"
            && a["content"]!["ruleKey"]!.GetValue<string>() == ruleKey && (version is null || a["content"]!["version"]!.GetValue<int>() == version))!["path"]!.GetValue<string>();
        return JsonNode.Parse(manifest)!["artifacts"]!.AsArray().Single(a => a!["path"]!.GetValue<string>() == path)!["hash"]!.GetValue<string>();
    }
}
