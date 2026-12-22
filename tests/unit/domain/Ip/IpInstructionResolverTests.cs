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

                IpRenewalDecisionRules.StandingDecisionOf(facts, period).Should().Be(Legacy(facts, period), $"{facts} at period {period}");
                unchanged++;
            }

        // The grid is the whole input space (6 x 4 per level, 6 periods): a stale count means the grid or the partition moved.
        (unchanged + changed).Should().Be(24 * 24 * 24 * Periods.Length);
        unchanged.Should().BeGreaterThan(changed);
        changed.Should().BeGreaterThan(0);
    }
}
