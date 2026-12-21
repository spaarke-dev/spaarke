using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064a (catalog codes agreed with rules-engine-r1, 2026-12-21; uac-r2's check 2): the renewal decision codes
/// (<c>ip-renewal-pay</c>, <c>-abandon</c>, <c>-hold</c>, <c>-do-not-renew</c>) are loaded ONLY by the catalog that defines them and by the
/// two mapping methods of the one key helper (<c>IpRenewalDecisionKey.EngineActionCodeOf</c>, <c>StandingActionCodeOf</c>). Every other
/// writer entry therefore cannot produce one: the codes are <c>const</c>s, so any use compiles to an <c>ldstr</c> in the method that uses it
/// (lambdas and state machines are attributed to their outermost type, and are allowed only in the catalog).
/// Enforced by: this guard (IL scan of <c>Sprk.Bff.Api</c>), with must-fire controls (a fixture method loading a code, directly and in a
/// lambda) and must-not-fire controls (the record-id prefix <c>ip-renewal-dr-</c>, and the real allowed methods). The catalog's own clash
/// check refuses a renewal code that is also another set's at load.
/// </summary>
public class IpRenewalActionCodeGuardTests
{
    private const string Catalog = "Sprk.Bff.Api.Services.Signals.Actions.DecisionActionCatalog";
    private const string Key = "Sprk.Bff.Api.Services.Ip.Renewals.IpRenewalDecisionKey";

    private static readonly HashSet<string> Codes = new(
        DecisionActionCatalog.IpRenewalActions.Select(a => a.Code), StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal)
    {
        $"{Key}::EngineActionCodeOf",
        $"{Key}::StandingActionCodeOf",
    };

    /// <summary>"File Type::Method" of every load of a renewal code outside the catalog and the two mapping methods.</summary>
    internal static List<string> Problems(IEnumerable<IlCallScan.FileLoad> loads) =>
        loads.Where(l => l.OpCode == "ldstr" && Codes.Contains(l.Value))
            .Where(l => !OuterType(l.Method).Equals(Catalog, StringComparison.Ordinal) && !AllowedMethods.Contains(l.Method))
            .Select(l => $"{l.File} {l.Method} loads {l.Value}")
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    private static string OuterType(string method)
    {
        var type = method[..method.IndexOf("::", StringComparison.Ordinal)];
        var nested = type.IndexOf('+', StringComparison.Ordinal);
        return nested < 0 ? type : type[..nested];
    }

    [Fact(DisplayName = "Task 064a: only the catalog and the key helper's two mapping methods load a renewal decision code")]
    public void OnlyTheCatalogAndTheKeyHelperLoadARenewalCode()
    {
        Assert.Equal(new[] { "ip-renewal-abandon", "ip-renewal-do-not-renew", "ip-renewal-hold", "ip-renewal-pay" }, Codes.Order(StringComparer.Ordinal));

        var loads = IlCallScan.FileLoads(typeof(Program).Assembly.Location);

        Assert.Empty(Problems(loads));
        // Must-not-fire on the real allowed sites: the helper's mapping methods do load the codes.
        Assert.Contains(loads, l => l.Method == $"{Key}::StandingActionCodeOf" && l.Value == DecisionActionCatalog.IpRenewalDoNotRenewCode);
        Assert.Contains(loads, l => l.Method == $"{Key}::EngineActionCodeOf" && l.Value == DecisionActionCatalog.IpRenewalHoldCode);
    }

    [Fact(DisplayName = "Task 064a controls: a code loaded elsewhere fires, directly and in a lambda; the record-id prefix does not")]
    public void Controls()
    {
        var fixture = typeof(IpRenewalActionCodeFixtures).FullName!;
        var loads = IlCallScan.FileLoads(typeof(IpRenewalActionCodeGuardTests).Assembly.Location)
            .Where(l => l.Method.StartsWith(fixture, StringComparison.Ordinal))
            .ToList();
        var problems = Problems(loads);

        Assert.Contains(problems, p => p.Contains("ForgesADoNotRenew", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("+<>c::", StringComparison.Ordinal) && p.Contains("ip-renewal-abandon", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("NamesTheRecordPrefix", StringComparison.Ordinal));
        Assert.Equal(2, problems.Count);
    }
}

/// <summary>Control fixtures for <see cref="IpRenewalActionCodeGuardTests"/>: never called.</summary>
internal static class IpRenewalActionCodeFixtures
{
    internal static string ForgesADoNotRenew() => DecisionActionCatalog.IpRenewalDoNotRenewCode;

    internal static Func<string> ForgesAnAbandonInALambda() => () => "ip-renewal-abandon";

    internal static string NamesTheRecordPrefix() => "ip-renewal-dr-sprk_iprenewal-";
}
