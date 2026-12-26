using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Who may supply each column that decides who sees a record (<see cref="RecordColumnSupply"/>, data-onboarding task 015 slice 4d-3):
/// the table covers the schema, agrees with contract rows 1 and 2, and both halves of its enforcement fire.
/// </summary>
/// <remarks>Pure functions, and the solution files read as text: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</remarks>
public class RecordColumnSupplyTests
{
    private const string Level = RecordColumnSets.AccessPermissionColumn;

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    private static readonly IReadOnlyDictionary<string, string> Folders = new Dictionary<string, string>
    {
        ["contact"] = "Contact",
        ["sprk_matter"] = "sprk_Matter",
        ["sprk_project"] = "sprk_Project",
        ["sprk_event"] = "sprk_Event",
        ["sprk_communication"] = "sprk_Communication",
        ["sprk_document"] = "sprk_Document",
    };

    public static TheoryData<string> Tables()
    {
        var data = new TheoryData<string>();
        foreach (var table in RecordColumnSets.R1TableColumnPolicies.Keys.Order(StringComparer.Ordinal))
            data.Add(table);
        return data;
    }

    [Fact]
    public void EveryR1Table_HasAnEntryAndACheck()
    {
        RecordColumnSupply.ByTable.Keys.Should().BeEquivalentTo(RecordColumnSets.R1TableColumnPolicies.Keys);
        RecordInvariants.Entries.Where(e => e.Invariant is ColumnSupplyCheck).Select(e => (e.TableLogicalName, e.Order)).Should()
            .BeEquivalentTo(RecordColumnSets.R1TableColumnPolicies.Keys.Select(t => (t, 215)));
        ColumnSupplyCheck.NotFromSourceCode.Should().Be("invariant.column_supply.not_from_source");
        ColumnSupplyCheck.NotFromDerivationCode.Should().Be("invariant.column_supply.not_from_derivation");
        FluentActions.Invoking(() => new ColumnSupplyCheck("sprk_todo")).Should().Throw<ArgumentException>();
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void EveryGovernedColumnOfTheSchema_IsListed(string table)
    {
        var governed = SchemaColumns(table).Where(column =>
            column is Level or RecordColumnSets.DocumentAccessRecordColumn or RecordColumnSupply.ContainerColumn
            || column.StartsWith("sprk_assigned", StringComparison.Ordinal)
            || (table == RecordColumnSets.DocumentTable
                && (column.StartsWith("sprk_related", StringComparison.Ordinal) || DocumentLinkFields.LogicalNames.Contains(column)))
            || (RecordColumnSets.R1RegardingPairTables.Contains(table)
                && column is RecordColumnSets.RegardingPairIdColumn or RecordColumnSets.RegardingPairTypeColumn)
            || (RecordFilingLookups.ByTable.TryGetValue(table, out var filing) && filing.Any(l => l.Column == column))
            || (RecordColumnSets.R1CoreAncestorColumns.TryGetValue(table, out var core) && core.Contains(column))).ToList();

        governed.Should().NotBeEmpty("the scan reads the solution file");
        var refusedByTheStampRule = RecordColumnSets.R1UnsupportedRegardingLookups.TryGetValue(table, out var unsupported) ? unsupported.ToArray() : [];
        governed.Where(column => RecordColumnSupply.For(table, column) is null).Should().BeEquivalentTo(refusedByTheStampRule,
            "each says who may supply it, but the lookups a load does not take: a row that holds one is refused by the stamp rule");
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void AColumnRowsOneOrTwoRefuse_IsNeverTheSources(string table)
    {
        var policy = RecordColumnSets.R1TableColumnPolicies[table];
        var rowTwo = new AccessColumnsCheck(table, policy);
        foreach (var (column, suppliers) in RecordColumnSupply.ByTable[table].Where(c => c.Value.FromSource))
        {
            ServerOwnedColumnRule.FirstServerOwnedColumn(table, policy, [column], numberAllowed: true).Should().BeNull(column);
            rowTwo.FirstRefusal([column]).Should().BeNull(column);
        }
    }

    /// <summary>The access columns, literally: the expected answers never come from the table under test.</summary>
    [Theory]
    [InlineData("contact", "sprk_containerid", false)]
    [InlineData("sprk_matter", "sprk_containerid", false)]
    [InlineData("sprk_project", "sprk_containerid", false)]
    [InlineData("sprk_event", "sprk_containerid", false)]
    [InlineData("sprk_communication", "sprk_containerid", false)]
    [InlineData("sprk_document", "sprk_containerid", false)]
    [InlineData("sprk_event", "sprk_accesspermission", true)]
    [InlineData("sprk_communication", "sprk_accesspermission", true)]
    [InlineData("sprk_communication", "sprk_accessinheritance", true)]
    [InlineData("sprk_document", "sprk_accesspermission", true)]
    [InlineData("sprk_document", "sprk_accessinheritance", true)]
    public void AnAccessColumn_IsNeverTheSources(string table, string column, bool inherited)
    {
        var suppliers = RecordColumnSupply.For(table, column)!;
        suppliers.FromSource.Should().BeFalse();
        suppliers.Derivations.Should().BeEquivalentTo(inherited ? ["InheritedAccessPermission"] : Array.Empty<string>());

        var result = new ColumnSupplyCheck(table).Check(
            new InvariantRow(new Entity(table) { [column] = "v" }, InvariantOperation.Create), Context, ReferenceSnapshot.Empty);
        (result.Code, result.Column).Should().Be(("invariant.column_supply.not_from_source", column));
    }

    [Fact]
    public void OnlyRegisteredDerivations_AreNamed_AndTheAccessPermissionIsNobodysOnAMatterOrAProject()
    {
        foreach (var (table, columns) in RecordColumnSupply.ByTable)
        {
            var registered = RecordInvariants.Entries
                .Where(e => e.Kind == InvariantKind.Derivation && e.TableLogicalName == table).Select(e => e.Invariant.Name);
            columns.Values.SelectMany(c => c.Derivations).Distinct().Should().BeSubsetOf(registered, table);
        }

        foreach (var table in new[] { "sprk_matter", "sprk_project" })
        {
            RecordColumnSupply.For(table, Level).Should().BeEquivalentTo(new { FromSource = false, Derivations = Array.Empty<string>() });
        }
    }

    [Theory]
    [MemberData(nameof(Tables))]
    public void TheCheck_RefusesEveryColumnTheSourceMayNotSupply_InAnyForm_AndNoOther(string table)
    {
        var check = new ColumnSupplyCheck(table);
        foreach (var (column, suppliers) in RecordColumnSupply.ByTable[table])
        {
            foreach (var key in new[] { column, column.ToUpperInvariant(), $" {column} ", $"{column}@odata.bind", $"_{column}_value" })
            {
                var result = check.Check(
                    new InvariantRow(new Entity(table) { [key] = "v" }, InvariantOperation.Create), Context, ReferenceSnapshot.Empty);
                result.IsAccepted.Should().Be(suppliers.FromSource, key);
                if (!suppliers.FromSource)
                    (result.Code, result.Column).Should().Be((ColumnSupplyCheck.NotFromSourceCode, column));
            }
        }

        check.Check(new InvariantRow(new Entity(table) { ["sprk_name"] = "n" }, InvariantOperation.Create), Context, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void ADocumentsIpLinks_AreRefused_ThoughSpaarkeFilesADocumentUnderThem()
    {
        foreach (var column in new[] { "sprk_relatedipright", "sprk_relatedipfamily" })
        {
            DocumentLinkFields.LogicalNames.Should().Contain(column, "Spaarke's own writers file under it");
            RecordColumnSupply.For("sprk_document", column)!.FromSource.Should().BeFalse("what a loaded document gets from it is not decided");
        }

        RecordColumnSupply.For("sprk_document", "sprk_relatedservicerequest")!.FromSource.Should().BeTrue();

        string Reason(string column) => new ColumnSupplyCheck("sprk_document").Check(
            new InvariantRow(new Entity("sprk_document") { [column] = "v" }, InvariantOperation.Create), Context, ReferenceSnapshot.Empty).Reason!;
        Reason("sprk_relatedipright").Should().Contain("does not take a link to an IP right").And.Contain("sprk_relatedipright");
        Reason("sprk_relatedipfamily").Should().Contain("does not take a link to an IP right");
        Reason("sprk_containerid").Should().NotContain("IP right").And.Contain("omit it");
    }

    [Theory]
    [InlineData("sprk_event", Level, "InheritedAccessPermission", true)]
    [InlineData("sprk_event", Level, "SomethingElse", false)]
    [InlineData("sprk_event", "sprk_containerid", "InheritedAccessPermission", false)]
    [InlineData("sprk_event", "sprk_assignedattorney1", "FieldMapping", false)]
    [InlineData("sprk_event", "sprk_assignedattorney1", "FieldMappingFromFilingParent", true)]
    [InlineData("sprk_event", "sprk_assignedto2", "FieldMappingFromFilingParent", true)]
    [InlineData("sprk_communication", "sprk_assignedtoexternal", "FieldMappingFromFilingParent", true)]
    [InlineData("sprk_document", "sprk_assignedtointernal", "FieldMappingFromFilingParent", true)]
    [InlineData("sprk_matter", "sprk_assignedattorney1", "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_project", "sprk_assignedattorney1", "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_event", Level, "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_event", "sprk_regardingmatter", "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_event", RecordColumnSets.RegardingPairIdColumn, "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_document", "sprk_relatedcontact", "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_document", "sprk_relatedorganization", "FieldMappingFromFilingParent", false)]
    [InlineData("sprk_event", "sprk_regardingmatter", "CoreAncestorStamp", true)]
    [InlineData("sprk_event", "sprk_regardingmatter", "SomethingElse", false)]
    [InlineData("sprk_event", "sprk_regardinginvoice", "CoreAncestorStamp", false)]
    [InlineData("sprk_event", RecordColumnSets.RegardingPairIdColumn, "CoreAncestorStamp", false)]
    [InlineData("sprk_document", "sprk_matter", "CoreAncestorStamp", false)]
    [InlineData("sprk_document", "sprk_relatedservicerequest", "SomethingElse", false)]
    [InlineData("sprk_document", "sprk_relatedipright", "SomethingElse", false)]
    [InlineData("sprk_document", Level, "InheritedAccessPermission", true)]
    [InlineData("sprk_document", Level, "SomethingElse", false)]
    [InlineData("sprk_matter", Level, "InheritedAccessPermission", false)]
    [InlineData("sprk_communication", "sprk_communicationthread", "CoreAncestorStamp", false)]
    [InlineData("sprk_event", "sprk_description", "SomethingElse", true)]
    public async Task ADerivedColumn_IsAcceptedOnlyFromTheDerivationNamedForIt_WhateverItDeclares(
        string table, string column, string name, bool accepted)
    {
        var registry = new RecordInvariantRegistry([new InvariantEntry(table, 1, new Declares(name, column))], []);

        var decision = (await registry.EvaluateAsync(
            table, [new InvariantRow(new Entity(table) { ["sprk_name"] = "n" }, InvariantOperation.Create)], Context)).Single();

        decision.IsAccepted.Should().Be(accepted);
        if (!accepted)
            (decision.Code, decision.Column).Should().Be((ColumnSupplyCheck.NotFromDerivationCode, column));
    }

    /// <summary>What the mapping from the filing parent may supply, literally: the assigned people and firms, and nothing else.</summary>
    [Theory]
    [InlineData("contact", "")]
    [InlineData("sprk_matter", "")]
    [InlineData("sprk_project", "")]
    [InlineData("sprk_event", "sprk_assignedattorney1 sprk_assignedattorney2 sprk_assignedlawfirm1 sprk_assignedlawfirm2 "
        + "sprk_assignedparalegal1 sprk_assignedparalegal2 sprk_assignedto sprk_assignedto1 sprk_assignedto2 sprk_assignedtoexternal "
        + "sprk_assignedtointernal")]
    [InlineData("sprk_communication", "sprk_assignedtoexternal sprk_assignedtointernal")]
    [InlineData("sprk_document", "sprk_assignedtoexternal sprk_assignedtointernal")]
    public void TheMappingDerivation_SuppliesExactlyTheAssignedColumns(string table, string columns)
    {
        var mapped = RecordColumnSupply.ByTable[table].Where(c => c.Value.Derivations.Contains("FieldMappingFromFilingParent")).ToList();

        mapped.Select(c => c.Key).Should().BeEquivalentTo(columns.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        mapped.Where(c => !c.Value.FromSource || c.Value.Derivations.Count != 1).Should().BeEmpty("the source may supply each too");
    }

    /// <summary>What a source MAY supply, literally, so that a sound column is not closed unnoticed.</summary>
    [Theory]
    [InlineData("contact", "")]
    [InlineData("sprk_matter", "ASSIGNED")]
    [InlineData("sprk_project", "ASSIGNED PAIR")]
    [InlineData("sprk_event", "ASSIGNED PAIR sprk_assignedto sprk_assignedto1 sprk_assignedto2 sprk_regardingagreement sprk_regardinganalysis "
        + "sprk_regardingbudget sprk_regardingcommunication sprk_regardingevent sprk_regardinginvoice sprk_regardingmatter "
        + "sprk_regardingproject sprk_regardingreportcard sprk_regardingservicerequest sprk_regardingworkassignment")]
    [InlineData("sprk_communication", "PAIR sprk_assignedtoexternal sprk_assignedtointernal sprk_regardinganalysis sprk_regardingbudget "
        + "sprk_regardingevent sprk_regardinginvoice sprk_regardingmatter sprk_regardingproject sprk_regardingreportcard "
        + "sprk_regardingservicerequest sprk_regardingworkassignment")]
    [InlineData("sprk_document", "sprk_assignedtoexternal sprk_assignedtointernal sprk_canonicaldocument sprk_email sprk_invoice "
        + "sprk_matter sprk_project sprk_relatedagreement sprk_relatedcontact sprk_relatedevent sprk_relatedinvoice sprk_relatedmatter "
        + "sprk_relatedorganization sprk_relatedproject sprk_relatedservicerequest sprk_relatedtodo sprk_relatedvendororg "
        + "sprk_relatedworkassignment sprk_workassignment")]
    public void TheColumnsASourceMaySupply_AreThese(string table, string columns)
    {
        var expected = columns
            .Replace("ASSIGNED", "sprk_assignedattorney1 sprk_assignedattorney2 sprk_assignedlawfirm1 sprk_assignedlawfirm2 "
                + "sprk_assignedparalegal1 sprk_assignedparalegal2 sprk_assignedtoexternal sprk_assignedtointernal", StringComparison.Ordinal)
            .Replace("PAIR", "sprk_regardingrecordid sprk_regardingrecordtype", StringComparison.Ordinal)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

        RecordColumnSupply.ByTable[table].Where(c => c.Value.FromSource).Select(c => c.Key).Should().BeEquivalentTo(expected);
    }

    /// <summary>A file of the unpacked solution, as text.</summary>
    internal static string SolutionFile(params string[] path)
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "src", "dataverse")))
            root = Path.GetDirectoryName(root);
        return File.ReadAllText(Path.Combine([root!, "src", "dataverse", "solutions", "SpaarkeMaster", .. path]));
    }

    internal static IEnumerable<string> SchemaColumns(string table) =>
        Regex.Matches(SolutionFile("Entities", Folders[table], "Entity.xml"), "<attribute PhysicalName=\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value.ToLowerInvariant()).Distinct();

    private sealed class Declares(string name, string column) : IRowDerivation
    {
        public string Name => name;

        public IReadOnlySet<string> DerivesServerOwnedColumns { get; } = new HashSet<string> { column };

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(new Dictionary<string, object?> { [column] = "v" });
    }
}
