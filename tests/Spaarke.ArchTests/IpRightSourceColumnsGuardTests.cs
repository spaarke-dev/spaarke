using Spaarke.Dataverse.FieldMapping;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 (owner 2026-12-25): every field-secured column of an IP right is classified exactly once for field mapping. Either no
/// rule copies it (<see cref="AccessModelSourceColumns.NeverCopied"/>), or it is copied to the records filed under the right
/// (<see cref="CopiedToFiledRecords"/>). A column counts as field-secured when SpaarkeMaster's <c>Entity.xml</c> marks it so, or when
/// <c>scripts/common/IpRenewalExpectedSecuredColumns.psd1</c> lists it for the table.
/// </summary>
/// <remarks>Enforced by: this scan (CI and the Stop hook). Must fire: an unclassified column of either source, a column classified twice, a
/// classified column that is in neither source. Must not fire: an unsecured column, a column of another table.</remarks>
public class IpRightSourceColumnsGuardTests
{
    private const string Table = "sprk_ipright";
    private const string FamilyValues = "sprk_familyvalues";
    private const string Reason = "copied to filed records (owner 2026-12-25)";

    /// <summary>The field-secured columns of a right that a record filed under it gets by the mapping rules.</summary>
    internal static readonly IReadOnlyList<string> CopiedToFiledRecords =
    [
        "sprk_closedreasonid",
        "sprk_familyid",
        "sprk_filingdate",
        "sprk_filingtypeid",
        "sprk_keychangebyid",
        "sprk_lifecycle",
        "sprk_nationalphaseentrydate",
        "sprk_nextrenewaldate",
        "sprk_parentrightid",
        "sprk_regardingipfamily",
        "sprk_renewalinstruction",
        "sprk_renewalinstructionfromperiod",
        "sprk_renewalinstructionsetby",
        "sprk_renewalinstructionseton",
        "sprk_renewalscope",
        "sprk_renewalservicestartdate",
        "sprk_stageid",
    ];

    /// <summary><see cref="CopiedToFiledRecords"/> as the entries of <see cref="AccessModelSourceColumnsGuardTests.BusinessColumns"/>.</summary>
    internal static IReadOnlyDictionary<string, string> BusinessColumns => CopiedToFiledRecords.Distinct().ToDictionary(c => $"{Table}.{c}", _ => Reason);

    /// <summary>The field-secured columns of a right: those of the solution's files and those of the expected list.</summary>
    internal static IReadOnlySet<string> Secured(IEnumerable<(string File, string Xml)> files, string psd1) =>
        AccessModelSourceColumnsGuardTests.ScanEntities(files).Secured.Where(c => c.Table == Table).Select(c => c.Column)
            .Concat(IpFieldSecurityTargetsGuardTests.Blocks(psd1).Values.SelectMany(columns => columns)
                .Where(c => c.StartsWith(Table + ".", StringComparison.Ordinal)).Select(c => c[(Table.Length + 1)..]))
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>What is wrong with the classification of <paramref name="secured"/>, a line each.</summary>
    internal static IReadOnlyList<string> Problems(IReadOnlySet<string> secured, IEnumerable<string> neverCopied, IEnumerable<string> copied)
    {
        var classified = neverCopied.Concat(copied).ToList();
        return
        [
            .. secured.Except(classified).Select(c => $"{c}: not classified").Order(StringComparer.Ordinal),
            .. classified.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => $"{g.Key}: classified more than once").Order(StringComparer.Ordinal),
            .. classified.Distinct().Except(secured).Select(c => $"{c}: not a field-secured column of the table").Order(StringComparer.Ordinal),
        ];
    }

    private static IEnumerable<(string File, string Xml)> MasterFile()
    {
        var files = AccessModelSourceColumnsGuardTests.RepoEntityFiles()
            .Where(f => f.File.Replace('\\', '/').EndsWith($"SpaarkeMaster/Entities/{Table}/Entity.xml", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Single(files);
        return files;
    }

    private static string ExpectedList() =>
        File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "scripts", "common", "IpRenewalExpectedSecuredColumns.psd1"));

    [Fact(DisplayName = "IP right as a mapping source: every field-secured column is classified exactly once")]
    public void EveryFieldSecuredColumnOfARight_IsClassifiedOnce()
    {
        var secured = Secured(MasterFile(), ExpectedList());
        // The family's values are never copied for another reason (the server manages them), so they need not be field-secured.
        var never = AccessModelSourceColumns.NeverCopied[Table].Where(c => c != FamilyValues || secured.Contains(c));
        var problems = Problems(secured, never, CopiedToFiledRecords);

        Assert.True(problems.Count == 0,
            "Classify each field-secured column of an IP right once: never copied by field mapping (AccessModelSourceColumns.NeverCopied), or " +
            "copied to the records filed under the right (IpRightSourceColumnsGuardTests.CopiedToFiledRecords).\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "IP right as a mapping source: the columns never copied are the two the owner named and the family's values, of a right only")]
    public void TheColumnsNeverCopied_ArePinned()
    {
        Assert.Equal([Table], AccessModelSourceColumns.NeverCopied.Keys);
        Assert.Equal(["sprk_accesspermission", FamilyValues, "sprk_issecure"], AccessModelSourceColumns.NeverCopied[Table].Order(StringComparer.Ordinal));
        Assert.True(AccessModelSourceColumns.IsNeverCopied(" SPRK_IPRight ", " SPRK_IsSecure "), "in any case and padding");

        Assert.False(AccessModelSourceColumns.IsNeverCopied(Table, "sprk_stageid"));
        Assert.False(AccessModelSourceColumns.IsNeverCopied("sprk_ipfamily", "sprk_issecure"));
        Assert.DoesNotContain(CopiedToFiledRecords, AccessModelSourceColumns.NeverCopied[Table].Contains);
        Assert.False(AccessModelSourceColumns.IsNeverCopied("sprk_matter", "sprk_accesspermission"));
    }

    [Fact(DisplayName = "IP right as a mapping source: the guard fires on a wrong classification, and on nothing else")]
    public void Controls()
    {
        const string xml = """
            <Entity><EntityInfo><entity Name="sprk_IPRight"><attributes>
              <attribute><LogicalName>sprk_issecure</LogicalName><IsSecured>1</IsSecured></attribute>
              <attribute><LogicalName>sprk_a</LogicalName><IsSecured>1</IsSecured></attribute>
              <attribute><LogicalName>sprk_plain</LogicalName><IsSecured>0</IsSecured></attribute>
            </attributes></entity></EntityInfo></Entity>
            """;
        var list = "@{\n    One = @{\n        sprk_ipright = @('sprk_b')\n        sprk_iprenewal = @('sprk_other')\n    }\n}\n";
        var secured = Secured([("control.xml", xml)], list);

        // Must not fire: every secured column once; the unsecured one and the other table's are not asked for.
        Assert.Equal(["sprk_a", "sprk_b", "sprk_issecure"], secured.Order(StringComparer.Ordinal));
        Assert.Empty(Problems(secured, ["sprk_issecure"], ["sprk_a", "sprk_b"]));

        // Must fire: unclassified (from the solution, from the list), classified twice (across the lists, within one), in neither source.
        Assert.Equal(["sprk_a: not classified"], Problems(secured, ["sprk_issecure"], ["sprk_b"]));
        Assert.Equal(["sprk_b: not classified"], Problems(secured, ["sprk_issecure"], ["sprk_a"]));
        Assert.Equal(["sprk_a: classified more than once"], Problems(secured, ["sprk_issecure", "sprk_a"], ["sprk_a", "sprk_b"]));
        Assert.Equal(["sprk_b: classified more than once"], Problems(secured, ["sprk_issecure"], ["sprk_a", "sprk_b", "sprk_b"]));
        Assert.Equal(["sprk_plain: not a field-secured column of the table"], Problems(secured, ["sprk_issecure"], ["sprk_a", "sprk_b", "sprk_plain"]));
    }
}
