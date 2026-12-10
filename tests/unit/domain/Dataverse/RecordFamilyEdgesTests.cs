using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using FluentAssertions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using EdgeKind = Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges.EdgeKind;
using FamilyKind = Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges.FamilyKind;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// field-mapping-server-write-path-r1 task 070 (FR-29) — the row shape and the exclusions of <see cref="RecordFamilyEdges"/>.
/// Parity with the existing registries, the UAC-r2 content pin and the Filing-only isolation views are
/// <c>tests/Spaarke.ArchTests/RecordFamilyEdgesGuardTests</c>.
/// KEEP path: tests/unit/domain/** (ADR-038 §2 — pure static data; no I/O, no mocks).
/// </summary>
public class RecordFamilyEdgesTests
{
    [Fact]
    public void All_EveryRow_IsFamilyKindFiling()
    {
        RecordFamilyEdges.All.Should().NotBeEmpty();
        RecordFamilyEdges.All.Should().OnlyContain(e => e.FamilyKind == FamilyKind.Filing);
    }

    [Fact]
    public void All_EachEdge_IsListedOnceAndALookupNamesOneParent()
    {
        RecordFamilyEdges.All
            .Select(e => $"{e.ChildTable}.{e.LookupColumn}->{e.ParentTable}".ToLowerInvariant())
            .Should().OnlyHaveUniqueItems();
        RecordFamilyEdges.All
            .Where(e => e.EdgeKind != EdgeKind.Pair)
            .Select(e => $"{e.ChildTable}.{e.LookupColumn}".ToLowerInvariant())
            .Should().OnlyHaveUniqueItems("a typed lookup targets one table; only the pair names several");
    }

    [Fact]
    public void EdgeKind_FollowsTheTableAndTheColumn_AgainstCoreAncestorResolver()
    {
        // The core tables and the four stamp columns are CoreAncestorResolver's, read here rather than restated.
        var stampCore = CoreAncestorResolver.CoreAncestorLookups
            .ToDictionary(l => l.LookupAttribute, l => l.EntityType, StringComparer.OrdinalIgnoreCase);

        foreach (var e in RecordFamilyEdges.All)
        {
            var expected = CoreAncestorResolver.IsCoreRecordEntity(e.ChildTable)
                ? e.LookupColumn == RecordFamilyEdges.PairIdColumn ? EdgeKind.Pair : EdgeKind.FilingCore
                : stampCore.ContainsKey(e.LookupColumn) ? EdgeKind.Stamp : EdgeKind.LineageHop;

            e.EdgeKind.Should().Be(expected, $"{e.ChildTable}.{e.LookupColumn}");
            if (e.EdgeKind == EdgeKind.Stamp)
            {
                e.ParentTable.Should().Be(stampCore[e.LookupColumn], $"a stamp names its own core ({e.ChildTable}.{e.LookupColumn})");
            }
        }
    }

    [Fact]
    public void InSecureFamily_IsFalseOnlyForAServiceRequestParent()
    {
        RecordFamilyEdges.All.Should().OnlyContain(e =>
            e.InSecureFamily != string.Equals(e.ParentTable, "sprk_servicerequest", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MatterToProject_IsTheRegardingPair_NeverTheAssociation()
    {
        // The ONLY edge filing a project under a matter is the pair — not a typed lookup, not the N:N association.
        var edge = RecordFamilyEdges.All.Should()
            .ContainSingle(e => e.ChildTable == "sprk_project" && e.ParentTable == "sprk_matter").Subject;

        edge.LookupColumn.Should().Be("sprk_regardingrecordid");
        edge.EdgeKind.Should().Be(EdgeKind.Pair);
        RecordFamilyEdges.PairTypeColumn.Should().Be("sprk_regardingrecordtype");
    }

    [Theory]
    [InlineData("sprk_signal", "sprk_matter", "sprk_matter")]
    [InlineData("sprk_signal", "sprk_decisionrecord", "sprk_decisionrecord")]
    [InlineData("sprk_signal", "sprk_regardingcommunication", "sprk_communication")]
    [InlineData("sprk_signal", "sprk_regardingdocument", "sprk_document")]
    [InlineData("sprk_signal", "sprk_regardingevent", "sprk_event")]
    [InlineData("sprk_signal", "sprk_regardinginvoice", "sprk_invoice")]
    [InlineData("sprk_signal", "sprk_regardingmatter", "sprk_matter")]
    [InlineData("sprk_signal", "sprk_regardingproject", "sprk_project")]
    [InlineData("sprk_signal", "sprk_regardingtodo", "sprk_todo")]
    [InlineData("sprk_signal", "sprk_regardingworkassignment", "sprk_workassignment")]
    [InlineData("sprk_decisionrecord", "sprk_matter", "sprk_matter")]
    [InlineData("sprk_decisionrecord", "sprk_project", "sprk_project")]
    [InlineData("sprk_decisionrecord", "sprk_workassignment", "sprk_workassignment")]
    [InlineData("sprk_decisionrecord", "sprk_regardingdocument", "sprk_document")]
    [InlineData("sprk_budgetrevision", "sprk_budget", "sprk_budget")]
    [InlineData("sprk_budgetrevision", "sprk_matter", "sprk_matter")]
    [InlineData("sprk_budgetbucket", "sprk_budget", "sprk_budget")]
    [InlineData("sprk_policy", "sprk_matter", "sprk_matter")]
    [InlineData("sprk_policyversion", "sprk_policy", "sprk_policy")]
    public void All_OntologyAndUac194Edges_ArePresent(string child, string column, string parent)
    {
        RecordFamilyEdges.All.Should().ContainSingle(e =>
            e.ChildTable == child && e.LookupColumn == column && e.ParentTable == parent && e.InSecureFamily);
    }

    [Theory]
    [InlineData("sprk_policy", "sprk_currentversion")] // a loop: the rule's own version
    [InlineData("sprk_signal", "sprk_policy")] // a citation, not a filing
    [InlineData("sprk_decisionrecord", "sprk_policyversion")] // a citation, not a filing
    public void All_ExcludedLookups_AreAbsent(string child, string column)
    {
        RecordFamilyEdges.All.Should().NotContain(e => e.ChildTable == child && e.LookupColumn == column);
    }

    [Theory]
    [InlineData("sprk_procedureassignment")] // configuration about the record (owner, 2026-10-27)
    [InlineData("sprk_invoicelineitem")] // until ebilling deploys it (#2348)
    [InlineData("sprk_externalrecordaccess")] // a grant row
    [InlineData("contact")]
    [InlineData("account")]
    [InlineData("sprk_organization")]
    [InlineData("systemuser")]
    [InlineData("team")]
    [InlineData("sprk_timekeeper")]
    public void All_ExcludedTables_AreNeitherChildNorParent(string table)
    {
        RecordFamilyEdges.All.Should().NotContain(e => e.ChildTable == table || e.ParentTable == table);
    }

    [Fact]
    public void All_NoAssociationOrPeopleLookup_IsAnEdge()
    {
        // N:N associations (sprk_Project_Matter_nn and the like) are relationships, not lookups; people lookups
        // (assigned*, attorneys, the law firm) name people and organizations.
        RecordFamilyEdges.All.Should().NotContain(e =>
            e.LookupColumn.EndsWith("_nn", StringComparison.OrdinalIgnoreCase)
            || e.LookupColumn.Contains("assigned", StringComparison.OrdinalIgnoreCase)
            || e.LookupColumn.Contains("attorney", StringComparison.OrdinalIgnoreCase)
            || e.LookupColumn.Contains("lawfirm", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matternumber")]
    [InlineData("sprk_project", "sprk_projectnumber")]
    [InlineData("sprk_workassignment", "sprk_workassignmentnumber")]
    [InlineData("sprk_servicerequest", "sprk_servicerequestnumber")]
    [InlineData("sprk_analysis", "sprk_analysis_number")]
    [InlineData("sprk_budget", "sprk_budgetnumber")]
    [InlineData("sprk_decisionrecord", "sprk_decisionnumber")]
    [InlineData("sprk_document", "sprk_document_number")]
    [InlineData("sprk_event", "sprk_eventnumber")]
    [InlineData("sprk_invoice", "sprk_invoicenumber")]
    [InlineData("sprk_reportcard", "sprk_reportcardnumber")]
    [InlineData("sprk_signal", "sprk_signalnumber")]
    // Solution source: these tables have no record-number column (Entity.xml), so they show nothing (#2513).
    [InlineData("sprk_communication", null)]
    [InlineData("sprk_communicationthread", null)]
    [InlineData("sprk_memo", null)]
    [InlineData("sprk_agreement", null)]
    [InlineData("sprk_todo", null)]
    public void RecordNumberColumnOf_KnownTables_ReturnsTheirNumberColumnOrNull(string table, string? expected)
    {
        RecordFamilyEdges.RecordNumberColumnOf(table).Should().Be(expected);
    }

    // #2513: the number columns are checked against the solution source, so a table that has a record number cannot be left
    // out of the family view, and a mapped column cannot name a column the table does not have.
    /// <summary>spaarke-ip-module-r1 task 030 (DEF-7): the IP tables live in spaarkedev1 but reach SpaarkeMaster only with task 046.</summary>
    private static readonly HashSet<string> AwaitingSpaarkeMaster = new(StringComparer.OrdinalIgnoreCase)
    {
        "sprk_ipfamily", "sprk_ipinventorlink", "sprk_ipownership", "sprk_ipright", "sprk_iprightlink",
        // task 050: the class and design item tables (live in spaarkedev1; task 046 ships them to SpaarkeMaster).
        "sprk_ipdesignitem", "sprk_iptrademarkclass",
    };

    [Fact]
    public void RecordNumberColumnOf_EveryFamilyTable_AgreesWithItsEntityXml()
    {
        var entities = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities");
        var tables = RecordFamilyEdges.All
            .SelectMany(e => new[] { e.ChildTable, e.ParentTable })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.Ordinal)
            .ToList();

        var problems = new System.Collections.Generic.List<string>();
        foreach (var table in tables)
        {
            var folder = Directory.EnumerateDirectories(entities).FirstOrDefault(d =>
                string.Equals(Path.GetFileName(d), table, StringComparison.OrdinalIgnoreCase));
            if (AwaitingSpaarkeMaster.Contains(table))
            {
                // Ratchet: once task 046 ships the table, its folder exists and the exemption must go.
                if (folder is not null)
                    problems.Add($"{table}: now in SpaarkeMaster; remove it from AwaitingSpaarkeMaster");
                continue;
            }

            if (folder is null)
            {
                problems.Add($"{table}: no Entity.xml folder");
                continue;
            }

            var attributes = XDocument.Load(Path.Combine(folder, "Entity.xml")).Descendants("attribute")
                .Select(a => (Name: (string?)a.Element("Name") ?? "", Auto: (string?)a.Element("AutoNumberFormat") ?? ""))
                .ToList();
            var mapped = RecordFamilyEdges.RecordNumberColumnOf(table);

            if (mapped is not null && !attributes.Any(a => a.Name.Equals(mapped, StringComparison.OrdinalIgnoreCase)))
                problems.Add($"{table}: maps {mapped}, which Entity.xml does not have");
            foreach (var auto in attributes.Where(a => a.Auto.Length > 0 && !a.Name.Equals(mapped, StringComparison.OrdinalIgnoreCase)))
                problems.Add($"{table}: {auto.Name} is an autonumber column that is not its record number column");
        }

        problems.Should().BeEmpty("every family table with a record-number column returns it, and no table maps a missing column");
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}
