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
        // spaarke-data-onboarding-r1 task 036a (uac-r2 ruling 2026-12-08): false exactly for a non-secure core's parent — the service
        // request and the import batch (RecordOwnershipResolver.NonSecureCoreRoots), read from the resolver, not a second list.
        RecordOwnershipResolver.NonSecureCoreRoots.Should().Contain("sprk_servicerequest");
        RecordFamilyEdges.All.Should().OnlyContain(e =>
            e.InSecureFamily != RecordOwnershipResolver.NonSecureCoreRoots.Contains(e.ParentTable));
        RecordFamilyEdges.All.Should().Contain(e => e.ParentTable == "sprk_importbatch" && !e.InSecureFamily);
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
        // Task 046 shipped the family, right, link, inventor link, ownership, class and design item tables (their entries are gone).
        // The renewal and wizard-run tables ship in SpaarkeMaster now too (uac-r2 2026-12-17), so nothing awaits it.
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
            if (folder is null && ScriptCreatedTables.TryGetValue(table, out var script))
            {
                // Checked against the script that creates the table instead: it exists, declares no autonumber column, and the
                // table maps no record-number column.
                var text = File.Exists(Path.Combine(RepoRoot(), script)) ? File.ReadAllText(Path.Combine(RepoRoot(), script)) : null;
                if (text is null)
                    problems.Add($"{table}: no Entity.xml folder, and its schema script {script} is missing");
                else if (text.Contains("AutoNumberFormat", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"{table}: {script} declares an autonumber column; map it as the record number");
                else if (RecordFamilyEdges.RecordNumberColumnOf(table) is { } mappedFromScript)
                    problems.Add($"{table}: maps {mappedFromScript}, which {script} does not create");
                continue;
            }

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

    /// <summary>
    /// Family tables not yet exported into the solution source, each with the repo script that creates it (checked in its place).
    /// spaarke-data-onboarding-r1 task 036a: sprk_importbatch, created by task 011's schema script; it leaves this list when the
    /// table is exported into <c>SpaarkeMaster/Entities</c> (then the Entity.xml check applies).
    /// </summary>
    private static readonly System.Collections.Generic.IReadOnlyDictionary<string, string> ScriptCreatedTables =
        new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_importbatch"] = Path.Combine("scripts", "dataverse", "Setup-OnboardingBatchSchema.ps1"),
        };

    // ── spaarke-ip-module-r1 task 023 criterion 4: the ledger tables' stamp edges against their Entity.xml, with a pending-source ratchet ──

    /// <summary>
    /// Stamp edges on a ledger table that are live but not yet in the unpacked solution source, each with its reason. A ratchet: once the
    /// table's <c>Entity.xml</c> has the column, the entry is STALE and fails (so task 046 cannot forget to remove it).
    /// </summary>
    internal static readonly System.Collections.Generic.IReadOnlyDictionary<string, string> PendingSourceSync =
        new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Empty: task 046 synced sprk_decisionrecord.sprk_regardingipfamily into the source (2026-12-11).
        };

    private static readonly string[] LedgerTables = ["sprk_decisionrecord", "sprk_signal"];

    [Fact]
    public void LedgerStampEdges_AreInTheirEntityXml_OrPendingSourceSync_AndNoPendingEntryIsStale()
    {
        var entities = Path.Combine(RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities");
        var declared = LedgerTables.ToDictionary(
            t => t,
            t => (System.Collections.Generic.IReadOnlySet<string>)XDocument
                .Load(Path.Combine(Directory.EnumerateDirectories(entities)
                    .First(d => string.Equals(Path.GetFileName(d), t, StringComparison.OrdinalIgnoreCase)), "Entity.xml"))
                .Descendants("attribute").Select(a => ((string?)a.Element("LogicalName") ?? "").Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        SourceSyncProblems(RecordFamilyEdges.All, declared, PendingSourceSync)
            .Should().BeEmpty("every stamp edge on a ledger table is a column its Entity.xml has, or is listed (with its reason) as pending");
    }

    [Fact]
    public void SourceSyncProblems_MustFire_OnAnUndeclaredStamp_AndOnAStalePendingEntry_AndNotOnADeclaredOrPendingOne()
    {
        var edges = RecordFamilyEdges.All.Where(e => e.ChildTable == "sprk_decisionrecord" && e.EdgeKind == EdgeKind.Stamp).ToList();
        edges.Should().Contain(e => e.LookupColumn == "sprk_regardingipfamily");
        var withoutIp = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlySet<string>>
        {
            ["sprk_decisionrecord"] = edges.Select(e => e.LookupColumn).Where(c => c != "sprk_regardingipfamily").ToHashSet(),
        };
        var withIp = new System.Collections.Generic.Dictionary<string, System.Collections.Generic.IReadOnlySet<string>>
        {
            ["sprk_decisionrecord"] = edges.Select(e => e.LookupColumn).ToHashSet(),
        };
        var none = new System.Collections.Generic.Dictionary<string, string>();
        // A pending entry as the guard saw one before task 046 (the live list is empty now).
        var pending = new System.Collections.Generic.Dictionary<string, string> { ["sprk_decisionrecord.sprk_regardingipfamily"] = "fixture" };

        // Must fire: undeclared and not pending; pending but now declared (stale).
        SourceSyncProblems(edges, withoutIp, none).Should().ContainSingle(p => p.Contains("sprk_regardingipfamily") && p.Contains("not in"));
        SourceSyncProblems(edges, withIp, pending).Should().ContainSingle(p => p.StartsWith("STALE"));
        // Must not fire: pending and undeclared; declared and not pending.
        SourceSyncProblems(edges, withoutIp, pending).Should().BeEmpty();
        SourceSyncProblems(edges, withIp, none).Should().BeEmpty();
    }

    internal static System.Collections.Generic.IReadOnlyList<string> SourceSyncProblems(
        System.Collections.Generic.IEnumerable<RecordFamilyEdges.Edge> edges,
        System.Collections.Generic.IReadOnlyDictionary<string, System.Collections.Generic.IReadOnlySet<string>> declaredByTable,
        System.Collections.Generic.IReadOnlyDictionary<string, string> pending)
    {
        var problems = new System.Collections.Generic.List<string>();
        foreach (var edge in edges.Where(e => e.EdgeKind == EdgeKind.Stamp && declaredByTable.ContainsKey(e.ChildTable)))
        {
            var key = $"{edge.ChildTable}.{edge.LookupColumn}";
            var isDeclared = declaredByTable[edge.ChildTable].Contains(edge.LookupColumn);
            if (pending.ContainsKey(key))
            {
                if (isDeclared)
                    problems.Add($"STALE: {key} is now in Entity.xml; remove its PendingSourceSync entry ({pending[key]})");
            }
            else if (!isDeclared)
            {
                problems.Add($"{key}: a stamp edge whose column is not in Entity.xml");
            }
        }

        return problems;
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
