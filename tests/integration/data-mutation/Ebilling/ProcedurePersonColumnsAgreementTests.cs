using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Procedures;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.Ebilling;

/// <summary>
/// ebilling-r1 #4482: the columns that record who published, re-dated or retired, and when. The BFF writes them, the script and the
/// SpaarkeMaster source create them, and the generic writers refuse them; a name that differs in one place would make every publish fail in the
/// environment that took it. Maintain-class (ADR-038): schema agreement and a data-mutation guarantee.
/// </summary>
public sealed class ProcedurePersonColumnsAgreementTests
{
    private static readonly (string Table, string Column, string Type)[] Expected =
    [
        (ProcedureEntity.VersionEntity, ProcedureEntity.VersionPublishedByColumn, "Lookup"),
        (ProcedureEntity.VersionEntity, ProcedureEntity.VersionDatesChangedByColumn, "Lookup"),
        (ProcedureEntity.VersionEntity, ProcedureEntity.VersionDatesChangedOnColumn, "DateTime"),
        (ProcedureEntity.VersionEntity, ProcedureEntity.RetiredByColumn, "Lookup"),
        (ProcedureEntity.VersionEntity, ProcedureEntity.RetiredOnColumn, "DateTime"),
        (ProcedureEntity.Entity, ProcedureEntity.RetiredByColumn, "Lookup"),
        (ProcedureEntity.Entity, ProcedureEntity.RetiredOnColumn, "DateTime"),
        ("sprk_ratecard", RateCardImportService.CardPublishedByColumn, "Lookup"),
        ("sprk_ratecard", RateCardImportService.CardPublishedOnColumn, "DateTime"),
    ];

    public static TheoryData<string, string, string> Columns
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var (table, column, type) in Expected) data.Add(table, column, type);
            return data;
        }
    }

    private sealed record ScriptColumn(string Table, string Column, string Schema, string Type, string Display);

    private static ScriptColumn[] ScriptColumns() => Regex.Matches(
            File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "ebilling", "Deploy-EbillingProcedurePersonColumns.ps1")),
            @"^\s*@\{ Table = '([^']+)'; Column = '([^']+)'; Schema = '([^']+)'; Type = '([^']+)'; Display = '([^']+)'; Description = ""[^""]+"" \}\s*$",
            RegexOptions.Multiline)
        .Select(m => new ScriptColumn(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value)).ToArray();

    [Fact(DisplayName = "#4482: the script creates exactly the columns the BFF writes")]
    public void TheScript_CreatesExactlyTheColumnsTheBffWrites() =>
        ScriptColumns().Select(c => (c.Table, c.Column, c.Type)).Should().BeEquivalentTo(Expected);

    [Theory(DisplayName = "#4482: the SpaarkeMaster source declares each column as the script creates it: optional and audited, and field-secured; a person is a systemuser lookup whose delete only clears it")]
    [MemberData(nameof(Columns))]
    public void TheSolutionSource_DeclaresTheColumn(string table, string column, string type)
    {
        var script = ScriptColumns().Single(c => c.Table == table && c.Column == column);
        script.Schema.ToLowerInvariant().Should().Be(column);
        var attribute = EntityXml(table).Descendants("attribute").Should()
            .ContainSingle(a => string.Equals(a.Element("LogicalName")!.Value, column, StringComparison.OrdinalIgnoreCase)).Subject;

        attribute.Attribute("PhysicalName")!.Value.Should().Be(script.Schema);
        attribute.Element("Type")!.Value.Should().Be(type == "Lookup" ? "lookup" : "datetime");
        attribute.Element("RequiredLevel")!.Value.Should().Be("none");
        attribute.Element("IsAuditEnabled")!.Value.Should().Be("1", "an earlier person stays in the audit history when a later change replaces them");
        attribute.Element("IsSecured")!.Value.Should().Be("1", "only the BFF writes it");
        attribute.Descendants("displayname").First().Attribute("description")!.Value.Should().Be(script.Display);
        if (type != "Lookup")
        {
            attribute.Element("Format")!.Value.Should().Be("datetime");
            attribute.Element("Behavior")!.Value.Should().Be("1", "user local: an instant");
            return;
        }

        var name = $"sprk_systemuser_{table}_{column["sprk_".Length..]}";
        var other = Path.Combine(SolutionRoot(), "Other");
        XDocument.Load(Path.Combine(other, "Relationships.xml")).Descendants("EntityRelationship")
            .Count(r => r.Attribute("Name")!.Value == name).Should().Be(1, "a relationship missing from the index is not packed");
        var relationship = XDocument.Load(Path.Combine(other, "Relationships", "SystemUser.xml")).Descendants("EntityRelationship")
            .Should().ContainSingle(r => r.Attribute("Name")!.Value == name).Subject;
        relationship.Element("ReferencedEntityName")!.Value.Should().BeEquivalentTo("SystemUser");
        relationship.Element("ReferencingEntityName")!.Value.Should().BeEquivalentTo(table);
        relationship.Element("ReferencingAttributeName")!.Value.Should().BeEquivalentTo(column);
        relationship.Element("CascadeDelete")!.Value.Should().Be("RemoveLink", "removing a user never removes a billing record");
        new[] { "CascadeAssign", "CascadeShare", "CascadeUnshare", "CascadeReparent" }.Select(e => relationship.Element(e)!.Value)
            .Should().OnlyContain(v => v == "NoCascade", "recording a person gives and moves no access");
    }

    [Fact(DisplayName = "#4482: the lock script's target is exactly these columns and the version's publish time")]
    public void TheLockTarget_IsExactlyTheseColumns()
    {
        var engine = File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "Set-DocumentPointerFieldSecurity.ps1"));
        var target = Regex.Match(engine, @"^\s*ProcedurePeople\s*=\s*@\{\s*Pairs\s*=\s*@\(([^)]*)\)", RegexOptions.Multiline);
        target.Success.Should().BeTrue();
        Regex.Matches(target.Groups[1].Value, "'([^']+)'").Select(m => m.Groups[1].Value).Should().BeEquivalentTo(
            Expected.Select(e => $"{e.Table}.{e.Column}").Append($"{ProcedureEntity.VersionEntity}.{ProcedureEntity.VersionPublishedOnColumn}"));
    }

    [Theory(DisplayName = "#4482: the generic writers refuse each column under every spelling, and no field mapping fills it")]
    [MemberData(nameof(Columns))]
    public void TheGenericWriters_RefuseTheColumn(string table, string column, string type)
    {
        var rule = RecordTableRules.Find(table);
        rule.Should().NotBeNull();
        rule!.WriterOnlyColumns.Should().Contain(column);
        rule.MappingProtectedColumns.Should().Contain(column);
        rule.GenericCreateOnlyRefused.Should().BeTrue("only the typed writers create these rows");
        var spellings = type == "Lookup" ? new[] { column, column.ToUpperInvariant(), column + "@odata.bind" } : new[] { column, column.ToUpperInvariant() };
        spellings.Should().OnlyContain(key => RecordTableRules.RefuseWriterOnlyColumns(table, new[] { key }) != null);
    }

    private static XDocument EntityXml(string table)
    {
        var entities = Path.Combine(SolutionRoot(), "Entities");
        return XDocument.Load(Path.Combine(
            Directory.GetDirectories(entities).Single(d => string.Equals(Path.GetFileName(d), table, StringComparison.OrdinalIgnoreCase)), "Entity.xml"));
    }

    private static string SolutionRoot() => Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster");

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git)) return dir.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
