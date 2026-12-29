using System.Xml.Linq;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1: a key-field change that gives an IP right another parent, filing type or filing date is written by the application (<c>IpKeyFieldChange.ApplyAsync</c>). The
/// columns it can write are a closed set (<see cref="IpKeyFieldChange.ApplicationColumns"/>), pinned here literally: a further one needs a decision of its own.
/// Of these only the parent, the filing type, the filing date and the column that records the person may be field-secured in the solution source; the change asks the
/// same of the environment before it writes (<c>CallerMayMakeChangeAsync</c>), with the same list (<see cref="IpKeyFieldChange.DecidedHere"/>).
/// Enforced by: this guard (ArchTests, Stop hook and CI), with controls for a column that is added, one that is missing and one that is secured.
/// </summary>
/// <remarks>That the write goes through the set, and that a column outside it has no row, is the behaviour tests' (<c>IpKeyFieldChangeTests.ApplicationWrite</c>).</remarks>
public class IpKeyFieldApplicationWriteGuardTests
{
    private static readonly string[] Expected =
    [
        "sprk_applicationnumber", "sprk_applicationnumbernorm", "sprk_entitysize", "sprk_filingdate", "sprk_filingtypeid", "sprk_identitydiscriminator",
        "sprk_identitynumbernorm", "sprk_internationalnumber", "sprk_internationalnumbernorm", "sprk_iptype", "sprk_keychangebyid", "sprk_kindofmark", "sprk_markform",
        "sprk_officeid", "sprk_parentrightid", "sprk_register",
    ];

    /// <summary>The columns of the set that may be field-secured.</summary>
    private static readonly string[] MayBeSecured = ["sprk_filingdate", "sprk_filingtypeid", "sprk_keychangebyid", "sprk_parentrightid"];

    private static readonly string EntityXml =
        Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipright", "Entity.xml");

    /// <summary>What <paramref name="columns"/> has beyond the list, and what it lacks of it.</summary>
    private static List<string> Differences(IEnumerable<string> columns, string[]? expected = null)
    {
        var set = columns.ToHashSet(StringComparer.Ordinal);
        return [.. set.Except(expected ?? Expected).Select(c => $"+ {c}"), .. (expected ?? Expected).Except(set).Select(c => $"- {c}")];
    }

    private static List<string> Secured(string entityXml) =>
        IpStageChangeFieldSecurityGuardTests.SecuredColumns(entityXml, [.. Expected.Except(MayBeSecured)]);

    private static string With(string column)
    {
        var document = XDocument.Parse(File.ReadAllText(EntityXml));
        document.Descendants("attribute").Single(a => (string?)a.Element("LogicalName") == column).Element("IsSecured")!.Value = "1";
        return document.ToString();
    }

    [Fact(DisplayName = "IP key-field change: the columns the application writes are exactly the reviewed ones")]
    public void TheColumnsAreAClosedSet()
    {
        var differences = Differences(IpKeyFieldChange.ApplicationColumns);
        Assert.True(differences.Count == 0,
            "The application writes these columns of a right for a person. A further one needs a decision of its own (what the person needs for it):\n  "
            + string.Join("\n  ", differences));
    }

    [Fact(DisplayName = "IP key-field change: of the columns the application writes only the ones it decides and the person may be field-secured in the solution source")]
    public void NoOtherColumnIsSecured()
    {
        Assert.Empty(Differences(IpKeyFieldChange.DecidedHere, MayBeSecured));
        var xml = File.ReadAllText(EntityXml);
        Assert.Empty(IpStageChangeFieldSecurityGuardTests.MissingColumns(xml, Expected));
        Assert.Empty(Secured(xml));
    }

    [Fact(DisplayName = "IP key-field change controls: an added, a missing and a secured column fire; a secured one it decides does not")]
    public void Controls()
    {
        Assert.Equal(["+ sprk_familyid"], Differences([.. Expected, "sprk_familyid"]));
        Assert.Equal(["- sprk_register"], Differences(Expected.Except(["sprk_register"])));
        Assert.Empty(Differences(Expected));
        Assert.Equal(["+ sprk_officeid"], Differences([.. MayBeSecured, "sprk_officeid"], MayBeSecured));
        Assert.Equal(["- sprk_parentrightid"], Differences(MayBeSecured.Except(["sprk_parentrightid"]), MayBeSecured));
        Assert.Equal(["sprk_officeid"], Secured(With("sprk_officeid")));
        Assert.Equal(["sprk_identitynumbernorm"], Secured(With("sprk_identitynumbernorm")));
        Assert.All(MayBeSecured, c => Assert.Empty(Secured(With(c))));
    }
}
