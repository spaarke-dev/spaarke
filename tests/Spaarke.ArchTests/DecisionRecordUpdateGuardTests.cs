using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 064 slice R1a (uac-r2 ruling, 2026-12-23): the BFF updates an existing Decision Record in two ways only, its owner, and
/// the core record columns where the core-ancestor reconciliation sets them. No content column is updated, by any identity. The shared trust check
/// (<c>ApplicationDecisionRecord</c>) accepts a record the BFF changed last, and it may do so only while this holds.
/// </summary>
/// <remarks>
/// <para><b>What is scanned.</b> Every BFF and shared-library call of an update method that takes the table first (<see cref="UpdateMethods"/>), and
/// every SDK <c>Entity</c> built for an existing row (<c>new Entity(table, id)</c>) in a file that sends an <c>UpdateRequest</c> or writes on the SDK service. (1) A call that names
/// <c>sprk_decisionrecord</c>, by a literal or a constant, is <c>AssignAsync</c> in <c>GateDecisionRecordSharing</c>, which can change an owner only.
/// (2) A call whose table is not a constant is counted per file in <see cref="VariableTableUpdates"/>, with what keeps a content column of a Decision
/// Record out of it: a new call fails here until it is read and listed. (3) The files listed as reaching a Decision Record write the owner alone,
/// or the core-ancestor columns alone.</para>
/// <para><b>What other guards hold.</b> The generic field updates (<c>UpdateRecordFieldsAsync</c>, <c>UpdateExistingRecordFieldsAsync</c>,
/// <c>IDataverseUserClient.PatchAsync</c>) refuse the writer-only tables (<see cref="WriterOnlyTablesUpdateGuardTests"/>); a literal update of the
/// table and the writer's own shape are <see cref="DecisionRecordContextImmutabilityTests"/>; who holds Write on the table is
/// <see cref="SignalWriterRoleGuardTests"/>.</para>
/// <para><b>Limits.</b> A source scan: a table name built at run time, and a request sent by <c>HttpClient</c> directly, are seen only as far as the
/// call names the table. <b>Controls</b>: <see cref="Detectors_MustFireAndMustNotFire"/>.</para>
/// </remarks>
public sealed class DecisionRecordUpdateGuardTests
{
    private const string BffRoot = "src/server/api/Sprk.Bff.Api/";
    private const string OwnerSharing = BffRoot + "Services/Signals/GateDecisionRecordSharing.cs";
    private const string Reconciler = BffRoot + "Services/Access/SecureChildReconciler.cs";
    private const string Restamper = BffRoot + "Services/Dataverse/CoreAncestorRestamper.cs";

    private static readonly HashSet<string> DecisionRecordNames = new(StringComparer.OrdinalIgnoreCase) { "sprk_decisionrecord", "sprk_decisionrecords" };
    private static readonly HashSet<string> OwnerKeys = new(StringComparer.Ordinal) { "ownerid", "ownerid@odata.bind" };

    private static readonly string[] UpdateMethods =
    [
        "UpdateAsync", "UpdateIfRowVersionMatchesAsync", "UpdateIfMatchAsync", "UpdateRecordFieldsIfUnchangedAsync", "BulkUpdateAsync",
        "BulkUpdateIfRowVersionsMatchAsync", "AssignAsync", "UpsertAsync",
    ];

    private const string Service = "not a Dataverse table: a service of that name takes its own item";
    private const string Root = "a secure root's own table";
    private const string Generic = "a generic update core, which refuses the writer-only tables (WriterOnlyTablesUpdateGuardTests)";
    private const string AccessPermission = "the tables with an inherited Access Permission (InheritedAccessPermission.Tables)";
    private const string Finance = "a finance table, by its callers' constants";

    /// <summary>File → (calls whose table is not a constant, what keeps a Decision Record's content out of them).</summary>
    private static readonly IReadOnlyDictionary<string, (int Calls, string Why)> VariableTableUpdates = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        [BffRoot + "Api/ExternalAccess/ProvisionProjectEndpoint.cs"] = (4, Root),
        [BffRoot + "Api/ExternalAccess/UnsecureProjectEndpoint.cs"] = (2, Root),
        [BffRoot + "Api/Finance/ProcedureEndpoints.cs"] = (1, Service),
        [BffRoot + "Api/Finance/RuleSetEndpoints.cs"] = (1, Service),
        [BffRoot + "Api/Memory/MemoryGovernanceEndpoints.cs"] = (1, Service),
        [BffRoot + "Api/Memory/PinnedMemoryEndpoints.cs"] = (1, Service),
        [BffRoot + "Api/Ontology/OntologyAdminClassificationEndpoints.cs"] = (1, Service),
        [BffRoot + "Infrastructure/Dataverse/AssignCascadeChildOwners.cs"] = (1, "the owner bind only, on its own fixed list of platform tables"),
        [BffRoot + "Services/Access/ChildAccessPermissionReconciler.cs"] = (2, AccessPermission),
        [BffRoot + "Services/Access/ExternalTeamShareSynchronizer.cs"] = (1, "the owner only"),
        [BffRoot + "Services/Access/SecureChildReconciler.cs"] = (4, "reaches a Decision Record: the owner only (TheReconciler_WritesTheOwnerOnly)"),
        [BffRoot + "Services/Access/SecureRootInheritance.Cascade.cs"] = (2, "a work assignment or a project only, refused otherwise"),
        [BffRoot + "Services/Ai/Handlers/MemoryWriteHandler.cs"] = (1, Service),
        [BffRoot + "Services/Ai/Insights/Nodes/ObservationEmitterNodeExecutor.cs"] = (1, Service),
        [BffRoot + "Services/Ai/Nodes/UpdateRecordNodeExecutor.cs"] = (1, Generic),
        [BffRoot + "Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs"] = (2, "its own playbook run and node run rows"),
        [BffRoot + "Services/Ai/PublicContracts/ActionSeam.cs"] = (1, Generic),
        [BffRoot + "Services/Ai/PublicContracts/ComposeMemoryCapture.cs"] = (1, Service),
        [BffRoot + "Services/Ai/PublicContracts/PreferenceMemoryCapture.cs"] = (1, Service),
        [BffRoot + "Services/Communication/Access/DirectMessageOwnerStep.cs"] = (1, "the owner only, on a message and the content filed under it"),
        [BffRoot + "Services/Communication/EmailDocumentFilingMirror.CreateFiling.cs"] = (1, "the email's communication (a constant of the other part of the class)"),
        [BffRoot + "Services/Compose/ComposeCreateOnSavePromoter.cs"] = (1, "the document it saves"),
        [BffRoot + "Services/Dataverse/CoreAncestorResolver.cs"] = (4, AccessPermission),
        [BffRoot + "Services/Dataverse/CoreAncestorRestamper.cs"] = (1, "reaches a Decision Record: the core record columns only (TheRestamper_WritesTheCoreRecordColumnsOnly)"),
        [BffRoot + "Services/Dataverse/InvoiceFamilyLockedWrite.cs"] = (1, "the locked columns of the invoice family's tables; no other table has one"),
        [BffRoot + "Services/Dataverse/RecordOwnershipResolver.cs"] = (6, "a re-file; its callers refuse the writer-only tables or name another table (WriterOnlyTablesUpdateGuardTests)"),
        [BffRoot + "Services/ExternalAccess/ExternalAccessReconciliationJob.cs"] = (1, "an external grant or a membership, by its rules' constants"),
        [BffRoot + "Services/Finance/Coding/CodeSetProposalService.cs"] = (1, Finance),
        [BffRoot + "Services/Finance/CoreRecordFirmAssignmentService.cs"] = (1, "a core record's firm columns; the record's type is a core record"),
        [BffRoot + "Services/Finance/InvoiceCorrectionService.cs"] = (1, Finance),
        [BffRoot + "Services/Finance/InvoiceLifecycleService.cs"] = (1, Finance),
        [BffRoot + "Services/Finance/Procedures/ProcedureAssignmentService.cs"] = (2, Finance),
        [BffRoot + "Services/Finance/Procedures/ProcedureService.cs"] = (1, Finance),
        [BffRoot + "Services/Finance/Procedures/WriteRefusingEntityService.cs"] = (5, "refuses every write"),
        [BffRoot + "Services/Finance/RateCardImportService.cs"] = (1, "a rate card or a procedure version, by its callers' constants"),
        [BffRoot + "Services/Finance/RuleSetService.cs"] = (1, Finance),
        [BffRoot + "Services/RecordCreation/RecordCreationService.Repair.cs"] = (1, "Repair refuses the append-only table before it reads the row"),
        [BffRoot + "Services/Monitoring/DontMonitorService.cs"] = (1, "the flag only, on a table that has it (SignalGuardTerms.FlagTables); the preflight refuses another one"),
        [BffRoot + "Services/Records/Jobs/RecordPrefillJobHandler.cs"] = (3, "a stored draft of a form (RecordDraftStore), no Dataverse row"),
        [BffRoot + "Services/Records/Jobs/RecordPrefillQueue.cs"] = (2, "a stored draft of a form (RecordDraftStore), no Dataverse row"),
        [BffRoot + "Services/Rules/Admin/DocketingSettingsStore.cs"] = (1, "a policy or a policy version, by its one caller's constants"),
        [BffRoot + "Services/Rules/Execution/Outcomes/Fields/UpdateFieldHandler.cs"] = (1, "its own field writer; the route names the field, not a table"),
        [BffRoot + "Services/Signals/Actions/DecisionRouteCores.cs"] = (1, Generic),
        [BffRoot + "Services/Signals/OntologyWriterDataverseClient.cs"] = (3, "the writer's connection itself; each caller is a call of this scan"),
        ["src/server/shared/Spaarke.Dataverse/Bulk/BulkRecordWriter.cs"] = (1, "a load's update of its own landed row; a table the invariant registry does not admit is refused before any I/O, and a Decision Record is never registered (RecordInvariants)"),
        [BffRoot + "Services/Rules/Evaluation/RunRecorder.Candidate.cs"] = (2, "its own rules run rows, sprk_processingjob (a constant of the other part of the class)"),
        [BffRoot + "Services/Rules/Evaluation/RunRecorder.CloseChoice.cs"] = (2, "its own rules run rows, sprk_processingjob (a constant of the other part of the class)"),
        [BffRoot + "Services/Rules/Evaluation/RunRecorder.CloseFinish.cs"] = (1, "its own rules run rows, sprk_processingjob (a constant of the other part of the class)"),
        [BffRoot + "Services/Rules/Evaluation/RunRecorder.TaskChoice.cs"] = (1, "its own rules run rows, sprk_processingjob (a constant of the other part of the class)"),
        ["src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchStageRuns.Baseline.cs"] = (1, "its own stage run row, sprk_processingjob (a constant of the other part of the class)"),
        ["src/server/shared/Spaarke.Rules.Data/WholeRead.cs"] = (4, "refuses every write"),
        ["src/server/shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs"] = (7, "the BFF's connection itself; each caller is a call of this scan"),
    };

    private static readonly Regex Call = new(
        @"(?:(?<=[\w)\]!])\s*\??\.\s*(?<method>" + string.Join("|", UpdateMethods) + @")\s*|\bnew\s+(?:Microsoft\.Xrm\.Sdk\.)?(?<method>Entity)\s*)\(", RegexOptions.Compiled);

    private static readonly Regex Constant = new(
        @"\b(?:class|record|struct|interface)\s+(?<type>[A-Za-z_]\w*)|\b(?:const|static\s+readonly)\s+string\s+(?<name>\w+)\s*=\s*(?<value>""[^""]*""|[\w.]+)\s*;", RegexOptions.Compiled);

    /// <summary>A file that can send an SDK entity as an update; elsewhere such an entity is an in-memory row.</summary>
    private static readonly Regex SendsSdkEntities = new(@"\b(?:UpdateRequest|UpsertRequest|UpdateMultipleRequest|UpsertMultipleRequest|GetOrganizationService|IOrganizationService\w*|ServiceClient)\b", RegexOptions.Compiled);

    private sealed record Update(string File, int Line, string Method, string Table, string? Resolved, IReadOnlyList<string> Args);

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Files = new(() => SourceScan.ServerSourceFiles()
        .Select(path => (Name: SourceScan.Relative(path).Replace('\\', '/'), Path: path))
        .Where(f => f.Name.StartsWith(BffRoot, StringComparison.Ordinal) || f.Name.StartsWith("src/server/shared/", StringComparison.Ordinal))
        .ToDictionary(f => f.Name, f => SourceScan.CodeText(SourceScan.ReadLines(f.Path)), StringComparer.Ordinal));

    [Fact(DisplayName = "064 R1a: the only calls that name the Decision Record table for an update change its owner")]
    public void AnUpdateThatNamesTheTable_ChangesItsOwnerOnly()
    {
        var updates = UpdatesIn(Files.Value);

        Assert.Empty(NamedUpdateProblems(updates));
        Assert.Equal(2, updates.Count(u => u.File == OwnerSharing && u.Method == "AssignAsync")); // non-vacuity: the scan sees both
    }

    [Fact(DisplayName = "064 R1a: every update whose table is not a constant is listed with what keeps a Decision Record's content out of it")]
    public void EveryUpdateOfAVariableTable_IsListed()
    {
        var problems = CensusProblems(UpdatesIn(Files.Value), VariableTableUpdates);

        Assert.True(problems.Count == 0,
            "The BFF updates an existing Decision Record's owner and core record columns only (uac-r2, 2026-12-23). Read the call: it must refuse "
            + "sprk_decisionrecord, take its table from a fixed list without it, or write the owner alone; then list it in VariableTableUpdates:\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "064 R1a: the secure-child reconciler writes the owner and no other column")]
    public void TheReconciler_WritesTheOwnerOnly()
    {
        Assert.Empty(OwnerOnlyProblems(Reconciler, Files.Value));
    }

    [Fact(DisplayName = "064 R1a: the core-ancestor restamper writes the core record columns and no other column")]
    public void TheRestamper_WritesTheCoreRecordColumnsOnly()
    {
        Assert.Empty(StampOnlyProblems(Files.Value[Restamper]));
        Assert.All(CoreAncestorResolver.CoreAncestorLookups, l => Assert.StartsWith("sprk_regarding", l.LookupAttribute, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "064 R1a: the fixed lists the census rests on leave the Decision Record out, or refuse it")]
    public void TheFixedLists_LeaveTheDecisionRecordOut()
    {
        Assert.False(InheritedAccessPermission.AppliesTo("sprk_decisionrecord"));
        Assert.DoesNotContain("sprk_decisionrecord", Sprk.Bff.Api.Services.Access.SecureChildLineage.Roots);
        Assert.False(Sprk.Bff.Api.Services.Signals.SignalEvaluator.HasFlag("sprk_decisionrecord"));
        Assert.Contains("sprk_decisionrecord", Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.AppendOnlyTables);
        Assert.NotNull(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.RefuseWriterOnlyTableUpdate("sprk_decisionrecord"));
        Assert.Empty(InvoiceFamilyLockedWrite.Split("sprk_decisionrecord", [new("sprk_reason", "x"), new("ownerid", "x")]).Locked);
    }

    [Fact(DisplayName = "064 R1a: every caller of the trust check hands it the configured identities")]
    public void EveryCaller_HandsInTheConfiguredIdentities()
    {
        var module = Files.Value[BffRoot + "Infrastructure/DI/IpModule.cs"];
        var construction = Regex.Match(module, @"new\s+(?:[\w.]+\.)?IpRenewalDecisionWriter\s*\(");
        Assert.True(construction.Success);
        Assert.Contains(ArgumentsAt(module, construction.Index + construction.Length), a => a.Contains("RecordContainerResolver.BffApplicationIdsFrom(", StringComparison.Ordinal));
        Assert.Matches(@"bffApplicationIds:\s*(?:[\w.]+\.)?RecordContainerResolver\.BffApplicationIdsFrom\(configuration\)", Files.Value[BffRoot + "Api/Ip/IpEndpoints.cs"]);

        var problems = ReinstatementReaderProblems(module);
        Assert.True(problems.Count == 0, "Build IpReinstatementReader with the Ontology writer's identity and the configured BFF ids:\n  " + string.Join("\n  ", problems));
        Assert.Equal([BffRoot + "Infrastructure/DI/IpModule.cs"], Files.Value.Where(f => NewReinstatementReader.IsMatch(f.Value)).Select(f => f.Key));
    }

    private static readonly Regex NewReinstatementReader = new(@"\bnew\s+(?:[\w.:]+\.)?IpReinstatementReader\s*\(");

    /// <summary>What is wrong with the module's construction of the reinstatement reader: it is built once, with the identity that creates the Decision
    /// Records and the BFF's own application ids of the server's configuration, each written out at the call.</summary>
    private static List<string> ReinstatementReaderProblems(string module)
    {
        if (NewReinstatementReader.Matches(module) is not [var construction])
            return ["it is not built exactly once"];
        var arguments = ArgumentsAt(module, construction.Index + construction.Length);
        var problems = new List<string>();
        if (!Regex.IsMatch(arguments.ElementAtOrDefault(1) ?? "", @"\Asp\.GetRequiredService<(?:[\w.]+\.)?DecisionRecordWriter>\(\)\.WriterUserIdAsync\z"))
            problems.Add($"writer identity: {arguments.ElementAtOrDefault(1)}");
        if (!Regex.IsMatch(arguments.ElementAtOrDefault(2) ?? "",
                @"\A(?:[\w.]+\.)?RecordContainerResolver\.BffApplicationIdsFrom\(\s*sp\.GetRequiredService<(?:[\w.]+\.)?IConfiguration>\(\)\)\z"))
            problems.Add($"BFF application ids: {arguments.ElementAtOrDefault(2)}");
        return problems;
    }

    [Fact]
    public void ReinstatementReaderConstruction_MustFireAndMustNotFire()
    {
        const string writer = "sp.GetRequiredService<Sprk.Bff.Api.Services.Signals.DecisionRecordWriter>().WriterUserIdAsync";
        const string ids = "Sprk.Bff.Api.Infrastructure.Dataverse.RecordContainerResolver.BffApplicationIdsFrom(sp.GetRequiredService<IConfiguration>())";
        static List<string> Of(string writer, string ids) => ReinstatementReaderProblems(
            $"services.AddScoped(sp => new Sprk.Bff.Api.Services.Ip.IpReinstatementReader(\n    sp.GetRequiredService<IGenericEntityService>(),\n    {writer},\n    {ids},\n    log));");

        Assert.Empty(Of(writer, ids));
        // The reader at its place in the library, written out in full.
        static List<string> InTheLibrary(string writer, string ids) => ReinstatementReaderProblems($"new Spaarke.Rules.Data.IpReinstatementReader(e, {writer}, {ids}, log);");
        Assert.Empty(InTheLibrary(writer, ids));
        Assert.StartsWith("writer identity: ", Assert.Single(InTheLibrary("_ => Task.FromResult(Guid.Empty)", ids)));
        Assert.Contains(Files.Value.Keys, f => f == RulesDataLibrary.Folder + "IpReinstatementReader.cs");
        Assert.Empty(Of("sp.GetRequiredService<DecisionRecordWriter>().WriterUserIdAsync", "RecordContainerResolver.BffApplicationIdsFrom(\n        sp.GetRequiredService<IConfiguration>())"));

        foreach (var other in new[]
                 {
                     "new HashSet<Guid>()", "[]", "ImmutableHashSet<Guid>.Empty", "RecordContainerResolver.BffApplicationIdsFrom(new ConfigurationBuilder().Build())",
                     "new HashSet<Guid>(RecordContainerResolver.BffApplicationIdsFrom(sp.GetRequiredService<IConfiguration>()).Take(0))", "bffApplicationIds",
                 })
            Assert.StartsWith("BFF application ids: ", Assert.Single(Of(writer, other)));
        foreach (var other in new[]
                 {
                     "ct => sp.GetRequiredService<IGenericEntityService>().GetCurrentIdentityIdAsync(ct)", "_ => Task.FromResult(Guid.Empty)",
                     "sp.GetRequiredService<OtherWriter>().WriterUserIdAsync", "writerIdentity",
                 })
            Assert.StartsWith("writer identity: ", Assert.Single(Of(other, ids)));
        Assert.Equal(2, Of(ids, writer).Count);
        Assert.Single(ReinstatementReaderProblems("services.AddScoped<IpReinstatementReader>();"));
        Assert.Single(ReinstatementReaderProblems($"new IpReinstatementReader(e, {writer}, {ids}, log); new IpReinstatementReader(e, {writer}, {ids}, log);"));
    }

    [Fact(DisplayName = "064 R1a controls: the detectors fire on a content update and stay silent on an owner, a stamp and another table")]
    public void Detectors_MustFireAndMustNotFire()
    {
        const string ok = """
            class A {
                private const string Table = B.Record; private const string Other = "sprk_todo"; private const string OwnerColumn = "ownerid";
                void M() {
                    _writer.AssignAsync(Table, id, team, ct);
                    _dataverse.UpdateAsync(Other, id, fields, ct);
                    _dataverse.UpdateAsync("sprk_todo", id, fields, ct);
                    var created = new Entity(Table);
                    var ownerUpdate = new Dictionary<string, object> { [OwnerColumn] = Ref("team", id) };
                    _dataverse.UpdateAsync(table, id, ownerUpdate, ct);
                }
            }
            class B { internal const string Record = "sprk_decisionrecord"; void N() { _service.Execute(new UpdateRequest()); } }
            """;
        IReadOnlyDictionary<string, string> One(string code, string file = OwnerSharing) => new Dictionary<string, string>(StringComparer.Ordinal) { [file] = code };
        var listed = new Dictionary<string, (int, string)>(StringComparer.Ordinal) { [OwnerSharing] = (1, "control") };

        Assert.Empty(NamedUpdateProblems(UpdatesIn(One(ok))));
        Assert.Empty(CensusProblems(UpdatesIn(One(ok)), listed));
        Assert.Empty(OwnerOnlyProblems(OwnerSharing, One(ok)));

        // (1) a named update: another method, another file, a constant of another type, an SDK entity for an existing row
        Assert.Single(NamedUpdateProblems(UpdatesIn(One(ok.Replace("_writer.AssignAsync(Table,", "_writer.UpdateAsync(Table,", StringComparison.Ordinal)))));
        Assert.Single(NamedUpdateProblems(UpdatesIn(One(ok, "src/x.cs"))));
        Assert.Single(NamedUpdateProblems(UpdatesIn(One(ok.Replace("UpdateAsync(Other,", "UpdateIfRowVersionMatchesAsync(A.Table,", StringComparison.Ordinal)))));
        Assert.Single(NamedUpdateProblems(UpdatesIn(One(ok.Replace("new Entity(Table)", "new Entity(Table, id)", StringComparison.Ordinal)))));

        // (2) the census: a new call, a call gone, an unlisted file
        Assert.Single(CensusProblems(UpdatesIn(One(ok.Replace("\"sprk_todo\", id", "other, id", StringComparison.Ordinal))), listed));
        Assert.Single(CensusProblems(UpdatesIn(One("class A { }")), listed));
        Assert.Single(CensusProblems(UpdatesIn(One(ok, "src/x.cs")), new Dictionary<string, (int, string)>()));

        // (3) the owner alone
        Assert.NotEmpty(OwnerOnlyProblems(OwnerSharing, One(ok.Replace("Ref(\"team\", id) }", "Ref(\"team\", id), [\"sprk_reason\"] = \"x\" }", StringComparison.Ordinal))));
        Assert.NotEmpty(OwnerOnlyProblems(OwnerSharing, One(ok.Replace("_dataverse.UpdateAsync(table", "ownerUpdate[\"sprk_reason\"] = \"x\"; _dataverse.UpdateAsync(table", StringComparison.Ordinal))));
        Assert.NotEmpty(OwnerOnlyProblems(OwnerSharing, One(ok.Replace("id, ownerUpdate, ct", "id, Fields(), ct", StringComparison.Ordinal))));

        // (3) the core record columns alone
        const string stamps = "var column = CoreAncestorResolver.StampColumnFor(rootType); fields[column] = x; fields[stamp.LookupAttribute] = y;";
        Assert.Empty(StampOnlyProblems(stamps));
        Assert.NotEmpty(StampOnlyProblems(stamps + " fields[\"sprk_reason\"] = z;"));
        Assert.NotEmpty(StampOnlyProblems(stamps + " fields.Add(\"sprk_reason\", z);"));
        Assert.NotEmpty(StampOnlyProblems(stamps + " var column = Name();"));
        Assert.NotEmpty(StampOnlyProblems("nothing"));
    }

    // ---- Detectors ----

    private static List<string> NamedUpdateProblems(IEnumerable<Update> updates) => updates
        .Where(u => u.Resolved is { } table && DecisionRecordNames.Contains(table) && !(u.File == OwnerSharing && u.Method == "AssignAsync"))
        .Select(u => $"{u.File}:{u.Line}: {u.Method}({u.Table}, …) updates an existing Decision Record").ToList();

    private static List<string> CensusProblems(IEnumerable<Update> updates, IReadOnlyDictionary<string, (int Calls, string Why)> listed)
    {
        var found = updates.Where(u => u.Resolved is null).GroupBy(u => u.File, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return found.Keys.Union(listed.Keys).Order(StringComparer.Ordinal)
            .Where(file => found.GetValueOrDefault(file, []).Count != (listed.TryGetValue(file, out var entry) ? entry.Calls : 0))
            .Select(file => $"{file}: {found.GetValueOrDefault(file, []).Count} call(s), {(listed.TryGetValue(file, out var entry) ? entry.Calls : 0)} listed: "
                + string.Join("; ", found.GetValueOrDefault(file, []).Select(u => $"{u.Line} {u.Method}({u.Table})")))
            .ToList();
    }

    /// <summary>Every variable-table update of <paramref name="file"/> hands over a dictionary built with the owner alone and never added to.</summary>
    private static List<string> OwnerOnlyProblems(string file, IReadOnlyDictionary<string, string> files)
    {
        var code = files[file];
        var constants = ConstantsOf(files);
        var updates = UpdatesIn(files).Where(u => u.File == file && u.Resolved is null).ToList();
        if (updates.Count == 0)
            return [$"{file}: no update found; the scan lost its signal"];

        var problems = new List<string>();
        foreach (var update in updates)
        {
            var fields = update.Args.ElementAtOrDefault(2) ?? "";
            var name = Regex.Escape(fields);
            var built = Regex.Matches(code, @"\b" + name + @"\s*=\s*new\s+Dictionary<string,\s*object>[^{;]*\{(?<keys>[^;]*)\}\s*;");
            if (!Regex.IsMatch(fields, @"^\w+$") || built.Count == 0)
                problems.Add($"{file}:{update.Line}: the written columns ({fields}) are not a dictionary built in this file");
            else if (built.Any(b => Regex.Matches(b.Groups["keys"].Value, @"\[(?<key>[^\]]+)\]\s*=").Select(k => Resolve(k.Groups["key"].Value.Trim(), file, constants))
                         .Any(key => key is null || !OwnerKeys.Contains(key))))
                problems.Add($"{file}:{update.Line}: {fields} holds a column that is not the owner");
            else if (Regex.IsMatch(code, @"\b" + name + @"\s*(?:\[|\.(?:Add|TryAdd)\s*\()"))
                problems.Add($"{file}:{update.Line}: {fields} is added to after it is built");
        }

        return problems;
    }

    /// <summary>The restamper's <c>fields</c> hold the columns <c>CoreAncestorResolver</c> names for a core record, and nothing else.</summary>
    private static List<string> StampOnlyProblems(string code)
    {
        var keys = Regex.Matches(code, @"\bfields\s*\[(?<key>[^\]]+)\]\s*=(?!=)").Select(m => m.Groups["key"].Value.Trim()).ToList();
        var problems = keys.Where(k => k is not ("column" or "stamp.LookupAttribute")).Select(k => $"fields[{k}] is not a core record column").ToList();
        if (keys.Count == 0)
            problems.Add("no written column found; the scan lost its signal");
        problems.AddRange(Regex.Matches(code, @"\bvar\s+column\s*=\s*(?<value>[^;]+);").Select(m => m.Groups["value"].Value)
            .Where(v => !v.Contains("CoreAncestorResolver.StampColumnFor(", StringComparison.Ordinal)).Select(v => $"column = {v} is not CoreAncestorResolver's"));
        if (Regex.IsMatch(code, @"\bfields\s*\.(?:Add|TryAdd)\s*\("))
            problems.Add("fields is added to by a call");
        return problems;
    }

    // ---- The scan ----

    private static List<Update> UpdatesIn(IReadOnlyDictionary<string, string> files)
    {
        var constants = ConstantsOf(files);
        var updates = new List<Update>();
        foreach (var (file, code) in files)
        {
            foreach (Match call in Call.Matches(code))
            {
                var args = ArgumentsAt(code, call.Index + call.Length);
                var method = call.Groups["method"].Value;
                if (args.Count == 0 || (method == "Entity" && (args.Count < 2 || !SendsSdkEntities.IsMatch(code))))
                    continue; // new Entity(table) is a row to create
                updates.Add(new Update(file, SourceScan.LineOf(code, call.Groups["method"].Index), method, args[0], Resolve(args[0], file, constants), args));
            }
        }

        return updates;
    }

    /// <summary>(file or type name, constant name) → its value: a quoted text, or the name of another constant.</summary>
    private static Dictionary<(string Scope, string Name), string> ConstantsOf(IReadOnlyDictionary<string, string> files)
    {
        var constants = new Dictionary<(string, string), string>();
        foreach (var (file, code) in files)
        {
            var type = "";
            foreach (Match m in Constant.Matches(code))
            {
                if (m.Groups["type"].Success)
                {
                    type = m.Groups["type"].Value;
                    continue;
                }

                foreach (var scope in new[] { file, type })
                {
                    // Two constants of one name and different values: the Decision Record's wins, so the scan can only over-report.
                    var key = (scope, m.Groups["name"].Value);
                    if (!constants.TryGetValue(key, out var held) || !DecisionRecordNames.Contains(held.Trim('"')))
                        constants[key] = m.Groups["value"].Value;
                }
            }
        }

        return constants;
    }

    /// <summary>The text <paramref name="expression"/> stands for, through constants that name other constants; null when it is not a constant.</summary>
    private static string? Resolve(string expression, string file, IReadOnlyDictionary<(string Scope, string Name), string> constants)
    {
        for (var (value, hop) = (expression, 0); hop < 5; hop++)
        {
            if (Regex.Match(value, @"^""(?<text>[^""]*)""$") is { Success: true } literal)
                return literal.Groups["text"].Value;
            var parts = value.Split('.');
            if (!constants.TryGetValue(parts.Length == 1 ? (file, parts[0]) : (parts[^2], parts[^1]), out var next))
                return null;
            value = next;
        }

        return null;
    }

    /// <summary>The top-level arguments of the call whose list starts at <paramref name="start"/>, on one line each.</summary>
    private static List<string> ArgumentsAt(string code, int start)
    {
        var args = new List<string>();
        var (depth, from) = (0, start);
        for (var i = start; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '"':
                    for (i++; i < code.Length && code[i] != '"'; i++)
                        if (code[i] == '\\')
                            i++;
                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}' when depth > 0:
                    depth--;
                    break;
                case ')' or ',' when depth == 0:
                    var arg = Regex.Replace(code[from..i], @"\s+", " ").Trim();
                    if (arg.Length > 0)
                        args.Add(arg);
                    if (code[i] == ')')
                        return args;
                    from = i + 1;
                    break;
            }
        }

        return args;
    }
}
