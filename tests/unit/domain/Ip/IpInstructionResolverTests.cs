using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 064c-1 (fact contract 1.6.0, §1.12): the ONE resolver of the standing renewal instruction. Domain-logic tests
/// (ADR-038): pure functions over the three levels (right, procedural parent, family), no I/O.
/// </summary>
/// <remarks>
/// Scope: the characterization that W5's derivation did not move for any input the 1.5.0 code answered the same way as the contract, then (below,
/// after the switch) the resolver's own rule and its users.
/// </remarks>
public class IpInstructionResolverTests
{
    private const long PayAuto = 659490000;
    private const long Ask = 659490001;
    private const long DoNotRenew = 659490002;
    private const long PaidOther = 659490003;
    private const long Unknown = 1;

    private static readonly long?[] Values = [null, PayAuto, Ask, DoNotRenew, PaidOther, Unknown];
    private static readonly int?[] Froms = [null, 1, 3, 5];
    private static readonly int[] Periods = [1, 2, 3, 4, 5, 6];

    /// <summary>Every combination of the three levels' instruction and from-period (6 x 4 per level), as the standing facts W5 reads.</summary>
    private static IEnumerable<IpRenewalStandingFacts> AllLevels()
    {
        foreach (var r in Values) foreach (var rf in Froms)
            foreach (var p in Values) foreach (var pf in Froms)
                foreach (var f in Values) foreach (var ff in Froms)
                    yield return new IpRenewalStandingFacts(r, rf, null, p, pf, f, ff, null);
    }

    // =====================================================================================
    // Characterization (written against the 1.5.0 code, BEFORE the switch): W5's derivation, as it was
    // =====================================================================================

    /// <summary>The 1.5.0 derivation, copied here as the oracle: first level holding an instruction; nothing decided below its from-period.</summary>
    private static IpRenewalStandingDerivation Legacy(IpRenewalStandingFacts facts, int period)
    {
        var (value, fromPeriod, source) =
            facts.RightInstruction is not null ? (facts.RightInstruction, facts.RightFromPeriod, "RIGHT")
            : facts.ParentInstruction is not null ? (facts.ParentInstruction, facts.ParentFromPeriod, "PARENT")
            : facts.FamilyInstruction is not null ? (facts.FamilyInstruction, facts.FamilyFromPeriod, "FAMILY")
            : ((long?)null, (int?)null, "DEFAULT");
        var decision = IpFactCodes.RenewalInstruction(value) switch
        {
            "PAY_AUTO" => IpRenewalDecisionKey.PayAuto,
            "DO_NOT_RENEW" => IpRenewalDecisionKey.DoNotRenew,
            _ => null,
        };
        return decision is null || (fromPeriod is { } from && period < from)
            ? new(null, null, IpRenewalDecisionRules.NoStandingDecisionCode)
            : new(decision, source, IpRenewalDecisionRules.WrittenCode);
    }

    /// <summary>
    /// Where the 1.5.0 answer is kept in 1.6.0: the first level holding an instruction covers the period (no from-period, or the period is at or
    /// past it), or no lower level holds an instruction either. Below its from-period with a lower level holding one is the ONE changed input.
    /// </summary>
    private static bool Unchanged(IpRenewalStandingFacts f, int period)
    {
        var levels = new (long? Instruction, int? From)[] { (f.RightInstruction, f.RightFromPeriod), (f.ParentInstruction, f.ParentFromPeriod), (f.FamilyInstruction, f.FamilyFromPeriod) };
        var holders = levels.Where(l => l.Instruction is not null).ToList();
        return holders.Count == 0 || holders[0].From is not { } from || period >= from || holders.Count == 1;
    }

    [Fact]
    public void StandingDecisionOf_AnswersAsTheOldCodeDid_ForEveryUnchangedInput()
    {
        var unchanged = 0;
        var changed = 0;
        foreach (var facts in AllLevels())
            foreach (var period in Periods)
            {
                if (!Unchanged(facts, period))
                {
                    changed++;
                    continue;
                }

                IpRenewalDecisionRules.StandingDecisionOf(facts, period, null).Should().Be(Legacy(facts, period), $"{facts} at period {period}");
                unchanged++;
            }

        // The grid is the whole input space (6 x 4 per level, 6 periods): a stale count means the grid or the partition moved.
        (unchanged + changed).Should().Be(24 * 24 * 24 * Periods.Length);
        unchanged.Should().BeGreaterThan(changed);
        changed.Should().BeGreaterThan(0);
    }

    // =====================================================================================
    // The rule (contract 1.6.0, 1.12): right -> its level; before its from-period -> the next level up
    // =====================================================================================

    /// <summary>The rule as the contract states it, written as the specification (not by calling the resolver).</summary>
    private static IpInstructionAt Oracle(IpRenewalStandingFacts f, int period)
    {
        (string Source, long? Value, int? From)[] levels = [("RIGHT", f.RightInstruction, f.RightFromPeriod), ("PARENT", f.ParentInstruction, f.ParentFromPeriod), ("FAMILY", f.FamilyInstruction, f.FamilyFromPeriod)];
        foreach (var (source, value, from) in levels)
        {
            if (value is not null && (from is null || period >= from))
                return new IpInstructionAt(IpFactCodes.RenewalInstruction(value) ?? "UNKNOWN", source, from, null);
        }

        return new IpInstructionAt("ASK", "DEFAULT", null, null);
    }

    private static IpRenewalStandingDerivation Decided(IpInstructionAt at) => at.Code switch
    {
        "PAY_AUTO" => new(IpRenewalDecisionKey.PayAuto, at.Source, IpRenewalDecisionRules.WrittenCode),
        "DO_NOT_RENEW" => new(IpRenewalDecisionKey.DoNotRenew, at.Source, IpRenewalDecisionRules.WrittenCode),
        _ => new(null, null, IpRenewalDecisionRules.NoStandingDecisionCode),
    };

    [Fact]
    public void InstructionFor_IsTheContractsRule_ForEveryCombinationOfLevelsAndPeriods()
    {
        var count = 0;
        foreach (var facts in AllLevels())
            foreach (var period in Periods)
            {
                IpFactCodes.InstructionFor(facts.InstructionLevels, period).Should().Be(Oracle(facts, period), $"{facts} at period {period}");
                count++;
            }

        count.Should().Be(24 * 24 * 24 * Periods.Length);
    }

    [Fact]
    public void StandingDecisionOf_IsTheResolversAnswer_ForEveryCombination_SoThereIsNoSecondCopyOfTheRule()
    {
        foreach (var facts in AllLevels())
            foreach (var period in Periods)
                IpRenewalDecisionRules.StandingDecisionOf(facts, period, null).Should().Be(Decided(Oracle(facts, period)), $"{facts} at period {period}");
    }

    [Fact]
    public void TheChain_ReadAtAPeriod_IsInstructionFor_ForEveryCombination()
    {
        foreach (var facts in AllLevels())
        {
            var chain = IpFactCodes.InstructionChain(facts.InstructionLevels);
            foreach (var period in Periods)
                ReadAt(chain, period).Should().Be(IpFactCodes.InstructionFor(facts.InstructionLevels, period), $"{facts} at period {period}");
            Depth(chain).Should().BeLessThanOrEqualTo(IpFactCodes.MaxInstructionDepth);
        }
    }

    /// <summary>How a reader walks the document: the first node that covers the period, else ASK (DEFAULT).</summary>
    private static IpInstructionAt ReadAt(IpInstructionChain chain, int period)
    {
        for (var node = chain; node is not null; node = node.BelowFromPeriod)
        {
            if (node.FromPeriod is not { } from || period >= from)
                return new IpInstructionAt(node.Code, node.Source, node.FromPeriod, node.ServiceStartDate);
        }

        return new IpInstructionAt("ASK", "DEFAULT", null, null);
    }

    private static int Depth(IpInstructionChain? chain) => chain is null ? 0 : 1 + Depth(chain.BelowFromPeriod);

    private static IpRenewalStandingFacts Levels(
        long? right = null, int? rightFrom = null, long? parent = null, int? parentFrom = null, long? family = null, int? familyFrom = null) =>
        new(right, rightFrom, null, parent, parentFrom, family, familyFrom, null);

    // right PAY_AUTO from 5, family DO_NOT_RENEW from 3 (shape section 4, OQ-10): periods 1-2 ASK, 3-4 DO_NOT_RENEW, 5+ PAY_AUTO
    // right PAY_AUTO from 7, parent DO_NOT_RENEW from 4, family PAY_AUTO from 2 (three levels): 1 ASK, 2-3 PAY_AUTO (family), 4-6 DO_NOT_RENEW (parent), 7+ PAY_AUTO
    public static TheoryData<string, int, string, string> WorkedCases => new()
    {
        { "two", 1, "ASK", "DEFAULT" },
        { "two", 2, "ASK", "DEFAULT" },
        { "two", 3, "DO_NOT_RENEW", "FAMILY" },
        { "two", 4, "DO_NOT_RENEW", "FAMILY" },
        { "two", 5, "PAY_AUTO", "RIGHT" },
        { "two", 9, "PAY_AUTO", "RIGHT" },
        { "three", 1, "ASK", "DEFAULT" },
        { "three", 2, "PAY_AUTO", "FAMILY" },
        { "three", 3, "PAY_AUTO", "FAMILY" },
        { "three", 4, "DO_NOT_RENEW", "PARENT" },
        { "three", 6, "DO_NOT_RENEW", "PARENT" },
        { "three", 7, "PAY_AUTO", "RIGHT" },
        { "null from-period applies to every period", 1, "DO_NOT_RENEW", "RIGHT" },
        { "from-period 1 applies to every period", 1, "PAY_AUTO", "RIGHT" },
        { "the next level up holds ASK", 1, "ASK", "PARENT" },
    };

    private static IpRenewalStandingFacts Worked(string name) => name switch
    {
        "two" => Levels(right: PayAuto, rightFrom: 5, family: DoNotRenew, familyFrom: 3),
        "three" => Levels(right: PayAuto, rightFrom: 7, parent: DoNotRenew, parentFrom: 4, family: PayAuto, familyFrom: 2),
        "null from-period applies to every period" => Levels(right: DoNotRenew, family: PayAuto),
        "from-period 1 applies to every period" => Levels(right: PayAuto, rightFrom: 1, family: DoNotRenew),
        "the next level up holds ASK" => Levels(right: PayAuto, rightFrom: 3, parent: Ask, family: DoNotRenew),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    [Theory]
    [MemberData(nameof(WorkedCases))]
    public void InstructionFor_WorkedCases_FromThePeriodOnTheLevelTakesIt_BeforeItTheNextLevelUpDoes(string name, int period, string code, string source)
    {
        var facts = Worked(name);

        var at = IpFactCodes.InstructionFor(facts.InstructionLevels, period);

        (at.Code, at.Source).Should().Be((code, source), $"{name} at period {period}");
        // W5 decides exactly PAY_AUTO / DO_NOT_RENEW from the same answer, with the supplying level as its source.
        var derived = IpRenewalDecisionRules.StandingDecisionOf(facts, period, null);
        if (code is "PAY_AUTO" or "DO_NOT_RENEW")
            derived.Should().Be(new IpRenewalStandingDerivation(code, source, IpRenewalDecisionRules.WrittenCode));
        else
            derived.Should().Be(new IpRenewalStandingDerivation(null, null, IpRenewalDecisionRules.NoStandingDecisionCode));
    }

    [Fact]
    public void TheFromPeriod_IsInclusive_TheLevelTakesThePeriodItStartsAt_AndNotThePeriodBefore()
    {
        var facts = Levels(right: PayAuto, rightFrom: 5, family: DoNotRenew);

        IpFactCodes.InstructionFor(facts.InstructionLevels, 4).Source.Should().Be("FAMILY");
        IpFactCodes.InstructionFor(facts.InstructionLevels, 5).Source.Should().Be("RIGHT");
        IpFactCodes.InstructionFor(facts.InstructionLevels, 6).Source.Should().Be("RIGHT");
    }

    [Fact]
    public void TheChain_OfTwoLevels_NestsTheNextLevelUp_AndTheChainEndsAtALevelThatCoversEveryPeriod()
    {
        var chain = IpFactCodes.InstructionChain(Levels(right: PayAuto, rightFrom: 5, family: DoNotRenew, familyFrom: 3).InstructionLevels);

        chain.Should().Be(new IpInstructionChain("PAY_AUTO", "RIGHT", 5, null, new IpInstructionChain("DO_NOT_RENEW", "FAMILY", 3, null, null)));
        IpFactCodes.InstructionChain(Levels(right: PayAuto, family: DoNotRenew, familyFrom: 3).InstructionLevels)
            .Should().Be(new IpInstructionChain("PAY_AUTO", "RIGHT", null, null, null), "a level with no from-period covers every period: nothing is below it");
        IpFactCodes.InstructionChain(Levels(right: PayAuto, rightFrom: 1, family: DoNotRenew).InstructionLevels)
            .Should().Be(new IpInstructionChain("PAY_AUTO", "RIGHT", 1, null, null), "from-period 1 covers every period: nothing is below it");
        IpFactCodes.InstructionChain(Levels().InstructionLevels).Should().Be(new IpInstructionChain("ASK", "DEFAULT", null, null, null));
    }

    [Fact]
    public void TheChain_OfThreeLevels_IsThreeDeep_AndSkipsALevelThatHoldsNothing()
    {
        var three = IpFactCodes.InstructionChain(Levels(right: PayAuto, rightFrom: 7, parent: DoNotRenew, parentFrom: 4, family: PayAuto, familyFrom: 2).InstructionLevels);

        three.Should().Be(new IpInstructionChain("PAY_AUTO", "RIGHT", 7, null,
            new IpInstructionChain("DO_NOT_RENEW", "PARENT", 4, null,
                new IpInstructionChain("PAY_AUTO", "FAMILY", 2, null, null))));
        Depth(three).Should().Be(3);
        Depth(IpFactCodes.InstructionChain(Levels(right: PayAuto, rightFrom: 7, family: PayAuto, familyFrom: 2).InstructionLevels)).Should().Be(2, "an empty parent is not a node");
    }

    [Fact]
    public void TheDepth_IsCappedAtThree_ForTheChain_AndForTheResolution()
    {
        // Five levels holding an instruction, none covering period 1: the fourth and fifth are never read.
        IpInstructionLevel[] five =
        [
            new("RIGHT", PayAuto, 9, null), new("PARENT", DoNotRenew, 9, null), new("FAMILY", PayAuto, 9, null), new("EXTRA-1", DoNotRenew, null, null),
            new("EXTRA-2", PayAuto, null, null),
        ];

        Depth(IpFactCodes.InstructionChain(five)).Should().Be(IpFactCodes.MaxInstructionDepth).And.Be(3);
        IpFactCodes.InstructionFor(five, 1).Should().Be(new IpInstructionAt("ASK", "DEFAULT", null, null), "a fourth level is beyond the cap");
        IpFactCodes.InstructionFor(five, 9).Source.Should().Be("RIGHT");
    }

    [Fact]
    public void AnUnknownOptionValue_HoldsTheLevel_AsUnknown_AndDecidesNothing()
    {
        var facts = Levels(right: Unknown, family: PayAuto);

        IpFactCodes.InstructionFor(facts.InstructionLevels, 3).Should().Be(new IpInstructionAt("UNKNOWN", "RIGHT", null, null));
        IpRenewalDecisionRules.StandingDecisionOf(facts, 3, null).Code.Should().Be(IpRenewalDecisionRules.NoStandingDecisionCode);
    }
}
