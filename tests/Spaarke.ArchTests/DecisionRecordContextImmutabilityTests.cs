using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// Ontology task 142 (D-34; child-record contract C8): a Decision Record's DECISION CONTEXT — <c>sprk_corerecordid</c>,
/// <c>sprk_corerecordtype</c>, <c>sprk_policyversion</c> and <c>sprk_factsnapshot</c> — is written once, by the create, and by no
/// later path. Its filing, stamps, owner and shares are LIVE (they move with the record's parents); its context never does.
/// </summary>
/// <remarks>
/// <para><b>What is pinned.</b> (1) In all server source, a WRITE of one of the four columns (an indexer or dictionary
/// initializer <c>["col"] =</c>, <c>.Add("col", …)</c>, <c>SetAttributeValue("col", …)</c>, a <c>{ "col", value }</c> initializer,
/// or a Web API <c>"col@odata.bind"</c>) appears only in the two create builders: <c>DecisionRecordWriter.Content</c> (the Decision
/// Record's create) and <c>SignalWriter.BuildEntity</c> (the Signal's create, whose columns the record copies). (2) The Decision
/// Record writer calls its Dataverse client for <c>CreateAsync</c> and <c>RetrieveAsync</c> only: it has no update path. (3) No
/// server code addresses a Decision Record row for an update through a STRING LITERAL (see <see cref="DecisionRecordUpdate"/>): a
/// table name held in a constant or a variable and handed to a generic writer is not seen by (3); rules (1) and (2) cover the writer
/// itself.</para>
/// <para><b>Crude by design</b>, like every <see cref="SourceScan"/> rule: it reads comment-stripped text, not a compilation. Each
/// rule has a must-fire control (a seeded violation is reported) and a must-not-fire control (the sanctioned shape and the reads
/// that name the same columns are not).</para>
/// <para><b>One create site, every entry point (task 042).</b> The writer's public entry points that create a record are every entry
/// point listed in <see cref="CreateEntryPoints"/> (today a human review, an automated communications-gate decision, a Do-lane
/// ConditionCleared closure and a billing decision). All must reach
/// the SAME private <c>CreateAsync</c> (the only <c>_writerClient.CreateAsync</c> call, which builds the payload from
/// <c>Content</c> and files and owns it through <c>FiledAndOwnedAsync</c>), so a new entry point cannot grow a second create that
/// skips the filing, the owner answer or the D-34 context rule. <see cref="OneCreateSiteReachedByEveryEntryPoint"/> pins it, with
/// must-fire and must-not-fire controls. <see cref="EveryPublicWriteResultMemberIsAListedEntryPoint"/> keeps the list complete: a public
/// member returning <c>DecisionRecordWriteResult</c> that is not listed fails (a new entry point cannot dodge the check by not being named).</para>
/// <para><b>MAINTENANCE.</b> A new create builder of a table that carries these columns joins <see cref="SanctionedWriters"/> with
/// its reason. A path that needs to change a recorded decision's context does not exist by design (D-34): raise it with the owner,
/// never add it here.</para>
/// </remarks>
public class DecisionRecordContextImmutabilityTests
{
    private const string Columns = "sprk_corerecordid|sprk_corerecordtype|sprk_policyversion|sprk_factsnapshot";

    /// <summary>A write of one of the four context columns.</summary>
    private static readonly Regex ContextWrite = new(
        $@"\[\s*""(?:{Columns})(?:@odata\.bind)?""\s*\]\s*=(?!=)"
        + $@"|\.(?:Add|TryAdd)\s*\(\s*""(?:{Columns})(?:@odata\.bind)?""\s*,"
        + $@"|SetAttributeValue\s*\(\s*""(?:{Columns})""\s*,"
        + $@"|\{{\s*""(?:{Columns})(?:@odata\.bind)?""\s*,\s*[^""\s]"
        + @"|""(?:sprk_corerecordtype|sprk_policyversion)@odata\.bind""",
        // Case-insensitive: a Web API bind uses the navigation property's PascalCase name ("sprk_PolicyVersion@odata.bind").
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>(file name, member) pairs that may write the context columns: the creates, each with its reason.</summary>
    private static readonly IReadOnlyDictionary<(string File, string Member), string> SanctionedWriters =
        new Dictionary<(string, string), string>
        {
            [("DecisionRecordWriter.cs", "Content")] = "the Decision Record's create payload (task 040 / 142): the record's ONLY create",
            [("SignalWriter.cs", "BuildEntity")] = "the Signal's create payload (task 030): the context the Decision Record copies",
        };

    /// <summary>A member declaration line (the census's rule): an access modifier, then a parameter list.</summary>
    private static readonly Regex MemberDeclaration = new(
        @"^[ \t]*(?:public|internal|private|protected)\b[^;=\n]*?\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    /// <summary>A call on the Decision Record writer's Dataverse client.</summary>
    private static readonly Regex WriterClientCall = new(@"\b_writerClient\s*\.\s*(?<method>\w+)\s*\(", RegexOptions.Compiled);

    /// <summary>Any mention of the writer's shared sysadmin reader (<c>IGenericEntityService</c>, which CAN create and update).</summary>
    private static readonly Regex EntitiesToken = new(@"\b_entities\b", RegexOptions.Compiled);

    /// <summary>The ONE sanctioned use: a read (task 149's gate-record lookup; task 153's condition-cleared lookup and its attribution read of the
    /// subject's last change; #4111 / D-243: <c>RetrieveAsync</c> of a candidate core row for the D-37 tie-break). Reads only: neither
    /// writes a Decision Record. <c>\s</c> spans newlines, so a split call is allowed.</summary>
    private static readonly Regex EntitiesLookupRead = new(@"\G_entities\s*\.\s*(?:RetrieveMultipleAsync|RetrieveAsync)\s*\(", RegexOptions.Compiled);

    /// <summary>(a) the field declaration (checked inline, preceded by the type) and (b) the constructor assignment: the only other sanctioned mentions.</summary>
    private static readonly Regex EntitiesCtorAssignment = new(@"\G_entities\s*=(?![=>])\s*entities\b[^;]*;", RegexOptions.Compiled);

    /// <remarks>Task 153 (adversarial pass 2 F1): <c>GetWriterUserIdAsync</c> is WhoAmI on the writer's own connection (a read of its
    /// identity, so the "already recorded" lookups match only rows the writer created); it writes nothing.</remarks>
    // spaarke-ip-module-r1 task 023 criterion 4 (owner option a, 2026-12-09): + ExecuteTransactionAsync, the IP close's one transaction. It
    // CREATES the Decision Record (a CreateRequest) beside the right's version-conditional update; it never updates a Decision Record
    // (CommitIpCloseAsync refuses a target that is not sprk_ipright), so the record stays create-only. Task 064's CommitIpReinstateAsync likewise.
    private static readonly HashSet<string> AllowedWriterClientCalls = new(StringComparer.Ordinal) { "CreateAsync", "RetrieveAsync", "GetWriterUserIdAsync", "ExecuteTransactionAsync" };

    /// <summary>A Decision Record row addressed for an update through a string literal: a Web API path to one row
    /// (<c>"sprk_decisionrecords(…"</c>), an update/upsert/patch call naming the table or its entity set as its first argument,
    /// or an SDK <c>Entity</c> built for an EXISTING row (<c>new Entity("sprk_decisionrecord", id)</c>, the shape an update
    /// takes; the create is <c>new Entity(Table)</c> with no id).</summary>
    private static readonly Regex DecisionRecordUpdate = new(
        @"""sprk_decisionrecords\("
        + @"|(?:UpdateAsync|UpsertAsync|UpdateRecordFieldsAsync|PatchAsync)\s*\(\s*""sprk_decisionrecords?"""
        + @"|new\s+Entity\s*\(\s*""sprk_decisionrecord""\s*,",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact(DisplayName = "Task 142 / D-34: the four Decision Record context columns are written only by the create builders")]
    public void ContextColumnsAreWrittenOnlyByTheCreateBuilders()
    {
        var problems = ServerFiles()
            .SelectMany(f => ContextWrites(f.Key, f.Value))
            .Where(w => !SanctionedWriters.ContainsKey((w.File, w.Member)))
            .Select(w => $"{w.File}:{w.Line} ({w.Member})")
            .ToList();

        Assert.True(problems.Count == 0,
            "D-34: a Decision Record's context (sprk_corerecordid, sprk_corerecordtype, sprk_policyversion, sprk_factsnapshot) is "
            + "written once, at create, and never by a later path. Writes outside the sanctioned create builders:\n  "
            + string.Join("\n  ", problems));

        // The sanctioned writers still exist and still write (a rename must move this list, not silently empty it).
        foreach (var ((file, member), why) in SanctionedWriters)
        {
            var code = ServerFiles().TryGetValue(file, out var c) ? c : string.Empty;
            Assert.True(ContextWrites(file, code).Any(w => w.Member == member),
                $"{file}.{member} ({why}) no longer writes the context columns: update {nameof(SanctionedWriters)}.");
        }
    }

    [Fact(DisplayName = "Task 142 / D-34: the Decision Record writer has no update path (Create and Retrieve only)")]
    public void DecisionRecordWriterOnlyCreatesAndReads()
    {
        var code = ServerFiles()["DecisionRecordWriter.cs"];
        var calls = WriterClientCall.Matches(code).Select(m => m.Groups["method"].Value).ToList();

        Assert.Contains("CreateAsync", calls);
        var others = calls.Where(c => !AllowedWriterClientCalls.Contains(c)).Distinct().ToList();
        Assert.True(others.Count == 0,
            "D-34: DecisionRecordWriter is create-only (a Decision Record is append-only except the live stamp columns, task 144 C2); it calls its Dataverse client for: " + string.Join(", ", others));

        // Task 149: the shared sysadmin reader the gate lookup uses can also create and update, so it is held to the one read.
        var entityOthers = EntitiesViolations(code);
        Assert.True(entityOthers.Count == 0,
            "D-34: DecisionRecordWriter may use the shared entity service only to declare it, assign it in the constructor and call RetrieveMultipleAsync or RetrieveAsync (reads: the gate record lookup, the D-243 core tie-break); other uses:\n  " + string.Join("\n  ", entityOthers));
    }

    /// <summary>Every <c>_entities</c> token that is not the field declaration, the constructor assignment or a
    /// <c>.RetrieveMultipleAsync(</c> call: a write call (also via <c>?.</c> or split across lines), a local alias, a method group, or a
    /// hand-off to a helper all land here. Returns "line N" for each.</summary>
    private static List<string> EntitiesViolations(string code)
    {
        var violations = new List<string>();
        foreach (Match m in EntitiesToken.Matches(code))
        {
            var before = code[..m.Index];
            if (Regex.IsMatch(before, @"\bIGenericEntityService\s+$")
                || EntitiesCtorAssignment.IsMatch(code, m.Index)
                || EntitiesLookupRead.IsMatch(code, m.Index))
            {
                continue;
            }

            violations.Add($"line {SourceScan.LineOf(code, m.Index)}");
        }

        return violations;
    }

    [Fact(DisplayName = "Task 149 / D-34: shared-entity-service detector controls — writes, aliases, ?. and split calls fire; the lookup read, declaration and constructor do not")]
    public void EntitiesCall_Controls()
    {
        static List<string> Scan(params string[] body) => EntitiesViolations(SourceScan.CodeText(
            new[] { "private async Task Other(Entity e, QueryExpression q, CancellationToken ct)", "{" }.Concat(body).Append("}").ToArray()));

        // Must fire: a create (or any write) through the shared sysadmin service.
        Assert.Single(Scan("    await _entities.CreateAsync(e, CancellationToken.None);"));

        // Must fire: the null-conditional form.
        Assert.Single(Scan("    await _entities?.UpdateAsync(e, ct);"));

        // Must fire: a local alias (the write then goes through the alias, which no token scan sees).
        Assert.Single(Scan("    var r = _entities;", "    await r.CreateAsync(e, ct);"));

        // Must fire: a call split across lines.
        Assert.Single(Scan("    await _entities", "        .CreateAsync(e, ct);"));

        // Must fire: a method group (no parenthesis) and a hand-off to a helper.
        Assert.Single(Scan("    Func<Entity, CancellationToken, Task<Guid>> f = _entities.CreateAsync;"));
        Assert.Single(Scan("    await Helper(_entities, e, ct);"));

        // Must NOT fire: the sanctioned lookup read, on one line or split across lines.
        Assert.Empty(Scan(
            "    var rows = await _entities.RetrieveMultipleAsync(q, ct).ConfigureAwait(false);",
            "    var more = await _entities",
            "        .RetrieveMultipleAsync(q, ct);",
            "    var again = await _entities . RetrieveMultipleAsync",
            "        (q, ct);",
            "    var row = await _entities.RetrieveAsync(\"sprk_matter\", id, columns, ct);",
            "    Func<string, Guid, string[], CancellationToken, Task<Entity>> read = (t, i, c, k) => _entities.RetrieveAsync(t, i, c, k);"));

        // Must NOT fire: the field declaration and the constructor assignment.
        Assert.Empty(EntitiesViolations(SourceScan.CodeText(new[]
        {
            "public sealed class DecisionRecordWriter",
            "{",
            "    private readonly IGenericEntityService _entities;",
            "",
            "    public DecisionRecordWriter(IGenericEntityService entities)",
            "    {",
            "        _entities = entities ?? throw new ArgumentNullException(nameof(entities));",
            "    }",
            "}",
        })));
    }

    /// <summary>The entry points that create a Decision Record (public members of the writer), each of which must reach <see cref="SharedCreate"/>.</summary>
    /// <remarks>Task 153 adds <c>WriteConditionClearedAsync</c> (the Routine record of a Do-lane ConditionCleared closure). Issue #2212 adds
    /// <c>WriteBillingDecisionAsync</c>, whose public overload is a forwarder: the overload that reaches <see cref="SharedCreate"/> is the
    /// one the check judges (see <see cref="CreateSiteProblems"/>). Completeness of this list is pinned by
    /// <see cref="EveryPublicWriteResultMemberIsAListedEntryPoint"/>. ebilling-r1 task 084h-1 adds <c>WriteRecordProcedureDecisionAsync</c> (the per-record
    /// Procedure entry, design 084h section 3.2), with the same forwarding public overload as the billing entry. spaarke-data-onboarding-r1
    /// task 036c adds <c>WriteImportBatchDecisionAsync</c> (the import batch approval, keyed, derived record id),
    /// and task 034 <c>WriteMatchConfirmationAsync</c> (a person confirms a match of an import, keyed, derived record id), and task 044
    /// <c>WriteImportBatchDontMonitorDecisionAsync</c> (what a batch created with Don't Monitor, keyed, derived record id).</remarks>
    private static readonly string[] CreateEntryPoints =
        ["WriteAsync", "WriteGateDecisionAsync", "WriteConditionClearedAsync", "WriteBillingDecisionAsync", "WriteRecordProcedureDecisionAsync",
         "WriteImportBatchDecisionAsync", "WriteMatchConfirmationAsync", "WriteDontMonitorDecisionAsync",
         "WriteImportBatchDontMonitorDecisionAsync"];

    private const string SharedCreate = "CreateAsync";

    private static readonly Regex WriterClientCreate = new(@"\b_writerClient\s*\.\s*CreateAsync\s*\(", RegexOptions.Compiled);

    /// <summary>The members that create a record inside a transaction with the right's update, one CreateRequest each: the IP close, and task 064's
    /// reinstatement.</summary>
    private static readonly string[] IpTransactionCommits = ["CommitIpCloseAsync", "CommitIpReinstateAsync"];

    private static readonly Regex IpCloseCreateRequest = new(@"\bnew\s+(?:Microsoft\.Xrm\.Sdk\.Messages\.)?CreateRequest\b", RegexOptions.Compiled);

    [Fact(DisplayName = "Task 042 / D-34: the writer has ONE create site and every entry point reaches it")]
    public void OneCreateSiteReachedByEveryEntryPoint()
    {
        var problems = CreateSiteProblems(ServerFiles()["DecisionRecordWriter.cs"]);

        Assert.True(problems.Count == 0,
            "The Decision Record writer must create through one private CreateAsync that every entry point calls (task 042):\n  "
            + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Task 042 / D-34: create-site detector controls — a second create, a missing entry point and a bypassing entry point fire")]
    public void OneCreateSite_Controls()
    {
        // Issue #2212: WriteBillingDecisionAsync has a forwarding public overload (request, ct) => the internal overload (request, supplier, ct).
        const string billingForwarder = "    public Task<R> WriteBillingDecisionAsync(B request, CancellationToken ct = default) =>\n        WriteBillingDecisionAsync(request, deciderContact: null, ct);\n";
        const string billingReaching = billingForwarder
            + "    internal async Task<R> WriteBillingDecisionAsync(B request, Func<Task<Guid>>? deciderContact, CancellationToken ct)\n"
            + "    {\n        return await CreateAsync(review, plan, null, ct);\n    }";
        const string billingNotReaching = billingForwarder
            + "    internal async Task<R> WriteBillingDecisionAsync(B request, Func<Task<Guid>>? deciderContact, CancellationToken ct)\n"
            + "    {\n        return new R();\n    }";
        // ebilling-r1 task 084h-1: WriteRecordProcedureDecisionAsync has the same forwarding public overload as the billing entry.
        const string procedureForwarder = "    public Task<R> WriteRecordProcedureDecisionAsync(P request, CancellationToken ct = default) =>\n        WriteRecordProcedureDecisionAsync(request, deciderContact: null, ct);\n";
        const string procedureReaching = procedureForwarder
            + "    internal async Task<R> WriteRecordProcedureDecisionAsync(P request, Func<Task<Guid>>? deciderContact, CancellationToken ct)\n"
            + "    {\n        return await CreateAsync(review, plan, null, ct);\n    }";
        const string procedureNotReaching = procedureForwarder
            + "    internal async Task<R> WriteRecordProcedureDecisionAsync(P request, Func<Task<Guid>>? deciderContact, CancellationToken ct)\n"
            + "    {\n        return new R();\n    }";
        // spaarke-data-onboarding-r1 task 036c: WriteImportBatchDecisionAsync is a single public entry (no forwarding overload).
        const string importBatchReaching = "    public async Task<R> WriteImportBatchDecisionAsync(I request, CancellationToken ct = default)\n"
            + "    {\n        return await CreateAsync(review, plan, null, ct);\n    }";
        const string importBatchNotReaching = "    public async Task<R> WriteImportBatchDecisionAsync(I request, CancellationToken ct = default)\n"
            + "    {\n        return new R();\n    }";
        const string matchReaching = "    public async Task<R> WriteMatchConfirmationAsync(I request, CancellationToken ct = default)\n"
            + "    {\n        return await CreateAsync(review, plan, null, ct);\n    }";
        const string matchNotReaching = "    public async Task<R> WriteMatchConfirmationAsync(I request, CancellationToken ct = default)\n"
            + "    {\n        return new R();\n    }";

        // spaarke-data-onboarding-r1 task 046: WriteDontMonitorDecisionAsync, the same shape.
        var dontMonitorReaching = matchReaching.Replace("WriteMatchConfirmationAsync", "WriteDontMonitorDecisionAsync");
        var dontMonitorNotReaching = matchNotReaching.Replace("WriteMatchConfirmationAsync", "WriteDontMonitorDecisionAsync");

        // spaarke-data-onboarding-r1 task 044: WriteImportBatchDontMonitorDecisionAsync, the same shape.
        var batchCountReaching = matchReaching.Replace("WriteMatchConfirmationAsync", "WriteImportBatchDontMonitorDecisionAsync");
        var batchCountNotReaching = matchNotReaching.Replace("WriteMatchConfirmationAsync", "WriteImportBatchDontMonitorDecisionAsync");

        // spaarke-ip-module-r1 task 023 c4 (uac-r2 review item 1): the IP close's ONE CreateRequest, inside CommitIpCloseAsync; task 064: the
        // reinstatement's ONE, inside CommitIpReinstateAsync.
        const string reinstateCommit = "    internal async Task CommitIpReinstateAsync(IpReinstateDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)\n"
            + "    {\n        await _writerClient.ExecuteTransactionAsync([rightUpdate, new CreateRequest { Target = record.Create }], ct);\n    }";
        const string ipCommit = "    internal async Task CommitIpCloseAsync(IpCloseDecisionRecord record, UpdateRequest rightUpdate, CancellationToken ct)\n"
            + "    {\n        await _writerClient.ExecuteTransactionAsync([rightUpdate, new CreateRequest { Target = record.Create }], ct);\n    }";

        string Writer(string gateBody, string extra = "", string clearedBody = "        return await CreateAsync(review, plan, null, ct);", string billing = billingReaching,
            string procedure = procedureReaching, string importBatch = importBatchReaching, string match = matchReaching, string commit = ipCommit, string reinstate = reinstateCommit,
            string? dontMonitor = null, string? batchCount = null) => SourceScan.CodeText(new[]
        {
            "public sealed class DecisionRecordWriter",
            "{",
            "    public async Task<R> WriteAsync(A request, DecisionRecordOwner? o, CancellationToken ct)",
            "    {",
            "        return await CreateAsync(request, Validate(request), o, ct);",
            "    }",
            "",
            "    public async Task<R> WriteGateDecisionAsync(G request, CancellationToken ct = default)",
            "    {",
            gateBody,
            "    }",
            "",
            "    public async Task<R> WriteConditionClearedAsync(C request, CancellationToken ct = default)",
            "    {",
            clearedBody,
            "    }",
            "",
            billing,
            "",
            procedure,
            "",
            importBatch,
            match,
            "",
            dontMonitor ?? dontMonitorReaching,
            "",
            batchCount ?? batchCountReaching,
            "",
            commit,
            "",
            reinstate,
            "",
            "    private async Task<R> CreateAsync(A request, Plan plan, DecisionRecordOwner? o, CancellationToken ct)",
            "    {",
            "        return await _writerClient.CreateAsync(entity, ct);",
            "    }",
            extra,
            "}",
        });

        // Must NOT fire: the sanctioned shape.
        Assert.Empty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);")));

        // Must fire: the gate entry builds and creates its own record (a second create site that skips filing and owner).
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await _writerClient.CreateAsync(new Entity(\"sprk_decisionrecord\"), ct);")));

        // Must fire: the gate entry never reaches the shared create.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return new R();")));

        // Must fire: a third member creates on its own.
        Assert.NotEmpty(CreateSiteProblems(Writer(
            "        return await CreateAsync(review, plan, null, ct);",
            "    private async Task Other(Entity e) { await _writerClient.CreateAsync(e, CancellationToken.None); }")));

        // Must fire: an entry point is renamed away (the list must move with it, not silently empty).
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);").Replace("WriteGateDecisionAsync", "WriteGateAsync")));

        // Must fire (task 153): the condition-cleared entry builds and creates its own record, or never reaches the shared create.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            clearedBody: "        return await _writerClient.CreateAsync(new Entity(\"sprk_decisionrecord\"), ct);")));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", clearedBody: "        return new R();")));

        // Must NOT fire (#2212): the billing forwarder's target is the overload that reaches the shared create.
        Assert.Empty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", billing: billingReaching)));

        // Must fire (#2212): the forwarder's target never reaches the shared create (the forward alone is not a create).
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", billing: billingNotReaching)));

        // Must fire (#2212): the billing entry point is renamed away (the list must move with it).
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            billing: billingReaching.Replace("WriteBillingDecisionAsync", "WriteBillingAsync"))));

        // Must fire (084h-1): the per-record Procedure forwarder's target never reaches the shared create, or the entry is renamed away.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", procedure: procedureNotReaching)));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            procedure: procedureReaching.Replace("WriteRecordProcedureDecisionAsync", "WriteProcedureAsync"))));

        // Must fire (036c): the import batch entry never reaches the shared create, or is renamed away.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", importBatch: importBatchNotReaching)));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", match: matchNotReaching)));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            importBatch: importBatchReaching.Replace("WriteImportBatchDecisionAsync", "WriteImportBatchAsync"))));

        // Must fire (046): the Don't Monitor entry never reaches the shared create, or is renamed away.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", dontMonitor: dontMonitorNotReaching)));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            dontMonitor: dontMonitorReaching.Replace("WriteDontMonitorDecisionAsync", "WriteDontMonitorAsync"))));

        // Must fire (044): the entry of a batch's Don't Monitor count never reaches the shared create, or is renamed away.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", batchCount: batchCountNotReaching)));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            batchCount: batchCountReaching.Replace("WriteImportBatchDontMonitorDecisionAsync", "WriteBatchCountAsync"))));

        // Must fire (uac-r2 review item 1): a second CreateRequest (another member builds its own transaction create), the IP close's create
        // moved out of CommitIpCloseAsync, or none at all.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            "    private async Task Other(Entity e) { await _writerClient.ExecuteTransactionAsync([new CreateRequest { Target = e }], CancellationToken.None); }")));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            commit: ipCommit.Replace("CommitIpCloseAsync", "CommitAnythingAsync"))));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", commit: "")));
        // Must fire (task 064): the reinstatement's create moved out of its commit, gone, or a second one inside it.
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            reinstate: reinstateCommit.Replace("CommitIpReinstateAsync", "CommitAnythingAsync"))));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);", reinstate: "")));
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            reinstate: reinstateCommit.Replace("[rightUpdate,", "[new CreateRequest(),"))));
        // Must fire: odd spacing does not hide a second one (a new spread over two lines, in another member).
        Assert.NotEmpty(CreateSiteProblems(Writer("        return await CreateAsync(review, plan, null, ct);",
            commit: ipCommit.Replace("new CreateRequest {", "new   CreateRequest  {") + "\n    private void Two(Entity e) { var c = new\n CreateRequest(); }")));
    }

    [Fact(DisplayName = "Issue #2212 / D-34: every public Decision Record write-result member of the writer is a listed entry point")]
    public void EveryPublicWriteResultMemberIsAListedEntryPoint()
    {
        var unlisted = UnlistedEntryPoints(ServerFiles()["DecisionRecordWriter.cs"]);

        Assert.True(unlisted.Count == 0,
            "Every public DecisionRecordWriter member returning DecisionRecordWriteResult creates a record and must be listed in "
            + $"{nameof(CreateEntryPoints)} so {nameof(OneCreateSiteReachedByEveryEntryPoint)} judges it:\n  "
            + string.Join("\n  ", unlisted.Select(n => $"unlisted Decision Record entry point {n}")));
    }

    [Fact(DisplayName = "Issue #2212 / D-34: entry-point completeness controls — an unlisted public write-result member fires; the sanctioned shape does not")]
    public void EntryPointCompleteness_Controls()
    {
        static string Writer(params string[] members) => SourceScan.CodeText(new[]
        {
            "public sealed record DecisionRecordWriteResult(Guid Id);",
            "public sealed class DecisionRecordWriter",
            "{",
            "    public DecisionRecordWriter(IX x) { }",
            "    public Task<DecisionRecordWriteResult> WriteAsync(A request, CancellationToken ct = default) => WriteAsync(request, null, ct);",
            "    public async Task<DecisionRecordWriteResult> WriteAsync(A request, DecisionRecordOwner? o, CancellationToken ct) { return await CreateAsync(request, o, ct); }",
            "    public async Task<DecisionRecordWriteResult> WriteGateDecisionAsync(G request, CancellationToken ct = default) { return await CreateAsync(request, null, ct); }",
            "    public async Task<DecisionRecordWriteResult> WriteConditionClearedAsync(C request, CancellationToken ct = default) { return await CreateAsync(request, null, ct); }",
            "    public Task<DecisionRecordWriteResult> WriteBillingDecisionAsync(B request, CancellationToken ct = default) => WriteBillingDecisionAsync(request, null, ct);",
            "    internal async Task<DecisionRecordWriteResult> WriteInternalAsync(B request, CancellationToken ct) { return await CreateAsync(request, null, ct); }",
            "    public string Describe(DecisionRecordWriteResult result) => result.ToString();",
            "    public Task<int> Count(CancellationToken ct) => Task.FromResult(0);",
            "    private async Task<DecisionRecordWriteResult> CreateAsync(A request, DecisionRecordOwner? o, CancellationToken ct) { return await _writerClient.CreateAsync(e, ct); }",
        }.Concat(members).Append("}").ToArray());

        // Must NOT fire: the sanctioned shape. The listed entry points and their overloads, a constructor, an internal and a private
        // member that return the type, and public members that only TAKE it or do not mention it, are all fine.
        Assert.Empty(UnlistedEntryPoints(Writer()));

        // Must fire: an extra public entry point that returns the write result and is not listed.
        Assert.Equal(new[] { "WriteXAsync" }, UnlistedEntryPoints(Writer(
            "    public async Task<DecisionRecordWriteResult> WriteXAsync(X request, CancellationToken ct = default) { return await CreateAsync(request, null, ct); }")));

        // Must fire: the return type wrapped in a nullable / collection generic, and a second unlisted member.
        Assert.Equal(new[] { "WriteYAsync", "WriteZAsync" }, UnlistedEntryPoints(Writer(
            "    public ValueTask<DecisionRecordWriteResult?> WriteYAsync(Y request) => default;",
            "    public static Task<IReadOnlyList<DecisionRecordWriteResult>> WriteZAsync(Z request) => default;")));
    }

    /// <summary>The public members of <c>DecisionRecordWriter</c> whose return type mentions <c>DecisionRecordWriteResult</c> and whose name is not in
    /// <see cref="CreateEntryPoints"/>. Only the text before the member's first <c>(</c> is judged (modifiers, return type, name), so a member that only
    /// TAKES the type as a parameter is not an entry point; the scan starts at the writer class, so the result record's own declaration is not read.</summary>
    private static List<string> UnlistedEntryPoints(string code)
    {
        var writer = Regex.Match(code, @"\bclass\s+DecisionRecordWriter\b");
        if (!writer.Success)
        {
            return new List<string> { "(DecisionRecordWriter class not found)" };
        }

        var unlisted = new List<string>();
        foreach (Match declaration in MemberDeclaration.Matches(code, writer.Index))
        {
            var head = declaration.Value;
            if (!Regex.IsMatch(head, @"^\s*public\b") || !head.Contains("DecisionRecordWriteResult", StringComparison.Ordinal))
            {
                continue;
            }

            var name = Regex.Match(head, @"\b(?<name>\w+)\s*(?:<[^>()]*>)?\s*\($").Groups["name"].Value;
            if (!CreateEntryPoints.Contains(name) && !unlisted.Contains(name))
            {
                unlisted.Add(name);
            }
        }

        return unlisted;
    }

    /// <summary>Problems with the writer's create shape: not exactly one <c>_writerClient.CreateAsync</c> call, that call outside
    /// <see cref="SharedCreate"/>, or an entry point in <see cref="CreateEntryPoints"/> that is missing or does not call <see cref="SharedCreate"/>.</summary>
    private static List<string> CreateSiteProblems(string code)
    {
        var problems = new List<string>();
        var members = MemberDeclaration.Matches(code).ToList();
        string NameOf(Match declaration) =>
            Regex.Match(code[declaration.Index..], @"\b(?<name>\w+)\s*(?:<[^>()]*>)?\s*\(").Groups["name"].Value;

        var creates = WriterClientCreate.Matches(code).ToList();
        if (creates.Count != 1)
        {
            problems.Add($"{creates.Count} _writerClient.CreateAsync call sites (expected exactly 1)");
        }

        foreach (var create in creates)
        {
            var owner = members.LastOrDefault(d => d.Index <= create.Index);
            var name = owner is null ? "(file)" : NameOf(owner);
            if (name != SharedCreate)
            {
                problems.Add($"_writerClient.CreateAsync is called from {name} (line {SourceScan.LineOf(code, create.Index)}), not from {SharedCreate}");
            }
        }

        // spaarke-ip-module-r1 task 023 c4 (uac-r2 review item 1): the IP close's transaction creates the record through a CreateRequest, a second
        // create site beside the shared CreateAsync. Exactly one per commit (each checks its table and derived id; task 064 adds the second); the IL half
        // (any newobj CreateRequest in the writer's types, target-typed new included) is IpCloseWriterCallSiteGuardTests.
        var createRequests = IpCloseCreateRequest.Matches(code).ToList();
        var createRequestOwners = new List<string>();
        foreach (var createRequest in createRequests)
        {
            var owner = members.LastOrDefault(d => d.Index <= createRequest.Index);
            var name = owner is null ? "(file)" : NameOf(owner);
            createRequestOwners.Add(name);
            if (!IpTransactionCommits.Contains(name))
            {
                problems.Add($"new CreateRequest in {name} (line {SourceScan.LineOf(code, createRequest.Index)}), not in {string.Join(" or ", IpTransactionCommits)}");
            }
        }

        foreach (var commit in IpTransactionCommits)
        {
            var count = createRequestOwners.Count(o => o == commit);
            if (count != 1)
                problems.Add($"{count} new CreateRequest sites in {commit} (expected exactly 1)");
        }

        foreach (var entry in CreateEntryPoints)
        {
            var declarations = members.Where(d => NameOf(d) == entry).ToList();
            if (declarations.Count == 0)
            {
                problems.Add($"entry point {entry} not found: update {nameof(CreateEntryPoints)}");
                continue;
            }

            // An entry point may have forwarding overloads (WriteAsync(request, ct) forwards to the 3-argument one): at least one
            // declaration must reach the shared create itself.
            var reaches = declarations.Any(declaration =>
            {
                var next = members.FirstOrDefault(d => d.Index > declaration.Index);
                return Regex.IsMatch(code[declaration.Index..(next?.Index ?? code.Length)], $@"\b{SharedCreate}\s*\(");
            });
            if (!reaches)
            {
                problems.Add($"entry point {entry} does not call {SharedCreate}");
            }
        }

        return problems;
    }

    [Fact(DisplayName = "Task 142 / D-34: no server code addresses a Decision Record row for an update through a string literal")]
    public void NoServerCodeUpdatesADecisionRecordByName()
    {
        var problems = ServerFiles()
            .SelectMany(f => DecisionRecordUpdate.Matches(f.Value).Select(m => $"{f.Key}:{SourceScan.LineOf(f.Value, m.Index)}"))
            .ToList();

        Assert.True(problems.Count == 0,
            "D-34: a Decision Record is append-only except the live stamp columns (task 144, C2); its context is never updated. Update paths found:\n  " + string.Join("\n  ", problems));
    }

    [Fact(DisplayName = "Task 142 / D-34: negative and positive controls — the detectors fire on seeded writes and not on reads")]
    public void Detectors_Controls()
    {
        var seeded = SourceScan.CodeText(new[]
        {
            "internal sealed class Seeded",
            "{",
            "    private Dictionary<string, object> Content(Request r)",
            "    {",
            "        var e = new Dictionary<string, object>();",
            "        e[\"sprk_policyversion\"] = new EntityReference(\"sprk_policyversion\", r.Version);",
            "        return e;",
            "    }",
            "",
            "    private async Task RewriteAsync(Guid id)",
            "    {",
            "        var row = new Entity(\"sprk_decisionrecord\", id);",
            "        row[\"sprk_corerecordid\"] = id.ToString();",
            "        row.Attributes.Add(\"sprk_factsnapshot\", \"{}\");",
            "        row.SetAttributeValue(\"sprk_corerecordtype\", new EntityReference(\"sprk_recordtype_ref\", id));",
            "        var body = new Dictionary<string, object?> { { \"sprk_PolicyVersion@odata.bind\", $\"/sprk_policyversions({id})\" } };",
            "        await _writerClient.UpdateAsync(row, CancellationToken.None);",
            "        await _api.PatchAsync(\"sprk_decisionrecord\", id, body);",
            "        await _http.SendAsync($\"sprk_decisionrecords({id})\");",
            "        await _api.UpdateAsync(\"sprk_decisionrecords\", id, body);",
            "    }",
            "",
            "    private IReadOnlyList<string> Reads(Entity e) => new[]",
            "    {",
            "        e.GetAttributeValue<string>(\"sprk_corerecordid\"),",
            "        e.GetAttributeValue<EntityReference>(\"sprk_policyversion\")?.Id.ToString(),",
            "    };",
            "",
            "    private static readonly string[] Select = { \"sprk_policyversion\", \"sprk_corerecordid\" };",
            "    private static bool Same(string a) => a == \"x\" && Select[0] == \"sprk_factsnapshot\";",
            "}",
        });

        var writes = ContextWrites("Seeded.cs", seeded).ToList();

        // Must fire: every seeded write, in the member that makes it.
        Assert.Contains(writes, w => w.Member == "RewriteAsync" && w.Line == 13); // indexer
        Assert.Contains(writes, w => w.Member == "RewriteAsync" && w.Line == 14); // Attributes.Add
        Assert.Contains(writes, w => w.Member == "RewriteAsync" && w.Line == 15); // SetAttributeValue
        Assert.Contains(writes, w => w.Member == "RewriteAsync" && w.Line == 16); // { "col@odata.bind", value }
        Assert.Contains(writes, w => w.Member == "Content" && w.Line == 6);       // the create builder's own write is seen

        // Must not fire: reads, a ColumnSet-style list and a comparison.
        Assert.DoesNotContain(writes, w => w.Line >= 22);

        // The writer-client and the update-by-name detectors.
        var calls = WriterClientCall.Matches(seeded).Select(m => m.Groups["method"].Value).ToList();
        Assert.Contains("UpdateAsync", calls);
        Assert.Equal(4, DecisionRecordUpdate.Matches(seeded).Count); // new Entity(table, id), PatchAsync(table), sprk_decisionrecords(, UpdateAsync(set)
        Assert.False(DecisionRecordUpdate.IsMatch("var entity = new Entity(Table); var other = new Entity(\"sprk_decisionrecord\");"), "a create has no id");
        Assert.False(DecisionRecordUpdate.IsMatch("var query = new QueryExpression(\"sprk_decisionrecord\");"), "a read query is not an update");
    }

    private sealed record Write(string File, string Member, int Line);

    private static IEnumerable<Write> ContextWrites(string fileName, string code)
    {
        var members = MemberDeclaration.Matches(code).ToList();
        foreach (Match m in ContextWrite.Matches(code))
        {
            var declaration = members.LastOrDefault(d => d.Index <= m.Index);
            var member = declaration is null
                ? "(file)"
                : Regex.Match(code[declaration.Index..], @"\b(?<name>\w+)\s*(?:<[^>()]*>)?\s*\(").Groups["name"].Value;
            yield return new Write(fileName, member, SourceScan.LineOf(code, m.Index));
        }
    }

    /// <summary>File name → comment-stripped code, for every server source file (same-named files concatenated, as the census does).</summary>
    private static Dictionary<string, string> ServerFiles()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in SourceScan.ServerSourceFiles())
        {
            var name = Path.GetFileName(path);
            var code = SourceScan.CodeText(SourceScan.ReadLines(path));
            files[name] = files.TryGetValue(name, out var existing) ? existing + "\n" + code : code;
        }

        return files;
    }
}
