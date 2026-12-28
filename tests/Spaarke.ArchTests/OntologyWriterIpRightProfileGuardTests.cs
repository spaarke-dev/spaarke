using System.Xml.Linq;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 DEF-40 (uac-r2 ruling 2026-12-23): the Ontology Service writer updates four status columns of an IP right in a
/// non-routine close, through a field-security profile of its own. The profile ships in SpaarkeMaster with a fixed id and may hold Read and
/// Update, never Create, on those four columns and nothing else. It has a row exactly for those that are field-secured in the source, because
/// Dataverse refuses a field permission on an unsecured column (0x8004f508). Which are: <see cref="IpFieldSecurityTargetsGuardTests"/>.
/// </summary>
public class OntologyWriterIpRightProfileGuardTests
{
    private const string ProfileName = "Spaarke Ontology Writer IP Right Writers";
    private const string ProfileId = "{7d0c1c52-6c0b-4b6e-9a53-4f16d93f6c7f}";
    private const string Table = "sprk_ipright";
    private static readonly string[] Columns = ["sprk_stageid", "sprk_lifecycle", "sprk_closedreasonid", "sprk_keychangebyid"];

    private static readonly string Solution = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster");

    [Fact]
    public void TheProfileShipsOnceWithItsFixedIdAndItsRootComponent()
    {
        var profile = Assert.Single(Profiles(), p => (string?)p.Attribute("name") == ProfileName);
        Assert.Equal(ProfileId, (string?)profile.Attribute("fieldsecurityprofileid"));

        Assert.Single(XDocument.Load(Path.Combine(Solution, "Other", "Solution.xml")).Descendants("RootComponent"),
            c => (string?)c.Attribute("type") == "70" && (string?)c.Attribute("id") == ProfileId);
    }

    [Fact]
    public void TheProfileHoldsExactlyTheSecuredColumnsOfTheFour()
    {
        var profile = Profiles().Single(p => (string?)p.Attribute("name") == ProfileName);
        Assert.Empty(Problems(Rows(profile), SecuredColumnsOfTheRight()));
    }

    [Fact]
    public void Control_ACorrectProfileHasNoProblem()
    {
        Assert.Empty(Problems([], []));
        Assert.Empty(Problems([Row("sprk_stageid")], ["sprk_stageid", "sprk_other"])); // another secured column is not this profile's
    }

    [Theory]
    [InlineData("sprk_ipright", "sprk_stageid", "4", "4", "0", false)] // a row on a column that is not secured
    [InlineData("sprk_ipright", "sprk_familyid", "4", "4", "0", true)] // a column outside the four
    [InlineData("sprk_ipfamily", "sprk_stageid", "4", "4", "0", true)] // another table
    [InlineData("sprk_ipright", "sprk_stageid", "4", "4", "4", true)] // Create
    [InlineData("sprk_ipright", "sprk_stageid", "4", "0", "0", true)] // no Update
    [InlineData("sprk_ipright", "sprk_stageid", "0", "4", "0", true)] // no Read
    public void Control_AWrongRowIsAProblem(string table, string column, string read, string update, string create, bool secured) =>
        Assert.NotEmpty(Problems([new(table, column, read, update, create)], secured ? [column] : []));

    [Fact]
    public void Control_ASecuredColumnWithoutItsRowIsAProblem() =>
        Assert.Single(Problems([], ["sprk_closedreasonid"]));

    private sealed record Permission(string? Table, string? Column, string? Read, string? Update, string? Create);

    private static Permission Row(string column) => new(Table, column, "4", "4", "0");

    private static List<string> Problems(IReadOnlyCollection<Permission> rows, IReadOnlyCollection<string> secured)
    {
        var expected = Columns.Where(secured.Contains).ToHashSet(StringComparer.Ordinal);
        var problems = rows.Where(r => r.Table != Table || r.Column is null || !expected.Contains(r.Column) || r != Row(r.Column))
            .Select(r => $"{r.Table}.{r.Column}: Read {r.Read}, Update {r.Update}, Create {r.Create} is not allowed").ToList();
        problems.AddRange(expected.Where(c => rows.Count(r => r.Table == Table && r.Column == c) != 1).Select(c => $"{Table}.{c} is secured and needs exactly one row"));
        return problems;
    }

    private static IEnumerable<XElement> Profiles() =>
        XDocument.Load(Path.Combine(Solution, "Other", "FieldSecurityProfiles.xml")).Descendants("FieldSecurityProfile");

    private static List<Permission> Rows(XElement profile) => profile.Descendants("FieldPermission")
        .Select(p => new Permission((string?)p.Element("EntityName"), (string?)p.Element("AttributeName"),
            (string?)p.Element("CanRead"), (string?)p.Element("CanUpdate"), (string?)p.Element("CanCreate"))).ToList();

    private static List<string> SecuredColumnsOfTheRight()
    {
        var entity = Directory.GetDirectories(Path.Combine(Solution, "Entities")).Single(d => string.Equals(Path.GetFileName(d), Table, StringComparison.OrdinalIgnoreCase));
        var attributes = XDocument.Load(Path.Combine(entity, "Entity.xml")).Descendants("attribute").ToList();
        Assert.NotEmpty(attributes);
        return attributes.Where(a => (string?)a.Element("IsSecured") == "1").Select(a => (string)a.Element("LogicalName")!).ToList();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "dataverse"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
