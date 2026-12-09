using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 302 (U-06 L-1; ebilling-r1 review 2026-12-08, <c>projects/spaarke-rules-engine-r1/notes/policy-store-fit.md</c>
/// 6 and 10.3): only the billing Procedure code writes <c>sprk_procedureassignment</c>. The billing override reader
/// <c>ProcedureResolver.ReadOverridesAsync</c> reads every active row on an invoice's record chain with no domain filter and THROWS on a
/// row shape billing never writes, so a row written by any other module (the docketing engine in particular, whose overrides live in its
/// settings body) would fault billing resolution for every invoice on that record. ADR-038 A1: a structural fitness function.
/// </summary>
/// <remarks>
/// <para><b>Method.</b> A source scan of <c>src/server/**</c> outside <c>Services/Finance/Procedures/</c>: a statement (comments stripped)
/// that names the table (<c>"sprk_procedureassignment"</c>, its entity set, or <c>ProcedureAssignmentEntity.Entity</c> /
/// <c>.EntitySet</c>) AND has a write shape (<c>new Entity(...)</c>, a Create / Update / Upsert / Delete / Associate call, an
/// Organization request of those kinds, or an HTTP POST / PATCH / PUT / DELETE) is a violation. Reads (<c>QueryExpression</c>) and the
/// access and lineage registries that only list the table name do not match.</para>
/// <para><b>Known limit.</b> The scan is statement-level: a write through a constant declared in another statement
/// (<c>const string T = "sprk_procedureassignment";</c> ... <c>new Entity(T)</c>) is not caught. Accepted with ebilling-r1 (review of
/// task 302, 2026-12-09); code review covers that shape.</para>
/// <para><b>Controls.</b> <see cref="Violations"/> is pure: seeded writes MUST be reported (must fire); a read, a registry entry and a
/// write inside the sanctioned folder MUST NOT be (must not fire).</para>
/// <para><b>Maintenance.</b> When this fails, a module outside the billing Procedure code writes override rows. Move the write into
/// <c>Services/Finance/Procedures/**</c> (ebilling-r1 owns it) or, for a docketing need, put it in the docketing settings body. Changing
/// the rule (for example filtering the reader by Procedure area) is an owner decision with ebilling-r1 (L-1).</para>
/// </remarks>
public class ProcedureAssignmentWriterTests
{
    internal const string SanctionedFolder = "src/server/api/Sprk.Bff.Api/Services/Finance/Procedures/";

    private static readonly Regex NamesTable = new(
        @"""sprk_procedureassignments?\b|\bProcedureAssignmentEntity\s*\.\s*(?:Entity|EntitySet)\b", RegexOptions.Compiled);

    private static readonly Regex WriteShape = new(
        @"\bnew\s+(?:[\w.]+\.)?(?:Entity|DataverseEntity)\s*\("
        + @"|\b(?:Create|Update|Upsert|Delete|Associate|Disassociate)\w*\s*\("
        + @"|\b(?:Create|Update|Upsert|Delete|Associate|Disassociate)Request\b"
        + @"|\bHttpMethod\s*\.\s*(?:Post|Patch|Put|Delete)\b",
        RegexOptions.Compiled);

    [Fact(DisplayName = "task 302 (L-1): no file outside Services/Finance/Procedures writes sprk_procedureassignment")]
    public void OnlyTheBillingProcedureCode_WritesProcedureAssignmentRows()
    {
        var violations = SourceScan.ServerSourceFiles()
            .Select(f => (Path: SourceScan.Relative(f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .SelectMany(f => Violations(f.Path, f.Text))
            .ToList();

        Assert.True(violations.Count == 0,
            "sprk_procedureassignment is written outside Services/Finance/Procedures (see the maintenance note in this file):\n  "
            + string.Join("\n  ", violations));
    }

    [Fact(DisplayName = "task 302 (L-1): the procedure-assignment writer check fires on a write elsewhere, and not on reads, registries or the sanctioned folder")]
    public void TheWriterCheck_FiresOnAWriteOutsideTheSanctionedFolder()
    {
        const string docketing = "src/server/api/Sprk.Bff.Api/Services/Rules/Settings/DocketingSettingsService.cs";

        // Must fire: each write shape, by literal and by constant.
        Assert.NotEmpty(Violations(docketing, "var row = new Entity(\"sprk_procedureassignment\") { [\"sprk_mode\"] = mode };"));
        Assert.NotEmpty(Violations(docketing, "var row = new Microsoft.Xrm.Sdk.Entity(ProcedureAssignmentEntity.Entity, id);"));
        Assert.NotEmpty(Violations(docketing, "await _entities.DeleteAsync(ProcedureAssignmentEntity.Entity, id, ct);"));
        Assert.NotEmpty(Violations(docketing, "await svc.ExecuteAsync(new UpsertRequest { Target = new Entity(ProcedureAssignmentEntity.Entity) }, ct);"));
        Assert.NotEmpty(Violations(docketing, "using var req = new HttpRequestMessage(HttpMethod.Patch, \"sprk_procedureassignments(\" + id + \")\");"));
        Assert.NotEmpty(Violations(docketing, "using var req = new HttpRequestMessage(HttpMethod.Delete, $\"sprk_procedureassignments({id})\");"));

        // Must not fire on another table whose name only starts the same way.
        Assert.Empty(Violations(docketing, "var row = new Entity(\"sprk_procedureassignment_log\");"));

        // Must not fire: a read, a registry entry, a comment, and a write inside the sanctioned folder.
        Assert.Empty(Violations(docketing, "var query = new QueryExpression(ProcedureAssignmentEntity.Entity) { NoLock = true };"));
        Assert.Empty(Violations(docketing, "private static readonly string[] Tables = [\"sprk_storedfile\", \"sprk_procedureassignment\", \"sprk_ruleset\"];"));
        Assert.Empty(Violations(docketing, "// never: new Entity(\"sprk_procedureassignment\")"));
        Assert.Empty(Violations(SanctionedFolder + "ProcedureAssignmentService.cs", "var row = new Entity(ProcedureAssignmentEntity.Entity, id);"));
    }

    /// <summary>The statements of <paramref name="text"/> that write the table, unless the file is in the sanctioned folder.</summary>
    internal static IReadOnlyList<string> Violations(string relativePath, string text)
    {
        if (relativePath.Replace('\\', '/').StartsWith(SanctionedFolder, StringComparison.Ordinal))
            return [];

        return SourceScan.Statements(text.Split('\n'))
            .Where(s => NamesTable.IsMatch(s.Statement) && WriteShape.IsMatch(s.Statement))
            .Select(s => $"{relativePath}:{s.Line}: {s.Statement.Trim()}")
            .ToList();
    }
}
