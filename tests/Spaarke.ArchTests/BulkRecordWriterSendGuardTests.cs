using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 014 (invariant registry contract rev. 4.1 §2.8) — the onboarding bulk writer sends a chunk
/// only after the invariant registry has run on it.
/// </summary>
/// <remarks>
/// <para>The writer's table is the request's, so the child-create census and the task 061 registry scan cannot see its creates
/// (a computed table; <c>RecordOwnerAssignmentCensusTests.EveryComputedTableCreateIsInANamedFile</c>). What keeps the writer
/// honest is this guard plus its <c>OwnerSeam</c> entry: (1) every Dataverse write call — every <c>_entities.*</c> call but a
/// <c>Retrieve*</c> / <c>Get*</c> read, and every bulk or write message name on any receiver — sits in a member that takes a
/// <c>RegistryClearedChunk</c>; (2) a <c>RegistryClearedChunk</c> is constructed exactly once, in the member that calls the
/// registry's <c>EvaluateAsync(</c>, after that call; (3) every <c>Entity</c> construction (<c>new Entity(…)</c> with one or two
/// arguments, <c>new Entity { … }</c>, a target-typed <c>Entity t = new(…)</c> or a target-typed return from a member returning
/// <c>Entity</c>) sits in <c>BuildCreateTarget</c> (the owner seam) or <c>BuildUpdateTarget</c> (never sets the owner); (3b) the Don't
/// Monitor column is named in <c>CreateTargetOf</c> alone, which only a create sends, and in <c>DontMonitorStamp.cs</c> only in
/// <c>Names</c> and <c>IsHeldBy</c>, which set nothing (data-onboarding task 044); (4) the
/// real file holds at least three sends, so a renamed client cannot empty the scan. Members are found with or without an access
/// modifier (uac-r2 review round 1).</para>
/// <para>Since uac-r2 review round 1 the token is also a COMPILER rule: its constructor is private and its one static factory,
/// <c>AfterRegistryAsync</c>, calls the registry before it constructs one. The scan stays, so moving the construction or the
/// call fails here too.</para>
/// <para>Known limits: the guard proves a send method HOLDS a cleared chunk, not that the rows it sends are that chunk's rows. The
/// send methods take the rows from the chunk's plan; a regression that sends other rows would be a unit-test failure
/// (BulkRecordWriterTests asserts what the registry saw against what was sent), not a guard failure. A target-typed construction
/// passed straight as an argument (<c>list.Add(new(chunk))</c>, <c>rows.Add(new(table))</c>) is not seen; a variable or a return
/// of the token or <c>Entity</c> type is. A member declared on a line that does not start it (two members on one line) is seen
/// only as part of the earlier member.</para>
/// </remarks>
public class BulkRecordWriterSendGuardTests
{
    private const string WriterFile = "BulkRecordWriter.cs";

    [Fact(DisplayName = "Task 014: every bulk send in the onboarding writer is reached only after the registry ran on the chunk")]
    public void EveryBulkSendFollowsTheRegistry()
    {
        var path = SourceScan.ServerSourceFiles().Single(f => Path.GetFileName(f) == WriterFile);
        var code = SourceScan.CodeText(File.ReadAllLines(path));
        var problems = SendGuardProblems(code);

        Assert.True(problems.Count == 0,
            "The onboarding bulk writer can reach a Dataverse write without the invariant registry having run on the chunk "
            + "(invariant registry contract §2.8). Every send method must take a RegistryClearedChunk, and only the registry step "
            + "may create one, after its _registry.EvaluateAsync call:\n  " + string.Join("\n  ", problems));

        // (d) A renamed client or a moved send must not leave the scan with nothing to check (CreateMultiple, and the two
        // ExecuteMultiple sends: Create row by row and Update).
        var sends = Send.Matches(code).Count;
        Assert.True(sends >= 3, $"The send guard found {sends} sends in {WriterFile}; expected at least 3. Update the Send pattern.");
    }

    [Fact(DisplayName = "Task 015: only the bulk writer and the onboarding validation ask for a table's admission, and each refuses every other answer")]
    public void OnlyTheWriterReadsATablesAdmission()
    {
        // The writer's own test covers every RecordTableAdmission value. A second consumer must treat every answer but Admitted as
        // "do not write" and have the same test before it is added here. InvariantCheck.cs (onboarding validation) writes nothing: a table
        // with any other answer blocks the batch (InvariantCheckTests.EveryAnswerButAdmitted_BlocksTheTable).
        var callers = SourceScan.ServerSourceFiles()
            .Where(f => AdmissionCall.IsMatch(SourceScan.CodeText(File.ReadAllLines(f))))
            .Select(f => Path.GetFileName(f)!)
            .ToList();

        Assert.Equal([WriterFile, "InvariantCheck.cs"], callers.Order(StringComparer.Ordinal));

        Assert.Matches(AdmissionCall, "if (_registry.GetTableAdmission(table) == x)");                         // must fire
        Assert.DoesNotMatch(AdmissionCall, "public RecordTableAdmission GetTableAdmission(string table)");     // must not fire
    }

    [Fact(DisplayName = "Onboarding 044: the writer names the Don't Monitor column only in CreateTargetOf, and only its create sends call that")]
    public void OnlyACreateCarriesTheStamp()
    {
        var files = SourceScan.ServerSourceFiles().ToDictionary(f => SourceScan.Relative(f).Replace('\\', '/'), StringComparer.Ordinal);
        string Code(string file) => SourceScan.CodeText(File.ReadAllLines(files["src/server/shared/Spaarke.Dataverse/Bulk/" + file]));

        Assert.Empty(StampProblems(Code(WriterFile)));
        Assert.Empty(StampHelperProblems(Code("DontMonitorStamp.cs")));
    }

    [Fact(DisplayName = "Onboarding 044: stamp rule controls — the stamp in a create passes; in an update, an upsert or a shared helper it fires")]
    public void StampControls()
    {
        Assert.Empty(StampProblems(WellFormed));                                                              // must not fire

        // Must fire: the Update builder sets the column, by constant or by name.
        const string UpdateTarget = "        var target = new Entity(row.Table, row.Id) { RowVersion = row.Version };\n";
        foreach (var set in new[]
                 {
                     "target[RecordColumnSets.MonitoringFlagColumn] = true;", "target[\"sprk_dontmonitor\"] = true;",
                     "target.Attributes.Add(\"Sprk_DontMonitor\", true);", "target[RecordColumnSets.MonitoringFlagOnly.First()] = true;",
                 })
        {
            Assert.Contains(StampProblems(WellFormed.Replace(UpdateTarget, UpdateTarget + "        " + set + "\n")), p => p.Contains("BuildUpdateTarget"));
        }

        // Must fire: the owner seam sets it. What the registry judges is built there.
        Assert.Contains(StampProblems(WellFormed.Replace(
                "        var target = new Entity(row.Table);\n", "        var target = new Entity(row.Table) { [RecordColumnSets.MonitoringFlagColumn] = true };\n")),
            p => p.Contains("BuildCreateTarget"));

        // Must fire: an upsert target, and a helper that any send could call.
        Assert.Contains(StampProblems(WellFormed.Replace(
                "        await _entities.CreateMultipleAsync(rows, ct);",
                "        rows[0][RecordColumnSets.MonitoringFlagColumn] = true;\n        await _entities.UpsertMultipleAsync(rows, ct);")),
            p => p.Contains("in SendAsync"));
        Assert.Contains(StampProblems(WellFormed.Replace(
                "    private static Entity? BuildCreateTarget(Row row)",
                "    private static void Stamp(Entity target) => target[RecordColumnSets.MonitoringFlagColumn] = true;\n    private static Entity? BuildCreateTarget(Row row)")),
            p => p.Contains("in Stamp"));

        // Must fire: an update sends the stamped target, and a writer that no longer sets the column.
        Assert.Contains(StampProblems(WellFormed.Replace("new UpdateRequest { Target = r }", "new UpdateRequest { Target = CreateTargetOf(run, r) }")),
            p => p.Contains("CreateTargetOf") && p.Contains("UpdateRequest"));
        Assert.Contains(StampProblems(WellFormed.Replace("RecordColumnSets.MonitoringFlagColumn", "RecordColumnSets.Other")), p => p.Contains("nothing sets"));

        // Must fire: a field that stands right after CreateTargetOf and gives the column another name.
        Assert.Contains(StampProblems(WellFormed.Replace(
                "    private static Entity BuildUpdateTarget(Row row)",
                "    private const string Flag = RecordColumnSets.MonitoringFlagColumn;\n    private static Entity BuildUpdateTarget(Row row)")),
            p => p.Contains("in <no member>"));

        // The helper file: a set fires, a read does not.
        Assert.Matches(StampSet, "target[RecordColumnSets.MonitoringFlagColumn] = true;");
        Assert.Matches(StampSet, "target.Attributes.Add(RecordColumnSets.MonitoringFlagColumn, true);");
        Assert.DoesNotMatch(StampSet, "stored.Attributes.TryGetValue(RecordColumnSets.MonitoringFlagColumn, out var flag)");
        Assert.DoesNotMatch(StampSet, "stored[RecordColumnSets.MonitoringFlagColumn] == x");

        Assert.Empty(StampHelperProblems(WellFormedHelper));                                                   // must not fire
        const string Anchor = "    internal static bool IsHeldBy(";
        foreach (var (member, where) in new[]
                 {
                     ("    private const string Flag = RecordColumnSets.MonitoringFlagColumn;\n    internal static void Stamp(Entity target) => target[Flag] = true;\n", "<no member>"),
                     ("    private const string Flag = \"sprk_dontmonitor\";\n    internal static void Stamp(Entity target) => target[Flag] = true;\n", "<no member>"),
                     ("    private static readonly string Flag = RecordColumnSets.MonitoringFlagOnly.First();\n", "<no member>"),
                     ("    internal static string Column() => RecordColumnSets.MonitoringFlagColumn;\n", "Column"),
                     ("    internal static void Stamp(Entity target) { var flag = RecordColumnSets.MonitoringFlagColumn; target[flag] = true; }\n", "Stamp"),
                 })
        {
            Assert.Contains(StampHelperProblems(WellFormedHelper.Replace(Anchor, member + Anchor)), p => p.Contains("in " + where));
            Assert.Contains(StampHelperProblems(WellFormedHelper.Replace("    /*last*/\n", member)), p => p.Contains("in " + where)); // after the last member too
        }

        Assert.Contains(StampHelperProblems(WellFormedHelper.Replace("        flag is true;", "        (target[RecordColumnSets.MonitoringFlagColumn] = true) is true;")),
            p => p.Contains("is set"));
        Assert.Contains(StampHelperProblems(WellFormedHelper.Replace("IsHeldBy", "Holds")), p => p.Contains("in Holds"));
    }

    /// <summary>
    /// A record that carries a batch's id is taken as that batch's own create (<c>OwnCreateFound</c>), so nothing but a create of the writer may
    /// put the id on a record.
    /// </summary>
    [Fact(DisplayName = "Onboarding 037: only a create of the bulk writer puts a batch's id on a record")]
    public void OnlyACreateCarriesTheBatchId()
    {
        var setters = SourceScan.ServerSourceFiles()
            .SelectMany(f => BatchIdSet.Matches(SourceScan.CodeText(File.ReadAllLines(f))).Select(_ => Path.GetFileName(f)!));
        Assert.Equal(KeyedByTheTable.Keys.Append(WriterFile).Order(StringComparer.Ordinal), setters.Order(StringComparer.Ordinal));

        var writer = SourceScan.CodeText(File.ReadAllLines(SourceScan.ServerSourceFiles().Single(f => Path.GetFileName(f) == WriterFile)));
        Assert.Matches(BatchIdOnACreate, writer);

        foreach (var set in new[]                                                                               // must fire
                 {
                     "target.Attributes[LandingColumns.ImportBatch] = new EntityReference(table, id);",
                     "[MigrationGuard.ImportBatchColumn] = batch,", "row[\"sprk_importbatch\"] = batch;",
                     "target.Attributes.Add(LandingColumns.ImportBatch, batch);", "KeyValuePair.Create(\"sprk_importbatch\", (object)batch)",
                     "KeyValuePair.Create<string, object>(LandingColumns.ImportBatch, batch)",
                     "new Dictionary<string, object?> { { LandingColumns.ImportBatch, batch } }", "{ { \"sprk_name\", name }, { \"sprk_importbatch\", batch } }",
                     "[\"sprk_importbatch@odata.bind\"] = batch,", "body[\"sprk_ImportBatch@odata.bind\"] = \"/sprk_importbatches(1)\";",
                     "body[$\"{LandingColumns.ImportBatch}@odata.bind\"] = bind;", "body[MigrationGuard.ImportBatchColumn + \"@odata.bind\"] = bind;",
                     "{ { \"sprk_importbatch@odata.bind\", \"/sprk_importbatches(1)\" } }", "body.Add(\"sprk_importbatch@odata.bind\", bind);",
                     "[SignalGuardTerms.BatchColumn] = batch,", "row[BatchColumn] = batch;", "row[ImportBatchColumn] = batch;",
                     "row.Attributes[SignalGuardTerms.BatchColumn] = batch;", "row.Attributes.Add(SignalGuardTerms.BatchColumn, batch);",
                     "row[LandingColumns.ImportBatchTable] = batch;", "row[StoredFileSchema.ImportBatchTable] = batch;",
                     "row[ImportBatchStore.EntityName] = batch;", "row[RecordOwnershipResolver.ImportBatchEntity] = batch;",
                     "row[DecisionRecordWriter.ImportBatchSubjectEntity] = batch;",
                     "target[LandingColumns.ImportBatch] ??= batch;", "body[\"sprk_importbatch@odata.bind\"] ??= bind;",
                 })
        {
            Assert.Matches(BatchIdSet, set);
        }

        foreach (var other in new[]                                                                             // must not fire
                 {
                     "stored[LandingColumns.ImportBatch] == x", "[\"sprk_importbatch\"] = \"sprk_name\",",
                     "[ImportBatchStageRuns.BatchColumn] = new EntityReference(table, id),", "[IpLanding.ImportBatchColumn] = batch,",
                     "stored.GetAttributeValue<EntityReference>(LandingColumns.ImportBatch)?.Id == id",
                     "new[] { LandingColumns.ImportBatch, LandingColumns.SourceSystem }", "string[] columns = { \"sprk_importbatch\", \"sprk_name\" };",
                     "{ { \"sprk_importbatch\", \"sprk_name\" }, }", "[ImportBatchColumn, EventSourceColumn],",
                     "stored[SignalGuardTerms.BatchColumn] == x", "body[\"sprk_importbatch@odata.bind\"] == x", "stored[LandingColumns.ImportBatch] ?? x",
                     "{ { ImportBatchStageRuns.BatchColumn, batch } }", "{ { IpLanding.ImportBatchColumn, batch } }",
                     "row[\"sprk_regardingimportbatch@odata.bind\"] = batch;", "[ApExportService.BatchLookup] = batch,", "names[id] = LandingColumns.ImportBatch;",
                 })
        {
            Assert.DoesNotMatch(BatchIdSet, other);
        }

        Assert.DoesNotMatch(BatchIdOnACreate, "if (run.StampSource) { target.Attributes[LandingColumns.ImportBatch] = batch; }");
        Assert.DoesNotMatch(BatchIdOnACreate, "if (row.Stored is null) { } target.Attributes[LandingColumns.ImportBatch] = batch;");
    }

    /// <summary>The files where the name is a key and no record is: an index by the name of the import batch's own table, which the column shares.</summary>
    private static readonly IReadOnlyDictionary<string, string> KeyedByTheTable = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ParentLineage.cs"] = "a dictionary of column names per table, here those of the table sprk_importbatch",
    };

    /// <summary>The names of the column in the server's code: its constants, those of the table it points to (the same text), and the text. The
    /// stage runs' own column (<c>ImportBatchStageRuns.BatchColumn</c>) is of no record of a load, and the IP tables' is <c>IpLanding</c>'s.</summary>
    private const string BatchIdName =
        @"(?:\bLandingColumns\s*\.\s*ImportBatch\b|(?<!\bIpLanding\.)\bImportBatchColumn\b|(?<!\bImportBatchStageRuns\.)\bBatchColumn\b"
        + @"|\bImportBatch(?:Table|Entity|SubjectEntity)\b|\bImportBatchStore\s*\.\s*EntityName\b|""(?i:sprk_importbatch)"")";

    /// <summary>The key that sets the lookup in a Web API body.</summary>
    private const string BatchIdBind =
        @"(?:""(?i:sprk_importbatch)@odata\.bind""|\$""\{\s*(?:\w+\.)*" + BatchIdName + @"\s*\}@odata\.bind""|" + BatchIdName + @"\s*\+\s*""@odata\.bind"")";

    /// <summary>The column as an index that is assigned (also by <c>??=</c>), as the key of a pair in a collection initializer, or as an argument of
    /// a member that sets one. A text as its value is another name, not an id; for the bind key it is one.</summary>
    private static readonly Regex BatchIdSet = new(
        BatchIdName + @"\s*\]\s*(?:\?\?)?=(?![=>])(?!\s*"")|" + BatchIdBind + @"\s*\]\s*(?:\?\?)?=(?![=>])"
        + @"|(?<=[{,]\s*)\{\s*(?:\w+\.)*(?:" + BatchIdBind + @"\s*,|" + BatchIdName + @"\s*,(?!\s*""))"
        + @"|\b(?:Add|TryAdd|SetAttributeValue|KeyValuePair(?:\.Create)?(?:\s*<[^()]*>)?)\s*\(\s*(?:\w+\.)*(?:" + BatchIdBind + "|" + BatchIdName + ")",
        RegexOptions.Compiled);

    /// <summary>The writer's assignment, first in the block of a row that has no stored record.</summary>
    private static readonly Regex BatchIdOnACreate = new(
        @"if\s*\(\s*row\.Stored is null\s*\)\s*\{\s*target\.Attributes\[LandingColumns\.ImportBatch\]\s*=", RegexOptions.Compiled);

    private const string WellFormedHelper =
        "public static class Helper\n"
        + "{\n"
        + "    public static bool Names(string column) =>\n"
        + "        string.Equals(Normalize(column).Trim(), RecordColumnSets.MonitoringFlagColumn, StringComparison.Ordinal);\n"
        + "    internal static bool IsHeldBy(Entity stored, StoredColumns read) =>\n"
        + "        read.Includes(RecordColumnSets.MonitoringFlagColumn)\n"
        + "        && stored.Attributes.TryGetValue(RecordColumnSets.MonitoringFlagColumn, out var flag) &&\n"
        + "        flag is true;\n"
        + "    /*last*/\n"
        + "}\n";

    /// <summary>What is wrong with the writer's helper file: the column outside the two members that read it, or set in one of them.</summary>
    private static List<string> StampHelperProblems(string code)
    {
        var members = Members(code);
        string MemberAt(int index) => members.LastOrDefault(m => m.Start <= index && index < EndOfBody(code, m))?.Name ?? "<no member>";
        return StampName.Matches(code).Where(m => MemberAt(m.Index) is not ("Names" or "IsHeldBy"))
            .Select(m => $"the Don't Monitor column in {MemberAt(m.Index)} (line {SourceScan.LineOf(code, m.Index)}); only Names and IsHeldBy may name it")
            .Concat(StampSet.Matches(code).Select(m => $"the Don't Monitor column is set (line {SourceScan.LineOf(code, m.Index)})"))
            .ToList();
    }

    private const string FlagName = @"(?:\bMonitoringFlag(?:Column|Only)\b|sprk_dontmonitor)";

    private static readonly Regex StampName = new(FlagName, RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The column as an index that is assigned, or as an argument of a member that sets one.</summary>
    private static readonly Regex StampSet = new(
        FlagName + @"[^\];]*\]\s*=(?!=)|\b(?:Add|TryAdd|SetAttributeValue|KeyValuePair(?:<[^>]*>)?)\s*\([^;)]*" + FlagName,
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CreateTargetCall = new(@"\bCreateTargetOf\s*\(\s*(?!RunContext\b)", RegexOptions.Compiled);

    /// <summary>The two shapes that send what <c>CreateTargetOf</c> built: the whole of a CreateMultiple, and a CreateRequest.</summary>
    private static readonly Regex CreateTargetSent = new(
        @"(?:\bCreateMultipleAsync\s*\([^;=]*=>\s*|\bCreateRequest\s*\{\s*Target\s*=\s*)$", RegexOptions.Compiled);

    private static List<string> StampProblems(string code)
    {
        var members = Members(code);
        string MemberAt(int index) => members.LastOrDefault(m => m.Start <= index && index < EndOfBody(code, m))?.Name ?? "<no member>";
        var named = StampName.Matches(code);
        var problems = named.Where(m => MemberAt(m.Index) != "CreateTargetOf")
            .Select(m => $"the Don't Monitor column in {MemberAt(m.Index)} (line {SourceScan.LineOf(code, m.Index)}); only CreateTargetOf sets it, and nothing else names it")
            .ToList();
        if (named.Count == problems.Count)
            problems.Add("nothing sets the Don't Monitor column in CreateTargetOf; the rule would check nothing");

        foreach (Match call in CreateTargetCall.Matches(code))
        {
            var before = code[code.LastIndexOfAny([';', '{', '}'], code.LastIndexOfAny([';', '{', '}'], call.Index - 1) - 1)..call.Index];
            if (!CreateTargetSent.IsMatch(before))
                problems.Add($"a CreateTargetOf call in {MemberAt(call.Index)} (line {SourceScan.LineOf(code, call.Index)}) that is no target of a create, such as one of an UpdateRequest");
        }

        return problems;
    }

    private static readonly Regex AdmissionCall = new(@"\.\s*GetTableAdmission\s*\(", RegexOptions.Compiled);

    [Fact(DisplayName = "Task 014: send guard controls — a well-formed writer passes; each bypass fires")]
    public void SendGuardControls()
    {
        Assert.Empty(SendGuardProblems(WellFormed));                                                          // must not fire

        // Must fire: a send in a member that holds no cleared chunk.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "private async Task SendAsync(RegistryClearedChunk cleared, List<Entity> rows)",
                "private async Task SendAsync(ChunkPlan chunk, List<Entity> rows)")),
            p => p.Contains("CreateMultipleAsync") && p.Contains("SendAsync"));

        // Must fire: the token built before the registry call.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n        return new RegistryClearedChunk(chunk);",
                "        var token = new RegistryClearedChunk(chunk);\n        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n        return token;")),
            p => p.Contains("before"));

        // Must fire: the token built in a member that does not call the registry.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "    private static Entity? BuildCreateTarget(Row row)",
                "    private RegistryClearedChunk Skip(ChunkPlan chunk) { return new RegistryClearedChunk(chunk); }\n    private static Entity? BuildCreateTarget(Row row)")),
            p => p.Contains("Skip"));

        // Must fire: a target-typed construction anywhere.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "    private static Entity? BuildCreateTarget(Row row)",
                "    private RegistryClearedChunk Skip(ChunkPlan chunk) => new(chunk);\n    private static Entity? BuildCreateTarget(Row row)")),
            p => p.Contains("target-typed"));

        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        return new RegistryClearedChunk(chunk);",
                "        RegistryClearedChunk token = new(chunk);\n        return token;")),
            p => p.Contains("target-typed"));

        // Must fire: a Create target built outside the owner seam.
        Assert.Contains(SendGuardProblems(WellFormed.Replace(
                "        await _entities.CreateMultipleAsync(rows, ct);",
                "        rows.Add(new Entity(table));\n        await _entities.CreateMultipleAsync(rows, ct);")),
            p => p.Contains("BuildCreateTarget"));

        // Must fire: an upsert or an ExecuteMultiple in a member with no token.
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private Task Other(List<Entity> rows) => _entities.UpsertMultipleAsync(rows, ct);"),
            p => p.Contains("UpsertMultipleAsync"));
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private Task Other(List<OrganizationRequest> r) => _entities.ExecuteMultipleContinueOnErrorAsync(r, ct);"),
            p => p.Contains("ExecuteMultipleContinueOnErrorAsync"));

        // uac-r2 review round 1 (a). Must fire: every _entities call but a Retrieve*/Get* read, in a member with no token.
        foreach (var call in new[]
                 {
                     "CreateAsync", "UpdateAsync", "UpsertAsync", "DeleteAsync", "AssociateAsync", "ExecuteTransactionAsync",
                     "BulkUpdateAsync", "BulkUpdateIfRowVersionsMatchAsync", "UpdateIfRowVersionMatchesAsync", "UpdateMultipleAsync",
                 })
        {
            Assert.Contains(SendGuardProblems(WellFormed + $"\n    private Task Other(Entity e) => _entities.{call}(e, ct);"),
                p => p.StartsWith(call + " in Other", StringComparison.Ordinal));
        }

        // Must fire: a write message called through another receiver (an alias of the client).
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private async Task Other(List<OrganizationRequest> r)\n    {\n        var svc = _entities;\n        await svc.ExecuteTransactionAsync(r, ct);\n    }"),
            p => p.StartsWith("ExecuteTransactionAsync in Other", StringComparison.Ordinal));
        Assert.Contains(SendGuardProblems(WellFormed + "\n    private async Task Other(List<Entity> rows)\n    {\n        var svc = _entities;\n        await svc.CreateMultipleAsync(rows, ct);\n    }"),
            p => p.StartsWith("CreateMultipleAsync in Other", StringComparison.Ordinal));

        // (b) Must fire: a send in a member declared WITHOUT an access modifier (it used to be read as part of the member above,
        // which holds a token): a method, an expression-bodied static, and a constructor.
        const string Anchor = "    private static Entity? BuildCreateTarget(Row row)";
        Assert.Contains(SendGuardProblems(WellFormed.Replace(Anchor,
                "    async Task Other(List<Entity> rows)\n    {\n        await _entities.CreateMultipleAsync(rows, ct);\n    }\n" + Anchor)),
            p => p.StartsWith("CreateMultipleAsync in Other", StringComparison.Ordinal));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(Anchor,
                "    static Task<BulkMessageResult> Other(List<Entity> rows) => _entities.UpsertMultipleAsync(rows, ct);\n" + Anchor)),
            p => p.StartsWith("UpsertMultipleAsync in Other", StringComparison.Ordinal));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(Anchor,
                "    Writer(IGenericEntityService entities)\n    {\n        entities.CreateAsync(seed);\n    }\n" + Anchor)),
            p => p.StartsWith("CreateAsync in Writer", StringComparison.Ordinal));

        // (c) Must fire: every Entity construction shape outside BuildCreateTarget / BuildUpdateTarget.
        const string SendLine = "        await _entities.CreateMultipleAsync(rows, ct);";
        foreach (var shape in new[]
                 {
                     "rows.Add(new Entity(table, Guid.NewGuid()));",
                     "rows.Add(new Entity { LogicalName = table });",
                     "rows.Add(new Entity() { LogicalName = table });",
                     "rows.Add(new Microsoft.Xrm.Sdk.Entity(table));",
                     "Entity extra = new(table);",
                     "Entity? extra = new(table, id);",
                 })
        {
            Assert.Contains(SendGuardProblems(WellFormed.Replace(SendLine, "        " + shape + "\n" + SendLine)),
                p => p.Contains("Entity construction") && p.Contains("in SendAsync"));
        }

        Assert.Contains(SendGuardProblems(WellFormed.Replace(Anchor, "    private static Entity Other(Row row) => new(row.Table);\n" + Anchor)),
            p => p.Contains("Entity construction") && p.Contains("in Other"));

        // (b) and (c) must not fire: reads, a lookup reference and a list of entities, and the Update builder's construction
        // (all in WellFormed, asserted empty above); a modifier-less member that holds a token.
        Assert.Empty(SendGuardProblems(WellFormed.Replace(Anchor,
            "    async Task Other(RegistryClearedChunk cleared, List<Entity> rows)\n    {\n        await _entities.CreateMultipleAsync(rows, ct);\n    }\n" + Anchor)));

        // uac-r2 round 2 (B). Must fire, even in a member that holds a token: any Upsert call or UpsertRequest, and a
        // CreateRequest whose Target is not CreateTargetOf(.
        const string RowByRow = "        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => (OrganizationRequest)new CreateRequest { Target = CreateTargetOf(run, r) }).ToList(), ct);";
        Assert.Contains(SendGuardProblems(WellFormed.Replace(SendLine, SendLine + "\n        await _entities.UpsertAsync(rows[0], ct);")),
            p => p.Contains("UpsertAsync") && p.Contains("forbidden"));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(SendLine, SendLine + "\n        await _entities.UpsertMultipleAsync(rows, ct);")),
            p => p.Contains("UpsertMultipleAsync") && p.Contains("forbidden"));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(RowByRow, RowByRow.Replace("new CreateRequest { Target = CreateTargetOf(run, r) }", "new UpsertRequest { Target = r }"))),
            p => p.Contains("UpsertRequest") && p.Contains("forbidden"));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(RowByRow, RowByRow.Replace("CreateTargetOf(run, r)", "r"))),
            p => p.Contains("CreateRequest") && p.Contains("CreateTargetOf"));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(RowByRow, RowByRow.Replace("new CreateRequest { Target = CreateTargetOf(run, r) }", "new CreateRequest()"))),
            p => p.Contains("CreateRequest") && p.Contains("CreateTargetOf"));
        Assert.Contains(SendGuardProblems(WellFormed.Replace(SendLine, SendLine + "\n        request.Target = rows[0];")),
            p => p.Contains(".Target ="));
    }

    private const string WellFormed =
        "public sealed class Writer\n"
        + "{\n"
        + "    private async Task<RegistryClearedChunk> EvaluateChunkAsync(ChunkPlan chunk, CancellationToken ct)\n"
        + "    {\n"
        + "        var rows = chunk.Rows;\n"
        + "        var decisions = await _registry.EvaluateAsync(table, rows, context, ct);\n"
        + "        return new RegistryClearedChunk(chunk);\n"
        + "    }\n"
        + "    private async Task SendAsync(RegistryClearedChunk cleared, List<Entity> rows)\n"
        + "    {\n"
        + "        await _entities.CreateMultipleAsync(rows, ct);\n"
        + "        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => new UpdateRequest { Target = r }).ToList(), ct);\n"
        + "        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => (OrganizationRequest)new CreateRequest { Target = CreateTargetOf(run, r) }).ToList(), ct);\n"
        + "    }\n"
        + "    private async Task ReadAsync(ChunkPlan chunk)\n"
        + "    {\n"
        + "        var found = await _entities.RetrieveMultipleAsync(query, ct);\n"
        + "        var columns = await _entities.GetColumnMetadataAsync(table, ct);\n"
        + "        EntityReference owner = new(\"team\", id);\n"
        + "        List<Entity> list = new();\n"
        + "    }\n"
        + "    private static Entity? BuildCreateTarget(Row row)\n"
        + "    {\n"
        + "        var target = new Entity(row.Table);\n"
        + "        return target;\n"
        + "    }\n"
        + "    private static Entity CreateTargetOf(RunContext run, Row row)\n"
        + "    {\n"
        + "        var target = BuildCreateTarget(row)!;\n"
        + "        if (row.Stamp) target[RecordColumnSets.MonitoringFlagColumn] = true;\n"
        + "        return target;\n"
        + "    }\n"
        + "    private static Entity BuildUpdateTarget(Row row)\n"
        + "    {\n"
        + "        var target = new Entity(row.Table, row.Id) { RowVersion = row.Version };\n"
        + "        return target;\n"
        + "    }\n"
        + "    private sealed class RegistryClearedChunk(ChunkPlan chunk) { public ChunkPlan Chunk { get; } = chunk; }\n"
        + "}\n";

    /// <summary>Words that start a statement or an expression, never a member's return type or name.</summary>
    private const string NotAMember =
        "if|else|for|foreach|while|do|switch|case|catch|finally|try|lock|using|fixed|checked|unchecked|return|await|throw|new|"
        + "yield|goto|when|where|in|is|as|out|ref|var|nameof|typeof|sizeof|default|stackalloc|from|select|let|on|by|into|join|"
        + "orderby|group|base|this|not|and|or|with";

    /// <summary>
    /// A member declaration at the start of a line, with or without an access modifier (uac-r2 review round 1 (b)): optional
    /// attributes and modifiers, then either a return type and a name, or (a constructor) a bare name whose parameter list is
    /// followed by a body, <c>=&gt;</c> or a <c>: base</c> / <c>: this</c> call.
    /// </summary>
    private static readonly Regex Member = new(
        @"^[ \t]*(?:\[[^\]\n]*\][ \t]*)*"
        + @"(?:(?:public|internal|private|protected|static|async|override|virtual|sealed|abstract|extern|unsafe|partial|readonly|file)[ \t]+)*"
        + @"(?:(?!(?:" + NotAMember + @")\b)(?:global::)?[A-Za-z_][\w.]*(?:<[^\n;=(){}]*>)?(?:\[[ \t,]*\])*\??[ \t]+"
        + @"(?<name>(?!(?:" + NotAMember + @")\b)[A-Za-z_]\w*)[ \t]*(?:<[^>\n]*>)?[ \t]*\("
        + @"|(?<name>(?!(?:" + NotAMember + @")\b)[A-Za-z_]\w*)[ \t]*\((?=(?:[^;{}()]|\([^;{}()]*\))*\)\s*(?:\{|=>|:\s*(?:base|this)\b)))",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>
    /// A Dataverse write (uac-r2 review round 1 (a)): every <c>_entities.*</c> call but a <c>Retrieve*</c> / <c>Get*</c> read, and
    /// every bulk or write message name on any receiver (an alias of the client).
    /// </summary>
    private static readonly Regex Send = new(
        @"\b_entities\s*\.\s*(?<call>(?!Retrieve|Get)[A-Za-z_]\w*)\s*\("
        + @"|(?<!\w)(?<call>CreateMultipleAsync|UpsertMultipleAsync|UpdateMultipleAsync|ExecuteMultipleContinueOnErrorAsync|ExecuteMultipleAsync"
        + @"|ExecuteTransactionAsync|BulkUpdate\w*Async|UpdateIfRowVersionMatchesAsync|UpsertAsync|CreateAsync|UpdateAsync|DeleteAsync"
        + @"|AssociateAsync|DisassociateAsync|ExecuteAsync)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex TokenConstruction = new(@"\bnew\s+RegistryClearedChunk\s*\(", RegexOptions.Compiled);

    /// <summary>A variable of the token type initialised target-typed (<c>RegistryClearedChunk t = new(chunk);</c>).</summary>
    private static readonly Regex TargetTypedTokenVariable = new(
        @"(?<![<\w])RegistryClearedChunk\??\s+\w+\s*=\s*new\s*\(", RegexOptions.Compiled);

    /// <summary>A target-typed return (<c>return new(chunk);</c>, <c>=> new(chunk)</c>) — a token when the member returns one.</summary>
    private static readonly Regex TargetTypedReturn = new(@"(?:\breturn|=>)\s*new\s*\(", RegexOptions.Compiled);

    /// <summary>The registry call: the writer's field, or the parameter of the token's static factory.</summary>
    private static readonly Regex RegistryCall = new(@"\b_?registry\s*\.\s*EvaluateAsync\s*\(", RegexOptions.Compiled);

    /// <summary>uac-r2 review round 1 (c): <c>new Entity(…)</c> with any arguments, <c>new Entity { … }</c>, qualified or not.</summary>
    private static readonly Regex EntityConstruction = new(
        @"\bnew\s+(?:global::)?(?:Microsoft\.Xrm\.Sdk\.)?Entity\s*[({]", RegexOptions.Compiled);

    /// <summary>A variable of type <c>Entity</c> initialised target-typed (<c>Entity t = new(table);</c>).</summary>
    private static readonly Regex TargetTypedEntityVariable = new(
        @"(?<![<\w.])(?:global::)?(?:Microsoft\.Xrm\.Sdk\.)?Entity\??\s+\w+\s*=\s*new\s*\(", RegexOptions.Compiled);

    /// <summary>A member header whose return type is <c>Entity</c> (its target-typed <c>return new(…)</c> builds one).</summary>
    private static readonly Regex ReturnsEntity = new(@"(?<![<\w.])Entity\??\s+\w+\s*(?:<[^>]*>)?\s*$", RegexOptions.Compiled);

    /// <summary>uac-r2 round 2 (B): an upsert of any kind, forbidden anywhere in the writer (a keyed upsert creates on a missing
    /// key without the owner seam, and updates without the row-version check).</summary>
    private static readonly Regex Upsert = new(@"\b(?<what>Upsert\w*Async)\s*\(|\b(?<what>UpsertRequest)\b", RegexOptions.Compiled);

    /// <summary>A <c>CreateRequest</c> construction and what follows it up to the end of the statement.</summary>
    private static readonly Regex CreateRequestConstruction = new(
        @"\bnew\s+(?:global::)?(?:Microsoft\.Xrm\.Sdk\.Messages\.)?CreateRequest\b(?<rest>[^;]*)", RegexOptions.Compiled);

    /// <summary>The only CreateRequest shape allowed: its initializer's first member is <c>Target = CreateTargetOf(</c>.</summary>
    private static readonly Regex CreateRequestFromTheSeam = new(
        @"^\s*(?:\(\s*\))?\s*\{\s*Target\s*=\s*CreateTargetOf\s*\(", RegexOptions.Compiled);

    /// <summary>A Target set after construction (<c>request.Target = …</c>), or a target-typed CreateRequest.</summary>
    private static readonly Regex TargetSetLater = new(
        @"\.\s*Target\s*=(?!=)|(?<![<\w.])CreateRequest\??\s+\w+\s*=\s*new\s*\(", RegexOptions.Compiled);

    /// <summary>The only members that may build an <c>Entity</c>: the owner seam and the Update builder (contract §2.8).</summary>
    private static readonly string[] EntityBuilders = { "BuildCreateTarget", "BuildUpdateTarget" };

    private sealed record MemberSpan(string Name, int Start, int End, string Header, string Parameters);

    private static List<string> SendGuardProblems(string code)
    {
        var members = Members(code);
        MemberSpan? At(int index) => members.LastOrDefault(m => m.Start <= index && index < m.End);
        var problems = new List<string>();

        foreach (Match send in Send.Matches(code))
        {
            var member = At(send.Index);
            if (member is null || !member.Parameters.Contains("RegistryClearedChunk", StringComparison.Ordinal))
                problems.Add($"{send.Groups["call"].Value} in {member?.Name ?? "<no member>"} (line {SourceScan.LineOf(code, send.Index)}) takes no RegistryClearedChunk");
        }

        var typed = TargetTypedTokenVariable.Matches(code).Select(m => m.Index)
            .Concat(members
                .Where(m => m.Header.Contains("RegistryClearedChunk", StringComparison.Ordinal)
                            && !Regex.IsMatch(m.Header, @"\b(?:class|record|struct)\b"))
                .SelectMany(m => TargetTypedReturn.Matches(code[m.Start..m.End]).Select(r => m.Start + r.Index)));
        foreach (var index in typed)
            problems.Add($"a target-typed RegistryClearedChunk construction (line {SourceScan.LineOf(code, index)}) — use new RegistryClearedChunk( in the registry step");

        var tokens = TokenConstruction.Matches(code);
        if (tokens.Count != 1)
            problems.Add($"RegistryClearedChunk is constructed {tokens.Count} times; exactly once, in the registry step");

        foreach (Match token in tokens)
        {
            var member = At(token.Index);
            var body = member is null ? "" : code[member.Start..member.End];
            var registry = RegistryCall.Match(body);
            if (member is null || !registry.Success)
                problems.Add($"RegistryClearedChunk constructed in {member?.Name ?? "<no member>"}, which does not call _registry.EvaluateAsync");
            else if (member.Start + registry.Index > token.Index)
                problems.Add($"RegistryClearedChunk constructed in {member.Name} before its _registry.EvaluateAsync call");
        }

        var entities = EntityConstruction.Matches(code).Select(m => m.Index)
            .Concat(TargetTypedEntityVariable.Matches(code).Select(m => m.Index))
            .Concat(members
                .Where(m => ReturnsEntity.IsMatch(m.Header))
                .SelectMany(m => TargetTypedReturn.Matches(code[m.Start..m.End]).Select(r => m.Start + r.Index)));
        foreach (Match upsert in Upsert.Matches(code))
            problems.Add($"{upsert.Groups["what"].Value} (line {SourceScan.LineOf(code, upsert.Index)}): an upsert is forbidden in the writer; Create rows go through CreateTargetOf, Update rows through a row-version-checked UpdateRequest");

        foreach (Match create in CreateRequestConstruction.Matches(code))
        {
            if (!CreateRequestFromTheSeam.IsMatch(create.Groups["rest"].Value))
                problems.Add($"a CreateRequest (line {SourceScan.LineOf(code, create.Index)}) whose Target is not CreateTargetOf(: every create goes through the owner seam");
        }

        foreach (Match later in TargetSetLater.Matches(code))
            problems.Add($"a request Target set outside its initializer (line {SourceScan.LineOf(code, later.Index)}, `.Target =` or a target-typed CreateRequest): use new CreateRequest {{ Target = CreateTargetOf(…) }}");

        foreach (var index in entities.Distinct().Order())
        {
            var member = At(index);
            if (member is null || !EntityBuilders.Contains(member.Name, StringComparer.Ordinal))
                problems.Add($"an Entity construction in {member?.Name ?? "<no member>"} (line {SourceScan.LineOf(code, index)}); only BuildCreateTarget (the owner seam) and BuildUpdateTarget may build one");
        }

        return problems;
    }

    /// <summary>Where the member's own body ends. Its span goes on to the next method, so a field between two methods stands in it too.</summary>
    private static int EndOfBody(string code, MemberSpan member)
    {
        var start = member.Start + member.Header.Length + member.Parameters.Length;
        var open = code.IndexOfAny(['{', ';', '='], start);
        if (open < 0 || open >= member.End || code[open] == ';') return Math.Min(open < 0 ? member.End : open, member.End);

        var depth = 0;
        for (var i = open; i < member.End; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth == 0 && code[open] == '{') return i + 1;
            else if (code[i] == ';' && depth == 0) return i;
        }

        return member.End;
    }

    private static List<MemberSpan> Members(string code)
    {
        var declarations = Member.Matches(code).ToList();
        var spans = new List<MemberSpan>();
        for (var i = 0; i < declarations.Count; i++)
        {
            var d = declarations[i];
            var open = d.Index + d.Length - 1;
            var depth = 0;
            var close = open;
            for (; close < code.Length; close++)
            {
                if (code[close] == '(')
                    depth++;
                else if (code[close] == ')' && --depth == 0)
                    break;
            }

            var end = i + 1 < declarations.Count ? declarations[i + 1].Index : code.Length;
            spans.Add(new MemberSpan(d.Groups["name"].Value, d.Index, end, code[d.Index..open], code[open..Math.Min(close + 1, code.Length)]));
        }

        return spans;
    }
}
