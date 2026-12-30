using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 408b (uac-r2 ruling 2026-12-11, ruling 3): the census of the BFF's generic update writers for the
/// engine-event lock, copied from <see cref="PrivateMessageWriteGuardCensusTests"/>. Every method that asks one of the shared column rules
/// every generic writer asks (<c>InheritedAccessPermission.RefuseAppOnlyWrite</c>, <c>RecordTableRules.RefuseFixedAfterCreateColumns</c>)
/// is a generic writer, or a predicate one of them asks. Each such method either also asks
/// <c>EngineEventRegardingLock.RefuseUpdateAsync</c> (the row check: on an event whose stored origin is System or Engine, the right, family
/// and type are fixed after create), or is listed below: as create-only, as never writing a <c>sprk_event</c>, as a predicate whose writer
/// asks the lock, or as a writer that reads no row and asks the shape-only refusal instead (<c>RefuseLockedColumns</c>), with a written
/// reason and an ADR citation. Task 405ag: whoever asks the lock gives it what the update writes, column and value: whether an Action that deadlines were made
/// from may take the update depends on the values (<see cref="AskedWithoutValues"/>). And whoever asks it hands over the change the lock let through once the
/// write is done, so that the Action's engine rows are read once more (<see cref="WithoutTheSignal"/>); so do the two callers that write what the re-file core
/// answers as no re-file (<see cref="PlainWriters"/>).
/// </summary>
/// <remarks>
/// <para><b>Why a census.</b> The column rules read no row, so they cannot know an event's stored origin; the lock reads it. A new generic
/// update path copied from an existing one asks the column rules and, without this test, can forget the lock: an engine Action could then
/// be re-filed onto another right through it. Here that is a build failure.</para>
/// <para><b>How the scan works.</b> As <see cref="PrivateMessageWriteGuardCensusTests"/>: a source scan of <c>src/server/**</c>, comments
/// stripped, each column-rule call attributed to the member it is written in (the nearest member declaration at four or eight spaces);
/// the member asks the lock when its text contains <c>EngineEventRegardingLock.RefuseUpdateAsync(</c>. The definitions are not callers.</para>
/// <para><b>Non-vacuity.</b> <see cref="Guarded"/> names the writers that must be found and must ask the lock, and every listed entry must
/// still be found as a caller. <b>Controls:</b> <see cref="Detector_MustFireOnAnUnguardedUpdateCaller_AndMustNotFireOnTheSanctionedShapes"/>.</para>
/// <para><b>Maintenance procedure (when this test fails).</b></para>
/// <list type="number">
/// <item>A new method asks a column rule and not the lock: if it sends an UPDATE of an existing row whose table can be <c>sprk_event</c>,
/// call <c>EngineEventRegardingLock.RefuseUpdateAsync</c> in the same method before the write and render its refusal (409
/// <c>record_update.regarding_locked</c>, 503 <c>record_update.regarding_locked.check_unavailable</c>), then add the method to
/// <see cref="Guarded"/>. Only if it is create-only, never writes a <c>sprk_event</c>, is a predicate whose writer asks the lock, or reads no
/// row (then it asks <c>RefuseLockedColumns</c>), list it with the reason and the ADR. Do not list a method to make the test pass.</item>
/// <item>A listed or guarded entry is no longer found: the method was renamed, moved or no longer asks a column rule. Update the entry.</item>
/// <item>A method asks the lock with the names of the columns only: give it the payload itself (names and values).</item>
/// <item>A method asks the lock and gives no signal after its write: give the lock an <c>EngineEventAcceptedChange</c>, and give that to
/// <c>EngineEventRegardingLock.SignalAfterWrite</c> directly after the write succeeded (not after a refused, failed or unknown one).</item>
/// <item>A guarded method no longer asks the lock: put the call back; <c>EngineEventRegardingLockPathTests</c> says why.</item>
/// </list>
/// <para>Enforced by: this census (ArchTests in CI and the Stop hook) and the behaviour tests (<c>EngineEventRegardingLockPathTests</c>,
/// <c>RecordRepairModeTests.EngineEventLock</c>, <c>WorkProductRecordPersisterTests</c>).</para>
/// </remarks>
public class EngineEventRegardingLockCensusTests
{
    private const string Guard = "EngineEventRegardingLock.RefuseUpdateAsync(";
    private const string ShapeOnly = "EngineEventRegardingLock.RefuseLockedColumns(";
    private const string Signal = "EngineEventRegardingLock.SignalAfterWrite(";
    private const string AcceptedChange = "EngineEventAcceptedChange()";
    private static readonly string[] ColumnRules = ["RefuseAppOnlyWrite", "RefuseFixedAfterCreateColumns"];

    private const string FieldMappingEndpoints = "src/server/api/Sprk.Bff.Api/Api/FieldMappings/FieldMappingEndpoints.cs";
    private const string RecordCreationService = "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.cs";
    private const string RecordCreationMapping = "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Mapping.cs";
    private const string RecordCreationRepair = "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Repair.cs";
    private const string OwnedChildWrite = "src/server/api/Sprk.Bff.Api/Services/Dataverse/OwnedChildWrite.cs";
    private const string ChildRoutes = "src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs";
    private const string UpdateTool = "src/server/api/Sprk.Bff.Api/Services/Records/RecordUpdateService.cs";

    /// <summary>A member of a source file: the repository-relative path (forward slashes) and the member name.</summary>
    internal sealed record Member(string File, string Method)
    {
        public override string ToString() => $"{File} {Method}";
    }

    /// <summary>A column-rule call: its member, the line, and whether the member asks the lock.</summary>
    internal sealed record Caller(Member Member, int Line, bool AsksGuard);

    /// <summary>
    /// A census entry for a caller that need not ask the lock itself. <paramref name="CoveredBy"/>, when set, is the writer that sends
    /// what the entry decides, and it must ask the lock. <paramref name="RequiredCall"/>, when set, must appear in the member's own text
    /// (a writer that reads no row asks the shape-only refusal).
    /// </summary>
    internal sealed record Listed(Member Member, string Reason, string Adr, Member? CoveredBy = null, string? RequiredCall = null);

    /// <summary>The generic update writers: each asks a column rule and the lock, in the same method.</summary>
    private static readonly IReadOnlyList<Member> Guarded = new[]
    {
        // The field-mapping push: PATCHes each existing child row.
        new Member(FieldMappingEndpoints, "ApplyMappingsToChildRecordsAsync"),
        // The playbook Update Record node and the action seam's confirmed proposal.
        new Member("src/server/api/Sprk.Bff.Api/Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs", "UpdateAsync"),
        // A playbook's output mapping.
        new Member("src/server/api/Sprk.Bff.Api/Services/Dataverse/DataverseUpdateHandler.cs", "UpdateAsync"),
        // Repair: PATCHes an existing row of a repaired table, and sprk_event is one.
        new Member(RecordCreationRepair, "RepairAsync"),
        // The ONE re-file core: the browser child routes (event filing included) and the chat update tool.
        new Member(OwnedChildWrite, "RefileAsync"),
    };

    /// <summary>The callers of the re-file core that write an update it answered as no re-file (a type alone): the signal is theirs to give.</summary>
    private static readonly IReadOnlyList<Member> PlainWriters = new[]
    {
        new Member(ChildRoutes, "UpdateAsync"),
        new Member(UpdateTool, "ApplyAsync"),
    };

    /// <summary>The one method that asks the lock and can change no right, family or type: it refuses those columns on every event, and asks for the base date alone.</summary>
    private static readonly Member BaseDateOnly = new("src/server/api/Sprk.Bff.Api/Services/Ai/WorkProductRecordPersister.cs", "PersistAsync");

    private const string RefileCoreReason =
        "covered by the ONE re-file core: every update it sends goes through OwnedChildWrite.RefileAsync, which asks the lock first "
        + "(task 408b notes, per-path coverage).";

    /// <summary>The callers that need not ask the lock, each with its reason and ADR.</summary>
    private static readonly IReadOnlyList<Listed> ListedCallers = new[]
    {
        new Listed(new Member(RecordCreationService, "DecideAsync"),
            "Create-only: it decides the columns of a NEW row, whose origin and type the create sets; the lock is update-side.",
            "ADR-002 (one server-side owner per invariant: the create service owns a new row's columns)"),
        new Listed(new Member(RecordCreationMapping, "DropAppOnlyRefusedRules"),
            "Create-only: it drops mapping rules from the columns of a NEW row and sends nothing.",
            "ADR-002 (the create service is the one owner of a new row's mapped columns)"),
        new Listed(new Member(RecordCreationMapping, "IsCopyInvariantColumn"),
            "A create-only predicate that writes nothing (step 5 of CreateAsync).",
            "ADR-002 (the create service is the one owner of a new row's mapped columns)"),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Services/Ai/DocumentProfileOutputMapper.cs", "BuildFields"),
            "Not an event: it asks the rule for sprk_document only, and builds document profile fields.",
            "ADR-013 (AI output is mapped onto the document by the BFF); ADR-002"),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Services/Communication/EmailDocumentFilingMirror.cs", "WriteDocumentAsync"),
            "Not an event: it asks the rule for sprk_document only, and writes only that document's filing columns.",
            "ADR-002 (one server-side owner per invariant: the communication's re-file owns its email documents' filing)"),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Services/Jobs/Handlers/InvoiceAttachmentClassificationJobHandler.cs", "WriteAsync"),
            "Not an event: it asks the rule for sprk_document only, and writes that document's fixed classification columns.",
            "ADR-002 (one server-side owner per invariant: the job owns a filed attachment's classification); ADR-013"),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Api/FieldMappings/PushRuleSelection.cs", "TypedWriterTargetRefusal"),
            "A predicate that writes nothing: the push's rule selection asks it per rule. The push's writer asks the lock per child row.",
            "ADR-002 (one server-side owner per invariant)",
            CoveredBy: new Member(FieldMappingEndpoints, "ApplyMappingsToChildRecordsAsync")),
        new Listed(new Member(FieldMappingEndpoints, "PushMayWrite"),
            "A predicate that writes nothing: the push preview lists what the push may write. The push's writer asks the lock per child row.",
            "ADR-002 (previews write nothing; the server-side writer owns the rule)",
            CoveredBy: new Member(FieldMappingEndpoints, "ApplyMappingsToChildRecordsAsync")),
        new Listed(new Member(RecordCreationRepair, "DocumentServerOwnedRefusal"),
            "A predicate that writes nothing: Repair's mapping asks it per rule; RepairAsync, which writes the patch, asks the lock on it.",
            "ADR-002 (Repair is the one server-side owner of the repaired columns)",
            CoveredBy: new Member(RecordCreationRepair, "RepairAsync")),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs", "UpdateAsync"),
            "The browser child routes (PATCH /api/v1/events/{id}/filing and the other child filing routes): " + RefileCoreReason,
            "ADR-002 (one re-file core, owner round 28 item 1)",
            CoveredBy: new Member(OwnedChildWrite, "RefileAsync")),
        new Listed(new Member(UpdateTool, "CheckColumns"),
            "The chat update tool's validation writes nothing; its execute sends every update through the re-file core.",
            "ADR-002 (one re-file core)",
            CoveredBy: new Member(OwnedChildWrite, "RefileAsync")),
        new Listed(new Member(UpdateTool, "ApplyAsync"),
            "The chat update tool and the Copilot record tools: " + RefileCoreReason + " A project pair write (FileProjectAsync) never targets an event; a versioned (Copilot) update of one is refused (VersionedUpdateUnsupported).",
            "ADR-002 (one re-file core)",
            CoveredBy: new Member(OwnedChildWrite, "RefileAsync")),
        new Listed(new Member("src/server/api/Sprk.Bff.Api/Services/Ai/WorkProductRecordPersister.cs", "PersistAsync"),
            "A single-field PATCH named by a registry row, as the user: uac-r2 ruling 4 gives it the shape-only refusal of the four locked "
            + "columns on every event, whatever its origin. No registry row targets them (task 408b notes). Task 405h: a base date asks the row "
            + "check too (WorkProductRecordPersisterTests).",
            "ADR-002; ADR-039 (the registry row is configuration)",
            RequiredCall: ShapeOnly),
    };

    [Fact(DisplayName = "408b: every generic update writer that asks a shared column rule also asks the engine-event lock, or is listed")]
    public void EveryGenericUpdateWriter_AsksTheEngineEventLock_OrIsListed()
    {
        var members = new Dictionary<Member, string>();
        var callers = new List<Caller>();
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var lines = SourceScan.ReadLines(file);
            callers.AddRange(FindCallers(relative, lines));
            foreach (var (member, text) in MemberTexts(relative, lines))
                members[member] = members.TryGetValue(member, out var seen) ? seen + "\n" + text : text;
        }

        var problems = Violations(callers, ListedCallers, members).ToList();
        var asked = members.Where(m => FieldsGiven(m.Value).Count > 0).ToList();
        problems.AddRange(asked.SelectMany(m => AskedWithoutValues(m.Key, m.Value)));
        problems.AddRange(asked.Where(m => m.Key != BaseDateOnly).SelectMany(m => WithoutTheSignal(m.Key, m.Value)));
        problems.AddRange(PlainWriters.Where(w => !members.GetValueOrDefault(w, string.Empty).Contains(Signal, StringComparison.Ordinal))
            .Select(w => $"{w}: writes what the re-file core answers as no re-file, and does not call {Signal}."));

        foreach (var expected in Guarded)
        {
            if (!callers.Any(c => c.Member == expected && c.AsksGuard))
                problems.Add($"{expected}: expected to ask a column rule and {Guard} in the same method; the scan lost its signal, the method moved, or the lock call was removed.");
        }

        foreach (var listed in ListedCallers)
        {
            if (!callers.Any(c => c.Member == listed.Member))
                problems.Add($"{listed.Member}: listed, but no longer found asking a column rule. Update or delete the entry (maintenance step 2).");
        }

        Assert.True(problems.Count == 0,
            "An engine or system event's right, family and type are fixed after create (task 408b). A generic writer that asks a shared "
            + $"column rule asks {Guard} in the same method before it writes, or is listed in this file with a reason and an ADR "
            + "(see the maintenance procedure in the file header):\n" + string.Join("\n", problems));

        // Non-vacuity: every guarded writer's ask was read with what it gives, and the work-product persister's base-date ask.
        Assert.Equal(Guarded.Count + 1, asked.Count);

        // Non-vacuity: the census found exactly the callers it names.
        Assert.Equal(Guarded.Count + ListedCallers.Count, callers.Select(c => c.Member).Distinct().Count());
    }

    [Fact(DisplayName = "408b: the census detector fires on an unguarded update caller and on a shape-only entry without its call, and not on the sanctioned shapes")]
    public void Detector_MustFireOnAnUnguardedUpdateCaller_AndMustNotFireOnTheSanctionedShapes()
    {
        const string file = "src/server/api/Sprk.Bff.Api/Services/Seeded/SeededWriter.cs";

        // Must fire: an update method that asks a column rule and writes without asking the lock (a comment does not count).
        var unguarded = Source(
            "    internal async Task UpdateAsync(string table, Guid id, Dictionary<string, object?> payload, CancellationToken ct)",
            "    {",
            "        if (RecordTableRules.RefuseFixedAfterCreateColumns(table, payload.Keys) is { } refusal)",
            "            throw new InvalidOperationException(refusal.Reason);",
            "        // EngineEventRegardingLock.RefuseUpdateAsync( in a comment does not count",
            "        await _entities.UpdateAsync(table, id, payload, ct);",
            "    }",
            "",
            "    internal async Task OtherAsync(IGenericEntityService entities, Guid id, CancellationToken ct)",
            "    {",
            "        await EngineEventRegardingLock.RefuseUpdateAsync(entities, \"sprk_event\", id, [], null, NullLogger.Instance, ct);",
            "    }");
        var fired = Violations(FindCallers(file, unguarded), Array.Empty<Listed>(), Texts(file, unguarded)).ToList();
        Assert.Single(fired);
        Assert.Contains("UpdateAsync", fired[0], StringComparison.Ordinal);

        // Must fire: the other column rule is a signal too.
        var appOnly = Source(
            "    internal async Task WriteAsync(string table, Guid id, Dictionary<string, object?> payload, CancellationToken ct)",
            "    {",
            "        if (InheritedAccessPermission.RefuseAppOnlyWrite(table, payload.Keys) is { } refusal)",
            "            throw new InvalidOperationException(refusal.Reason);",
            "        await _entities.UpdateAsync(table, id, payload, ct);",
            "    }");
        Assert.Single(Violations(FindCallers(file, appOnly), Array.Empty<Listed>(), Texts(file, appOnly)));

        // Must fire: a listed predicate whose writer does not ask the lock.
        var predicate = Source(
            "    internal static bool MayWrite(string table, string column) =>",
            "        InheritedAccessPermission.RefuseAppOnlyWrite(table, [column]) is null;",
            "",
            "    internal async Task WriteAsync(string table, Guid id, CancellationToken ct)",
            "    {",
            "        await _entities.UpdateAsync(table, id, new(), ct);",
            "    }");
        var listedPredicate = new Listed(new Member(file, "MayWrite"), "seeded", "ADR-002", CoveredBy: new Member(file, "WriteAsync"));
        var uncovered = Violations(FindCallers(file, predicate), new[] { listedPredicate }, Texts(file, predicate)).ToList();
        Assert.Single(uncovered);
        Assert.Contains("WriteAsync", uncovered[0], StringComparison.Ordinal);

        // Must fire: a listed shape-only writer that lost its shape-only call.
        var shapeLost = Source(
            "    internal async Task PersistAsync(string table, string field, CancellationToken ct)",
            "    {",
            "        if (RecordTableRules.RefuseFixedAfterCreateColumns(table, [field]) is { } refusal)",
            "            throw new InvalidOperationException(refusal.Reason);",
            "        await _user.PatchAsync(table, field, ct);",
            "    }");
        var listedShape = new Listed(new Member(file, "PersistAsync"), "seeded", "ADR-002", RequiredCall: ShapeOnly);
        Assert.Single(Violations(FindCallers(file, shapeLost), new[] { listedShape }, Texts(file, shapeLost)));

        // Must not fire: the same shape-only writer asking the shape-only refusal.
        var shapeKept = Source(
            "    internal async Task PersistAsync(string table, string field, CancellationToken ct)",
            "    {",
            "        if (RecordTableRules.RefuseFixedAfterCreateColumns(table, [field]) is { } refusal)",
            "            throw new InvalidOperationException(refusal.Reason);",
            "        if (EngineEventRegardingLock.RefuseLockedColumns(table, [field]) is { } locked)",
            "            throw new InvalidOperationException(locked.Reason);",
            "        await _user.PatchAsync(table, field, ct);",
            "    }");
        Assert.Empty(Violations(FindCallers(file, shapeKept), new[] { listedShape }, Texts(file, shapeKept)));

        // Must not fire: an update method asking the lock before it writes.
        var guarded = Source(
            "    internal async Task UpdateAsync(string table, Guid id, Dictionary<string, object?> payload, CancellationToken ct)",
            "    {",
            "        if (RecordTableRules.RefuseFixedAfterCreateColumns(table, payload.Keys) is { } refusal)",
            "            throw new InvalidOperationException(refusal.Reason);",
            "        if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(",
            "                _entities, table, id, payload, null, _logger, ct) is { } lockRefusal)",
            "            throw EngineEventRegardingLock.UpdateRefused(table, lockRefusal);",
            "        await _entities.UpdateAsync(table, id, payload, ct);",
            "    }");
        var guardedCallers = FindCallers(file, guarded);
        Assert.Single(guardedCallers);
        Assert.True(guardedCallers[0].AsksGuard);
        Assert.Empty(Violations(guardedCallers, Array.Empty<Listed>(), Texts(file, guarded)));

        Assert.Empty(Texts(file, guarded).SelectMany(m => AskedWithoutValues(m.Key, m.Value)));

        // Must fire (task 405ag): the same method giving the lock the column names without the values, in each form.
        foreach (var names in new[] { "payload.Keys", "item.Columns", "payload.Keys.Select(k => KeyValuePair.Create(k, (object?)null))" })
        {
            var namesOnly = guarded.Select(line => line.Replace("id, payload, null,", $"id, {names}, null,", StringComparison.Ordinal)).ToArray();
            Assert.Contains("UpdateAsync", Assert.Single(Texts(file, namesOnly).SelectMany(m => AskedWithoutValues(m.Key, m.Value))), StringComparison.Ordinal);
        }

        // Must fire (task 405ag): the same method, which gives no signal after its write; giving one of the two halves alone is none either.
        Assert.Single(Texts(file, guarded).SelectMany(m => WithoutTheSignal(m.Key, m.Value)));
        var signals = guarded.Select(line => line
            .Replace("null, _logger, ct)", "null, _logger, ct, accepted: accepted)", StringComparison.Ordinal)
            .Replace("payload, ct);", "payload, ct); EngineEventRegardingLock.SignalAfterWrite(accepted, _logger);", StringComparison.Ordinal)).ToList();
        Assert.Single(Texts(file, signals).SelectMany(m => WithoutTheSignal(m.Key, m.Value)));

        // Must not fire: it hands the accepted change over after the write.
        signals.Insert(4, "        var accepted = new EngineEventAcceptedChange();");
        Assert.Empty(Texts(file, signals).SelectMany(m => WithoutTheSignal(m.Key, m.Value)));

        // Must not fire: the definitions of the column rules themselves.
        var definitions = Source(
            "    internal static RecordOwnerResolution? RefuseAppOnlyWrite(",
            "        string? table, IEnumerable<string> keys, WriteIdentity identity = WriteIdentity.AppOnly)",
            "    {",
            "        return null;",
            "    }",
            "",
            "    internal static RecordOwnerResolution? RefuseFixedAfterCreateColumns(string? table, IEnumerable<string> keys)",
            "    {",
            "        return null;",
            "    }");
        Assert.Empty(FindCallers(file, definitions));
    }

    /// <summary>Seeded source for the controls, in a file-scoped namespace as the BFF's files are.</summary>
    private static string[] Source(params string[] lines) => new[] { "namespace Seeded;", string.Empty }.Concat(lines).ToArray();

    private static IReadOnlyDictionary<Member, string> Texts(string file, IReadOnlyList<string> lines) =>
        MemberTexts(file, lines).ToDictionary(m => m.Member, m => m.Text);

    // A member declaration, as PrivateMessageWriteGuardCensusTests reads one.
    private static readonly Regex MemberDeclaration = new(
        @"^(?<indent> +)(?:(?:public|internal|private|protected|static|async|override|sealed|virtual|new|partial|extern|unsafe)\s+)+[^=;]*?\b(?<name>\w+)\s*(?:<[^=;]*?>)?\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex FileScopedNamespace = new(@"^namespace\s+[\w.]+\s*;", RegexOptions.Compiled);

    private static readonly Regex ColumnRuleCall = new(@"\b(?:" + string.Join("|", ColumnRules) + @")\s*\(", RegexOptions.Compiled);

    /// <summary>The member declarations of a file (see <see cref="PrivateMessageWriteGuardCensusTests"/> for the limits).</summary>
    private static List<(string Name, int Start, int End)> Members(IReadOnlyList<string> code)
    {
        var memberIndent = code.Any(l => FileScopedNamespace.IsMatch(l)) ? 4 : 8;
        var starts = new List<(string Name, int Start)>();
        for (var i = 0; i < code.Count; i++)
        {
            var match = MemberDeclaration.Match(code[i]);
            if (match.Success && match.Groups["indent"].Length == memberIndent)
                starts.Add((match.Groups["name"].Value, i));
        }

        var members = new List<(string Name, int Start, int End)>();
        for (var m = 0; m < starts.Count; m++)
            members.Add((starts[m].Name, starts[m].Start, m + 1 < starts.Count ? starts[m + 1].Start : code.Count));

        return members;
    }

    private static string[] CodeLines(IReadOnlyList<string> lines) => lines.Select(SourceScan.StripLineComment).ToArray();

    /// <summary>Every member of a file and its comment-stripped text.</summary>
    internal static IEnumerable<(Member Member, string Text)> MemberTexts(string relativePath, IReadOnlyList<string> lines)
    {
        var code = CodeLines(lines);
        foreach (var (name, start, end) in Members(code))
            yield return (new Member(relativePath, name), string.Join("\n", code[start..end]));
    }

    /// <summary>Every column-rule call in a file, attributed to its member; a rule's own definition is not a call.</summary>
    internal static IReadOnlyList<Caller> FindCallers(string relativePath, IReadOnlyList<string> lines)
    {
        var code = CodeLines(lines);
        var members = Members(code);
        var callers = new List<Caller>();
        for (var i = 0; i < code.Length; i++)
        {
            if (!ColumnRuleCall.IsMatch(code[i]))
                continue;

            var owner = members.LastOrDefault(m => m.Start <= i && i < m.End);
            if (owner.Name is null)
            {
                callers.Add(new Caller(new Member(relativePath, $"(unattributed, line {i + 1})"), i + 1, AsksGuard: false));
                continue;
            }

            // The declaration line of a rule itself is its definition, not a call.
            if (ColumnRules.Contains(owner.Name) && owner.Start == i)
                continue;

            var text = string.Join("\n", code[owner.Start..owner.End]);
            callers.Add(new Caller(new Member(relativePath, owner.Name), i + 1, text.Contains(Guard, StringComparison.Ordinal)));
        }

        return callers;
    }

    private static readonly Regex NamesOnly = new(@"\.(?:Keys|Columns)\b", RegexOptions.Compiled);

    /// <summary>Task 405ag: a member that gives the lock the names of the columns it writes without their values.</summary>
    internal static IEnumerable<string> AskedWithoutValues(Member member, string text) =>
        FieldsGiven(text).Where(fields => NamesOnly.IsMatch(fields)).Select(fields => $"{member}: asks {Guard} with the column names only ({fields}).");

    /// <summary>Task 405ag: a member that asks the lock and does not hand the change it let through over after the write.</summary>
    internal static IEnumerable<string> WithoutTheSignal(Member member, string text) =>
        text.Contains(Guard, StringComparison.Ordinal)
        && !(text.Contains(AcceptedChange, StringComparison.Ordinal) && text.Contains(Signal, StringComparison.Ordinal))
            ? [$"{member}: asks {Guard} and does not give its accepted change to {Signal} after the write."]
            : [];

    /// <summary>What each ask of the lock in a member gives as the update's fields: the fourth argument of the call.</summary>
    private static List<string> FieldsGiven(string text)
    {
        var given = new List<string>();
        for (var at = text.IndexOf(Guard, StringComparison.Ordinal); at >= 0; at = text.IndexOf(Guard, at + 1, StringComparison.Ordinal))
        {
            var arguments = new List<string> { string.Empty };
            var depth = 1;
            for (var i = at + Guard.Length; i < text.Length && depth > 0; i++)
            {
                depth += text[i] switch { '(' or '[' or '{' => 1, ')' or ']' or '}' => -1, _ => 0 };
                if (depth == 1 && text[i] == ',')
                    arguments.Add(string.Empty);
                else if (depth > 0)
                    arguments[^1] += text[i];
            }

            given.Add(arguments.Count > 3 ? arguments[3].Trim() : "(too few arguments).Keys");
        }

        return given;
    }

    /// <summary>
    /// The census rule: a caller that does not ask the lock is a problem unless listed; a listed predicate's writer must ask it; a listed
    /// shape-only writer must make its required call.
    /// </summary>
    internal static IEnumerable<string> Violations(
        IEnumerable<Caller> callers, IReadOnlyList<Listed> listed, IReadOnlyDictionary<Member, string> memberTexts)
    {
        foreach (var caller in callers.Where(c => !c.AsksGuard).GroupBy(c => c.Member))
        {
            var entry = listed.FirstOrDefault(l => l.Member == caller.Key);
            if (entry is null)
            {
                yield return $"{caller.Key} (line {caller.First().Line}): asks a column rule but not {Guard}, and is not listed as create-only, "
                             + "not an event, a predicate whose writer asks the lock, or a shape-only writer.";
                continue;
            }

            if (entry.CoveredBy is { } writer
                && !(memberTexts.TryGetValue(writer, out var writerText) && writerText.Contains(Guard, StringComparison.Ordinal)))
                yield return $"{caller.Key}: listed as covered by {writer}, but {writer} does not ask {Guard}.";

            if (entry.RequiredCall is { } required
                && !(memberTexts.TryGetValue(caller.Key, out var ownText) && ownText.Contains(required, StringComparison.Ordinal)))
                yield return $"{caller.Key}: listed as a shape-only writer, but it does not call {required}.";
        }
    }
}
