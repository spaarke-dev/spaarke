using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 156 (notes §4; invariant E-1): no BFF code writes a <c>sprk_document</c>'s filing or link
/// columns on an UPDATE or a reparent without asking THE email-document write gate (<see cref="EmailDocumentWriteGate"/>)
/// first, so an email document is never re-filed apart from its communication.
/// </summary>
/// <remarks>
/// <para><b>Rule A (the write calls).</b> A source scan of <c>src/server/api/Sprk.Bff.Api/**</c> (comments and string contents
/// blanked) finds every call that can reach a document's lookups on an update: <c>ReparentAsync(</c> whose table is not a
/// non-document string literal (S1), <c>OwnedChildWrite.RefileAsync(</c> whose table argument is not one (S2),
/// <c>new DocumentRefileCore(…).RefileAsync(</c> (S3), <c>ChildRecordEndpoints.UpdateAsync(</c> whose table argument is not one
/// (S4) and <c>.UpdateChildAsync(</c> (<see cref="DecisionRouteCores.UpdateChildAsync"/>) whose table argument is not one (S5). Each such SITE must be gated: the method it is in (the outermost method block; lambdas and local functions closed
/// before the site do not count) calls a GATE ASKER before the site, or the method is private and every call to it is itself
/// gated. A gate asker is a method that calls <c>.DecideAsync(</c> in a file that names <see cref="EmailDocumentWriteGate"/> (confirmed
/// against the COMPILED BFF: its IL references <see cref="EmailDocumentWriteGate.DecideAsync"/>) AND USES ITS ANSWER, or a method
/// that calls a gate asker (same class by bare name, another class as <c>Type.Method(</c>). The answer is not used when the call is
/// a bare statement (<c>await gate.DecideAsync(…);</c>), a discard (<c>_ = …;</c>), or assigned to a name that is not read again
/// before the site (in an asker: before its end); anything else (<c>is</c>, <c>switch</c>, a member read, <c>return</c>, an
/// argument, a name read later) uses it.</para>
/// <para><b>The allow-list is bound, never a name.</b> An ungated site passes only when its (file, class, method) is in
/// <see cref="AllowedWriters"/> with that exact site count AND the entry's evidence holds: a LAYER entry is the method a signal
/// names (S2-S5), so every caller of it is itself a site this rule checks; a TOKENS entry needs the named refusals written
/// in that method before the call ends. A new file, a new method in a listed file, or a listed method with one more site is
/// not covered. An entry that no longer matches a site is STALE.</para>
/// <para><b>Rule B (typed lookup writes).</b> Assigning a typed document lookup (<c>MatterLookup</c>, …, <c>IsEmailArchive</c>,
/// <c>RelatedFiling</c>, <c>RelatedCommunicationId</c>) or calling <c>DocumentAssociationMap.TryApply(</c> /
/// <c>EmailDocumentFilingMap.TryApply(</c> happens only in <see cref="ApprovedTypedWriters"/>, each with its exact count: the
/// create paths of tasks 155 and 130 (creates are out of this rule's scope; tasks 155 and 080 own them). A declaration
/// (<c>string InvoiceLookup =</c>) and a read are not writes.</para>
/// <para><b>Rule C (keyed link writes; task 156 review).</b> Inside a method whose code names <c>sprk_document</c> or
/// <c>sprk_documents</c> in a string, a link column (<see cref="EmailDocumentWriteGate.TriggerColumns"/> and every
/// <see cref="DocumentLinkFields.All"/> logical name; compared lower case with <c>@odata.bind</c> and <c>_x_value</c> removed)
/// written as a string-literal key (<c>x["k"] = …</c>, an initializer <c>["k"] = …</c>, <c>Entity["k"] = …</c>,
/// <c>.Add("k", …)</c>, <c>.TryAdd(</c>, <c>TryAddChange(changes, "k", …)</c>) is gated by the same gate-before-site rule, or is
/// in <see cref="KeyedWriteBaseline"/>: a RATCHET of today's ungated methods with their exact counts (all of them creates or
/// unwritten in-memory rows). A new method, a changed count and a stale entry fail.</para>
/// <para><b>Compiled companion.</b> A text scan reads no types. <see cref="EveryCompiledSignalReference_IsACallTheSourceScanSees"/>
/// reads the compiled BFF (<see cref="IlCallScan"/>): every type whose IL references one of the five signal methods must be a
/// class in which the text saw a call of it (a method group or a stored <c>DocumentRefileCore</c> has no shape the text
/// reads). CLASS-granular, as <c>DocumentReparentSingleCoreGuardTests</c> is FILE-granular.</para>
/// <para><b>Controls.</b> Must fire: seven ungated signals (a variable table, a <c>"Sprk_Document"</c> literal, a request built
/// outside the call, a core re-file, a variable-table <c>OwnedChildWrite.RefileAsync</c> <c>ChildRecordEndpoints.UpdateAsync</c> and <c>DecisionRouteCores.UpdateChildAsync</c>);
/// a gate asked after the write, one inside an uncalled lambda, a private helper with an ungated caller; an allow-list entry
/// whose evidence is gone, a moved site, a stale entry; a new typed write; a method group. Must not fire: the gate asked first
/// (directly, through a helper, through another class, through a private helper's only caller), a non-document literal table, a
/// comment, a string, declarations, an approved create, <c>UpdateDocumentRequest { SearchIndexed = … }</c>. A gate whose answer is
/// ignored (bare call, discard, a name never read before the write) does not gate (must fire). Rule C must fire: a plain
/// dictionary write of <c>sprk_matter</c>, an <c>Entity["sprk_relatedcontact"]</c> write, an <c>.Add("sprk_Matter@odata.bind",</c>,
/// a write after an ignored answer, a new/recounted/stale baseline entry; must not fire: a gated write (answer tested, or assigned
/// and read), a non-document method, a field initializer, reads, <c>==</c>, a comment, strings, a non-link column. Seeding proofs on
/// the production source: removing any allow-list or baseline entry, removing the chat tool's gate call, and ignoring its answer,
/// make the scan fire.</para>
/// <para><b>Limits (known).</b> (K1) A link-column write the text cannot read is invisible to Rules A-C: a key that is not a string
/// literal (a variable, a constant, an interpolation, a loop over a column list), a pair initializer <c>{ "k", v }</c>, or a write in
/// a method whose code never names <c>sprk_document</c>/<c>sprk_documents</c> in a string (the table arrives as a parameter, or the
/// row is built elsewhere) and that calls none of the five signals. Today the generic writers of that shape (the chat tool, the
/// Update Record core, the output-mapping handler, PUT) ask the gate before their write; that is reviewed, not proved. (K2) Creates
/// are not scanned by Rules A and B and are baselined in Rule C (tasks 155, 158, 080). (K3) Asker names resolve by (class, method
/// name): an overload or a same-named class elsewhere is not told apart. (K4) A method chosen at run time is beyond every scan. (K5)
/// "Answer used" is textual: a name read in any way counts, even when the read does not decide the write.
/// Enforced by: ArchTests (CI and the Stop hook), root CLAUDE.md §16.</para>
/// </remarks>
public class EmailDocumentLookupWriteGuardTests
{
    private const string BffPrefix = "src/server/api/Sprk.Bff.Api/";

    // ── the allow-list (Rule A) ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>An ungated site that may stand: where it is, how many, the evidence it must still show, and why.</summary>
    /// <param name="Layer">True: the method is the target of a scanned signal (its callers are checked instead).</param>
    /// <param name="Tokens">Calls that must be written in the method before the site's call ends.</param>
    private sealed record AllowedWriter(string File, string Class, string Method, int Sites, bool Layer, string[] Tokens, string Reason);

    private static readonly IReadOnlyList<AllowedWriter> AllowedWriters = new[]
    {
        new AllowedWriter(BffPrefix + "Api/FieldMappings/FieldMappingEndpoints.cs", "FieldMappingEndpoints",
            "ApplyMappingsToChildRecordsAsync", 1, false,
            ["InheritedAccessPermission.RefuseAppOnlyWrite(", "EmailDocumentMappingTargets.Refuses("],
            "Task 080: the push refuses every document link column (RefuseAppOnlyWrite) and skips an email document's record "
            + "lookups (EmailDocumentMappingTargets.Refuses) before this reparent; owner D5 keeps that refusal."),
        new AllowedWriter(BffPrefix + "Api/ChildRecordEndpoints.cs", "ChildRecordEndpoints", "RefileAsync", 1, false,
            ["RefileTables.Contains("],
            "PATCH /child-records re-files only RefileTables, which excludes sprk_document (asserted on the compiled set too)."),
        new AllowedWriter(BffPrefix + "Api/ChildRecordEndpoints.cs", "ChildRecordEndpoints", "UpdateAsync", 1, true, [],
            "The child-record write core: every ChildRecordEndpoints.UpdateAsync call is itself a scanned site (S4)."),
        new AllowedWriter(BffPrefix + "Services/Communication/EmailDocumentFilingMirror.cs", "EmailDocumentFilingMirror",
            "WriteDocumentAsync", 1, false, ["DocumentRefileCaller.None("],
            "The mirror itself: it moves a communication's email documents after the communication's own re-file, with no "
            + "caller (DocumentRefileCaller.None: the core checks every change against the communication)."),
        new AllowedWriter(BffPrefix + "Services/Documents/DocumentRefileCore.cs", "DocumentRefileCore", "RefileAsync", 1, true, [],
            "THE document re-file core (task 159): every DocumentRefileCore(...).RefileAsync call is itself a scanned site (S3)."),
        new AllowedWriter(BffPrefix + "Services/Dataverse/OwnedChildWrite.cs", "OwnedChildWrite", "RefileAsync", 1, true, [],
            "The shared reparent: every OwnedChildWrite.RefileAsync call is itself a scanned site (S2) - the gated chat tool and "
            + "ChildRecordEndpoints.UpdateAsync."),
        new AllowedWriter(BffPrefix + "Services/Signals/Actions/DecisionRouteCores.cs", "DecisionRouteCores", "UpdateChildAsync", 1,
            true, [],
            "The decision executors' adapter over the child-records update core: every UpdateChildAsync call is itself a scanned "
            + "site (S5); each passes \"sprk_todo\" today."),
    };

    /// <summary>The methods a signal names: their own sites are covered by checking every call to them.</summary>
    private static readonly IReadOnlySet<(string Class, string Method)> LayerTargets = new HashSet<(string, string)>
    {
        ("OwnedChildWrite", "RefileAsync"),
        ("DocumentRefileCore", "RefileAsync"),
        ("ChildRecordEndpoints", "UpdateAsync"),
        ("DecisionRouteCores", "UpdateChildAsync"),
    };

    // ── the approved typed writers (Rule B) ──────────────────────────────────────────────────────────────────────────

    private sealed record ApprovedTypedWriter(string File, int Writes, string Reason);

    private static readonly IReadOnlyList<ApprovedTypedWriter> ApprovedTypedWriters = new[]
    {
        new ApprovedTypedWriter(BffPrefix + "Services/Office/OfficeDocumentPersistence.cs", 9,
            "Task 155b-2: the Office save's .eml CREATE (its association, its filing from the save's plan, its communication link)."),
        new ApprovedTypedWriter(BffPrefix + "Workers/Office/UploadFinalizationWorker.cs", 4,
            "Task 155c: the attachment children's and the fallback CREATE, with the decision the save carried."),
        new ApprovedTypedWriter(BffPrefix + "Services/Office/OfficeService.cs", 1,
            "Task 155b-2: a scratch CreateDocumentRequest, never sent, proving the plan's filing can be staged."),
        new ApprovedTypedWriter(BffPrefix + "Services/Office/OfficeJobQueue.cs", 1,
            "Task 130: the upload job's payload (RelatedCommunicationId) the worker's CREATE of the children carries."),
    };

    // ── the ratchet baseline (Rule C) ────────────────────────────────────────────────────────────────────────────────

    // Today's ungated keyed link writes (2026-12-15): each is a CREATE of a new sprk_document (new DataverseEntity("sprk_document")
    // { … }) or an in-memory row that is never written. Creates are out of Rules A-C (K2; tasks 155, 158, 080 own them).
    private static readonly IReadOnlyList<KeyedWriter> KeyedWriteBaseline = new KeyedWriter[]
    {
        new(BffPrefix + "Services/Communication/CommunicationService.cs", "CommunicationService", "ArchiveExistingAttachmentsAsync", 2,
            "The on-demand attachment archive's CREATE of each attachment's document (source type, link to C)."),
        new(BffPrefix + "Services/Communication/CommunicationService.cs", "CommunicationService", "ArchiveToSpeAsync", 3,
            "The .eml archive's CREATE (source type, link to C, IsEmailArchive)."),
        new(BffPrefix + "Services/Communication/CommunicationService.cs", "CommunicationService", "ArchiveOutboundAttachmentsAsync", 2,
            "The send's outbound attachment CREATE (source type, link to C)."),
        new(BffPrefix + "Services/Communication/IncomingCommunicationProcessor.cs", "IncomingCommunicationProcessor",
            "ProcessIncomingAttachmentsAsync", 2, "The inbound attachment CREATE (source type, link to C)."),
        new(BffPrefix + "Services/Communication/IncomingCommunicationProcessor.cs", "IncomingCommunicationProcessor",
            "ArchivedEmlDocument", 3, "The inbound .eml archive's row for its CREATE (source type, link to C, IsEmailArchive)."),
        new(BffPrefix + "Services/Communication/MessageAttachmentMaterializer.cs", "MessageAttachmentMaterializer", "MaterializeAsync", 1,
            "A chat/message attachment's CREATE (link to its message's communication)."),
        new(BffPrefix + "Services/Office/OfficeService.cs", "OfficeService", "DecideEmailSaveFilingAsync", 1,
            "Task 155b-2: an in-memory probe row the save's filing plan is decided from; never written."),
        new(BffPrefix + "Services/Office/OfficeService.cs", "OfficeService", "KeepThePickAsync", 1,
            "Task 155b-2 (owner D3): the staged input row the Access Permission is decided from; never written."),
    };

    // ── the scan ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 156: every update path to a document's links asks the email-document write gate first (Rule A)")]
    public void EveryDocumentLinkWrite_AsksTheEmailDocumentWriteGateFirst()
    {
        var files = ProductionFiles();
        var scan = Scan(files, AllowedWriters);

        // The ChildRecordEndpoints entry's evidence, on the compiled set the route asks.
        Assert.DoesNotContain("sprk_document", ChildRecordEndpoints.RefileTables);

        Assert.True(scan.Problems.Count == 0,
            "A document's links are changed on an update only after THE email-document write gate (task 156, E-1): the gate "
            + "decides whether the document moves with its communication. Ask it before the write, or (for a reviewed writer that "
            + "cannot reach an email document's links) list it with its evidence and reason.\nProblems:\n"
            + string.Join("\n", scan.Problems) + "\nSites: " + Describe(scan.Sites));

        // Non-vacuity: the scan sees the gated sites it is about (PUT, chat tool, Update Record core, output-mapping handler).
        foreach (var (file, method) in new[]
                 {
                     ("Api/DataverseDocumentsEndpoints.cs", (string?)null),
                     ("Services/Ai/Handlers/DataverseUpdateRecordHandler.cs", "RefileIfFiledAsync"),
                     ("Services/Ai/Nodes/ActionCore/UpdateRecordActionCore.cs", "UpdateAsync"),
                     ("Services/Dataverse/DataverseUpdateHandler.cs", "UpdateAsync"),
                 })
        {
            Assert.True(scan.Sites.Any(s => s.File == BffPrefix + file && (method is null || s.Method?.Name == method) && s.Gated),
                $"the scan did not see a GATED site in {file} {method} - it lost its signal. Sites: " + Describe(scan.Sites));
        }
    }

    [Fact(DisplayName = "Task 156: typed document lookups are written only by the approved create paths (Rule B)")]
    public void TypedDocumentLookups_AreWrittenOnlyByTheApprovedCreatePaths()
    {
        var hits = TypedWrites(ProductionFiles());

        Assert.True(hits.Count >= ApprovedTypedWriters.Sum(a => a.Writes),
            "the scan saw fewer typed writes than the approved list - it lost its signal: " + string.Join("; ", hits));

        var problems = TypedWriteProblems(hits, ApprovedTypedWriters);
        Assert.True(problems.Count == 0,
            "A document's typed filing lookups are set only on the approved CREATE paths (task 156 Rule B; tasks 155/130). An "
            + "update sends them through the email-document write gate:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 156: keyed link-column writes in document methods ask the gate first, or are in the ratchet baseline (Rule C)")]
    public void KeyedDocumentLinkWrites_AskTheGateFirst_OrAreInTheBaseline()
    {
        var (writes, problems) = KeyedWrites(ProductionFiles(), KeyedWriteBaseline);

        Assert.True(problems.Count == 0,
            "A method that names a document table and writes a link column by key (dictionary, indexer, Entity[…]) asks THE "
            + "email-document write gate first and uses its answer (task 156 Rule C). The baseline is a ratchet: new sites fail, "
            + "and a site that goes away must leave it.\nProblems:\n" + string.Join("\n", problems)
            + "\nWrites: " + string.Join("; ", writes.Select(w => $"{w.File}:{w.Line} {w.Class}.{w.Method} \"{w.Key}\" gated={w.Gated}")));

        // Non-vacuity: the scan still sees every baselined write (a stale entry already fails above; this states the floor).
        Assert.True(writes.Count >= KeyedWriteBaseline.Sum(b => b.Sites),
            "the scan saw fewer keyed link writes than the baseline lists - it lost its signal.");
    }

    [Fact(DisplayName = "Task 156: each gate asker the text sees is confirmed in the compiled BFF")]
    public void EveryTextGateAsker_IsConfirmedInIl()
    {
        var scan = Scan(ProductionFiles(), AllowedWriters);
        Assert.NotEmpty(scan.DirectAskers);

        var unconfirmed = scan.DirectAskers.Where(a => !CompiledAskers.Value.Contains(a)).ToList();
        Assert.True(unconfirmed.Count == 0,
            "These methods name EmailDocumentWriteGate and call .DecideAsync( in text, but their compiled body does not call "
            + "EmailDocumentWriteGate.DecideAsync: " + string.Join(", ", unconfirmed.Select(a => $"{a.Class}.{a.Method}"))
            + ". Compiled askers: " + string.Join(", ", CompiledAskers.Value.Select(a => $"{a.Class}.{a.Method}")));
    }

    [Fact(DisplayName = "Task 156: every compiled reference to a signal method is a call the source scan sees")]
    public void EveryCompiledSignalReference_IsACallTheSourceScanSees()
    {
        var seen = Scan(ProductionFiles(), AllowedWriters).Calls;
        var compiled = CompiledSignalCallers(typeof(DocumentRefileCore).Assembly.GetTypes());

        Assert.Contains(compiled, c => c.Kind == "S1" && c.Class == nameof(DocumentRefileCore));
        Assert.Contains(compiled, c => c.Kind == "S2" && c.Class == "DataverseUpdateRecordHandler");
        Assert.Contains(compiled, c => c.Kind == "S3" && c.Class == nameof(EmailDocumentFilingMirror));
        Assert.Contains(compiled, c => c.Kind == "S4" && c.Class == "CommunicationEndpoints");
        Assert.Contains(compiled, c => c.Kind == "S5" && c.Class == "MarkCompleteExecutor");

        var problems = UnseenCompiledCallers(compiled, seen);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    // ── controls ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Task 156 control: an ungated document link write is flagged (each signal)")]
    public void Guard_MustFire_UngatedWrites()
    {
        var scan = Scan(Parse(("Services/Seeded/SeededWriters.cs", SeededUngatedWriters)), []);

        var ungated = scan.Problems.Where(p => p.StartsWith("UNGATED", StringComparison.Ordinal)).ToList();
        Assert.True(ungated.Count == 7 && scan.Problems.Count == 7,
            "must fire: a variable-table ReparentAsync, a \"Sprk_Document\" literal, a request built outside the call, a "
            + "DocumentRefileCore re-file, and an OwnedChildWrite.RefileAsync, a ChildRecordEndpoints.UpdateAsync and a "
            + "DecisionRouteCores.UpdateChildAsync with a variable table, none gated. Got: " + string.Join(" | ", scan.Problems));
    }

    [Fact(DisplayName = "Task 156 control: a gate asked AFTER the write, an uncalled gate lambda, or an ungated private caller does not gate it")]
    public void Guard_MustFire_GateTooLateOrNotOnThePath()
    {
        var scan = Scan(Parse(("Services/Seeded/SeededLateGate.cs", SeededLateGate)), []);

        Assert.True(scan.Problems.Count == 3 && scan.Problems.All(p => p.StartsWith("UNGATED", StringComparison.Ordinal)),
            "must fire: the gate after the write; a gate inside a lambda closed before the write; a private helper one of whose "
            + "callers does not ask the gate. Got: " + string.Join(" | ", scan.Problems));
    }

    [Fact(DisplayName = "Task 156 control: an allow-list entry whose evidence is gone, a moved site, and a stale entry are flagged")]
    public void Guard_MustFire_AllowListEvidence()
    {
        var entries = new[]
        {
            new AllowedWriter("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededListed.cs", "SeededListed", "PushAsync", 1, false,
                ["EmailDocumentMappingTargets.Refuses("], "r"),
            new AllowedWriter("src/server/api/Sprk.Bff.Api/Services/Seeded/SeededListed.cs", "SeededListed", "Gone", 1, false, [], "r"),
        };

        var scan = Scan(Parse(("Services/Seeded/SeededListed.cs", SeededListedWithoutEvidence)), entries);

        Assert.Contains(scan.Problems, p => p.StartsWith("EVIDENCE missing", StringComparison.Ordinal) && p.Contains("PushAsync"));
        Assert.Contains(scan.Problems, p => p.StartsWith("UNGATED", StringComparison.Ordinal) && p.Contains("OtherAsync"));
        Assert.Contains(scan.Problems, p => p.StartsWith("STALE", StringComparison.Ordinal) && p.Contains("Gone"));
        Assert.Equal(3, scan.Problems.Count);
    }

    [Fact(DisplayName = "Task 156 control: gated writes, literal non-document tables, comments, strings and declarations report nothing")]
    public void Guard_MustNotFire_SanctionedShapes()
    {
        var scan = Scan(Parse(
            ("Services/Seeded/SeededGated.cs", SeededGated),
            ("Services/Seeded/SeededAskerElsewhere.cs", SeededAskerElsewhere)), []);

        Assert.True(scan.Problems.Count == 0,
            "must not fire: a gate asked first (directly, through a helper, through another class's asker), a private helper "
            + "whose only caller asks first, a non-document literal table, a comment, a string and declarations. Got: "
            + string.Join(" | ", scan.Problems) + "\nSites: " + Describe(scan.Sites));
        Assert.Equal(4, scan.Sites.Count);
    }

    [Fact(DisplayName = "Task 156 control: a gate whose answer is ignored (a bare call, a discard, a name never read) does not gate the write")]
    public void Guard_MustFire_GateResultIgnored()
    {
        var scan = Scan(Parse(("Services/Seeded/SeededIgnoredGate.cs", SeededIgnoredGate)), []);

        Assert.True(scan.Problems.Count == 3 && scan.Problems.All(p => p.StartsWith("UNGATED", StringComparison.Ordinal)),
            "must fire: await gate.DecideAsync(...); / _ = await gate.DecideAsync(...); / var unread = await gate.DecideAsync(...); "
            + "before the write. Got: " + string.Join(" | ", scan.Problems));
        Assert.DoesNotContain(scan.DirectAskers, a => a.Class == "SeededIgnoredGate" && a.Method is "BareCallAsync" or "DiscardAsync");
    }

    [Fact(DisplayName = "Task 156 control: Rule C flags ungated keyed link writes in a document method")]
    public void KeyedWrites_MustFire_UngatedKeyedWrites()
    {
        var (writes, problems) = KeyedWrites(Parse(("Services/Seeded/SeededKeyed.cs", SeededKeyedWrites)), []);

        Assert.True(problems.Count == 4 && problems.All(p => p.StartsWith("UNGATED keyed", StringComparison.Ordinal)),
            "must fire: a plain dictionary write of sprk_matter, an Entity indexer write of sprk_relatedcontact, an Add of "
            + "sprk_Matter@odata.bind, and a write after a DecideAsync whose answer is ignored. Got: " + string.Join(" | ", problems));
        Assert.Equal(4, writes.Count);
    }

    [Fact(DisplayName = "Task 156 control: Rule C's baseline is a ratchet (a new site, a changed count and a stale entry fail)")]
    public void KeyedWrites_MustFire_TheRatchet()
    {
        var files = Parse(("Services/Seeded/SeededKeyed.cs", SeededKeyedWrites));
        const string file = BffPrefix + "Services/Seeded/SeededKeyed.cs";
        var (_, problems) = KeyedWrites(files,
        [
            new KeyedWriter(file, "SeededKeyed", "PlainDictionaryAsync", 1, "r"),
            new KeyedWriter(file, "SeededKeyed", "EntityIndexerAsync", 2, "r"),
            new KeyedWriter(file, "SeededKeyed", "AddAsync", 1, "r"),
            new KeyedWriter(file, "SeededKeyed", "Gone", 1, "r"),
        ]);

        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("UNGATED keyed", StringComparison.Ordinal) && p.Contains("IgnoredResultAsync"));
        Assert.Contains(problems, p => p.StartsWith("Baseline entry", StringComparison.Ordinal) && p.Contains("EntityIndexerAsync"));
        Assert.Contains(problems, p => p.StartsWith("STALE baseline", StringComparison.Ordinal) && p.Contains("Gone"));
    }

    [Fact(DisplayName = "Task 156 control: Rule C passes a gated write, a non-document method, reads, comments, strings and other columns")]
    public void KeyedWrites_MustNotFire_SanctionedShapes()
    {
        var (writes, problems) = KeyedWrites(Parse(("Services/Seeded/SeededKeyedSafe.cs", SeededKeyedSafe)), []);

        Assert.True(problems.Count == 0, "must not fire. Got: " + string.Join(" | ", problems));
        Assert.Equal(new[] { true, true, true }, writes.Select(w => w.Gated).ToArray());
    }

    [Fact(DisplayName = "Task 156 seeding proof: removing any Rule C baseline entry makes the production scan fire")]
    public void SeedingProof_RemovingABaselineEntry_Fires()
    {
        var files = ProductionFiles();
        foreach (var entry in KeyedWriteBaseline)
        {
            var (_, problems) = KeyedWrites(files, KeyedWriteBaseline.Where(b => b != entry).ToList());
            Assert.True(problems.Count == 1 && problems[0].StartsWith("UNGATED keyed", StringComparison.Ordinal)
                                            && problems[0].Contains(entry.File) && problems[0].Contains(entry.Method),
                $"without the entry for {entry.File} {entry.Method}, its writes must be reported. Got: " + string.Join(" | ", problems));
        }
    }

    [Fact(DisplayName = "Task 156 seeding proof: ignoring the chat tool's gate answer makes the production scan fire")]
    public void SeedingProof_IgnoringTheChatToolGateAnswer_Fires()
    {
        const string chat = BffPrefix + "Services/Ai/Handlers/DataverseUpdateRecordHandler.cs";
        const string asked = "var decision = await gate.DecideAsync(";
        Assert.Contains(asked, ProductionFiles().Single(f => f.File == chat).Original, StringComparison.Ordinal);

        var files = ProductionFiles()
            .Select(f => f.File != chat ? f : ParseOne(f.File, f.Original.Replace(asked, "await gate.DecideAsync(", StringComparison.Ordinal)))
            .ToList();

        var scan = Scan(files, AllowedWriters);
        Assert.True(scan.Problems.Count == 1 && scan.Problems[0].StartsWith("UNGATED", StringComparison.Ordinal)
                                             && scan.Problems[0].Contains(chat) && scan.Problems[0].Contains("RefileIfFiledAsync"),
            "with the gate's answer ignored, the chat tool's OwnedChildWrite.RefileAsync must be reported. Got: "
            + string.Join(" | ", scan.Problems));
    }

    [Fact(DisplayName = "Task 156 control: Rule B flags a new typed lookup write and not a declaration, a read or another column")]
    public void TypedWrites_MustFireAndMustNotFire()
    {
        var hits = TypedWrites(Parse(("Services/Seeded/SeededTyped.cs", SeededTypedWrites)));

        Assert.Equal(new[] { 4, 5, 6, 7, 8 }, hits.Select(h => h.Line).ToArray());
        var problems = TypedWriteProblems(hits, [new ApprovedTypedWriter(BffPrefix + "Services/Seeded/Elsewhere.cs", 1, "r")]);
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("NEW typed", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("STALE", StringComparison.Ordinal));
        Assert.Empty(TypedWriteProblems(hits, [new ApprovedTypedWriter(BffPrefix + "Services/Seeded/SeededTyped.cs", 5, "r")]));
    }

    [Fact(DisplayName = "Task 156 seeding proof: removing any allow-list entry makes the production scan fire")]
    public void SeedingProof_RemovingAnAllowListEntry_Fires()
    {
        var files = ProductionFiles();
        foreach (var entry in AllowedWriters)
        {
            var scan = Scan(files, AllowedWriters.Where(a => a != entry).ToList());
            Assert.True(scan.Problems.Any(p => p.StartsWith("UNGATED", StringComparison.Ordinal) && p.Contains(entry.File)),
                $"without the entry for {entry.File} {entry.Method}, its site must be reported. Got: " + string.Join(" | ", scan.Problems));
        }
    }

    [Fact(DisplayName = "Task 156 seeding proof: removing the chat tool's gate call makes the production scan fire")]
    public void SeedingProof_RemovingTheChatToolGateCall_Fires()
    {
        const string chat = BffPrefix + "Services/Ai/Handlers/DataverseUpdateRecordHandler.cs";
        var files = ProductionFiles()
            .Select(f => f.File != chat ? f : ParseOne(f.File, f.Original.Replace(
                "await GateDocumentWriteAsync(", "await NotTheGateAsync(", StringComparison.Ordinal)))
            .ToList();

        Assert.Contains("await GateDocumentWriteAsync(", ProductionFiles().Single(f => f.File == chat).Original, StringComparison.Ordinal);
        var scan = Scan(files, AllowedWriters);
        Assert.True(scan.Problems.Count == 1 && scan.Problems[0].StartsWith("UNGATED", StringComparison.Ordinal)
                                             && scan.Problems[0].Contains(chat) && scan.Problems[0].Contains("RefileIfFiledAsync"),
            "without the gate call in ExecuteChatAsync, the chat tool's OwnedChildWrite.RefileAsync must be reported. Got: "
            + string.Join(" | ", scan.Problems));
    }

    [Fact(DisplayName = "Task 156 control: the compiled companion flags a method group the text cannot see, and not a call it sees")]
    public void CompiledGuard_MustFire_AMethodGroup_AndNotACallItSees()
    {
        var compiled = CompiledSignalCallers([typeof(MethodGroupSeed)]);
        Assert.Equal(new[] { ("S1", nameof(EmailDocumentLookupWriteGuardTests)) }, compiled.Select(c => (c.Kind, c.Class)).ToArray());

        Assert.Single(UnseenCompiledCallers(compiled, []));
        Assert.Empty(UnseenCompiledCallers(compiled,
            [new SignalCall("S1", nameof(EmailDocumentLookupWriteGuardTests), "x.cs", 1)]));
    }

    /// <summary>A seeded method-group reference for the compiled companion's control. Never run.</summary>
    private static class MethodGroupSeed
    {
        internal static Func<RecordReparent, Func<CancellationToken, Task>, CancellationToken, Task<RecordOwnerResolution>> Seed(
            IRecordOwnershipResolver resolver) => resolver.ReparentAsync;
    }

    // ── the detector ──────────────────────────────────────────────────────────────────────────────────────────────────

    private enum BlockKind { Other, Type, Method, Callable }

    private sealed record Block(int HeaderStart, int Open, int Close, BlockKind Kind, string Name, bool IsPrivate);

    /// <summary>A method body (the outermost method block), with the class it is declared in.</summary>
    private sealed record MethodText(ParsedFile Owner, string Class, string OuterClass, string Name, int HeaderStart, int Open, int Close,
        bool IsPrivate);

    private sealed class ParsedFile
    {
        public required string File { get; init; }
        public required string Original { get; init; }
        public required string Code { get; init; }
        public required string Blank { get; init; }
        public required IReadOnlyList<Block> Blocks { get; init; }
        public List<MethodText> Methods { get; } = [];
        public bool NamesTheGate => GateType.IsMatch(Blank);

        public MethodText? MethodAt(int index) => Methods.FirstOrDefault(m => m.Open < index && index < m.Close);

        public (string Class, string OuterClass) ClassAt(int index)
        {
            var types = Blocks.Where(b => b.Kind == BlockKind.Type && b.Open < index && index < b.Close).OrderBy(b => b.Open).ToList();
            return types.Count == 0 ? ("", "") : (types[^1].Name, types[0].Name);
        }
    }

    /// <summary>One signal-shaped call (any table): what the compiled companion compares against.</summary>
    private sealed record SignalCall(string Kind, string OuterClass, string File, int Line);

    private sealed record Site(string File, int Line, int Index, int CallEnd, string Kind, string? Table, MethodText? Method, string Class)
    {
        public bool Gated { get; set; }
    }

    private sealed record ScanResult(
        IReadOnlyList<Site> Sites, IReadOnlyList<SignalCall> Calls, IReadOnlyList<string> Problems, IReadOnlyList<(string Class, string Method)> DirectAskers);

    private static readonly Regex ReparentCall = new(@"(?:(?<dot>\.)\s*|(?<![\w.]))ReparentAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex OwnedChildRefile = new(@"\bOwnedChildWrite\s*\.\s*RefileAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex NewRefileCore = new(@"\bnew\s+(?:[\w.]+\.)?DocumentRefileCore\s*\(", RegexOptions.Compiled);
    private static readonly Regex ThenRefile = new(@"^\s*\.\s*RefileAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex ChildRecordUpdate = new(@"\bChildRecordEndpoints\s*\.\s*UpdateAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex DecisionUpdateChild = new(@"\.\s*UpdateChildAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex EntityLogicalNameSet = new(@"\bEntityLogicalName\s*=\s*([^,\r\n}]+)", RegexOptions.Compiled);
    private static readonly Regex StringLiteral = new("^\"[^\"]*\"$", RegexOptions.Compiled);
    private static readonly Regex GateDecide = new(@"\.\s*DecideAsync\s*\(", RegexOptions.Compiled);
    private static readonly Regex GateType = new(@"\bEmailDocumentWriteGate\b", RegexOptions.Compiled);
    private static readonly Regex CallShape = new(
        @"(?<![\w])(?:(?<recv>[A-Za-z_]\w*)\s*\.\s*)?(?<name>[A-Za-z_]\w*)\s*(?:<[^<>();{}]*>)?\s*\(", RegexOptions.Compiled);
    private static readonly HashSet<string> WordsBeforeACall = new(StringComparer.Ordinal) { "await", "return", "yield", "else", "in", "case" };

    private static readonly HashSet<string> NotMethodNames = new(StringComparer.Ordinal)
    {
        "if", "for", "foreach", "while", "switch", "using", "lock", "catch", "when", "fixed", "return", "await", "new", "nameof",
        "typeof", "sizeof", "default", "checked", "unchecked", "base", "this", "else", "do", "try", "finally", "get", "set", "init",
        "add", "remove", "in", "is", "as", "throw", "yield", "var", "operator", "delegate",
    };

    private static ScanResult Scan(IReadOnlyList<ParsedFile> files, IReadOnlyList<AllowedWriter> allowed)
    {
        var calls = new List<SignalCall>();
        var sites = new List<Site>();
        foreach (var file in files)
            sites.AddRange(SitesIn(file, calls));

        var (askers, direct) = Askers(files);
        var problems = new List<string>();
        var matched = allowed.ToDictionary(a => a, _ => 0);

        foreach (var site in sites.OrderBy(s => s.File, StringComparer.Ordinal).ThenBy(s => s.Line))
        {
            var where = $"{site.File}:{site.Line} ({site.Kind}, table {site.Table ?? "not a literal"}, in {site.Class}.{site.Method?.Name ?? "no method"})";
            if (site.Method is { } method && GatedAt(method, site.Index, files, askers, new HashSet<string>()))
            {
                site.Gated = true;
                continue;
            }

            var entry = allowed.FirstOrDefault(a => a.File == site.File && a.Class == site.Class && a.Method == site.Method?.Name);
            if (entry is null)
            {
                problems.Add($"UNGATED document link write: {where}. Ask the email-document write gate (EmailDocumentWriteGate.DecideAsync, "
                             + "or a method that does) before it.");
                continue;
            }

            matched[entry]++;
            if (entry.Layer && !LayerTargets.Contains((entry.Class, entry.Method)))
            {
                problems.Add($"EVIDENCE missing for {entry.File} {entry.Method}: a layer entry must be a method a signal names.");
                continue;
            }

            var region = Region(site.Method!, site.CallEnd);
            var absent = entry.Tokens.Where(t => !TokenRegex(t).IsMatch(region)).ToList();
            if (absent.Count > 0)
                problems.Add($"EVIDENCE missing for {where}: the allow-list entry needs {string.Join(", ", absent)} before the write.");
        }

        foreach (var (entry, count) in matched)
        {
            if (count == 0)
                problems.Add($"STALE allow-list entry {entry.File} {entry.Class}.{entry.Method}: no ungated site matches it. Remove it.");
            else if (count != entry.Sites)
                problems.Add($"Allow-list entry {entry.File} {entry.Class}.{entry.Method} now covers {count} ungated sites; it allows {entry.Sites}.");
        }

        return new ScanResult(sites, calls, problems, direct);
    }

    private static Regex TokenRegex(string token) => new(
        @"\b" + Regex.Escape(token).Replace(@"\.", @"\s*\.\s*", StringComparison.Ordinal).Replace(@"\(", @"\s*\(", StringComparison.Ordinal));

    /// <summary>Every site in <paramref name="file"/>; every signal-shaped call (any table) is added to <paramref name="calls"/>.</summary>
    private static IEnumerable<Site> SitesIn(ParsedFile file, List<SignalCall> calls)
    {
        var text = file.Blank;
        var found = new List<Site>();

        void Add(string kind, int index, int open, string? table, bool isSite)
        {
            var (cls, outer) = file.ClassAt(index);
            var line = SourceScan.LineOf(text, index);
            calls.Add(new SignalCall(kind, outer, file.File, line));
            if (isSite)
                found.Add(new Site(file.File, line, index, CloseOf(text, open), kind, table, file.MethodAt(index), cls));
        }

        foreach (Match m in ReparentCall.Matches(text))
        {
            if (!m.Groups["dot"].Success && IsDeclaration(text, m.Index))
                continue;
            var open = m.Index + m.Length - 1;
            var set = EntityLogicalNameSet.Match(file.Code, open, CloseOf(text, open) - open);
            var table = set.Success ? set.Groups[1].Value.Trim() : null;
            Add("S1", m.Index, open, table, !IsNonDocumentLiteral(table));
        }

        foreach (var (match, open) in Calls(OwnedChildRefile, text, file, "OwnedChildWrite", "RefileAsync"))
            Add("S2", match, open, ArgumentAt(file, open, 2), !IsNonDocumentLiteral(ArgumentAt(file, open, 2)));

        foreach (Match m in NewRefileCore.Matches(text))
        {
            var after = CloseOf(text, m.Index + m.Length - 1) + 1;
            var then = ThenRefile.Match(text[after..Math.Min(text.Length, after + 200)]);
            if (then.Success)
                Add("S3", m.Index, after + then.Length - 1, null, true);
        }

        foreach (var (match, open) in Calls(new Regex(@"(?!)"), text, file, "DocumentRefileCore", "RefileAsync"))
            Add("S3", match, open, null, true);

        foreach (var (match, open) in Calls(ChildRecordUpdate, text, file, "ChildRecordEndpoints", "UpdateAsync"))
            Add("S4", match, open, ArgumentAt(file, open, 0), !IsNonDocumentLiteral(ArgumentAt(file, open, 0)));

        foreach (var (match, open) in Calls(DecisionUpdateChild, text, file, "DecisionRouteCores", "UpdateChildAsync"))
            Add("S5", match, open, ArgumentAt(file, open, 1), !IsNonDocumentLiteral(ArgumentAt(file, open, 1)));

        return found;
    }

    /// <summary>Qualified calls (<paramref name="qualified"/>) anywhere, and bare non-declaration calls of <paramref name="method"/>
    /// inside class <paramref name="cls"/>: (match index, index of the opening parenthesis).</summary>
    private static IEnumerable<(int Index, int Open)> Calls(Regex qualified, string text, ParsedFile file, string cls, string method)
    {
        foreach (Match m in qualified.Matches(text))
            yield return (m.Index, m.Index + m.Length - 1);

        foreach (Match m in new Regex(@"(?<![\w.])" + method + @"\s*\(").Matches(text))
        {
            if (file.ClassAt(m.Index).Class != cls || IsDeclaration(text, m.Index))
                continue;
            yield return (m.Index, m.Index + m.Length - 1);
        }
    }

    private static bool IsNonDocumentLiteral(string? table) =>
        table is not null && StringLiteral.IsMatch(table) && !string.Equals(table, "\"sprk_document\"", StringComparison.OrdinalIgnoreCase);

    /// <summary>The <paramref name="position"/>-th top-level argument of the call opening at <paramref name="open"/> (original
    /// text, trimmed), or null.</summary>
    private static string? ArgumentAt(ParsedFile file, int open, int position)
    {
        var close = CloseOf(file.Blank, open);
        var start = open + 1;
        var depth = 0;
        var index = 0;
        for (var i = open + 1; i <= close; i++)
        {
            var c = file.Blank[i];
            if (c is '(' or '[' or '{')
                depth++;
            else if ((c is ')' or ']' or '}') && i != close)
                depth--;
            if ((c == ',' && depth == 0) || i == close)
            {
                if (index == position)
                    return file.Code[start..i].Trim();
                index++;
                start = i + 1;
            }
        }

        return null;
    }

    /// <summary>The index of the bracket closing the one at <paramref name="open"/> (or the end of the text).</summary>
    private static int CloseOf(string text, int open)
    {
        var depth = 0;
        for (var i = open; i < text.Length; i++)
        {
            if (text[i] is '(' or '{' or '[')
                depth++;
            else if (text[i] is ')' or '}' or ']' && --depth == 0)
                return i;
        }

        return text.Length - 1;
    }

    /// <summary>Copied from <c>DocumentReparentSingleCoreGuardTests.IsDeclaration</c>: whether the bare name at
    /// <paramref name="index"/> is declared rather than called.</summary>
    private static bool IsDeclaration(string code, int index)
    {
        var i = index - 1;
        while (i >= 0 && char.IsWhiteSpace(code[i]))
            i--;
        if (i < 0)
            return false;

        var before = code[i];
        if (before == '>')
            return i == 0 || code[i - 1] != '=';
        if (before == ']')
            return true;
        if (before == '?')
        {
            var previous = i > 0 ? code[i - 1] : ' ';
            return previous != '?' && (previous is '>' or ']' || char.IsLetterOrDigit(previous) || previous == '_');
        }
        if (!char.IsLetterOrDigit(before) && before != '_')
            return false;

        var end = i + 1;
        while (i >= 0 && (char.IsLetterOrDigit(code[i]) || code[i] == '_'))
            i--;
        return !WordsBeforeACall.Contains(code[(i + 1)..end]);
    }

    // ── gate askers and gating ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Every gate asker (class, method), to a fixed point; and the DIRECT ones (name the gate type, call DecideAsync).</summary>
    private static (HashSet<(string, string)> All, List<(string Class, string Method)> Direct) Askers(IReadOnlyList<ParsedFile> files)
    {
        var methods = files.SelectMany(f => f.Methods).ToList();
        var direct = methods
            .Where(m => m.Owner.NamesTheGate && UsesGateResult(Body(m), Body(m).Length))
            .Select(m => (m.Class, m.Name))
            .Distinct()
            .ToList();
        var all = new HashSet<(string, string)>(direct);

        bool changed;
        do
        {
            changed = false;
            foreach (var m in methods)
            {
                if (all.Contains((m.Class, m.Name)))
                    continue;
                if (CallsIn(m, Body(m)).Any(all.Contains))
                    changed |= all.Add((m.Class, m.Name));
            }
        }
        while (changed);

        return (all, direct);
    }

    private static string Body(MethodText m) => m.Owner.Blank[(m.Open + 1)..m.Close];

    /// <summary>The (class, method) of every call in <paramref name="region"/> whose target the text can name.</summary>
    private static IEnumerable<(string, string)> CallsIn(MethodText m, string region)
    {
        foreach (Match call in CallShape.Matches(region))
        {
            var name = call.Groups["name"].Value;
            if (call.Groups["recv"].Success)
            {
                var receiver = call.Groups["recv"].Value;
                yield return (receiver == "this" ? m.Class : receiver, name);
                continue;
            }

            var i = call.Index - 1;
            while (i >= 0 && char.IsWhiteSpace(region[i]))
                i--;
            if (i < 0 || region[i] != '.')
                yield return (m.Class, name);
        }
    }

    /// <summary>The method's body text from its start to <paramref name="limit"/>, with every lambda or local function body that
    /// closes before <paramref name="limit"/> blanked (it is not run there).</summary>
    private static string Region(MethodText m, int limit)
    {
        var text = m.Owner.Blank.ToCharArray(m.Open + 1, Math.Max(0, limit - m.Open - 1));
        foreach (var block in m.Owner.Blocks.Where(b => b.Kind is BlockKind.Callable or BlockKind.Method
                                                         && b.Open > m.Open && b.Close < limit))
        {
            for (var i = block.Open; i <= block.Close; i++)
                text[i - m.Open - 1] = ' ';
        }

        return new string(text);
    }

    /// <summary>Whether a gate asker is called in <paramref name="m"/> before <paramref name="index"/>, or <paramref name="m"/> is
    /// private and every reference to it is a call that is itself gated.</summary>
    private static bool GatedAt(MethodText m, int index, IReadOnlyList<ParsedFile> files, HashSet<(string, string)> askers, HashSet<string> visiting)
    {
        var region = Region(m, index);
        if ((m.Owner.NamesTheGate && UsesGateResult(region, region.Length)) || CallsIn(m, region).Any(askers.Contains))
            return true;
        if (!m.IsPrivate || !visiting.Add($"{m.Owner.File}:{m.Open}"))
            return false;

        var references = 0;
        foreach (var file in files)
        {
            foreach (var type in file.Blocks.Where(b => b.Kind == BlockKind.Type && b.Name == m.Class))
            {
                foreach (Match r in new Regex(@"(?<![\w])" + Regex.Escape(m.Name) + @"\b").Matches(file.Blank[..type.Close], type.Open))
                {
                    if (file == m.Owner && r.Index >= m.HeaderStart && r.Index < m.Open)
                        continue;
                    references++;

                    var caller = file.MethodAt(r.Index);
                    var after = file.Blank[(r.Index + r.Length)..];
                    var before = file.Blank[..r.Index].TrimEnd();
                    var isCall = Regex.IsMatch(after, @"^\s*(?:<[^<>();{}]*>)?\s*\(")
                                 && (!before.EndsWith('.') || before.EndsWith("this.", StringComparison.Ordinal));
                    if (caller is null || !isCall || !GatedAt(caller, r.Index, files, askers, visiting))
                        return false;
                }
            }
        }

        return references > 0;
    }

    private static readonly Regex ConfigureAwaitTail = new(@"^\s*\.\s*ConfigureAwait\s*\([^()]*\)", RegexOptions.Compiled);
    private static readonly Regex DiscardedCall = new(@"^(?:_\s*=\s*)?(?:await\s+)?(?!(?:return|yield|throw)\b)[^=;]+$", RegexOptions.Compiled);
    private static readonly Regex AssignedCall = new(
        @"^(?:[\w<>?,.\[\]\s]+\s)?(?<name>[A-Za-z_]\w*)\s*=\s*\(?\s*(?:await\s+)?[^=;]*$", RegexOptions.Compiled);

    /// <summary>
    /// Task 156 review: whether <paramref name="text"/> (blanked code) calls <c>.DecideAsync(</c> before <paramref name="limit"/> AND
    /// uses its result there. Not used: the call as a bare statement (<c>await gate.DecideAsync(…);</c>), a discard
    /// (<c>_ = await …;</c>), or a result assigned to a name never read again before <paramref name="limit"/>. Used: anything else
    /// (a name read later, <c>is</c>, <c>switch</c>, a member read, <c>return</c>, an argument). Text-level: a name read in an
    /// unrelated way counts as used (a known limit, stated in the class remarks).
    /// </summary>
    private static bool UsesGateResult(string text, int limit)
    {
        foreach (Match call in GateDecide.Matches(text[..Math.Min(limit, text.Length)]))
        {
            var close = CloseOf(text, call.Index + call.Length - 1);
            if (close >= limit)
                continue;

            var start = text.LastIndexOfAny([';', '{', '}'], call.Index) + 1;
            var prefix = text[start..call.Index].Trim();
            var rest = text[(close + 1)..];
            var next = rest[ConfigureAwaitTail.Match(rest).Length..].TrimStart();
            if (DiscardedCall.IsMatch(prefix) && next.StartsWith(';'))
                continue;

            if (AssignedCall.Match(prefix) is { Success: true } assigned)
            {
                var name = assigned.Groups["name"].Value;
                var end = text.IndexOf(';', close);
                if (name != "_" && end >= 0 && end < limit
                    && new Regex(@"(?<![\w.])" + Regex.Escape(name) + @"\b").IsMatch(text[(end + 1)..limit]))
                {
                    return true;
                }

                continue;
            }

            return true;
        }

        return false;
    }

    // ── Rule B ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record TypedWrite(string File, int Line, string What);

    private static readonly Regex TypedAssignment = new(
        @"(?<![\w])(?<name>MatterLookup|ProjectLookup|InvoiceLookup|WorkAssignmentLookup|EventLookup|TodoLookup|ContactLookup|"
        + @"ParentDocumentLookup|EmailLookup|IsEmailArchive|RelatedFiling|RelatedCommunicationId)\s*(?:\?\?)?=(?![=>])",
        RegexOptions.Compiled);

    private static readonly Regex TypedApply = new(@"\b(?<name>DocumentAssociationMap|EmailDocumentFilingMap)\s*\.\s*TryApply\s*\(", RegexOptions.Compiled);

    private static List<TypedWrite> TypedWrites(IReadOnlyList<ParsedFile> files)
    {
        var hits = new List<TypedWrite>();
        foreach (var file in files)
        {
            foreach (Match m in TypedAssignment.Matches(file.Blank))
            {
                var i = m.Index - 1;
                while (i >= 0 && char.IsWhiteSpace(file.Blank[i]))
                    i--;
                if (i >= 0 && file.Blank[i] is '.' or '{' or ',')
                    hits.Add(new TypedWrite(file.File, SourceScan.LineOf(file.Blank, m.Index), m.Groups["name"].Value + " ="));
            }

            foreach (Match m in TypedApply.Matches(file.Blank))
            {
                hits.Add(new TypedWrite(file.File, SourceScan.LineOf(file.Blank, m.Index), m.Groups["name"].Value + ".TryApply("));
            }
        }

        return hits.OrderBy(h => h.File, StringComparer.Ordinal).ThenBy(h => h.Line).ToList();
    }

    private static List<string> TypedWriteProblems(IReadOnlyList<TypedWrite> hits, IReadOnlyList<ApprovedTypedWriter> approved)
    {
        var problems = new List<string>();
        foreach (var group in hits.GroupBy(h => h.File))
        {
            var entry = approved.FirstOrDefault(a => a.File == group.Key);
            var lines = string.Join(", ", group.Select(h => $"{h.Line} {h.What}"));
            if (entry is null)
                problems.Add($"NEW typed document lookup write: {group.Key} (line {lines}). An update re-files a document through the "
                             + "email-document write gate; a create is reviewed and listed here with its reason.");
            else if (group.Count() != entry.Writes)
                problems.Add($"Approved typed writer {group.Key} now makes {group.Count()} typed lookup writes (line {lines}); it is "
                             + $"approved for {entry.Writes}. Review that each is a create, then update the count.");
        }

        foreach (var entry in approved.Where(a => hits.All(h => h.File != a.File)))
            problems.Add($"STALE approved typed writer {entry.File}: it no longer writes a typed document lookup. Remove it.");

        return problems;
    }

    // ── Rule C ────────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A keyed link-column write in a method that names a document table.</summary>
    private sealed record KeyedWrite(string File, int Line, string Key, string Class, string Method)
    {
        public bool Gated { get; set; }
    }

    /// <summary>A reviewed ungated keyed-write method of today: where, how many, and why it cannot reach a document's links.</summary>
    private sealed record KeyedWriter(string File, string Class, string Method, int Sites, string Reason);

    /// <summary>The link columns a keyed write is checked for: the gate's trigger columns and every document link column.</summary>
    private static readonly Lazy<IReadOnlySet<string>> LinkColumns = new(() =>
        EmailDocumentWriteGate.TriggerColumns
            .Concat(DocumentLinkFields.All.Select(f => f.LogicalName))
            .Select(c => c.ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal));

    // A literal key written: an indexer or initializer assignment (["k"] = …), or Add / TryAdd / TryAddChange("k", …) with an
    // optional first argument (EmailDocumentWriteGate.TryAddChange(changes, "k", …)).
    private static readonly Regex KeyedIndexerWrite = new(@"\[\s*\$?@?""(?<key>[^""\\]+)""\s*\]\s*=(?![=>])", RegexOptions.Compiled);
    private static readonly Regex KeyedAddWrite = new(
        @"\b(?:Add|TryAdd|TryAddChange)\s*\(\s*(?:[A-Za-z_][\w.]*\s*,\s*)?\$?@?""(?<key>[^""\\]+)""\s*,", RegexOptions.Compiled);
    private static readonly Regex NamesADocumentTable = new(@"""[^""\r\n]*\bsprk_documents?\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>A key as a column: lower case, <c>@odata.bind</c> and the <c>_x_value</c> wrapping removed.</summary>
    private static string KeyColumn(string key)
    {
        var column = key.Trim().ToLowerInvariant();
        if (column.EndsWith("@odata.bind", StringComparison.Ordinal))
            column = column[..^"@odata.bind".Length];
        if (column.StartsWith('_') && column.EndsWith("_value", StringComparison.Ordinal))
            column = column[1..^"_value".Length];
        return column;
    }

    /// <summary>Every keyed link-column write inside a method whose code names <c>sprk_document</c> or <c>sprk_documents</c>
    /// (in a string), with whether the gate is asked (and its result used) before it; and the problems against
    /// <paramref name="baseline"/> (a ratchet: a new method, a changed count, and a stale entry all fail).</summary>
    private static (List<KeyedWrite> Writes, List<string> Problems) KeyedWrites(
        IReadOnlyList<ParsedFile> files, IReadOnlyList<KeyedWriter> baseline)
    {
        var (askers, _) = Askers(files);
        var writes = new List<KeyedWrite>();
        foreach (var file in files)
        {
            foreach (var match in KeyedIndexerWrite.Matches(file.Code).Concat(KeyedAddWrite.Matches(file.Code)))
            {
                // Code only: the match must start outside a string (Blank keeps code, blanks string contents).
                if (file.Blank[match.Index] != file.Code[match.Index] || !LinkColumns.Value.Contains(KeyColumn(match.Groups["key"].Value)))
                    continue;
                if (file.MethodAt(match.Index) is not { } method
                    || !NamesADocumentTable.IsMatch(file.Code[(method.Open + 1)..method.Close]))
                {
                    continue;
                }

                writes.Add(new KeyedWrite(file.File, SourceScan.LineOf(file.Blank, match.Index), match.Groups["key"].Value,
                    method.Class, method.Name)
                {
                    Gated = GatedAt(method, match.Index, files, askers, new HashSet<string>()),
                });
            }
        }

        var problems = new List<string>();
        foreach (var group in writes.Where(w => !w.Gated).GroupBy(w => (w.File, w.Class, w.Method)))
        {
            var entry = baseline.FirstOrDefault(b => (b.File, b.Class, b.Method) == group.Key);
            var lines = string.Join(", ", group.Select(w => $"{w.Line} \"{w.Key}\""));
            if (entry is null)
                problems.Add($"UNGATED keyed link write: {group.Key.File} {group.Key.Class}.{group.Key.Method} (line {lines}). A method that "
                             + "names a document table writes a link column by key: ask the email-document write gate (and use its "
                             + "result) before it.");
            else if (group.Count() != entry.Sites)
                problems.Add($"Baseline entry {entry.File} {entry.Class}.{entry.Method} now has {group.Count()} ungated keyed writes "
                             + $"(line {lines}); it lists {entry.Sites}. A new one is gated; a removed one lowers the count.");
        }

        foreach (var entry in baseline.Where(b => !writes.Any(w => !w.Gated && (w.File, w.Class, w.Method) == (b.File, b.Class, b.Method))))
            problems.Add($"STALE baseline entry {entry.File} {entry.Class}.{entry.Method}: no ungated keyed write matches it. Remove it.");

        return (writes.OrderBy(w => w.File, StringComparer.Ordinal).ThenBy(w => w.Line).ToList(), problems);
    }

    // ── the compiled companion ────────────────────────────────────────────────────────────────────────────────────────

    private sealed record CompiledCaller(string Kind, string Class, string Type);

    private static readonly Lazy<HashSet<(string Class, string Method)>> CompiledAskers = new(() =>
        IlCallScan.MethodReferences(typeof(EmailDocumentWriteGate).Assembly.GetTypes())
            .Where(r => r.Target.DeclaringType == typeof(EmailDocumentWriteGate) && r.Target.Name == nameof(EmailDocumentWriteGate.DecideAsync))
            .SelectMany(r => new[]
            {
                (IlCallScan.Outermost(r.Caller).Name, IlCallScan.SourceMethodName(r.Caller, r.CallerMethod)),
                // A lambda's body is named after its method (<Method>b__N_M).
                (IlCallScan.Outermost(r.Caller).Name, Regex.Match(r.CallerMethod.Name, "^<(?<m>[^>]+)>").Groups["m"].Value),
            })
            .ToHashSet());

    private static List<CompiledCaller> CompiledSignalCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Select(r => (r.Caller, Kind: r.Target switch
            {
                { Name: nameof(IRecordOwnershipResolver.ReparentAsync), DeclaringType: { } owner }
                    when typeof(IRecordOwnershipResolver).IsAssignableFrom(owner) => "S1",
                { Name: nameof(OwnedChildWrite.RefileAsync), DeclaringType: { } owner } when owner == typeof(OwnedChildWrite) => "S2",
                { Name: nameof(DocumentRefileCore.RefileAsync), DeclaringType: { } owner } when owner == typeof(DocumentRefileCore) => "S3",
                { Name: nameof(ChildRecordEndpoints.UpdateAsync), DeclaringType: { } owner } when owner == typeof(ChildRecordEndpoints) => "S4",
                { Name: nameof(DecisionRouteCores.UpdateChildAsync), DeclaringType: { } owner } when owner == typeof(DecisionRouteCores) => "S5",
                _ => null,
            }))
            .Where(r => r.Kind is not null)
            .Select(r => new CompiledCaller(r.Kind!, IlCallScan.Outermost(r.Caller).Name.Split('`')[0], IlCallScan.Outermost(r.Caller).FullName!))
            .Distinct()
            .ToList();

    private static List<string> UnseenCompiledCallers(IReadOnlyList<CompiledCaller> compiled, IReadOnlyList<SignalCall> seen) =>
        compiled
            .Where(c => !seen.Any(s => s.Kind == c.Kind && s.OuterClass == c.Class))
            .Select(c => $"UNSEEN compiled reference ({c.Kind}): {c.Type} references the signal method, but the source scan sees no "
                         + "call of it in that class (a method group, a stored DocumentRefileCore, or another shape the text cannot "
                         + "read). Call it directly so the guard can read it.")
            .ToList();

    // ── parsing ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Lazy<IReadOnlyList<ParsedFile>> Production = new(() =>
        SourceScan.ServerSourceFiles()
            .Select(f => (File: SourceScan.Relative(f).Replace('\\', '/'), Path: f))
            .Where(f => f.File.StartsWith(BffPrefix, StringComparison.Ordinal))
            .Select(f => ParseOne(f.File, SourceScan.ReadText(f.Path)))
            .ToList());

    private static IReadOnlyList<ParsedFile> ProductionFiles() => Production.Value;

    private static IReadOnlyList<ParsedFile> Parse(params (string File, string Text)[] files) =>
        files.Select(f => ParseOne(BffPrefix + f.File, f.Text)).ToList();

    private static ParsedFile ParseOne(string file, string original)
    {
        var (code, blank) = Lex(original);
        var blocks = BlocksOf(blank);
        var methods = new List<MethodText>();
        foreach (var block in blocks.Where(b => b.Kind == BlockKind.Method))
        {
            if (blocks.Any(o => o.Kind == BlockKind.Method && o.Open < block.Open && block.Close < o.Close))
                continue;
            var types = blocks.Where(t => t.Kind == BlockKind.Type && t.Open < block.Open && block.Close < t.Close).OrderBy(t => t.Open).ToList();
            methods.Add(new MethodText(null!, types.Count == 0 ? "" : types[^1].Name, types.Count == 0 ? "" : types[0].Name,
                block.Name, block.HeaderStart, block.Open, block.Close, block.IsPrivate));
        }

        // A local function is a callable inside a method, not a method of its own.
        var finalBlocks = blocks
            .Select(b => b.Kind == BlockKind.Method && !methods.Any(m => m.Open == b.Open) ? b with { Kind = BlockKind.Callable } : b)
            .ToList();
        methods.AddRange(ExpressionBodiedMethods(blank, finalBlocks));
        var parsed = new ParsedFile { File = file, Original = original, Code = code, Blank = blank, Blocks = finalBlocks };
        parsed.Methods.AddRange(methods.Select(m => m with { Owner = parsed }));
        return parsed;
    }

    /// <summary>
    /// The expression-bodied methods (<c>Task X(…) =&gt; …;</c>) declared directly in each type: a member-level segment (between
    /// <c>;</c> and member blocks) with a top-level <c>=&gt;</c> whose header is a method's. Body: from the arrow to the <c>;</c>.
    /// </summary>
    private static IEnumerable<MethodText> ExpressionBodiedMethods(string blank, IReadOnlyList<Block> blocks)
    {
        var types = blocks.Where(b => b.Kind == BlockKind.Type).ToList();
        foreach (var type in types)
        {
            var outer = types.Where(t => t.Open <= type.Open && type.Close <= t.Close).OrderBy(t => t.Open).First().Name;
            var segment = type.Open + 1;
            var depth = 0;
            var arrow = -1;
            for (var i = type.Open + 1; i < type.Close; i++)
            {
                var c = blank[i];
                if (arrow < 0 && depth == 0 && c == '{')
                {
                    // A member block or a nested type: skip it; the next member starts after it.
                    i = blocks.First(b => b.Open == i).Close;
                    segment = i + 1;
                    continue;
                }

                if (c is '(' or '[' or '{')
                    depth++;
                else if (c is ')' or ']' or '}')
                    depth--;
                else if (depth == 0 && arrow < 0 && c == '=' && i + 1 < type.Close && blank[i + 1] == '>')
                    arrow = i;
                else if (depth == 0 && c == ';')
                {
                    if (arrow >= 0 && Classify(blank[segment..arrow]) is { Kind: BlockKind.Method } member)
                    {
                        var start = segment + (blank[segment..arrow].Length - blank[segment..arrow].TrimStart().Length);
                        yield return new MethodText(null!, type.Name, outer, member.Name, start, arrow + 1, i, member.IsPrivate);
                    }

                    segment = i + 1;
                    arrow = -1;
                }
            }
        }
    }

    private static IReadOnlyList<Block> BlocksOf(string blank)
    {
        var blocks = new List<Block>();
        var stack = new Stack<int>();
        for (var i = 0; i < blank.Length; i++)
        {
            if (blank[i] == '{')
            {
                stack.Push(i);
            }
            else if (blank[i] == '}' && stack.Count > 0)
            {
                var open = stack.Pop();
                var headerStart = blank.LastIndexOfAny([';', '{', '}'], Math.Max(0, open - 1)) + 1;
                var (kind, name, isPrivate) = Classify(blank[headerStart..open]);
                blocks.Add(new Block(headerStart, open, i, kind, name, isPrivate));
            }
        }

        return blocks.OrderBy(b => b.Open).ToList();
    }

    private static readonly Regex LeadingAttributes = new(@"^\s*(?:\[[^\[\]]*\]\s*)+", RegexOptions.Compiled);
    private static readonly Regex TypeHeader = new(@"\b(?:class|struct|record|interface|enum)\s+(?<name>[A-Za-z_]\w*)", RegexOptions.Compiled);
    private static readonly Regex CtorInitializer = new(@"\)\s*:\s*(?:base|this)\s*\(.*\)\s*$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex WhereClause = new(@"\)\s*where\s+\w+\s*:.*$", RegexOptions.Compiled | RegexOptions.Singleline);

    private static (BlockKind Kind, string Name, bool IsPrivate) Classify(string header)
    {
        var h = header.Trim();
        if (h.EndsWith("=>", StringComparison.Ordinal) || Regex.IsMatch(h, @"\bdelegate\s*(?:\([^()]*\))?$"))
            return (BlockKind.Callable, "", false);

        h = LeadingAttributes.Replace(h, string.Empty);
        if (TypeHeader.Match(h) is { Success: true } type && !h.Contains('='))
            return (BlockKind.Type, type.Groups["name"].Value, false);

        h = CtorInitializer.Replace(h, ")");
        h = WhereClause.Replace(h, ")").TrimEnd();
        if (!h.EndsWith(')'))
            return (BlockKind.Other, "", false);

        var depth = 0;
        var open = -1;
        for (var i = h.Length - 1; i >= 0; i--)
        {
            if (h[i] == ')')
                depth++;
            else if (h[i] == '(' && --depth == 0)
            {
                open = i;
                break;
            }
        }

        if (open < 0)
            return (BlockKind.Other, "", false);

        var before = h[..open].TrimEnd();
        if (before.EndsWith('>'))
        {
            var lt = before.LastIndexOf('<');
            if (lt < 0)
                return (BlockKind.Other, "", false);
            before = before[..lt].TrimEnd();
        }

        var name = Regex.Match(before, @"(?<![\w.])(?<name>[A-Za-z_]\w*)$");
        if (!name.Success || NotMethodNames.Contains(name.Groups["name"].Value))
            return (BlockKind.Other, "", false);

        var prefix = before[..name.Index].TrimEnd();
        if (prefix.Length == 0 || prefix.Contains('=') || prefix.EndsWith('.') || Regex.IsMatch(prefix, @"\bnew$"))
            return (BlockKind.Other, "", false);

        var isPrivate = !Regex.IsMatch(prefix, @"\b(?:public|internal|protected)\b");
        return (BlockKind.Method, name.Groups["name"].Value, isPrivate);
    }

    /// <summary>
    /// The text twice, offsets kept: <c>Code</c> with comments blanked; <c>Blank</c> with comments AND the contents of string
    /// and character literals blanked (quotes kept, new lines kept). Handles verbatim, interpolated (holes with nested strings)
    /// and raw strings.
    /// </summary>
    private static (string Code, string Blank) Lex(string text)
    {
        var code = text.ToCharArray();
        var blank = text.ToCharArray();

        void BlankRange(char[] target, int from, int to)
        {
            for (var i = from; i < to && i < target.Length; i++)
            {
                if (target[i] is not '\n' and not '\r')
                    target[i] = ' ';
            }
        }

        char At(int i) => i < text.Length ? text[i] : '\0';

        int ScanCode(int i, bool stopAtBrace)
        {
            var depth = 0;
            while (i < text.Length)
            {
                var c = text[i];
                if (c == '/' && At(i + 1) == '/')
                {
                    var end = text.IndexOf('\n', i);
                    end = end < 0 ? text.Length : end;
                    BlankRange(code, i, end);
                    BlankRange(blank, i, end);
                    i = end;
                }
                else if (c == '/' && At(i + 1) == '*')
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? text.Length : end + 2;
                    BlankRange(code, i, end);
                    BlankRange(blank, i, end);
                    i = end;
                }
                else if (c == '\'')
                {
                    var end = text.IndexOf('\'', At(i + 1) == '\\' ? i + 3 : i + 2);
                    end = end < 0 ? text.Length - 1 : end;
                    BlankRange(blank, i + 1, end);
                    i = end + 1;
                }
                else if (c == '"' || ((c == '$' || c == '@') && IsStringStart(i)))
                {
                    i = ScanString(i);
                }
                else
                {
                    if (c == '{')
                        depth++;
                    else if (c == '}')
                    {
                        if (stopAtBrace && depth == 0)
                            return i;
                        depth--;
                    }

                    i++;
                }
            }

            return i;
        }

        bool IsStringStart(int i)
        {
            if (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_'))
                return false;
            var j = i;
            while (j < text.Length && text[j] is '$' or '@')
                j++;
            return j < text.Length && text[j] == '"';
        }

        int ScanString(int i)
        {
            var dollars = 0;
            var verbatim = false;
            while (text[i] is '$' or '@')
            {
                if (text[i] == '$')
                    dollars++;
                else
                    verbatim = true;
                i++;
            }

            var quotes = 0;
            while (At(i + quotes) == '"')
                quotes++;

            if (quotes >= 3)
            {
                var fence = new string('"', quotes);
                var end = text.IndexOf(fence, i + quotes, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end;
                BlankRange(blank, i + quotes, end);
                return Math.Min(text.Length, end + quotes);
            }

            var start = i + 1;
            var j = start;
            while (j < text.Length)
            {
                var c = text[j];
                if (verbatim && c == '"' && At(j + 1) == '"')
                {
                    j += 2;
                }
                else if (c == '"')
                {
                    break;
                }
                else if (!verbatim && c == '\\')
                {
                    j += 2;
                }
                else if (!verbatim && c == '\n')
                {
                    break;
                }
                else if (dollars > 0 && c == '{' && At(j + 1) == '{')
                {
                    j += 2;
                }
                else if (dollars > 0 && c == '{')
                {
                    j = ScanCode(j + 1, stopAtBrace: true) + 1;
                }
                else
                {
                    j++;
                }
            }

            BlankRange(blank, start, Math.Min(j, text.Length));
            return Math.Min(text.Length, j + 1);
        }

        ScanCode(0, stopAtBrace: false);
        return (new string(code), new string(blank));
    }

    private static string Describe(IEnumerable<Site> sites) =>
        string.Join("; ", sites.Select(s => $"{s.File}:{s.Line} {s.Kind} {s.Class}.{s.Method?.Name ?? "-"}{(s.Gated ? " gated" : "")}"));

    // ── seeded source ─────────────────────────────────────────────────────────────────────────────────────────────────

    private const string SeededUngatedWriters = """
        namespace Seeded;
        internal sealed class SeededWriters
        {
            internal async Task VariableTableAsync(string table, Guid id)
            {
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);
            }

            internal async Task MixedCaseLiteralAsync(Guid id)
            {
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = "Sprk_Document", RecordId = id }, Write, ct);
            }

            internal async Task PrebuiltAsync(RecordReparent request)
            {
                var gateText = "EmailDocumentWriteGate gate; gate.DecideAsync(id, changes, ct)";
                await _ownership.ReparentAsync(request, Write, ct);
            }

            internal async Task CoreAsync(Guid id)
            {
                var outcome = await new DocumentRefileCore(_ownership, _restamper, _children, _logger)
                    .RefileAsync(new DocumentRefileRequest { DocumentId = id }, ct);
            }

            internal async Task OwnedChildAsync(string tablename, Guid id)
            {
                // EmailDocumentWriteGate gate = ...; await gate.DecideAsync(id, changes, ct);   (a comment is no gate)
                var outcome = await OwnedChildWrite.RefileAsync(_dataverse, _ownership, tablename, id, set, key, item, oid, ct);
            }

            internal Task<IResult> ChildRecordAsync(string table, Guid id) =>
                ChildRecordEndpoints.UpdateAsync(table, id, body, user, ownership, restamper, children, httpContext, logger, ct);

            internal Task<RouteReply> DecisionAsync(string table, Guid id) => Cores.UpdateChildAsync(http, table, id, body, ct);
        }
        """;

    private const string SeededLateGate = """
        namespace Seeded;
        internal sealed class SeededLateGate
        {
            internal async Task TooLateAsync(string table, Guid id)
            {
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);
                var decision = await _gate.DecideAsync(id, changes, ct);
                EmailDocumentWriteGate unused = null;
            }

            internal async Task LambdaNotRunAsync(string table, Guid id)
            {
                Func<Task> never = async () =>
                {
                    var gate = _services.GetRequiredService<EmailDocumentWriteGate>();
                    await gate.DecideAsync(id, changes, ct);
                };
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);
            }

            internal async Task GatedCallerAsync(string table, Guid id)
            {
                await AskGateAsync(id);
                await HelperAsync(table, id);
            }

            internal async Task UngatedCallerAsync(string table, Guid id)
            {
                await HelperAsync(table, id);
            }

            private async Task HelperAsync(string table, Guid id)
            {
                var outcome = await OwnedChildWrite.RefileAsync(_dataverse, _ownership, table, id, set, key, item, oid, ct);
            }

            private async Task AskGateAsync(Guid id)
            {
                var gate = _services.GetRequiredService<EmailDocumentWriteGate>();
                if ((await gate.DecideAsync(id, changes, ct)).Decision != EmailDocumentWriteDecision.Unchanged)
                    throw new InvalidOperationException();
            }
        }
        """;

    private const string SeededListedWithoutEvidence = """
        namespace Seeded;
        internal sealed class SeededListed
        {
            internal async Task PushAsync(string targetEntity, Guid id)
            {
                if (InheritedAccessPermission.RefuseAppOnlyWrite(targetEntity, keys) is { } refused)
                    return;
                await ownership.ReparentAsync(new RecordReparent { EntityLogicalName = targetEntity, RecordId = id }, Write, ct);
            }

            internal async Task OtherAsync(string targetEntity, Guid id)
            {
                await ownership.ReparentAsync(new RecordReparent { EntityLogicalName = targetEntity, RecordId = id }, Write, ct);
            }
        }
        """;

    private const string SeededGated = """
        namespace Seeded;
        internal sealed class SeededGated
        {
            private readonly EmailDocumentWriteGate _gate;

            internal async Task DirectAsync(string table, Guid id)
            {
                if (await _gate.DecideAsync(id, changes, ct) is { Decision: not EmailDocumentWriteDecision.Unchanged })
                    return;
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);
            }

            internal async Task ThroughHelperAsync(string table, Guid id)
            {
                if (await RefuseLinkChangeAsync(id) is { } refusal)
                    throw refusal;
                await ChildRecordEndpoints.UpdateAsync(table, id, body, user, ownership, restamper, children, httpContext, logger, ct);
            }

            internal async Task ThroughAnotherClassAsync(string table, Guid id, HttpContext context)
            {
                var decided = await Sprk.Bff.Api.Api.SeededAskerElsewhere.AskAsync(id, context);
                var refile = await new Sprk.Bff.Api.Services.Documents.DocumentRefileCore(a, b, c, d)
                    .RefileAsync(new DocumentRefileRequest { DocumentId = id }, ct);
            }

            internal async Task ExecuteAsync(string tablename, Guid id)
            {
                if (await RefuseLinkChangeAsync(id) is { } refusal)
                    return;
                var step = await RefileStepAsync(tablename, id);
            }

            private async Task<RefileOutcome> RefileStepAsync(string tablename, Guid id) =>
                await this.RefileStepCoreAsync(tablename, id);

            private async Task<RefileOutcome> RefileStepCoreAsync(string tablename, Guid id)
            {
                return await OwnedChildWrite.RefileAsync(_dataverse, _ownership, tablename, id, set, key, item, oid, ct);
            }

            private async Task<Exception?> RefuseLinkChangeAsync(Guid id)
            {
                var decision = await _gate.DecideAsync(id, changes, ct);
                return decision.Decision == EmailDocumentWriteDecision.Refuse ? new Exception() : null;
            }

            internal async Task NotADocumentAsync(Guid id)
            {
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = "sprk_communication", RecordId = id }, Write, ct);
                await OwnedChildWrite.RefileAsync(_dataverse, _ownership, "sprk_todo", id, set, key, item, oid, ct);
                await ChildRecordEndpoints.UpdateAsync("sprk_event", id, body, user, ownership, restamper, children, httpContext, logger, ct);
                await Cores.UpdateChildAsync(http, "sprk_todo", id, body, ct);
                // await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table }, Write, ct);
                var text = "await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table }, Write, ct);";
                var verbatim = @"OwnedChildWrite.RefileAsync(a, b, table)";
                var interpolated = $"{(id == Guid.Empty ? "x" : "OwnedChildWrite.RefileAsync(a, b, table)")} new DocumentRefileCore(a).RefileAsync(r)";
            }

            public Task<RecordOwnerResolution> ReparentAsync(RecordReparent request, Func<CancellationToken, Task> apply, CancellationToken ct)
            {
                return Task.FromResult<RecordOwnerResolution>(null!);
            }
        }
        """;

    private const string SeededAskerElsewhere = """
        namespace Sprk.Bff.Api.Api;
        internal static class SeededAskerElsewhere
        {
            internal static async Task<bool> AskAsync(Guid id, HttpContext context)
            {
                var gate = context.RequestServices.GetRequiredService<EmailDocumentWriteGate>();
                return (await gate.DecideAsync(id, changes, ct)).Decision == EmailDocumentWriteDecision.Unchanged;
            }
        }
        """;

    private const string SeededIgnoredGate = """
        namespace Seeded;
        internal sealed class SeededIgnoredGate
        {
            private readonly EmailDocumentWriteGate _gate;

            internal async Task BareCallAsync(string table, Guid id)
            {
                await _gate.DecideAsync(id, changes, ct).ConfigureAwait(false);
                await _ownership.ReparentAsync(new RecordReparent { EntityLogicalName = table, RecordId = id }, Write, ct);
            }

            internal async Task DiscardAsync(string table, Guid id)
            {
                _ = await _gate.DecideAsync(id, changes, ct);
                await OwnedChildWrite.RefileAsync(_dataverse, _ownership, table, id, set, key, item, oid, ct);
            }

            internal async Task UnreadAsync(string table, Guid id)
            {
                var decision = await _gate.DecideAsync(id, changes, ct);
                await ChildRecordEndpoints.UpdateAsync(table, id, body, user, ownership, restamper, children, httpContext, logger, ct);
                Log(decision);
            }
        }
        """;

    private const string SeededKeyedWrites = """
        namespace Seeded;
        internal sealed class SeededKeyed
        {
            private readonly EmailDocumentWriteGate _gate;

            internal async Task PlainDictionaryAsync(Guid id, Guid matter)
            {
                var changes = new Dictionary<string, object?>();
                changes["sprk_matter"] = matter;
                await _client.UpdateAsync("sprk_documents", id, changes, ct);
            }

            internal async Task EntityIndexerAsync(Guid id, Guid contact)
            {
                var row = new Entity("sprk_document", id);
                row["sprk_relatedcontact"] = new EntityReference("contact", contact);
                await _service.UpdateAsync(row, ct);
            }

            internal async Task AddAsync(Guid id, Guid matter)
            {
                var payload = new Dictionary<string, object?>();
                payload.Add("sprk_Matter@odata.bind", $"/sprk_matters({matter})");
                await _http.PatchAsync($"sprk_documents({id})", payload, ct);
            }

            internal async Task IgnoredResultAsync(Guid id, Guid project)
            {
                await _gate.DecideAsync(id, changes, ct);
                changes["sprk_project"] = project;
                await _client.UpdateAsync("sprk_documents", id, changes, ct);
            }
        }
        """;

    private const string SeededKeyedSafe = """
        namespace Seeded;
        internal sealed class SeededKeyedSafe
        {
            private readonly EmailDocumentWriteGate _gate;
            private static readonly Dictionary<string, string> Map = new() { ["sprk_matter"] = "sprk_documents" };

            internal async Task GatedAsync(Guid id, Guid matter)
            {
                if (await _gate.DecideAsync(id, changes, ct) is { Decision: not EmailDocumentWriteDecision.Unchanged })
                    return;
                changes["sprk_matter"] = matter;
                await _client.UpdateAsync("sprk_documents", id, changes, ct);
            }

            internal async Task AssignedAndReadAsync(Guid id, Guid matter)
            {
                var decision = await _gate.DecideAsync(id, changes, ct).ConfigureAwait(false);
                if (decision.Decision != EmailDocumentWriteDecision.OwnRefile)
                    return;
                var row = new Entity("sprk_document", id);
                row["sprk_matter"] = new EntityReference("sprk_matter", matter);
                EmailDocumentWriteGate.TryAddChange(changes, "sprk_relatedmatter", null);
            }

            internal void NotADocument(Guid id, Guid matter)
            {
                var row = new Entity("sprk_event", id);
                row["sprk_matter"] = new EntityReference("sprk_matter", matter);
            }

            internal void ReadsCommentsAndStrings(Entity row)
            {
                var table = "sprk_document";
                var matter = row["sprk_matter"];
                if (row["sprk_matter"] == null)
                    return;
                changes["sprk_name"] = "x";
                // row["sprk_matter"] = id;
                var verbatim = @"row[""sprk_matter""] = id";
                var escaped = "changes[\"sprk_project\"] = id";
            }
        }
        """;

    private const string SeededTypedWrites = """
        namespace Seeded;
        internal sealed class SeededTyped
        {
            void A(UpdateDocumentRequest request) { request.MatterLookup = id; }
            void B() { var r = new UpdateDocumentRequest { Name = "x", ParentDocumentLookup = parent }; }
            void C() { create.RelatedCommunicationId ??= other; }
            void D() { EmailDocumentFilingMap.TryApply(create, targets); }
            void E() { _ = Spaarke.Dataverse.DocumentAssociationMap
                .TryApply(create, "sprk_matter", id); }
            internal static readonly string InvoiceLookup = "sprk_invoice";
            void F() { var same = request.MatterLookup == id; var read = request.IsEmailArchive; }
            void G() { var job = new UpdateDocumentRequest { SearchIndexed = true }; }
            void H() { var text = "MatterLookup = id"; } // request.MatterLookup = id;
        }
        """;
}

