using System.Reflection;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// field-mapping-server-write-path-r1 task 048 fix round 2 (owner decision 2026-11-05, D-204 extended to the general delete path):
/// a Signal, a Decision Record and a Budget Revision are changed only by their writers, so the general delete path refuses those
/// tables through <see cref="RecordTableRules.RefuseWriterOnlyTableDelete"/>, which reads the same registry flag the create and
/// update refusals read (<see cref="RecordTableRule.CreatedOnlyByItsWriter"/>). Sibling of <see cref="WriterOnlyTablesUpdateGuardTests"/>. Task 418 (uac-r2, 2026-12-12): the
/// delete refusal reads <see cref="RecordTableRule.GenericDeleteRefused"/>: every table refused on update is refused on delete, and the tables
/// refused on delete only are the explicit <see cref="DeleteOnlyRefusedTables"/>.
/// </summary>
/// <remarks>
/// <para><b>Which paths.</b> The only delete whose table a caller (or a playbook's configuration) chooses is the chat delete tool
/// (<c>DataverseDeleteRecordHandler</c>), which asks the check in both <c>ValidateChat</c> and <c>ExecuteChatAsync</c> and is pinned by
/// name. Every other BFF member that sends a delete through a scanned API (<c>IDataverseUserClient.DeleteAsync</c>,
/// <c>IGenericEntityService.DeleteAsync</c>, <c>DataverseWebApiClient.DeleteAsync</c>) either asks the check or is listed below with the
/// reason its table is fixed in code. A new delete path is therefore caught here and has to decide. <b>Closed list, no baseline</b>: a
/// listed member that now asks the check, or no longer sends a delete, fails the test.</para>
/// <para><b>Exempt: the method that implements a scanned API's <c>DeleteAsync</c></b> (task 049 fix round 1; narrowed in fix round 3).
/// A decorator of <c>IDataverseUserClient</c> (e.g. <c>CallerMetadataReadMemo</c>) implements <c>DeleteAsync</c> by passing the caller's
/// path on to the client it wraps. It chooses no table: its callers do, and the scan already sees each of them at its own call to that
/// API. So a call to a scanned API's <c>DeleteAsync</c> is not counted when the calling member IS the method that implements it: the
/// target of the type's interface map for an interface API, or an override of the class API's virtual <c>DeleteAsync</c>. The exemption
/// is by that method's identity, not by its name: another member that deletes is still counted, including an extra <c>DeleteAsync</c>
/// overload on the same type and an override of any other virtual that calls <c>base.DeleteAsync</c>.</para>
/// <para><b>One list.</b> The refusal equals the registry flag table by table, agrees with the update refusal and the chat create
/// tool's check, and its compiled body reads the flag (it cannot become a hand-written list).</para>
/// <para><b>Limit.</b> The scan sees only those three APIs; a future delete on another API (the Dataverse SDK client directly, a raw
/// HTTP call) would not be seen. Enforced by: this guard (ArchTests in CI and the Stop hook) and the behaviour tests
/// (<c>DataverseDeleteRecordHandlerTests</c>). <b>Controls</b>: <see cref="Detector_MustFireAndMustNotFire"/>.</para>
/// </remarks>
public class WriterOnlyTablesDeleteGuardTests
{
    /// <summary>
    /// spaarke-rules-engine-r1 task 418 (uac-r2 ruling A.1, guard split approved 2026-12-12): the tables whose GENERIC DELETE is refused
    /// although their update is not (<see cref="RecordTableRule.GenericDeleteOnlyRefused"/>). Explicit and closed: a registry row refused on
    /// delete but not on update must be listed here, and every listed table must be such a row.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> DeleteOnlyRefusedTables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_policy"] = "task 418 (uac-r2 A.1): a policy decides which rule is in force; its rule columns are writer-only, its rows are removed only on its administration page.",
        ["sprk_policyversion"] = "task 418 (uac-r2 A.1): removing a version changes which rule is in force as surely as rewriting its columns.",
        ["sprk_iprightlink"] = "spaarke-ip-module-r1 task 025 (coordinator 2026-12-09): a link is removed only by DELETE /api/ip/iprightlinks/{id}, which keeps the links a filing type requires.",
        ["sprk_iprenewal"] = "spaarke-ip-module-r1 task 063b (uac-r2 ruling 2026-12-17 (2)): a renewal period is written only by the BFF's app-only writers (W3, the import); no person deletes one, and the IP roles hold no Delete.",
    };

    /// <summary>Members that send a delete through a scanned API without the check, each with the reason its table is fixed in code.</summary>
    private static readonly IReadOnlyList<(Type Type, string Method, string Reason)> FixedTableDeletes = new[]
    {
        (typeof(Sprk.Bff.Api.Api.Ai.AnalysisEndpoints), "CompensatePromoteAnalysisDeleteAsync",
            "Compensates a promote: removes the sprk_analysis row it just created (AnalysisEntityLogicalName)."),
        (typeof(Sprk.Bff.Api.Services.Ai.PlaybookRuns.DetachedPlaybookRunner), "DeleteEmptyAnalysisAsync",
            "Removes the sprk_analysis row (PlaybookRunResultsReader.AnalysisEntitySet) THIS playbook start just created, as the caller (the caller's OBO client, never app-only), "
            + "when the start did not end Started and nothing will ever fill it (spaarkeai-mcp-bff-api-r2 task 037d, D-037-cleanup)."),
        (typeof(Sprk.Bff.Api.Api.Reporting.ReportingEndpoints), "CreateReport",
            "Rolls back the sprk_report row this create just wrote; a fixed table."),
        (typeof(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService), "RemoveOneMemberFamilyAsync",
            "Compensates a family-less IP right create (spaarke-ip-module-r1 task 021; owner 2026-12-08, E2): removes the sprk_ipfamily row "
            + "(IpFamilyInvariant.FamilyTable) THIS request just created when the right was not created; a fixed table."),
        (typeof(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService), "RunPostCreateRulesAsync",
            "Post-create refusal: deletes only the row this create just wrote, in the same table (uac-r2 2026-12-11: keep this wording; widening the delete must change this pin), when a post-create rule refused it (spaarke-ip-module-r1 task 051, FR-12: the second of two "
            + "concurrent class rows or design items); the table is the one the create wrote, which the create path has already checked is not a writer-only table."),
        (typeof(Sprk.Bff.Api.Api.Reporting.ReportingEndpoints), "DeleteReport",
            "Removes a sprk_report row by its own route; the path is built from the fixed set name sprk_reports."),
        (typeof(Sprk.Bff.Api.Api.SpeAdmin.ConfigEndpoints), "DeleteConfigAsync",
            "Removes a row of the route's own constant entity set (the SPE admin configuration table)."),
        (typeof(Sprk.Bff.Api.Api.SpeAdmin.EnvironmentEndpoints), "DeleteEnvironmentAsync",
            "Removes a row of the route's own constant entity set (the SPE admin environment table)."),
        (typeof(Sprk.Bff.Api.Services.Access.SecureRootInheritance), "CompleteIsolatedCreateAsync",
            "Removes the work assignment or project this call was just handed after creating it into isolation; its table comes from the create path, which refuses the three tables."),
        (typeof(Sprk.Bff.Api.Services.Communication.MessageAttachmentMaterializer), "CompensateAsync",
            "Rolls back the sprk_document row THIS MaterializeAsync call just created when its link-row create fails; the table is the "
            + "literal \"sprk_document\" (messaging-communication-app-r4, #3924)."),
        (typeof(Sprk.Bff.Api.Services.Communication.MessageAttachmentMaterializer), "UndoAsync",
            "Undoes one attachment THIS Message send stored when the send fails after its materialize step: the literal "
            + "\"sprk_communicationattachment\" link row, then CompensateAsync's sprk_document (messaging-communication-app-r4, #4114)."),
        (typeof(Sprk.Bff.Api.Services.Communication.CommunicationService), "UndoUnreadableMessageAsync",
            "Removes the sprk_communication row THIS Message send just created, when its sender could not read it: filed under no record and "
            + "into no thread, or its sender cannot read it; first the sprk_communicationparticipant rows THIS send's participant "
            + "index wrote for it (a Direct pair send checked after the owner step). The tables are the literals "
            + "\"sprk_communication\" and \"sprk_communicationparticipant\" (messaging-communication-app-r4, #4114, #4211, #4212, #4654)."),
        (typeof(Sprk.Bff.Api.Services.Communication.CommunicationService), "DeleteThreadIfEmptyAsync",
            "Removes the new Direct sprk_communicationthread of a sender-only Message send THIS send failed, after its message is "
            + "deleted, and only when no other message is filed into it; the table is the literal \"sprk_communicationthread\" "
            + "(messaging-communication-app-r4, #4211)."),
        (typeof(Sprk.Bff.Api.Services.Communication.ThreadResolver), "DeleteUnfiledDirectThreadAsync",
            "Removes the Direct sprk_communicationthread THIS resolve call just created when filing the message into it failed; the "
            + "table is the literal \"sprk_communicationthread\" (messaging-communication-app-r4, #4114)."),
        (typeof(Sprk.Bff.Api.Services.Ai.Membership.MembershipJunctionUpdater), "HandleAsync",
            "Removes rows of its own junction table (JunctionEntityLogicalName)."),
        (typeof(Sprk.Bff.Api.Services.Finance.Files.StoredFileReconcileJob), "DeleteRowAsync",
            "Removes a stored-file row (StoredFileSchema.Entity)."),
        (typeof(Sprk.Bff.Api.Services.Finance.Files.StoredFileService), "RemoveOwnUploadAsync",
            "Removes the stored-file row (StoredFileSchema.Entity) an upload just wrote, when it left its invoice over the file limit (ebilling-r1 task 123 fix round 2)."),
        // ebilling-r1 task 117 (O-17): uac-r2 core-record-delete design §14 — "an assignment row left with no core lookup ... is removed by
        // ebilling's O-17 sweep". uac-r2 to agree this entry in its review of the 117 hand-off.
        (typeof(Sprk.Bff.Api.Services.Finance.Procedures.ProcedureAssignmentService), "DeleteOrphanAssignmentsAsync",
            "Removes a sprk_procedureassignment row (AssignmentTable) left with every core lookup null, after a re-read (the O-17 sweep, task 117). "
            + "ADR-002: no plugin cleans up after a core-record delete, so the BFF's scheduled sweep does; uac-r2 core-record-delete design §14 "
            + "(projects/unified-access-control-r2/notes/core-record-delete-design.md) assigns this delete to ebilling's O-17 sweep."),
        (typeof(Sprk.Bff.Api.Services.Finance.RateCardImportService), "CompensateAsync",
            "Removes the Pending sprk_timekeeper rows (TimekeeperEntity) a failed import just created; its card goes through DeleteOnRowVersion below."),
        (typeof(Sprk.Bff.Api.Services.Finance.RuleSetService), "CreateDraftRuleAsync",
            "Rolls back the rule rows it just created; fixed finance tables."),
        (typeof(Sprk.Bff.Api.Services.Finance.RuleSetService), "DeleteIfPresentAsync",
            "Private helper of the compensations above; its callers pass the policy and version entities."),
        (typeof(Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionService), "CompensateAsync",
            "Rolls back the invoice submission row it just created (SubmissionEntity)."),
        (typeof(Sprk.Bff.Api.Services.Finance.Submission.SubmissionCommitGate), "DeleteIfPresentAsync",
            "Private helper whose callers pass the approval, line and invoice entities of the submission."),
        (typeof(Sprk.Bff.Api.Services.Ip.IpLinkChange), "DeleteAsync",
            "Task 025: the ONE typed delete of an IP link (sprk_iprightlink, a fixed table; every generic delete refuses it through "
            + "RecordTableRule.GenericDeleteOnlyRefused), run as the caller after IpLinkRules.CheckLinkChangeAsync keeps the required links."),
        // spaarke-rules-engine-r1 task 402: the executor's compensation releases the claim row THIS run created (re-read first: it must still hold
        // the intent key and this run id). sprk_event is not a writer-only table; the table is the constant EngineEventColumns.Table.
        (typeof(Sprk.Bff.Api.Services.Rules.Execution.EngineEventCreator), "ReleaseClaimAsync",
            "Removes the sprk_event claim row (EngineEventColumns.Table) this engine run just created, after a re-read shows it still holds this intent key and run id."),
        (typeof(Sprk.Bff.Api.Services.Workspace.WorkspaceLayoutService), "DeleteLayoutAsync",
            "Removes a workspace layout row (EntityName); a fixed table."),
    };

    /// <summary>
    /// ISS-083 (uac-r2 2026-12-23): members that build a <c>DeleteRequest</c> for a Dataverse transaction, which the scan of
    /// <c>DeleteAsync</c> does not see. Closed list; each table is fixed in code.
    /// </summary>
    private static readonly IReadOnlyList<(Type Type, string Method, string Reason)> TransactionDeletes = new[]
    {
        (typeof(Sprk.Bff.Api.Services.Finance.RateCardImportService), "DeleteOnRowVersion",
            "Removes ONE Draft sprk_ratecard (RateCardEntity), on the row version it was read as a Draft with; its rates go with it. Private helper of "
            + "DeleteDraftAsync (a card a billing administrator no longer needs; owner decision and uac-r2 2026-12-23) and of CompensateAsync (the card a "
            + "failed import just created; uac-r2 F1 2026-12-23). Both refuse a card that is not a Draft."),
        (typeof(Sprk.Bff.Api.Services.Finance.Procedures.ProcedureAssignmentService), "RemoveAsync",
            "Removes one sprk_procedureassignment row (AssignmentTable): the override taken off a record, in the transaction that records the decision."),
        (typeof(Sprk.Bff.Api.Services.Finance.Submission.SubmissionCommitGate), "CompensateAsync",
            "Undoes a failed commit: the stored file rows (StoredFileSchema.Entity) and the sprk_invoice (InvoiceEntity) this submission created."),
        (typeof(Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.RenewalCheckStore), "WriteAsync",
            "Replaces ONE sprk_renewalcheck row (RenewalCheckColumns.Table), a writer-only table whose one writer this is: a row at an id the check computed, which a "
            + "successful read shows another identity created or last changed. The delete, on the row version read, and the create at the same id are in one "
            + "transaction, and only after RenewalCheckIdentity answered \"not changed\" (spaarke-rules-engine-r1 task 405l)."),
    };

    private static readonly IReadOnlyList<(Type Type, string Method)> DeleteTools = new[]
    {
        (typeof(Sprk.Bff.Api.Services.Ai.Handlers.DataverseDeleteRecordHandler), "ValidateChat"),
        (typeof(Sprk.Bff.Api.Services.Ai.Handlers.DataverseDeleteRecordHandler), "ExecuteChatAsync"),
    };

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    [Fact(DisplayName = "048 fix 2 (D-204): every BFF member that sends a delete through a scanned API refuses the writer-only tables, or is listed with its fixed table")]
    public void EveryGenericDeletePath_RefusesTheWriterOnlyTables_OrIsListed()
    {
        var deleters = DeletersOf(BffTypes.Value);
        var askers = AskersOf(BffTypes.Value);

        var problems = MissingDeleteCheck(deleters, askers, FixedTableDeletes.Select(p => (p.Type, p.Method)))
            .Select(m => $"{m.Type.FullName}.{m.Method}: sends a delete through a scanned API without asking RecordTableRules.RefuseWriterOnlyTableDelete")
            .ToList();

        foreach (var (type, method, _) in FixedTableDeletes)
        {
            if (askers.Contains((type, method)))
                problems.Add($"STALE entry {type.FullName}.{method}: it now asks the delete check; remove it from the list.");
            if (!deleters.Contains((type, method)))
                problems.Add($"STALE entry {type.FullName}.{method}: it no longer sends a delete through a scanned API; remove it from the list.");
        }

        foreach (var (type, method) in DeleteTools)
        {
            if (!deleters.Contains((type, method)) && method == "ExecuteChatAsync")
                problems.Add($"{type.FullName}.{method}: expected to be seen sending a delete; the scan lost its signal.");
            if (!askers.Contains((type, method)))
                problems.Add($"{type.FullName}.{method}: expected to ask RecordTableRules.RefuseWriterOnlyTableDelete; the check was removed.");
        }

        Assert.True(problems.Count == 0,
            "A Signal, a Decision Record and a Budget Revision are changed only by their writers (owner decision D-204, extended to the "
            + "general delete path). A member that deletes a caller- or configuration-chosen table asks "
            + "RecordTableRules.RefuseWriterOnlyTableDelete before it reads or deletes; one that deletes a table fixed in code is listed in "
            + "FixedTableDeletes with the reason:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "048 fix 2 (D-204): the delete refusal, the update refusal and the create refusals read one list, the registry flag")]
    public void TheDeleteRefusal_IsTheRegistryFlag_TheListTheOtherRefusalsRead()
    {
        foreach (var rule in RecordTableRules.All)
        {
            var refused = RecordTableRules.RefuseWriterOnlyTableDelete(rule.Table);
            // Task 418 (guard split, uac-r2 2026-12-12): the delete refusal reads its own flag; the update refusal the writer-only flag.
            Assert.True((refused is not null) == rule.GenericDeleteRefused, $"{rule.Table}: the delete refusal disagrees with its registry flag.");
            Assert.True((RecordTableRules.RefuseWriterOnlyTableUpdate(rule.Table) is not null) == rule.CreatedOnlyByItsWriter,
                $"{rule.Table}: the update refusal disagrees with the writer-only flag.");
            // ebilling-r1 task 164a-1 (uac-r2 Q6): the chat create refuses every table the delete refuses, and the create-only
            // tables besides (RecordTableRule.GenericCreateRefused; an invoice line's delete is not refused).
            var createRefused = Sprk.Bff.Api.Services.Ai.Handlers.DataverseCreateRecordHandler.IsCreatedOnlyByItsWriter(rule.Table);
            Assert.True(createRefused == rule.GenericCreateRefused, $"{rule.Table}: the chat create tool's refusal disagrees with the registry.");
            Assert.True(refused is null || createRefused || rule.GenericDeleteOnlyRefused,
                $"{rule.Table}: the delete refusal is not matched by the chat create tool's refusal.");
            if (refused is not null)
            {
                Assert.Equal("record_delete.changed_only_by_its_writer", refused.RefusalCode);
                Assert.Equal(RecordTableRules.RemovedOnlyByItsWriterReasonCode, refused.RefusalCode);
                Assert.Equal(RecordTableRules.ChangedOnlyByItsWriterDeleteMessage(rule.Table), refused.Reason);
                Assert.DoesNotContain("Do NOT", refused.Reason);
                Assert.Contains("Do NOT retry this request",
                    Sprk.Bff.Api.Services.Ai.Handlers.DataverseDeleteRecordHandler.ChangedOnlyByItsWriterChatMessage(rule.Table));
            }
        }

        Assert.NotNull(RecordTableRules.RefuseWriterOnlyTableDelete(" SPRK_Signal "));
        Assert.Null(RecordTableRules.RefuseWriterOnlyTableDelete("sprk_notregisteredfixture"));
        Assert.Null(RecordTableRules.RefuseWriterOnlyTableDelete(null));

        Assert.True(ReadsTheDeleteFlag(typeof(RecordTableRules).GetMethod(
                nameof(RecordTableRules.RefuseWriterOnlyTableDelete), BindingFlags.Static | BindingFlags.NonPublic)!),
            "RecordTableRules.RefuseWriterOnlyTableDelete must read RecordTableRule.GenericDeleteRefused (the writer-only flag or the delete-only flag).");
        Assert.True(WriterOnlyTablesUpdateGuardTests.ReadsTheWriterOnlyFlag(typeof(RecordTableRule).GetProperty(
                nameof(RecordTableRule.GenericDeleteRefused))!.GetMethod!),
            "RecordTableRule.GenericDeleteRefused must include CreatedOnlyByItsWriter, so every table refused on update is refused on delete.");
        Assert.True(RecordTableRules.Get("sprk_iprightlink").GenericDeleteOnlyRefused && !RecordTableRules.Get("sprk_iprightlink").CreatedOnlyByItsWriter,
            "sprk_iprightlink refuses the generic delete only (task 025): its create (child-records) and update paths stay open.");
    }

    [Fact(DisplayName = "ISS-083 (uac-r2): every BFF member that builds a DeleteRequest is listed with its fixed table; the control is found")]
    public void EveryDeleteRequest_IsListed()
    {
        Assert.Equal(
            TransactionDeletes.Select(p => $"{p.Type.FullName}.{p.Method}").Order(StringComparer.Ordinal),
            DeleteRequestBuildersOf(BffTypes.Value).Select(m => $"{m.Type.FullName}.{m.Method}").Order(StringComparer.Ordinal));

        // Must fire: a member that builds one and is not listed.
        Assert.Equal([(typeof(WriterOnlyDeleteControlRequest), "Delete")], DeleteRequestBuildersOf([typeof(WriterOnlyDeleteControlRequest)]));
    }

    [Fact(DisplayName = "ISS-083 (uac-r2): only its rates refer to a rate card, and nothing refers to a rate, so the delete of a Draft card takes nothing else")]
    public void OnlyTheRates_ReferToARateCard()
    {
        var folder = Path.Combine(SourceScan.RepoRoot, "src", "dataverse", "solutions", "SpaarkeMaster", "Other", "Relationships");
        var toThem = Directory.EnumerateFiles(folder, "*.xml")
            .SelectMany(path => System.Xml.Linq.XDocument.Load(path).Descendants("EntityRelationship"))
            .Where(r => ((string?)r.Element("ReferencedEntityName"))?.ToLowerInvariant() is "sprk_ratecard" or "sprk_ratecardrate")
            .Select(r => $"{(string?)r.Element("ReferencingEntityName")} -> {(string?)r.Element("ReferencedEntityName")}: {(string?)r.Element("CascadeDelete")}".ToLowerInvariant())
            .ToList();

        Assert.Equal(["sprk_ratecardrate -> sprk_ratecard: cascade"], toThem);
    }

    internal static IReadOnlyList<(Type Type, string Method)> DeleteRequestBuildersOf(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.IsConstructor && r.Target.DeclaringType == typeof(Microsoft.Xrm.Sdk.Messages.DeleteRequest))
            .Select(r => (IlCallScan.Outermost(r.Caller), CoreRecordPairUpdateCheckGuardTests.SourceMember(r.Caller, r.CallerMethod)))
            .Distinct().ToList();

    [Fact(DisplayName = "418 guard split (uac-r2 2026-12-12): refused on update implies refused on delete; the delete-only tables are exactly the explicit list")]
    public void RefusedOnUpdate_IsRefusedOnDelete_AndTheDeleteOnlyTablesAreListed()
    {
        var problems = DeleteSplitProblems(RegistryRows(), DeleteOnlyRefusedTables.Keys);

        Assert.True(problems.Count == 0,
            "The delete and update refusals disagree with the split (a table refused on update must be refused on delete; a table refused on "
            + "delete only must be in DeleteOnlyRefusedTables with its reason, and every listed table must be such a registry row):\n  "
            + string.Join("\n  ", problems));
        Assert.All(DeleteOnlyRefusedTables, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Value), $"{entry.Key}: no reason."));
    }

    [Fact(DisplayName = "418 guard split control: an update-only refusal and an unregistered listed table are found; the current set is not")]
    public void DeleteSplit_MustFireAndMustNotFire()
    {
        // Must fire: a table refused on update but not on delete; a listed delete-only table that is not in the registry; a listed table
        // whose delete is not refused; a delete-only refusal that is not listed.
        var rows = new[]
        {
            ("sprk_fixture_updateonly", true, false),
            ("sprk_fixture_listednotrefused", false, false),
            ("sprk_fixture_unlisted", false, true),
            ("sprk_fixture_both", true, true),
        };
        var problems = DeleteSplitProblems(rows, ["sprk_fixture_notregistered", "sprk_fixture_listednotrefused"]);

        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, p => p.StartsWith("sprk_fixture_updateonly: refused on update but not on delete", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("sprk_fixture_notregistered: listed as delete-only but not in the registry", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("sprk_fixture_listednotrefused: listed as delete-only but its delete is not refused", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("sprk_fixture_unlisted: refused on delete only but not listed", StringComparison.Ordinal));

        // Must not fire: the current registry and list.
        Assert.Empty(DeleteSplitProblems(RegistryRows(), DeleteOnlyRefusedTables.Keys));
        Assert.Contains(RegistryRows(), r => r.Table == "sprk_policy" && !r.UpdateRefused && r.DeleteRefused);
        Assert.Contains(RegistryRows(), r => r.Table == "sprk_signal" && r.UpdateRefused && r.DeleteRefused);

        // The delete-flag read: a hand-written list is not the flag; the flag read is.
        Assert.False(ReadsTheDeleteFlag(typeof(WriterOnlyDeleteControlFlagReads).GetMethod(
            nameof(WriterOnlyDeleteControlFlagReads.HandWrittenList), BindingFlags.Static | BindingFlags.NonPublic)!));
        Assert.True(ReadsTheDeleteFlag(typeof(WriterOnlyDeleteControlFlagReads).GetMethod(
            nameof(WriterOnlyDeleteControlFlagReads.ReadsTheFlag), BindingFlags.Static | BindingFlags.NonPublic)!));
    }

    /// <summary>Each registry row with what the update and delete refusals answer for it.</summary>
    private static IReadOnlyList<(string Table, bool UpdateRefused, bool DeleteRefused)> RegistryRows() =>
        RecordTableRules.All
            .Select(rule => (rule.Table, RecordTableRules.RefuseWriterOnlyTableUpdate(rule.Table) is not null,
                RecordTableRules.RefuseWriterOnlyTableDelete(rule.Table) is not null))
            .ToList();

    /// <summary>The split's checker: refused on update implies refused on delete; the delete-only rows are exactly the listed tables.</summary>
    internal static IReadOnlyList<string> DeleteSplitProblems(
        IEnumerable<(string Table, bool UpdateRefused, bool DeleteRefused)> rows, IEnumerable<string> deleteOnlyListed)
    {
        var all = rows.ToList();
        var listed = new HashSet<string>(deleteOnlyListed, StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var (table, updateRefused, deleteRefused) in all)
        {
            if (updateRefused && !deleteRefused)
                problems.Add($"{table}: refused on update but not on delete.");
            if (!updateRefused && deleteRefused && !listed.Contains(table))
                problems.Add($"{table}: refused on delete only but not listed in DeleteOnlyRefusedTables.");
        }

        foreach (var table in listed.Order(StringComparer.Ordinal))
        {
            var row = all.FirstOrDefault(r => string.Equals(r.Table, table, StringComparison.OrdinalIgnoreCase));
            if (row.Table is null)
                problems.Add($"{table}: listed as delete-only but not in the registry.");
            else if (!row.DeleteRefused || row.UpdateRefused)
                problems.Add($"{table}: listed as delete-only but its delete is not refused, or its update is refused too.");
        }

        return problems;
    }

    /// <summary>Whether <paramref name="method"/>'s compiled body reads <see cref="RecordTableRule.GenericDeleteRefused"/>.</summary>
    internal static bool ReadsTheDeleteFlag(MethodInfo method) =>
        IlCallScan.ReferencedMethods(IlCallScan.CompiledBody(method)).Any(m =>
            m.DeclaringType == typeof(RecordTableRule) && m.Name == "get_" + nameof(RecordTableRule.GenericDeleteRefused));

    [Fact(DisplayName = "048 fix 2 control: a member that deletes without the check is found; one that asks it, or is listed, is not")]
    public void Detector_MustFireAndMustNotFire()
    {
        var fixtures = new[]
        {
            typeof(WriterOnlyDeleteControlNoCheck), typeof(WriterOnlyDeleteControlWithCheck), typeof(WriterOnlyDeleteControlWebApiNoCheck),
            typeof(WriterOnlyDeleteControlForwardingDecorator), typeof(WriterOnlyDeleteControlOverloadDecorator),
            typeof(WriterOnlyDeleteControlWebApiSubclass),
        };
        var types = fixtures.SelectMany(IlCallScan.WithNested).ToList();
        var deleters = DeletersOf(types);
        var askers = AskersOf(types);

        // Must fire: a delete through the generic entity service, and one through the Web API client, without the check; a
        // decorator's OTHER member that deletes through the client it wraps; an extra DeleteAsync(Guid) OVERLOAD on a decorator
        // (the same name as the interface method, so only the method's identity tells them apart); and a subclass's override of
        // ANOTHER virtual that calls base.DeleteAsync on a fixed table. Must not fire: a decorator's own DeleteAsync, forwarding
        // to that client, and a subclass's override of the base virtual DeleteAsync (the exemption).
        Assert.Equal(
            new[]
            {
                $"{nameof(WriterOnlyDeleteControlForwardingDecorator)}.Purge",
                $"{nameof(WriterOnlyDeleteControlNoCheck)}.Delete",
                $"{nameof(WriterOnlyDeleteControlOverloadDecorator)}.DeleteAsync",
                $"{nameof(WriterOnlyDeleteControlWebApiNoCheck)}.Delete",
                $"{nameof(WriterOnlyDeleteControlWebApiSubclass)}.UpdateAsync",
            },
            MissingDeleteCheck(deleters, askers, []).Select(m => $"{m.Type.Name}.{m.Method}").Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain((typeof(WriterOnlyDeleteControlForwardingDecorator), "DeleteAsync"), deleters);
        Assert.DoesNotContain((typeof(WriterOnlyDeleteControlWebApiSubclass), "DeleteAsync"), deleters);

        // The real decorator is exempt through its interface map.
        var memo = DeletersOf(IlCallScan.WithNested(typeof(Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient).Assembly
            .GetTypes().Single(t => t.Name == "CallerMetadataReadMemo")).ToList());
        Assert.DoesNotContain(memo, m => m.Method == "DeleteAsync");

        // Must not fire when listed; the member that asks the check is never named.
        Assert.Equal(
            new[] { $"{nameof(WriterOnlyDeleteControlWebApiNoCheck)}.Delete" },
            MissingDeleteCheck(deleters, askers,
                    [
                        (typeof(WriterOnlyDeleteControlNoCheck), "Delete"), (typeof(WriterOnlyDeleteControlForwardingDecorator), "Purge"),
                        (typeof(WriterOnlyDeleteControlOverloadDecorator), "DeleteAsync"),
                        (typeof(WriterOnlyDeleteControlWebApiSubclass), "UpdateAsync"),
                    ])
                .Select(m => $"{m.Type.Name}.{m.Method}").ToArray());
    }

    /// <summary>The detector: each deleting member that does not ask the delete check and is not listed.</summary>
    internal static IReadOnlyList<(Type Type, string Method)> MissingDeleteCheck(
        IReadOnlySet<(Type Type, string Method)> deleters,
        IReadOnlySet<(Type Type, string Method)> askers,
        IEnumerable<(Type Type, string Method)> listed)
    {
        var excused = listed.ToHashSet();
        return deleters.Where(m => !askers.Contains(m) && !excused.Contains(m))
            .OrderBy(m => $"{m.Type.FullName}.{m.Method}", StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The APIs whose <c>DeleteAsync</c> the scan counts.</summary>
    private static readonly IReadOnlyList<Type> ScannedDeleteApis =
        [typeof(IDataverseUserClient), typeof(IGenericEntityService), typeof(DataverseWebApiClient)];

    /// <summary>
    /// Each (outermost type, source member) whose compiled body sends a delete through a scanned API, except a type's own
    /// <c>DeleteAsync</c> forwarding to the API that type implements (see the class remarks).
    /// </summary>
    internal static IReadOnlySet<(Type Type, string Method)> DeletersOf(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == "DeleteAsync" && ScannedDeleteApis.Contains(r.Target.DeclaringType!))
            .Select(r => (Caller: r.Caller, CallerMethod: r.CallerMethod,
                Member: CoreRecordPairUpdateCheckGuardTests.SourceMember(r.Caller, r.CallerMethod), Api: r.Target.DeclaringType!))
            .Where(d => !IsTheApisOwnForwardingDelete(d.Caller, d.CallerMethod, d.Api))
            .Select(d => (IlCallScan.Outermost(d.Caller), d.Member))
            .ToHashSet();

    /// <summary>
    /// Whether the calling body belongs to the method that implements <paramref name="api"/>'s <c>DeleteAsync</c>: for an interface
    /// API the target of the type's interface map for a <c>DeleteAsync</c> of that interface, for a class API an override of its
    /// virtual <c>DeleteAsync</c>. Decided by the method's metadata identity, never by its name alone.
    /// </summary>
    private static bool IsTheApisOwnForwardingDelete(Type caller, MethodBase callerMethod, Type api)
    {
        if (IlCallScan.SourceMethod(caller, callerMethod) is not MethodInfo source || source.Name != "DeleteAsync"
            || source.DeclaringType is not { } type || type == api || !api.IsAssignableFrom(type))
        {
            return false;
        }

        if (api.IsInterface)
        {
            var map = type.GetInterfaceMap(api);
            for (var i = 0; i < map.TargetMethods.Length; i++)
            {
                if (map.InterfaceMethods[i].Name == "DeleteAsync" && map.TargetMethods[i].HasSameMetadataDefinitionAs(source))
                    return true;
            }

            return false;
        }

        var baseDefinition = source.GetBaseDefinition();
        return baseDefinition.Name == "DeleteAsync" && baseDefinition.DeclaringType == api
               && !baseDefinition.HasSameMetadataDefinitionAs(source);
    }

    /// <summary>Each (outermost type, source member) whose compiled body asks <c>RecordTableRules.RefuseWriterOnlyTableDelete</c>.</summary>
    internal static IReadOnlySet<(Type Type, string Method)> AskersOf(IEnumerable<Type> types) =>
        WriterOnlyTablesUpdateGuardTests.AskersOf(types, nameof(RecordTableRules.RefuseWriterOnlyTableDelete));
}

// Compiled control fixtures for WriterOnlyTablesDeleteGuardTests.Detector_MustFireAndMustNotFire. Top-level types (the scan
// attributes nested types to their outermost one). Never run; only their IL is read.

/// <summary>MUST FIRE: deletes through the generic entity service without the check.</summary>
internal static class WriterOnlyDeleteControlNoCheck
{
    internal static Task Delete(IGenericEntityService entities, string table, Guid id) => entities.DeleteAsync(table, id);
}

/// <summary>MUST FIRE: builds a delete for a transaction and is not listed.</summary>
internal static class WriterOnlyDeleteControlRequest
{
    internal static object Delete(string table, Guid id) =>
        new Microsoft.Xrm.Sdk.Messages.DeleteRequest { Target = new Microsoft.Xrm.Sdk.EntityReference(table, id) };
}

/// <summary>MUST FIRE: deletes through the Web API client without the check.</summary>
internal static class WriterOnlyDeleteControlWebApiNoCheck
{
    internal static Task Delete(DataverseWebApiClient client, string entitySet, Guid id) => client.DeleteAsync(entitySet, id);
}

/// <summary>
/// A decorator of the caller's client (as <c>CallerMetadataReadMemo</c>). MUST NOT FIRE: its own <c>DeleteAsync</c> forwards to the
/// client it wraps. MUST FIRE: <see cref="Purge"/>, another member, deletes through that client.
/// </summary>
internal sealed class WriterOnlyDeleteControlForwardingDecorator(IDataverseUserClient inner) : IDataverseUserClient
{
    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) =>
        inner.GetAsync(relativePath, cancellationToken);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        inner.PostAsync(absoluteApiPath, jsonBody, cancellationToken);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation,
        CancellationToken cancellationToken) =>
        inner.PostAsync(absoluteApiPath, jsonBody, preferRepresentation, cancellationToken);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        inner.PatchAsync(relativePath, jsonBody, cancellationToken);

    public async Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        await inner.DeleteAsync(relativePath, cancellationToken);

    internal Task<DataverseUserResponse> Purge(string relativePath) => inner.DeleteAsync(relativePath, CancellationToken.None);
}

/// <summary>
/// A decorator whose interface <c>DeleteAsync</c> forwards (MUST NOT FIRE) but which also has an extra <c>DeleteAsync(Guid)</c> overload
/// that deletes a fixed writer-only table (MUST FIRE: the overload is not the interface method, whatever its name).
/// </summary>
internal sealed class WriterOnlyDeleteControlOverloadDecorator(IDataverseUserClient inner) : IDataverseUserClient
{
    public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken) =>
        inner.GetAsync(relativePath, cancellationToken);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
        inner.PostAsync(absoluteApiPath, jsonBody, cancellationToken);

    public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation,
        CancellationToken cancellationToken) =>
        inner.PostAsync(absoluteApiPath, jsonBody, preferRepresentation, cancellationToken);

    public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
        inner.PatchAsync(relativePath, jsonBody, cancellationToken);

    public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
        inner.DeleteAsync(relativePath, cancellationToken);

    internal Task<DataverseUserResponse> DeleteAsync(Guid signalId) =>
        inner.DeleteAsync($"sprk_signals({signalId:D})", CancellationToken.None);
}

/// <summary>
/// A subclass of the Web API client. Its override of the base virtual <c>DeleteAsync</c> forwards (MUST NOT FIRE); its override of
/// ANOTHER virtual, <c>UpdateAsync</c>, calls <c>base.DeleteAsync</c> on a fixed table (MUST FIRE).
/// </summary>
internal sealed class WriterOnlyDeleteControlWebApiSubclass(
    Microsoft.Extensions.Configuration.IConfiguration configuration,
    Microsoft.Extensions.Logging.ILogger<DataverseWebApiClient> logger) : DataverseWebApiClient(configuration, logger)
{
    public override Task DeleteAsync(string entitySetName, Guid id, CancellationToken cancellationToken = default) =>
        base.DeleteAsync(entitySetName, id, cancellationToken);

    public override Task UpdateAsync(string entitySetName, Guid id, object entity, CancellationToken cancellationToken = default) =>
        base.DeleteAsync("sprk_signals", id, cancellationToken);
}

/// <summary>MUST NOT FIRE: asks the check first.</summary>
internal static class WriterOnlyDeleteControlWithCheck
{
    internal static async Task Delete(IDataverseUserClient user, string table, string path)
    {
        if (RecordTableRules.RefuseWriterOnlyTableDelete(table) is not null)
            return;
        await user.DeleteAsync(path, CancellationToken.None);
    }
}

/// <summary>Control fixture for <see cref="WriterOnlyTablesDeleteGuardTests.DeleteSplit_MustFireAndMustNotFire"/>: never run; only its IL is read.</summary>
internal static class WriterOnlyDeleteControlFlagReads
{
    internal static bool HandWrittenList(string table) => table is "sprk_policy" or "sprk_signal";

    internal static bool ReadsTheFlag(string table) => RecordTableRules.Find(table) is { GenericDeleteRefused: true };
}
