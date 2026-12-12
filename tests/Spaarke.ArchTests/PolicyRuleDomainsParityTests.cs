using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// #2300 (review of the H12b policies seed): the control plane's <c>RuleDomains</c> (a port, in
/// <c>src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs</c>) and the BFF's
/// <c>RuleDomains</c> (<c>src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs</c>, ebilling-r1 task 070 / ontology-r1 review of
/// task 019) name the same <c>sprk_policy</c> domain column and the same Billing and Ontology values. The two are separate deployables
/// (the control plane has no reference to the BFF), so nothing but this test keeps them in step: a value changed on one side only makes the
/// seed and the H13 check judge rows the BFF reads as another domain's, or the reverse. ADR-038 A1: a structural fitness function.
/// </summary>
/// <remarks>
/// <para><b>Method.</b> A source scan: each file's <c>const</c> lines for <see cref="SharedConstants"/> are parsed to name → literal, and
/// the two maps must be equal. A constant missing from either file is a failure, not a pass.</para>
/// <para><b>Controls.</b> <see cref="Mismatches"/> is pure. A seeded changed value and a seeded missing constant MUST be reported (must
/// fire); the two live files MUST NOT be (must not fire).</para>
/// <para><b>Maintenance.</b> When this fails, the rule-domain allowlist changed on one side only. The BFF's is the rule; change the control
/// plane's port to match (and its seed and H13 tests), or, if the BFF value is the wrong one, fix it there. A new constant both sides
/// share is added to <see cref="SharedConstants"/>.</para>
/// </remarks>
public class PolicyRuleDomainsParityTests
{
    internal const string BffFile = "src/server/api/Sprk.Bff.Api/Services/Signals/RuleDomain.cs";
    internal const string ControlPlaneFile = "src/server/services/Sprk.Provisioning.ControlPlane.Core/Handlers/AppConfigSeed/PolicyRuleDomains.cs";

    /// <summary>The constants both <c>RuleDomains</c> classes declare and must agree on.</summary>
    internal static readonly IReadOnlyList<string> SharedConstants = new[] { "PolicyDomainColumn", "PolicyDomainBilling", "PolicyDomainOntology", "PolicyDomainDocketing" };

    private static readonly Regex ConstLine = new(
        @"\bconst\s+(?:string|int)\s+(?<name>\w+)\s*=\s*(?<value>""[^""]*""|-?\d+)\s*;", RegexOptions.Compiled);

    [Fact(DisplayName = "#2300: the control plane's RuleDomains constants equal the BFF's")]
    public void TheControlPlanesRuleDomainConstants_EqualTheBffs()
    {
        var bff = Constants(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, BffFile)));
        var controlPlane = Constants(File.ReadAllText(Path.Combine(SourceScan.RepoRoot, ControlPlaneFile)));

        var problems = Mismatches(bff, controlPlane);

        Assert.True(problems.Count == 0,
            "The control plane's RuleDomains port no longer matches the BFF's (see the maintenance note in this file):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "#2300: the RuleDomains parity check fires on a changed or missing constant, and not on equal ones")]
    public void TheParityCheck_FiresOnAChangedOrMissingConstant()
    {
        const string sanctioned = """
            public static class RuleDomains
            {
                public const string PolicyDomainColumn = "sprk_domain";
                public const int PolicyDomainBilling = 100000000;
                public const int PolicyDomainOntology = 100000001;
                public const int PolicyDomainDocketing = 100000002;
            }
            """;
        var bff = Constants(sanctioned);

        // Must not fire: the same constants (with internal visibility) agree.
        Assert.Empty(Mismatches(bff, Constants(sanctioned.Replace("public const", "internal const"))));

        // Must fire: a changed value, a changed column name, a missing constant on either side.
        Assert.NotEmpty(Mismatches(bff, Constants(sanctioned.Replace("100000001;", "100000002;"))));
        Assert.NotEmpty(Mismatches(bff, Constants(sanctioned.Replace("\"sprk_domain\"", "\"sprk_policydomain\""))));
        Assert.NotEmpty(Mismatches(bff, Constants(sanctioned.Replace("public const int PolicyDomainBilling = 100000000;", ""))));
        Assert.NotEmpty(Mismatches(Constants(sanctioned.Replace("public const int PolicyDomainOntology = 100000001;", "")), bff));

        // spaarke-rules-engine-r1 task 302: Docketing removed from either list, or renumbered on one side, fails.
        Assert.NotEmpty(Mismatches(bff, Constants(sanctioned.Replace("public const int PolicyDomainDocketing = 100000002;", ""))));
        Assert.NotEmpty(Mismatches(Constants(sanctioned.Replace("public const int PolicyDomainDocketing = 100000002;", "")), bff));
        Assert.NotEmpty(Mismatches(bff, Constants(sanctioned.Replace("PolicyDomainDocketing = 100000002;", "PolicyDomainDocketing = 100000003;"))));
    }

    /// <summary>The <c>const</c> declarations of a source text, by name (code text only; comments stripped).</summary>
    internal static IReadOnlyDictionary<string, string> Constants(string source)
    {
        var code = SourceScan.CodeText(source.Split('\n'));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in ConstLine.Matches(code))
            map[m.Groups["name"].Value] = m.Groups["value"].Value;
        return map;
    }

    /// <summary>Every shared constant that is missing from either side or differs between them.</summary>
    internal static IReadOnlyList<string> Mismatches(IReadOnlyDictionary<string, string> bff, IReadOnlyDictionary<string, string> controlPlane)
    {
        var problems = new List<string>();
        foreach (var name in SharedConstants)
        {
            var inBff = bff.TryGetValue(name, out var b);
            var inControlPlane = controlPlane.TryGetValue(name, out var c);
            if (!inBff)
                problems.Add($"{name}: not declared in {BffFile}");
            if (!inControlPlane)
                problems.Add($"{name}: not declared in {ControlPlaneFile}");
            if (inBff && inControlPlane && !string.Equals(b, c, StringComparison.Ordinal))
                problems.Add($"{name}: BFF {b}, control plane {c}");
        }
        return problems;
    }
}
