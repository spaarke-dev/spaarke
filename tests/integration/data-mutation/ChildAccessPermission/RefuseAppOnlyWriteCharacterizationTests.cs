using System.Text;
using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;
using WriteIdentity = Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.WriteIdentity;

namespace Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission;

/// <summary>
/// Characterization (golden-master) test of <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/>. This is uac-r2's
/// condition 1 for data-onboarding slice 4b: the refactor that moves the function's column arms to a shared library must
/// leave every answer byte-identical — every refusal code, the column the reason names, and the exact reason wording.
/// <para><b>Inputs.</b> Generated deterministically, each list in ordinal order: TABLES are the union of every table any set or
/// rule the function consults knows (<see cref="InheritedAccessPermission.AccessTables"/> with the platform security tables,
/// <see cref="InheritedAccessPermission.RecordTables"/>, <see cref="InheritedAccessPermission.Tables"/>, the keys of
/// <see cref="InheritedAccessPermission.SecureRootColumns"/>, <see cref="InheritedAccessPermission.AccessColumns"/> and
/// <see cref="InheritedAccessPermission.BffOwnedCommunicationColumns"/>, every <see cref="RecordTableRules.All"/> table, the
/// document and invoice tables the function names, and every table <see cref="InheritedAccessPermission.IsAssignedToGrantColumn"/>
/// answers true for), plus an ordinary table, a name that is not an identifier, null, and a root in mixed case with surrounding
/// spaces. COLUMNS are the union of every member of every set (the narrowing columns, the submission marker, the D7 links, the
/// document's and a communication's BFF-owned columns, every secure root's and every table's access columns, every rule's
/// writer-only columns, the owner and creator columns), every canonical Assigned-To registry column, the six invoice money
/// columns and the columns the access-column reason branches name, plus a control column (<c>sprk_name</c>) and the key forms
/// <see cref="SecureRootInheritance.NormalizeColumn"/> maps (case, <c>@odata.bind</c> and other <c>@</c> suffixes,
/// <c>_{column}_value</c>, surrounding spaces, a space before the <c>@</c>, a bare <c>_value</c>, the empty key), then, appended
/// after the sorted list (task 015 slice 4b commit 3), the malformed forms of <see cref="MalformedColumns"/>. IDENTITIES
/// are every <see cref="WriteIdentity"/>. Every table × single-column payload × identity is asked, then multi-column payloads
/// that exercise the precedence where sets overlap: for every table, each pair of arms that applies to it, the
/// lower-precedence column first (computed), and a short fixed list.</para>
/// <para><b>Create and update.</b> The function has no operation parameter: a create and an update are the same call, so each
/// line stands for both. No operation is invented here.</para>
/// <para><b>Answers.</b> An answer is <c>null</c> or <c>Outcome | code | reason</c>. <see cref="RecordOwnerResolution"/> has no
/// column member; the column is the one the reason names. When a refusal carries any member beyond what
/// <see cref="RecordOwnerResolution.Refused(string, string)"/> sets, the answer ends <c>| extras: {record}</c>. A <c>|</c>,
/// <c>"</c>, <c>\</c>, CR or LF inside a value is escaped; tables and columns are quoted, null is <c>null</c>.</para>
/// <para><b>Golden file</b> (compact, lossless). <c>RefuseAppOnlyWriteCharacterization.golden.txt</c>, beside this file:
/// (1) a header with the exact table, column and identity lists, so a changed enumeration fails the comparison; (2) a reason
/// dictionary, <c>#id = Outcome | code | reason</c>, each distinct answer numbered in first-seen order of the enumeration
/// (table, then column, then identity, then the multi-column payloads); (3) one line per single-column (table, identity),
/// <c>"table" | Identity | "col"=#id …</c>, listing only the refused columns in the column list's order (a column not listed
/// was answered null); (4) one line per multi-column call, <c>"table" | ["col", …] | Identity =&gt; #id</c> or
/// <c>=&gt; null</c>. Compared byte-identical after normalising line endings to <c>\n</c>. A mismatch prints the first
/// differing lines and writes the full uncompressed listing (one line per call,
/// <c>"table" | ["col", …] | Identity =&gt; answer</c>) to a temp file whose path it prints, so two runs can be diffed. To
/// regenerate the golden file from the current code (only when a change of answer is intended and reviewed), run this test
/// with the environment variable <c>SPAARKE_REGENERATE_GOLDEN=1</c>, for example
/// <c>$env:SPAARKE_REGENERATE_GOLDEN='1'; dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~RefuseAppOnlyWriteCharacterizationTests"</c>;
/// it writes the file and passes. Then clear the variable and run it again.</para>
/// </summary>
public class RefuseAppOnlyWriteCharacterizationTests
{
    private const string RegenerateVariable = "SPAARKE_REGENERATE_GOLDEN";
    private const string GoldenFileName = "RefuseAppOnlyWriteCharacterization.golden.txt";

    private static readonly string[] GoldenDirectory = ["tests", "integration", "data-mutation", "ChildAccessPermission"];

    [Fact]
    public void EveryAnswer_IsByteIdentical_ToTheGoldenFile()
    {
        var calls = Calls();
        var actual = Compact(calls);
        var path = GoldenPath();

        if (Environment.GetEnvironmentVariable(RegenerateVariable) == "1")
        {
            File.WriteAllText(path, actual, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return;
        }

        File.Exists(path).Should().BeTrue(
            $"the golden file {path} holds the answers; regenerate it with {RegenerateVariable}=1 only for an intended change");
        var expected = File.ReadAllText(path, Encoding.UTF8).Replace("\r\n", "\n").Replace("\r", "\n");
        if (string.Equals(expected, actual, StringComparison.Ordinal))
            return;

        var listing = Path.Combine(Path.GetTempPath(),
            $"RefuseAppOnlyWriteCharacterization.actual.{DateTime.UtcNow:yyyyMMddHHmmssfff}.txt");
        File.WriteAllText(listing, string.Join("\n", calls.Select(FullLine)) + "\n",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Assert.Fail(Mismatch(expected, actual, listing));
    }

    [Fact]
    public void TheGeneratedCalls_ReachEveryRefusalCode()
    {
        // Guards the generator, not the function: a golden file that never reached an arm would prove nothing about it.
        var lines = Lines();
        string[] codes =
        [
            InheritedAccessPermission.AppOnlyTableNameInvalidReasonCode,
            InheritedAccessPermission.AppOnlyAccessTableWriteReasonCode,
            InheritedAccessPermission.AppOnlyDocumentWriteReasonCode,
            InheritedAccessPermission.AppOnlyDocumentLinkWriteReasonCode,
            InheritedAccessPermission.AppOnlyDocumentBffColumnWriteReasonCode,
            InheritedAccessPermission.AppOnlySecureRootWriteReasonCode,
            InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode,
            RecordTableRules.ChangedOnlyByItsWriterColumnReasonCode,
            InheritedAccessPermission.BffOwnedCommunicationColumnReasonCode,
            InheritedAccessPermission.AppOnlyOwnerWriteReasonCode,
            InheritedAccessPermission.AppOnlyCreatorWriteReasonCode,
            InheritedAccessPermission.PlaybookAssignedToWriteReasonCode,
            InheritedAccessPermission.ColumnKeyMalformedReasonCode,
        ];

        foreach (var code in codes)
            lines.Should().Contain(l => l.Contains($" | {code} | ", StringComparison.Ordinal), code);

        lines.Should().Contain(l => l.EndsWith("=> null", StringComparison.Ordinal));

        // The access-column reason has nine wordings (the invoice, tracking and Don't Monitor branches); every one is reached.
        lines.Where(l => l.Contains($" | {InheritedAccessPermission.AppOnlyAccessColumnWriteReasonCode} | ", StringComparison.Ordinal))
            .Select(l => l[(l.IndexOf(" is set by Spaarke (", StringComparison.Ordinal) + 1)..])
            .Distinct(StringComparer.Ordinal)
            .Should().HaveCount(9);
    }

    // ── Generator ─────────────────────────────────────────────────────────────────────────────────────────────────

    internal static IReadOnlyList<string?> GeneratedTables()
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        known.UnionWith(InheritedAccessPermission.AccessTables);
        known.UnionWith(InheritedAccessPermission.PlatformSecurityTables);
        known.UnionWith(InheritedAccessPermission.RecordTables);
        known.UnionWith(InheritedAccessPermission.Tables);
        known.UnionWith(InheritedAccessPermission.SecureRootColumns.Keys);
        known.UnionWith(InheritedAccessPermission.AccessColumns.Keys);
        known.UnionWith(InheritedAccessPermission.BffOwnedCommunicationColumns.Keys);
        known.UnionWith(RecordTableRules.All.Select(rule => rule.Table));
        known.Add(ExternalDocumentNarrowing.DocumentTable);
        known.Add(FinanceBaseValues.InvoiceEntity);
        known.UnionWith(MembershipOptionsDefaults.CanonicalAccessConferringRegistry.Keys
            .Where(root => InheritedAccessPermission.IsAssignedToGrantColumn(root, InheritedAccessPermission.AssignedToColumnPrefix)));
        known.Add("sprk_plaintable");
        known.Add("bad name;");
        known.Add(" SPRK_Matter ");

        return [null, .. known.Order(StringComparer.Ordinal)];
    }

    internal static IReadOnlyList<string> GeneratedColumns()
    {
        var known = new HashSet<string>(StringComparer.Ordinal)
        {
            InheritedAccessPermission.Column,
            AccessInheritance.Column,
            InheritedAccessPermission.SubmissionMarkerColumn,
            "sprk_name",

            // The access-column reason branches.
            InvoiceSubmissionPersister.SubmissionFindingsJson,
            InvoiceSubmissionPersister.SubmissionReasonCode,
            TrackingNumberAllocator.FirmInvoiceNumberColumn,
            TrackingNumberAllocator.ScopeColumn,
            TrackingNumberAllocator.SequenceColumn,
            TrackingNumberAllocator.PreviousSequenceColumn,
            InvoiceReviewDetail.Column,

            // The six invoice money columns (IsInvoiceMoneyColumn).
            InvoiceReviewService.InvTotalAmount,
            InvoiceTotalsService.InvoiceFeesTotal,
            InvoiceTotalsService.InvoiceExpensesTotal,
            InvoiceTotalsService.InvoiceLineAdjustmentsTotal,
            InvoiceTotalsService.InvoiceInvoiceAdjustmentsTotal,
            InvoiceTotalsService.InvoiceApprovedTotal,

            // The key forms NormalizeColumn maps, on an access column and a communication column.
            "SPRK_STANDINGGRANT",
            "sprk_standinggrant@odata.bind",
            "sprk_standinggrant@OData.Community.Display.V1.FormattedValue",
            "_sprk_standinggrant_value",
            " sprk_standinggrant ",
            "sprk_standinggrant @odata.bind",
            "_sprk_sentby_value",
            "_SPRK_SENTBY_VALUE",
            "_sprk_sentby_value@odata.bind",
            "sprk_sentby @odata.bind",
            "_value",
            "",
        };

        known.UnionWith(InheritedAccessPermission.DocumentLinkColumns);
        known.UnionWith(InheritedAccessPermission.BffOwnedDocumentColumns);
        known.UnionWith(InheritedAccessPermission.SecureRootColumns.Values.SelectMany(set => set));
        known.UnionWith(InheritedAccessPermission.AccessColumns.Values.SelectMany(set => set));
        known.UnionWith(InheritedAccessPermission.BffOwnedCommunicationColumns.Values.SelectMany(set => set));
        known.UnionWith(InheritedAccessPermission.OwnerColumns);
        known.UnionWith(InheritedAccessPermission.CreatorColumns);
        known.UnionWith(RecordTableRules.All.SelectMany(rule => rule.WriterOnlyColumns));
        known.UnionWith(MembershipOptionsDefaults.CanonicalAccessConferringRegistry.Values
            .SelectMany(columns => columns.Select(c => c.Field)));

        // Task 015 slice 4b commit 3: the malformed key forms, appended AFTER the sorted list so every earlier header entry, line
        // and column position is unchanged.
        return [.. known.Order(StringComparer.Ordinal), .. MalformedColumns.Where(c => !known.Contains(c))];
    }

    /// <summary>
    /// Task 015 slice 4b commit 3: malformed key forms (<c>Spaarke.Dataverse.Invariants.ServerOwnedColumnRule.TryNormalizeWellFormedColumn</c>)
    /// on an access column and a communication column, in this order, at the end of the column list: a fullwidth <c>＠</c>
    /// (U+FF20), a trailing non-breaking space (U+00A0), inner whitespace, an <c>@odata.type</c> suffix and a leading space; then a
    /// key with no column in it (<c>__value</c>); then two well-formed keys whose arm commit 3 changed (<c>sprk_threadtype @odata.bind</c>,
    /// <c>sprk_accessinheritance @odata.bind</c>).
    /// </summary>
    internal static readonly string[] MalformedColumns =
    [
        "sprk_standinggrant\uFF20odata.bind",
        "sprk_sentby\uFF20odata.bind",
        "sprk_standinggrant\u00A0",
        "sprk_sentby\u00A0",
        "sprk_standing grant",
        "sprk_sent by",
        "sprk_standinggrant@odata.type",
        "sprk_sentby@odata.type",
        " sprk_standinggrant",
        " sprk_sentby",
        "__value",

        // Two well-formed keys (an ASCII @, one space before it) that commit 3 moved to an earlier arm; appended last so the
        // header's earlier lists stay unchanged. The diff script's allow-list names exactly these two.
        "sprk_threadtype @odata.bind",
        "sprk_accessinheritance @odata.bind",
    ];

    internal static IReadOnlyList<WriteIdentity> GeneratedIdentities() =>
        [.. Enum.GetValues<WriteIdentity>().OrderBy(i => i.ToString(), StringComparer.Ordinal)];

    /// <summary>
    /// The arms of the function that can name a column of <paramref name="table"/>, highest precedence first (as the function's
    /// summary states it). Used only to CHOOSE multi-column payloads; every answer comes from the function itself.
    /// </summary>
    private static IReadOnlyList<(string Arm, IReadOnlyList<string> Columns)> ArmsOf(string table)
    {
        var arms = new List<(string, IReadOnlyList<string>)>();
        var isDocument = string.Equals(table, ExternalDocumentNarrowing.DocumentTable, StringComparison.OrdinalIgnoreCase);
        static IReadOnlyList<string> Sorted(IEnumerable<string> columns) => [.. columns.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        if (InheritedAccessPermission.RecordTables.Contains(table))
        {
            arms.Add(("narrowing", Sorted(isDocument
                ? [InheritedAccessPermission.Column, AccessInheritance.Column, InheritedAccessPermission.SubmissionMarkerColumn]
                : [InheritedAccessPermission.Column, AccessInheritance.Column])));
        }

        if (isDocument)
        {
            arms.Add(("link", Sorted(InheritedAccessPermission.DocumentLinkColumns)));
            arms.Add(("bffdocument", Sorted(InheritedAccessPermission.BffOwnedDocumentColumns)));
        }

        if (InheritedAccessPermission.SecureRootColumns.TryGetValue(table, out var root))
            arms.Add(("secureroot", Sorted(root)));
        if (InheritedAccessPermission.AccessColumns.TryGetValue(table, out var access))
            arms.Add(("access", Sorted(access)));
        if (RecordTableRules.Find(table) is { WriterOnlyColumns.Count: > 0 } rule)
            arms.Add(("writeronly", Sorted(rule.WriterOnlyColumns)));
        if (InheritedAccessPermission.BffOwnedCommunicationColumns.TryGetValue(table, out var communication))
            arms.Add(("communication", Sorted(communication)));
        arms.Add(("owner", Sorted(InheritedAccessPermission.OwnerColumns)));
        arms.Add(("creator", Sorted(InheritedAccessPermission.CreatorColumns)));
        if (MembershipOptionsDefaults.CanonicalAccessConferringRegistry.TryGetValue(table, out var assigned)
            && InheritedAccessPermission.IsAssignedToGrantColumn(table, InheritedAccessPermission.AssignedToColumnPrefix))
        {
            arms.Add(("assignedto", Sorted(assigned.Select(c => c.Field))));
        }

        return arms;
    }

    internal static IReadOnlyList<(string? Table, string[] Columns)> MultiColumnPayloads(IReadOnlyList<string?> tables)
    {
        var payloads = new List<(string?, string[])>();

        // Computed: for each pair of arms on a table, the lower-precedence arm's first column, then the higher one's. A column
        // that both arms hold is skipped (the single-column calls already ask it on that table).
        foreach (var table in tables)
        {
            if (table is null || !Spaarke.Dataverse.DataverseIdentifier.IsTableName(table)
                || InheritedAccessPermission.AccessTables.Contains(table))
            {
                continue;
            }

            var arms = ArmsOf(table);
            for (var high = 0; high < arms.Count; high++)
            {
                for (var low = high + 1; low < arms.Count; low++)
                {
                    var highColumn = arms[high].Columns.FirstOrDefault(c => !arms[low].Columns.Contains(c, StringComparer.OrdinalIgnoreCase));
                    var lowColumn = arms[low].Columns.FirstOrDefault(c => !arms[high].Columns.Contains(c, StringComparer.OrdinalIgnoreCase));
                    if (highColumn is null || lowColumn is null)
                        continue;
                    payloads.Add((table, [lowColumn, highColumn]));
                }
            }
        }

        // Fixed: the named overlaps, payload order within one arm, and a mixed-case padded table.
        payloads.Add(("contact", ["ownerid", "sprk_standinggrant"]));
        payloads.Add(("contact", ["sprk_standinggrant", "ownerid"]));
        payloads.Add(("sprk_matter", ["sprk_name", InheritedAccessPermission.Column]));
        payloads.Add(("sprk_matter", [InheritedAccessPermission.Column, "ownerid", "sprk_assignedattorney1"]));
        payloads.Add(("sprk_communication", ["sprk_sentby", AccessInheritance.Column]));
        payloads.Add(("sprk_communication", [AccessInheritance.Column, "sprk_sentby"]));
        payloads.Add(("sprk_document", ["sprk_parentdocument", InheritedAccessPermission.Column]));
        payloads.Add(("sprk_document", ["sprk_filepath", "sprk_parentdocument"]));
        payloads.Add(("sprk_document", [InheritedAccessPermission.SubmissionMarkerColumn, AccessInheritance.Column]));
        payloads.Add(("sprk_invoice", ["sprk_firm", InvoiceTotalsService.InvoiceFeesTotal]));
        payloads.Add(("sprk_invoice", [InvoiceTotalsService.InvoiceFeesTotal, "sprk_firm"]));
        payloads.Add(("sprk_plaintable", ["owninguser", "ownerid"]));
        payloads.Add(("sprk_plaintable", ["ownerid", "owninguser"]));
        payloads.Add(("sprk_plaintable", ["createdby", "ownerid"]));
        payloads.Add(("sprk_plaintable", []));
        payloads.Add((" SPRK_Matter ", ["sprk_assignedattorney1", "SPRK_ISSECURE"]));
        payloads.Add((" SPRK_Document ", ["_SPRK_PARENTDOCUMENT_VALUE", "Sprk_AccessPermission@odata.bind"]));

        return payloads;
    }

    /// <summary>One call and its answer (<see langword="null"/> when the write may proceed).</summary>
    internal sealed record Call(string? Table, string[] Columns, WriteIdentity Identity, bool SingleColumn, string? Answer);

    /// <summary>Every call, in enumeration order: table × column × identity, then each multi-column payload × identity.</summary>
    internal static IReadOnlyList<Call> Calls()
    {
        var tables = GeneratedTables();
        var columns = GeneratedColumns();
        var identities = GeneratedIdentities();
        var calls = new List<Call>(tables.Count * columns.Count * identities.Count + 1024);

        foreach (var table in tables)
            foreach (var column in columns)
                foreach (var identity in identities)
                    calls.Add(new Call(table, [column], identity, SingleColumn: true, Answer(table, [column], identity)));

        foreach (var (table, payload) in MultiColumnPayloads(tables))
            foreach (var identity in identities)
                calls.Add(new Call(table, payload, identity, SingleColumn: false, Answer(table, payload, identity)));

        return calls;
    }

    /// <summary>The full, uncompressed listing: one line per call.</summary>
    internal static IReadOnlyList<string> Lines() => [.. Calls().Select(FullLine)];

    private static string CallText(Call call) =>
        $"{Quote(call.Table)} | [{string.Join(", ", call.Columns.Select(Quote))}] | {call.Identity}";

    private static string FullLine(Call call) => $"{CallText(call)} => {call.Answer ?? "null"}";

    private static string? Answer(string? table, string[] columns, WriteIdentity identity)
    {
        var result = InheritedAccessPermission.RefuseAppOnlyWrite(table, columns, identity);
        if (result is null)
            return null;

        var answer = $"{result.Outcome} | {Escape(result.RefusalCode)} | {Escape(result.Reason)}";
        var plain = result.RefusalCode is { } code && result.Reason is { } reason
            ? RecordOwnerResolution.Refused(code, reason)
            : null;
        return result == plain ? answer : $"{answer} | extras: {Escape(result.ToString())}";
    }

    /// <summary>
    /// The golden file's compact form, lossless: the header lists fix every single-column call, the dictionary every answer
    /// text, and a single-column call whose column a line does not list was answered null.
    /// </summary>
    internal static string Compact(IReadOnlyList<Call> calls)
    {
        var tables = GeneratedTables();
        var columns = GeneratedColumns();
        var identities = GeneratedIdentities();

        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (call.Answer is { } answer && !ids.ContainsKey(answer))
                ids.Add(answer, ids.Count + 1);
        }

        var lines = new List<string>
        {
            "# RefuseAppOnlyWrite characterization (RefuseAppOnlyWriteCharacterizationTests). Regenerate only with SPAARKE_REGENERATE_GOLDEN=1.",
            $"tables ({tables.Count}): {string.Join(" ", tables.Select(Quote))}",
            $"columns ({columns.Count}): {string.Join(" ", columns.Select(Quote))}",
            $"identities ({identities.Count}): {string.Join(" ", identities)}",
            $"reasons ({ids.Count}):",
        };
        lines.AddRange(ids.Select(pair => $"#{pair.Value} = {pair.Key}"));

        lines.Add("single-column calls: \"table\" | identity | \"column\"=#reason for each refused column, in column-list order; a column not listed was answered null:");
        var single = calls.Where(c => c.SingleColumn)
            .ToDictionary(c => (c.Table ?? "\0null", c.Columns[0], c.Identity), c => c.Answer);
        foreach (var table in tables)
        {
            foreach (var identity in identities)
            {
                var refused = columns
                    .Select(column => (column, answer: single[(table ?? "\0null", column, identity)]))
                    .Where(x => x.answer is not null)
                    .Select(x => $" {Quote(x.column)}=#{ids[x.answer!]}");
                lines.Add($"{Quote(table)} | {identity} |{string.Concat(refused)}");
            }
        }

        lines.Add("multi-column calls:");
        lines.AddRange(calls.Where(c => !c.SingleColumn)
            .Select(c => $"{CallText(c)} => {(c.Answer is { } answer ? $"#{ids[answer]}" : "null")}"));

        return string.Join("\n", lines) + "\n";
    }

    private static string Quote(string? value) => value is null ? "null" : $"\"{Escape(value)}\"";

    private static string Escape(string? value) =>
        value is null
            ? "null"
            : value.Replace("\\", "\\\\").Replace("|", "\\|").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");

    // ── Golden file ───────────────────────────────────────────────────────────────────────────────────────────────

    private static string GoldenPath() => Path.Combine([RepoRoot(), .. GoldenDirectory, GoldenFileName]);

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

        throw new InvalidOperationException("Repository root (.git) not found above " + AppContext.BaseDirectory);
    }

    private static string Mismatch(string expected, string actual, string listing)
    {
        var want = expected.Split('\n');
        var got = actual.Split('\n');
        var report = new StringBuilder();
        report.AppendLine($"RefuseAppOnlyWrite's answers differ from {GoldenFileName} (expected {want.Length - 1} lines, got {got.Length - 1}).");
        report.AppendLine($"The full uncompressed listing of this run (one line per call) is at: {listing}");
        report.AppendLine($"If the change of answer is intended and reviewed, regenerate with {RegenerateVariable}=1.");

        var shown = 0;
        for (var i = 0; i < Math.Max(want.Length, got.Length) && shown < 10; i++)
        {
            var w = i < want.Length ? want[i] : "<no line>";
            var g = i < got.Length ? got[i] : "<no line>";
            if (string.Equals(w, g, StringComparison.Ordinal))
                continue;
            report.AppendLine($"line {i + 1}:");
            report.AppendLine($"  expected: {w}");
            report.AppendLine($"  actual:   {g}");
            shown++;
        }

        return report.ToString();
    }
}
