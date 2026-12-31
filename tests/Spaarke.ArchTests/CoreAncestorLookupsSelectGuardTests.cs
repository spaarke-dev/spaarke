using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Structural fitness function (spaarke-ip-module-r1 task 030 fix, uac-r2 review F2, 2026-12-09): no Dataverse read SELECTS
/// the whole <c>CoreAncestorResolver.CoreAncestorLookups</c> list without first keeping only the stamp columns the table has.
/// </summary>
/// <remarks>
/// <para><b>Why a guard.</b> Not every stamped table carries every stamp column (<c>CoreAncestorLookups</c> remarks: "presence
/// is always resolved against live metadata, never assumed"). Task 030 added the IP family stamp (<c>sprk_regardingipfamily</c>),
/// which only the IP tables and five activity tables carry. Two reads selected the whole list: the gate Decision Record read
/// (<c>GateDecisionRecordSharing.FindGateRecordsAsync</c>), whose fault was logged and swallowed so gate records silently
/// stopped being shared and re-owned, and the app-only pair reader (<c>OwnedChildWrite.PairAgreementColumns</c> →
/// <c>AppOnlyReaders</c>), which answered 500 for a Decision Record or Signal. Dataverse faults a query naming a column its table
/// lacks, so the next stamp column added to the list breaks every such read again.</para>
/// <para><b>The rule.</b> A C# statement under <c>src/server/api/Sprk.Bff.Api/</c> or <c>src/server/shared/Spaarke.Dataverse/</c>
/// (where the list is declared, <c>CoreAncestorTaxonomy</c>) that names <c>CoreAncestorLookups</c> and
/// EITHER reaches a query (<c>ColumnSet(</c>, <c>$select</c>, <c>RetrieveAsync(</c>, <c>RetrieveMultipleAsync(</c>) OR turns
/// the list into a column list (<c>.Select(…).ToArray()</c> / <c>.ToList()</c>, or <c>Add(</c> / <c>AddRange(</c> of the list)
/// must also filter it by the columns the table has: a <c>Where(… .Contains(…))</c> over a probed set
/// (<c>CoreAncestorResolver.ProbeColumnsAsync</c>, as <c>CoreAncestorStampReconciliationJob</c> and
/// <c>NotificationRecipientAccess</c> do). A static path with no probe uses <c>RecordFamilyEdges.StampColumnsDeclaredOn</c>
/// instead of the list. Reading a row's values in memory (<c>GetAttributeValue</c>) and membership tests (<c>Any</c>,
/// <c>ToHashSet</c>, <c>ToDictionary</c>) are not reads and are not flagged.</para>
/// <para><b>Allowlist.</b> <see cref="Allowed"/>: each entry names the file, a snippet of the statement and why the whole list is
/// safe there, citing ADR-034 (the core-ancestor stamp). An entry that no longer matches any statement fails
/// <see cref="EveryAllowlistEntry_StillMatchesAStatement"/> (remove it).</para>
/// <para><b>Maintenance procedure.</b> When this guard fires: (1) if the table can lack a stamp column, probe
/// (<c>var present = await coreAncestors.ProbeColumnsAsync(table, ct); CoreAncestorLookups.Where(l => present.Contains(l.LookupAttribute))</c>)
/// or, on a static path with no probe, use <c>RecordFamilyEdges.StampColumnsDeclaredOn(table)</c>; (2) only when the table is
/// one that carries EVERY stamp column (to-do, event, communication, memo, analysis: <c>CoreAncestorLookups</c> remarks) and
/// always will, add an <see cref="Allowed"/> entry with that reason. When a stamp column is added to <c>CoreAncestorLookups</c>,
/// re-check every allowlisted table carries it in every environment, or move that entry to a probe.</para>
/// <para>MAINTAIN-class (ADR-038 A1): the mechanism, not scaffolding.</para>
/// </remarks>
public class CoreAncestorLookupsSelectGuardTests
{
    /// <summary>The projects scanned: the BFF and the shared library that declares the list.</summary>
    private static readonly string[] ScannedRoots = ["src/server/api/Sprk.Bff.Api/", "src/server/shared/Spaarke.Dataverse/", RulesDataLibrary.Folder];

    [Fact(DisplayName = "414c control: the scan reads the library Spaarke.Rules.Data too")]
    public void TheLibrary_IsScanned() => Assert.Contains(ScannedStatements(), s => RulesDataLibrary.IsSource(s.Relative));

    /// <summary>Statements allowed to take the whole list: (file suffix, statement snippet, reason).</summary>
    private static readonly (string File, string Snippet, string Reason)[] Allowed =
    [
        ("Services/Signals/AssignTaskNotifier.cs", "FilingColumns",
            "The task's filing columns, read on sprk_event (TaskTable), which carries every stamp column (CoreAncestorLookups " +
            "remarks; task 015). ADR-034."),
        ("Services/Signals/PersonalToDoAssignee.cs", "FilingColumns",
            "The to-do's filing columns, read on sprk_todo, which carries every stamp column (CoreAncestorLookups remarks; " +
            "task 015). ADR-034."),
        ("Services/Dataverse/CoreAncestorRestamper.cs", "columns.AddRange(CoreAncestorResolver.CoreAncestorLookups",
            "ChildColumns: the method returns columns.Where(host.Contains), the probed set its callers pass. ADR-034."),
        ("Spaarke.Dataverse/CoreAncestorTaxonomy.cs", "StandardRootColumns()",
            "The root columns of the to-do, event, communication, analysis and memo (IntermediateRootColumns), which carry every " +
            "stamp column (CoreAncestorLookups remarks); a table that lacks one lists its own columns there. ADR-034."),
    ];

    [Fact]
    public void NoReadSelectsTheWholeCoreAncestorLookupsList_WithoutProbing()
    {
        var offenders = new List<string>();
        foreach (var (relative, statement) in ScannedStatements())
        {
            if (IsViolation(statement) && !IsAllowed(relative, statement))
                offenders.Add($"{relative}: {Shorten(statement)}");
        }

        Assert.True(
            offenders.Count == 0,
            "A read selects the whole CoreAncestorResolver.CoreAncestorLookups list without keeping only the stamp columns the " +
            "table has. Dataverse faults a query naming a column its table lacks (task 030 F2: sprk_regardingipfamily on " +
            "sprk_decisionrecord). Probe (CoreAncestorResolver.ProbeColumnsAsync, then Where(l => present.Contains(l.LookupAttribute))) " +
            "or, on a static path, use RecordFamilyEdges.StampColumnsDeclaredOn(table); see this test's remarks. Found: " +
            string.Join(" | ", offenders));
    }

    [Fact]
    public void EveryAllowlistEntry_StillMatchesAStatement()
    {
        var statements = ScannedStatements().ToList();
        var stale = Allowed
            .Where(a => !statements.Any(s => s.Relative.EndsWith(a.File, StringComparison.OrdinalIgnoreCase)
                                             && IsViolation(s.Statement) && s.Statement.Contains(a.Snippet, StringComparison.Ordinal)))
            .Select(a => $"{a.File} [{a.Snippet}]")
            .ToList();

        Assert.True(stale.Count == 0, "Allowlist entries that no longer match a flagged statement (remove them): " + string.Join(" | ", stale));
    }

    [Fact]
    public void Detector_FiresOnAnUnprobedSelect_AndIgnoresTheProbedAndInMemoryShapes()
    {
        // Must fire: the two shapes task 030 F2 fixed, and a $select built from the list.
        string[] violations =
        [
            "var query = new QueryExpression(Table) { ColumnSet = new ColumnSet(new[] { OwningUserColumn }" +
            ".Concat(CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)).ToArray()), TopCount = 10, };",
            "Add(CoreAncestorResolver.CoreAncestorLookups.Select(l => (l.LookupAttribute, l.EntityType)));",
            "var row = await entities.RetrieveAsync(table, id, CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute).ToArray(), ct);",
            "var url = $\"sprk_todos?$select={string.Join(\",\", CoreAncestorLookups.Select(l => l.LookupAttribute))}\";",
            // The shared library's shapes: the list under the name of the class that declares it.
            "var query = new QueryExpression(table) { ColumnSet = new ColumnSet(CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute).ToArray()) };",
            "columns.AddRange(CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute));",
        ];
        Assert.All(violations, v => Assert.True(IsViolation(v), v));

        // Must not fire: the probed pattern, the declared-registry pattern, in-memory reads and membership tests.
        string[] clean =
        [
            "var stampColumns = CoreAncestorResolver.CoreAncestorLookups.Where(l => present.Contains(l.LookupAttribute)).ToList();",
            "var stampColumns = CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute).Where(host.Contains).ToArray();",
            "Add(RecordFamilyEdges.StampColumnsDeclaredOn(key).Select(l => (l.LookupAttribute, l.EntityType)));",
            "var setRootIds = CoreAncestorLookups.Select(l => row.GetAttributeValue<EntityReference>(l.LookupAttribute)?.Id ?? Guid.Empty).Where(id => id != Guid.Empty).ToHashSet();",
            "var explicitRoot = CoreAncestorResolver.CoreAncestorLookups.Any(l => carriable.Contains(l.EntityType) && fields.ContainsKey(l.LookupAttribute));",
            "return CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute).ToHashSet(StringComparer.OrdinalIgnoreCase);",
            // The shared library's shapes: the stamp rule's columns, kept to those the table has; a row's lookups by table.
            "_coreColumns = CoreAncestorTaxonomy.CoreAncestorLookups.Select(l => l.LookupAttribute).Where(stampColumns.Contains).ToArray();",
            "var core = CoreAncestorTaxonomy.CoreAncestorLookups.FirstOrDefault(l => l.EntityType == target).LookupAttribute;",
        ];
        Assert.All(clean, c => Assert.False(IsViolation(c), c));
    }

    private static readonly Regex Probed = new(@"\.Where\([^;]*\.Contains\b", RegexOptions.Compiled);
    private static readonly Regex Materialized = new(
        @"CoreAncestorLookups\s*\.Select\([^;]*\.To(Array|List)\(\)|\b(Add|AddRange)\(\s*(CoreAncestor(Resolver|Taxonomy)\.)?CoreAncestorLookups\b",
        RegexOptions.Compiled);

    private static readonly string[] QuerySinks = ["ColumnSet(", "$select", "RetrieveAsync(", "RetrieveMultipleAsync("];

    /// <summary>Whether one C# statement takes the whole list into a read or a column list, unfiltered.</summary>
    internal static bool IsViolation(string statement)
    {
        if (!statement.Contains("CoreAncestorLookups", StringComparison.Ordinal))
            return false;
        if (Probed.IsMatch(statement))
            return false;
        // In memory: the lookups' VALUES read from a row, never a column list.
        if (statement.Contains("GetAttributeValue", StringComparison.Ordinal) && !QuerySinks.Any(s => statement.Contains(s, StringComparison.Ordinal)))
            return false;
        return QuerySinks.Any(s => statement.Contains(s, StringComparison.Ordinal)) || Materialized.IsMatch(statement);
    }

    private static bool IsAllowed(string relative, string statement) =>
        Allowed.Any(a => relative.EndsWith(a.File, StringComparison.OrdinalIgnoreCase) && statement.Contains(a.Snippet, StringComparison.Ordinal));

    /// <summary>Every statement (text up to a <c>;</c>, line comments stripped) of every source file under <see cref="ScannedRoots"/>.</summary>
    private static IEnumerable<(string Relative, string Statement)> ScannedStatements()
    {
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            if (!ScannedRoots.Any(root => relative.Contains(root, StringComparison.OrdinalIgnoreCase)))
                continue;

            var buffer = new StringBuilder();
            foreach (var line in File.ReadAllLines(file))
            {
                var code = SourceScan.StripLineComment(line).Trim();
                if (code.Length == 0)
                    continue;
                buffer.Append(code).Append(' ');
                if (code.EndsWith(';'))
                {
                    yield return (relative, buffer.ToString());
                    buffer.Clear();
                }
            }
        }
    }

    private static string Shorten(string statement) => statement.Length <= 220 ? statement.Trim() : statement[..220].Trim() + "…";
}
