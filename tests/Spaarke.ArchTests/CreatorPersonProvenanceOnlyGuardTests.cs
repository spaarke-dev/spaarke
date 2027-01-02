using System.Text.RegularExpressions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 task 037b (b3a; owner-approved column, uac-r2 condition c): <c>sprk_createdbyperson</c> on an IP right link records
/// who the link was made for and is PROVENANCE ONLY: no reader, filter or notice uses it for access.
/// <list type="bullet">
/// <item>The link table is in <see cref="RecordCreatorPerson.ProvenanceOnlyTables"/>, so <see cref="RecordCreatorPerson.IsTrustedForAccess"/>
/// is false for it, and true for every other stamped table (no other table changes).</item>
/// <item>The generic access readers (F3's move out of a secure record, the unfiled communication's creator, the people-targeting creator
/// term) ask <see cref="RecordCreatorPerson.IsTrustedForAccess"/>. <see cref="RecordCreatorPerson.IsStamped"/> is the WRITE question: its call
/// sites are exactly the stamping writers listed in <see cref="IsStampedCallers"/>; a new caller fails here until it is listed with a reason
/// (a writer) or asks <see cref="RecordCreatorPerson.IsTrustedForAccess"/> (a reader).</item>
/// <item>THE RATCHET (uac-r2 pass 2 F3): every <c>src/server/**</c> file that names the creator-person column, in any form (the logical name or
/// <c>_sprk_createdbyperson_value</c> in any quote style, FetchXML or OData; <c>RecordCreatorPerson.Column/ValueColumn/NavigationProperty</c>;
/// <c>RecordCreatorPersonColumn.LogicalName/NavigationProperty</c>), is listed in <see cref="CreatorColumnFiles"/> with its reference count and a
/// reason. A new file, or a listed file whose count goes up or down, fails until the list is updated. This catches the readers a statement scan
/// cannot see (a multi-line <c>QueryExpression</c>, single-quote FetchXML, an OData <c>$filter</c>, a table held in a variable, a reader that never
/// asks <c>IsStamped</c> or <c>IsTrustedForAccess</c>).</item>
/// <item>No server statement names the link table (<c>sprk_iprightlink</c> or <c>sprk_iprightlinks</c>, any quote style) and the creator-person
/// column together. Kept as a second layer for the swap case: a listed file keeps its count but one reference becomes a link read.</item>
/// <item>Every <c>IsStamped</c> TOKEN counts, not only a direct call: a method group (<c>.Where(RecordCreatorPerson.IsStamped)</c>), a
/// <c>Func</c> taken from it and a <c>nameof</c> are all uses. The two stamped-table sets (<see cref="RecordCreatorPerson.StampedTables"/>,
/// <see cref="RecordCreatorPerson.StampedChildTables"/>) are read only inside <c>RecordCreatorPerson.cs</c>, so the set cannot be asked directly
/// (<c>StampedChildTables.Contains(table)</c>) to get round <see cref="RecordCreatorPerson.IsTrustedForAccess"/>.</item>
/// </list>
/// Enforced by: these ArchTests (CI and the Stop hook). Must-fire: a multi-line <c>QueryExpression</c>, single-quote FetchXML, an OData filter, a table in a variable and a new unlisted file (ratchet); a changed count in a listed file; a synthetic unlisted <c>IsStamped</c> caller, a synthetic statement that
/// reads a link's creator person, the link table taken out of the provenance set, the method-group and <c>Func</c> forms of <c>IsStamped</c>, a
/// direct read of a stamped-table set in another file. Must-not-fire: the real source at its listed counts, a statement naming only one of the two, the existing
/// stamped tables, a comment or cref mention, and the definition file itself.
/// </summary>
public class CreatorPersonProvenanceOnlyGuardTests
{
    /// <summary>The files that use <see cref="RecordCreatorPerson.IsStamped"/> and how often: each use stamps or protects the column.</summary>
    internal static readonly IReadOnlyDictionary<string, (int Calls, string Reason)> IsStampedCallers = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        ["RecordCreatorPerson.cs"] = (1, "IsTrustedForAccess: IsStamped and not provenance only"),
        ["RecordOwnershipResolver.cs"] = (2, "RecordOwnerResolution.StampCreatorOn (SDK row, Web API payload): the stamp"),
        ["RecordCreationService.cs"] = (2, "step 9's trace text, and the isolated create body's stamp"),
        ["DocumentCheckoutService.cs"] = (1, "the file version create's stamp"),
    };

    /// <summary>
    /// THE RATCHET: every <c>src/server/**</c> file that names the <c>sprk_createdbyperson</c> column (see <see cref="CreatorColumnReference"/>),
    /// the number of references (after comments and <c>cref</c> are stripped) and why. Keys are paths under <c>src/server/</c>, with <c>/</c>.
    /// A file that is not listed fails until it is listed with a reason; a listed file whose count changes (up or down) fails, so a reader
    /// cannot slip into a file that already writes or stamps the column. The column is provenance only on <c>sprk_iprightlink</c> (uac-r2
    /// condition c): an entry that READS it to decide access is the thing this list exists to stop. Today every entry stamps, binds, lists or
    /// DTO-maps the column; the readers are the access-decision ones that go through <see cref="RecordCreatorPerson.IsTrustedForAccess"/>, which is
    /// false for the link table. Update the count and reason together when a file legitimately changes.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, (int References, string Reason)> CreatorColumnFiles = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        ["api/Sprk.Bff.Api/Api/ExternalAccess/Dtos/ExternalProjectDtos.cs"] = (3, "three external DTO fields (_sprk_createdbyperson_value on a to-do, event, document row): the SPA offers Delete only on the caller's own rows (FR-26); the server re-checks. No link table"),
        ["api/Sprk.Bff.Api/Api/ExternalAccess/ExternalModuleDataEndpoints.cs"] = (1, "external service request documents route: sprk_document's creator stamps are IdsOnly columns (an id, never a name); document table only"),
        ["api/Sprk.Bff.Api/Api/ExternalAccess/ProvisionProjectEndpoint.cs"] = (21, "secure provisioning's resume: reads the person who created a secure ROOT (project, matter, work assignment) in its own query, decides and logs, and its refusal texts name the column; roots only, never a link"),
        ["api/Sprk.Bff.Api/Api/ExternalAccess/SecureRecordRoot.cs"] = (1, "CreatorPersonSelect: the $select of a secure root's creator person; roots only"),
        ["api/Sprk.Bff.Api/Api/ExternalAccess/UnsecureProjectEndpoint.cs"] = (2, "unsecure of a secure root: the $select and the DTO property of the root's creator person; roots only"),
        ["api/Sprk.Bff.Api/Api/Filters/AnalysisAuthorizationFilter.cs"] = (2, "sprk_analysis with no anchor is personal: reads its creator person (own query, fails closed) and compares with the caller; the analysis table, not a link"),
        ["api/Sprk.Bff.Api/Api/Finance/InvoiceSubmissionEndpoints.cs"] = (2, "invoice submission read: selects the submitter's creator person and returns the display name only; invoice submission table only"),
        ["api/Sprk.Bff.Api/Infrastructure/DI/ExternalAccessModule.cs"] = (1, "external document grid's readable columns include the creator stamps so Delete is offered on the caller's own rows; document table only"),
        ["api/Sprk.Bff.Api/Infrastructure/Dataverse/RecordContainerResolver.DocumentPointer.cs"] = (1, "CreatedByPersonColumn: a sprk_document pointer's creator person, read in its own query for the file-pointer access check; document table only"),
        ["api/Sprk.Bff.Api/Infrastructure/ExternalAccess/ExternalDataService.cs"] = (4, "external plane's creator stamps: the bind key, the CreatorColumns server-written set, RecordCreator.Column and the Web API read form (external to-do, event, document rows); no link table"),
        ["api/Sprk.Bff.Api/Services/Ai/Handlers/DataverseCreateRecordHandler.cs"] = (1, "the refusal text a chat create gets when it names the server-stamped column; it reads nothing"),
        ["api/Sprk.Bff.Api/Services/Ai/Membership/MembershipResolverService.cs"] = (1, "CreatorPersonAttribute: the people-targeting creator term, kept only for tables RecordCreatorPerson.IsTrustedForAccess admits, so no sprk_iprightlink term"),
        ["api/Sprk.Bff.Api/Services/Ai/Workflows/MatterSummaryWorkflow.cs"] = (1, "SecuredColumns the matter summary never selects"),
        ["api/Sprk.Bff.Api/Services/Dataverse/RecordCreatorPerson.cs"] = (3, "the definition: Column, ValueColumn, NavigationProperty"),
        ["api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs"] = (5, "F3 move out of a secure record and the unfiled communication's creator: the reads, behind creatorPersonIsTrusted / IsTrustedForAccess (false for the link table), and the own-query read for an unverifiable column"),
        ["api/Sprk.Bff.Api/Services/DocumentCheckoutService.cs"] = (1, "the file version create's stamp (a Web API bind): write only"),
        ["api/Sprk.Bff.Api/Services/ExternalAccess/GrantExpiryReminderJob.cs"] = (3, "the expiry reminder reads a secure ROOT's creator person (select, link-entity, alias); roots only"),
        ["api/Sprk.Bff.Api/Services/Finance/InvoiceLineAddService.cs"] = (2, "invoice line add: the caller stamped on the line decides whether a repeat is the same add; invoice line table only"),
        ["api/Sprk.Bff.Api/Services/Finance/Procedures/ProcedureAssignmentService.cs"] = (3, "procedure assignment override row: the decider stamped on the row, compared on read-back; that table only"),
        ["api/Sprk.Bff.Api/Services/Finance/Procedures/RecordProcedureReadService.cs"] = (1, "reads the override rows' creator person to show who set them; procedure assignment table only"),
        ["api/Sprk.Bff.Api/Services/Finance/Submission/FromEmailSubmissionService.cs"] = (3, "submission from email: the submitter's creator person (select, read, caller filter); invoice submission table only"),
        ["api/Sprk.Bff.Api/Services/Finance/Submission/InvoiceSubmissionPersister.cs"] = (4, "invoice submission persister: the submitter's creator person (snapshot column, read, refusals); invoice submission table only"),
        ["api/Sprk.Bff.Api/Services/Finance/Submission/SubmissionOutcomeNotifier.cs"] = (2, "the outcome notice goes to the submission's creator person; invoice submission table only"),
        ["api/Sprk.Bff.Api/Services/Intake/IntakeRunStore.cs"] = (1, "DocumentCreatedByPerson: the intake document's creator person stamp; document table only"),
        ["api/Sprk.Bff.Api/Services/Ip/IpWizardRunWriter.cs"] = (1, "RequestedByColumn: the wizard RUN row's requesting person (the completer checks it); the run table, not the link table"),
        // Merge of origin/master (2026-12-17): the rules engine's and onboarding's references, each on its own table (never sprk_iprightlink).
        ["api/Sprk.Bff.Api/Services/Onboarding/ImportBatchPeople.cs"] = (2, "who staged a batch: the creator person of every stage run (sprk_processingjob, own query), which only bars that person as approver and as confirmer of a match; an unknown person refuses"),
        ["api/Sprk.Bff.Api/Services/Onboarding/OnboardingStageRunCreator.cs"] = (2, "a stage run's create (sprk_processingjob): an existing run is reused only by the person it records; one that records nobody is refused"),
        ["api/Sprk.Bff.Api/Services/Rules/Admin/DocketingSettingsService.cs"] = (2, "docketing settings proposals: the sprk_rulesimulation row's requesting person (select, and the caller-is-requester check); that table only"),
        ["api/Sprk.Bff.Api/Services/Rules/Closures/ClosedTaskQuery.cs"] = (1, "the query of the closed engine Tasks filters creator person IS NULL, as the miss sweep's does; sprk_event only"),
        ["shared/Spaarke.Rules.Data/RulesEventColumns.cs"] = (2, "an engine row has no creator person: the check, and the one column set it is read with (RulesEventColumns.CreatorColumns; the BFF's EngineTaskRow asks these two; EngineRowSealGuardTests lists every method that takes the set); sprk_event only"),
        ["api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs"] = (3, "engine-row queries filter creator person IS NULL (a person's row is never matched); sprk_event only; the third is master's H-4 completion-regarding read (#4404)"),
        ["api/Sprk.Bff.Api/Services/Rules/Recalculation/RollbackService.cs"] = (1, "rollback's engine-row query filters creator person IS NULL; sprk_event only"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Miss/MissQuery.cs"] = (1, "the miss sweep's engine-row query filters creator person IS NULL; sprk_event only"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderPlanner.cs"] = (1, "the reminder sweep's engine-row query filters creator person IS NULL, as the miss sweep's does; sprk_event only"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/Reminder/ReminderStore.cs"] = (1, "the reminder request row is stamped with the person who asked; the reminder table only"),
        ["api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/RenewalCheckReader.cs"] = (1, "the renewal check's query of the open engine Tasks filters creator person IS NULL, as the miss sweep's does; sprk_event only"),
        ["api/Sprk.Bff.Api/Services/RecordCreation/RecordCreationService.Mapping.cs"] = (1, "the server-owned columns a field mapping may never write"),
        ["api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs"] = (2, "matter and project secure-root select columns (the creator person comes back with the root); roots only"),
        ["api/Sprk.Bff.Api/Services/Signals/SignalReadService.cs"] = (1, "do-lane mine filter: creator is the caller, for the rules that set CreatorIsCaller (sprk_event, sprk_workassignment); never the link table"),
        ["api/Sprk.Bff.Api/Services/Workspace/TodoGenerationService.cs"] = (1, "FieldTodoCreatedByPerson: a to-do made by a person is theirs, Rule 4 never overwrites it; sprk_todo only"),
        ["shared/Spaarke.Dataverse/DataverseServiceClientImpl.cs"] = (3, "document list and search show 'Created by' from the document's creator person (two column sets, the name helper); document table only"),
        ["shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs"] = (1, "onboarding #4380: the creator columns a server-owned column set names (write refusal); it reads nothing"),
        ["shared/Spaarke.Dataverse/Invariants/ServerOwnedColumnRule.cs"] = (3, "onboarding #4380: the shared server-owned column rule (the value form and the name and bind matches) refuses a payload that names it; moved here from ParentLineage.CreatorColumns"),
        ["shared/Spaarke.Dataverse/Models.cs"] = (1, "EventOwnershipScope.ToFilter: an event the caller created (sprk_event)"),
        ["shared/Spaarke.Dataverse/Onboarding/ImportBatchStageRuns.Baseline.cs"] = (2, "ReadBaselineAsync: the read of a baseline run's own creator person, which must equal the batch's releaser; run table only, no write"),
        ["shared/Spaarke.Dataverse/Onboarding/ImportBatchStageRuns.cs"] = (2, "ReadAdoptedAsync: the read of an onboarding stage run's own creator person, which must equal the batch's stager before an extract; run table only, no write"),
        ["shared/Spaarke.Dataverse/Onboarding/ImportBatchStore.cs"] = (1, "CreatedByPersonColumn: the import batch's own creator person; bars them as approver and limits a Draft's policy request to them; batch table only"),
        ["shared/Spaarke.Dataverse/RecordCreatorPersonColumn.cs"] = (2, "the definition: LogicalName and NavigationProperty"),
    };

    /// <summary>Any <c>IsStamped</c> token: a call, a method group, a <c>Func</c> assignment or a <c>nameof</c>.</summary>
    private static readonly Regex IsStampedToken = new(@"\bIsStamped\b", RegexOptions.Compiled);
    private static readonly Regex IsStampedDefinition = new(@"\bbool\s+IsStamped\s*\(", RegexOptions.Compiled);

    /// <summary>The two stamped-table sets; a read of either outside <see cref="SetOwnerFile"/> asks the set instead of IsTrustedForAccess.</summary>
    private static readonly Regex StampedSetToken = new(@"\bStamped(Child)?Tables\b", RegexOptions.Compiled);

    private static readonly Regex CrefAttribute = new(@"\bcref\s*=\s*""[^""]*""", RegexOptions.Compiled);

    /// <summary>The only server file that may name the stamped-table sets (the definition). No other src file reads them today.</summary>
    internal const string SetOwnerFile = "RecordCreatorPerson.cs";

    /// <summary>
    /// The link table in any form: its logical name or entity set (<c>sprk_iprightlink</c>, <c>sprk_iprightlinks</c>) in any quote style
    /// or none (a double-quoted literal, FetchXML <c>name='sprk_iprightlink'</c>, an OData path <c>sprk_iprightlinks?$filter=</c>), or the
    /// constants that hold it.
    /// </summary>
    private static readonly Regex LinkTableToken = new(
        @"(?<![a-z0-9_])sprk_iprightlinks?(?![a-z0-9_])|\bIpLinks\.LinkTable\b|\bIpWizardLinkWriter\.Table\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The creator-person column in every form a server file can name it: the logical name or the Web API read form
    /// (<c>_sprk_createdbyperson_value</c>) in any quote style or none (a <c>"..."</c> or <c>'...'</c> literal, FetchXML, an OData
    /// <c>$filter</c>/<c>$select</c>/<c>$expand</c>), and the constants that hold it: <c>RecordCreatorPerson.Column</c>, <c>.ValueColumn</c>,
    /// <c>.NavigationProperty</c>, and the shared seam's <c>RecordCreatorPersonColumn.LogicalName</c> / <c>.NavigationProperty</c>
    /// (<c>RecordCreatorPerson.Column</c> is a <c>const</c> alias of <c>RecordCreatorPersonColumn.LogicalName</c>). The seam's
    /// <c>StampIfKnown</c> / <c>BindIfKnown</c> do not name the column at the call site and are write-only, so they are not matched.
    /// </summary>
    private static readonly Regex CreatorColumnReference = new(
        @"(?<![a-z0-9])_?sprk_createdbyperson(?:_value)?(?![a-z0-9])"
        + @"|\bRecordCreatorPerson\.(?:Column|ValueColumn|NavigationProperty)\b"
        + @"|\bRecordCreatorPersonColumn\.(?:LogicalName|NavigationProperty)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex CreatorColumnToken = new(
        @"(?<![a-z0-9])_?sprk_createdbyperson|\bRecordCreatorPerson\.(Column|ValueColumn|NavigationProperty)\b|\bRecordCreatorPersonColumn\.LogicalName\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The lines with <c>/* */</c> and <c>//</c> (so <c>///</c>) comments and <c>cref</c> attributes removed. Strings are not parsed (as
    /// <see cref="SourceScan.StripLineComment"/>).
    /// </summary>
    internal static IEnumerable<string> CodeLines(IEnumerable<string> lines)
    {
        var inBlock = false;
        foreach (var raw in lines)
        {
            var line = raw;
            var code = new System.Text.StringBuilder();
            while (line.Length > 0)
            {
                if (inBlock)
                {
                    var end = line.IndexOf("*/", StringComparison.Ordinal);
                    if (end < 0) { line = string.Empty; break; }
                    inBlock = false;
                    line = line[(end + 2)..];
                    continue;
                }

                var block = line.IndexOf("/*", StringComparison.Ordinal);
                var lineComment = line.IndexOf("//", StringComparison.Ordinal);
                if (lineComment >= 0 && (block < 0 || lineComment < block))
                {
                    code.Append(line[..lineComment]);
                    line = string.Empty;
                }
                else if (block >= 0)
                {
                    code.Append(line[..block]);
                    line = line[(block + 2)..];
                    inBlock = true;
                }
                else
                {
                    code.Append(line);
                    line = string.Empty;
                }
            }

            yield return CrefAttribute.Replace(code.ToString(), string.Empty);
        }
    }

    /// <summary>The <c>IsStamped</c> token counts per file name that differ from <see cref="IsStampedCallers"/>. Empty when they agree.</summary>
    internal static List<string> IsStampedCallerProblems(IEnumerable<(string Path, string[] Lines)> files)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, lines) in files)
        {
            var calls = CodeLines(lines)
                .Sum(l => IsStampedToken.Matches(l).Count - IsStampedDefinition.Matches(l).Count);
            if (calls > 0)
                counts[Path.GetFileName(path)] = counts.GetValueOrDefault(Path.GetFileName(path)) + calls;
        }

        var problems = new List<string>();
        foreach (var file in counts.Keys.Union(IsStampedCallers.Keys).Order(StringComparer.Ordinal))
        {
            var found = counts.GetValueOrDefault(file);
            var expected = IsStampedCallers.TryGetValue(file, out var entry) ? entry.Calls : 0;
            if (found != expected)
            {
                problems.Add($"{file}: {found} RecordCreatorPerson.IsStamped use(s), expected {expected}. A reader that decides access asks "
                             + "RecordCreatorPerson.IsTrustedForAccess (a provenance-only table's creator person is never evidence), in any form "
                             + "(call, method group, Func); a new writer is listed in IsStampedCallers with its reason.");
            }
        }

        return problems;
    }

    /// <summary>A file's path under <c>src/server/</c> with <c>/</c> separators (the key of <see cref="CreatorColumnFiles"/>); the file name when it is not under it.</summary>
    internal static string ServerRelative(string path)
    {
        var p = path.Replace('\\', '/');
        var i = p.LastIndexOf("src/server/", StringComparison.Ordinal);
        return i >= 0 ? p[(i + "src/server/".Length)..] : Path.GetFileName(p);
    }

    /// <summary>The reference count of the creator-person column per server file (comments and <c>cref</c> stripped); files with none are absent.</summary>
    internal static Dictionary<string, int> CreatorColumnCounts(IEnumerable<(string Path, string[] Lines)> files)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (path, lines) in files)
        {
            var n = CodeLines(lines).Sum(l => CreatorColumnReference.Matches(l).Count);
            if (n > 0)
                counts[ServerRelative(path)] = counts.GetValueOrDefault(ServerRelative(path)) + n;
        }

        return counts;
    }

    /// <summary>The files whose creator-person reference count differs from <see cref="CreatorColumnFiles"/> (unlisted, changed or gone). Empty when they agree.</summary>
    internal static List<string> CreatorColumnFileProblems(IEnumerable<(string Path, string[] Lines)> files)
    {
        var counts = CreatorColumnCounts(files);
        var problems = new List<string>();
        foreach (var file in counts.Keys.Union(CreatorColumnFiles.Keys).Order(StringComparer.Ordinal))
        {
            var found = counts.GetValueOrDefault(file);
            var listed = CreatorColumnFiles.TryGetValue(file, out var entry);
            var expected = listed ? entry.References : 0;
            if (found == expected)
                continue;

            problems.Add(listed
                ? $"{file}: {found} reference(s) to sprk_createdbyperson, listed with {expected}. Re-read the change: on sprk_iprightlink the column is provenance only "
                  + "(never read it to decide access; ask RecordCreatorPerson.IsTrustedForAccess). If it is legitimate, update the count and the reason in CreatorColumnFiles."
                : $"{file}: {found} reference(s) to sprk_createdbyperson, not listed. A new file that names the column is a new reader or writer of it: on sprk_iprightlink "
                  + "it is provenance only (never read it to decide access; ask RecordCreatorPerson.IsTrustedForAccess). List it in CreatorColumnFiles with its count and reason.");
        }

        return problems;
    }

    /// <summary>Every code line outside <see cref="SetOwnerFile"/> that names <c>StampedTables</c> or <c>StampedChildTables</c>.</summary>
    internal static List<string> StampedSetReads(IEnumerable<(string Path, string[] Lines)> files)
    {
        var found = new List<string>();
        foreach (var (path, lines) in files.Where(f => Path.GetFileName(f.Path) != SetOwnerFile))
        {
            var n = 0;
            foreach (var code in CodeLines(lines))
            {
                n++;
                if (StampedSetToken.IsMatch(code))
                    found.Add($"{SourceScan.Relative(path)}:{n}: {code.Trim()}");
            }
        }

        return found;
    }

    /// <summary>Every statement that names the link table and the creator-person column together.</summary>
    internal static List<string> LinkCreatorReads(IEnumerable<(string Path, string[] Lines)> files)
    {
        var found = new List<string>();
        foreach (var (path, lines) in files)
        {
            foreach (var (statement, line) in SourceScan.Statements(lines))
            {
                if (LinkTableToken.IsMatch(statement) && CreatorColumnToken.IsMatch(statement))
                    found.Add($"{SourceScan.Relative(path)}:{line}: {statement.Trim()}");
            }
        }

        return found;
    }

    private static IEnumerable<(string Path, string[] Lines)> ServerFiles() =>
        SourceScan.ServerSourceFiles().Select(f => (f, SourceScan.ReadLines(f)));

    // ── The real source (must not fire) ─────────────────────────────────────────────────────────────

    /// <summary>The renewal period table (task 063): its creator person is provenance only too (uac-r2 ruling 1).</summary>
    private const string RenewalTable = "sprk_iprenewal";

    [Fact(DisplayName = "037b b3a (c) / 063 (ruling 1): the link's and the renewal's creator person are provenance only; every other stamped table is unchanged")]
    public void TheLinkAndRenewalTables_AreProvenanceOnly_AndNoOtherStampedTableIs()
    {
        Assert.Contains(IpLinks.LinkTable, RecordCreatorPerson.StampedChildTables);
        Assert.Contains(RenewalTable, RecordCreatorPerson.StampedChildTables);
        Assert.Equal([RenewalTable, IpLinks.LinkTable], RecordCreatorPerson.ProvenanceOnlyTables.Order(StringComparer.Ordinal));
        foreach (var provenanceOnly in new[] { IpLinks.LinkTable, RenewalTable })
        {
            Assert.True(RecordCreatorPerson.IsStamped(provenanceOnly), "the BFF stamps it (the c1-r1 census needs it)");
            Assert.False(RecordCreatorPerson.IsTrustedForAccess(provenanceOnly));
            Assert.False(RecordCreatorPerson.IsTrustedForAccess(provenanceOnly.ToUpperInvariant()));
        }

        // Must not fire: every other stamped table, root or child, still decides access as before.
        foreach (var table in RecordCreatorPerson.StampedTables.Concat(RecordCreatorPerson.StampedChildTables).Where(t => t != IpLinks.LinkTable && t != RenewalTable))
            Assert.True(RecordCreatorPerson.IsTrustedForAccess(table), table);
        Assert.False(RecordCreatorPerson.IsTrustedForAccess("sprk_notstamped"));
        Assert.False(RecordCreatorPerson.IsTrustedForAccess(null));
    }

    [Fact(DisplayName = "037b b3a (c): IsStamped is called only by the listed stamping writers; access readers ask IsTrustedForAccess")]
    public void IsStamped_IsCalledOnlyByTheListedWriters()
    {
        var problems = IsStampedCallerProblems(ServerFiles());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact(DisplayName = "037b b3a (c): no server statement reads a link's creator person")]
    public void NoServerStatement_ReadsALinksCreatorPerson()
    {
        var reads = LinkCreatorReads(ServerFiles());

        Assert.True(reads.Count == 0, "sprk_createdbyperson on sprk_iprightlink is provenance only (uac-r2 condition c):"
                                      + Environment.NewLine + string.Join(Environment.NewLine, reads));
    }

    [Fact(DisplayName = "037b b3a (c): the stamped-table sets are named only in RecordCreatorPerson.cs; no reader asks the set directly")]
    public void StampedTableSets_AreReadOnlyInTheirDefinitionFile()
    {
        var reads = StampedSetReads(ServerFiles());

        Assert.True(reads.Count == 0, "StampedTables/StampedChildTables include the provenance-only link table; a reader that decides access asks "
                                      + "RecordCreatorPerson.IsTrustedForAccess, not the set (uac-r2 condition c):"
                                      + Environment.NewLine + string.Join(Environment.NewLine, reads));
    }

    [Fact(DisplayName = "037b b3a (c) ratchet: every server file that names sprk_createdbyperson is listed with its count and reason; an unlisted file or a changed count fails")]
    public void EveryFileNamingTheCreatorPersonColumn_IsListedAtItsCount()
    {
        var problems = CreatorColumnFileProblems(ServerFiles());

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        Assert.All(CreatorColumnFiles, e =>
        {
            Assert.True(e.Value.References > 0, e.Key);
            Assert.False(string.IsNullOrWhiteSpace(e.Value.Reason), e.Key);
        });
    }

    // ── The guards bite (must fire) ─────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "037b b3a (c) must-fire: an unlisted IsStamped caller, or a listed file with one more call, is reported")]
    public void IsStampedGuard_FiresOnAnUnlistedCaller()
    {
        var real = ServerFiles().ToList();
        var reader = ("src/server/api/Sprk.Bff.Api/Services/Access/SomeAccessReader.cs", new[]
        {
            "var creator = RecordCreatorPerson.IsStamped(table) ? row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column)?.Id : null;",
        });

        var problems = IsStampedCallerProblems(real.Append(reader));
        Assert.Equal(["SomeAccessReader.cs"], problems.Select(p => p.Split(':')[0]));

        var resolver = real.Single(f => Path.GetFileName(f.Path) == "RecordOwnershipResolver.cs");
        var swapped = real.Where(f => f != resolver)
            .Append((resolver.Path, resolver.Lines.Append("var trusted = RecordCreatorPerson.IsStamped(request.EntityLogicalName);").ToArray()));
        Assert.Equal(["RecordOwnershipResolver.cs"], IsStampedCallerProblems(swapped).Select(p => p.Split(':')[0]));

        // Must not fire: the definition, a comment and IsTrustedForAccess are not calls.
        Assert.Empty(IsStampedCallerProblems(real.Append(("x/Other.cs", new[]
        {
            "public static bool IsStamped(string? t) => false;",
            "// RecordCreatorPerson.IsStamped(table) in a comment",
            "var ok = RecordCreatorPerson.IsTrustedForAccess(table);",
        }))).Where(p => p.StartsWith("Other.cs", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: a statement naming the link table and the creator-person column is reported, in any quote style; one alone is not")]
    public void LinkCreatorGuard_FiresOnAStatementNamingBoth()
    {
        (string, string[])[] fire =
        [
            ("a.cs", ["var q = new QueryExpression(\"sprk_iprightlink\") { ColumnSet = new ColumnSet(RecordCreatorPerson.Column) };"]),
            ("b.cs", ["query.Criteria.AddCondition(RecordCreatorPerson.Column, ConditionOperator.Equal, caller); var t = IpLinks.LinkTable;"]),
            ("c.cs", ["var url = $\"{IpWizardLinkWriter.Table}?$select=_sprk_createdbyperson_value\";"]),
            ("d.cs", ["var fx = \"<fetch><entity name='sprk_iprightlink'><attribute name='sprk_createdbyperson'/></entity></fetch>\";"]),
            ("e.cs", ["var url = \"sprk_iprightlinks?$filter=_sprk_createdbyperson_value eq \" + caller;"]),
        ];
        Assert.Equal(5, LinkCreatorReads(fire).Count);

        (string, string[])[] quiet =
        [
            ("f.cs", ["var q = new QueryExpression(\"sprk_iprightlink\");"]),
            ("g.cs", ["var c = RecordCreatorPerson.Column;"]),
            ("h.cs", ["// \"sprk_iprightlink\" and RecordCreatorPerson.Column in a comment"]),
            ("i.cs", ["var f = \"<entity name='sprk_iprightlinkid'/>\"; var c = \"sprk_createdbyperson\";"]),
        ];
        Assert.Empty(LinkCreatorReads(quiet));
    }

    [Fact(DisplayName = "037b b3a (c) ratchet must-fire: a multi-line QueryExpression, single-quote FetchXML, an OData filter and a table in a variable are each reported as an unlisted reader")]
    public void CreatorColumnRatchet_FiresOnEveryReaderShape()
    {
        var real = ServerFiles().ToList();
        (string, string[])[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/New/MultiLineQuery.cs",
            [
                "var query = new QueryExpression(",
                "    \"sprk_iprightlink\")",
                "{",
                "    ColumnSet = new ColumnSet(",
                "        RecordCreatorPerson.Column),",
                "};",
            ]),
            ("src/server/api/Sprk.Bff.Api/Services/New/SingleQuoteFetch.cs",
            [
                "var fetch = \"<fetch><entity name='sprk_iprightlink'><attribute name='sprk_createdbyperson'/></entity></fetch>\";",
            ]),
            ("src/server/api/Sprk.Bff.Api/Services/New/ODataFilter.cs",
            [
                "var url = $\"sprk_iprightlinks?$filter=_sprk_createdbyperson_value eq {caller:D}\";",
            ]),
            ("src/server/api/Sprk.Bff.Api/Services/New/TableInVariable.cs",
            [
                "var table = IpLinks.LinkTable;",
                "var q = new QueryExpression(table);",
                "q.Criteria.AddCondition(RecordCreatorPersonColumn.LogicalName, ConditionOperator.Equal, caller);",
            ]),
            ("src/server/api/Sprk.Bff.Api/Services/New/NeverAsksTrust.cs",
            [
                "var creator = row.GetAttributeValue<EntityReference>(RecordCreatorPerson.NavigationProperty);",
            ]),
        ];

        var problems = CreatorColumnFileProblems(real.Concat(fire));
        Assert.Equal(
            ["api/Sprk.Bff.Api/Services/New/MultiLineQuery.cs", "api/Sprk.Bff.Api/Services/New/NeverAsksTrust.cs", "api/Sprk.Bff.Api/Services/New/ODataFilter.cs",
             "api/Sprk.Bff.Api/Services/New/SingleQuoteFetch.cs", "api/Sprk.Bff.Api/Services/New/TableInVariable.cs"],
            problems.Select(p => p.Split(':')[0]));
        Assert.All(problems, p => Assert.Contains("not listed", p, StringComparison.Ordinal));
    }

    [Fact(DisplayName = "037b b3a (c) ratchet must-fire: a listed file with one more reference, or one fewer, or a listed file that no longer names the column, is reported")]
    public void CreatorColumnRatchet_FiresOnAChangedCount()
    {
        var real = ServerFiles().ToList();
        var resolver = real.Single(f => ServerRelative(f.Path) == "api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs");
        var listed = CreatorColumnFiles["api/Sprk.Bff.Api/Services/Dataverse/RecordOwnershipResolver.cs"].References;

        // One more reference: a new reader in a file that already stamps.
        var more = real.Where(f => f != resolver)
            .Append((resolver.Path, resolver.Lines.Append("var who = row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column);").ToArray()));
        var problems = CreatorColumnFileProblems(more);
        var single = Assert.Single(problems);
        Assert.Contains($"{listed + 1} reference(s)", single, StringComparison.Ordinal);
        Assert.Contains($"listed with {listed}", single, StringComparison.Ordinal);

        // One fewer: the count is a ratchet down as well.
        var fewer = real.Where(f => f != resolver).Append((resolver.Path, DropFirstReference(resolver.Lines)));
        Assert.Contains($"{listed - 1} reference(s)", Assert.Single(CreatorColumnFileProblems(fewer)), StringComparison.Ordinal);

        // A listed file that no longer names it at all.
        var gone = real.Where(f => f != resolver).Append((resolver.Path, new[] { "// nothing here any more" }));
        Assert.Contains("0 reference(s)", Assert.Single(CreatorColumnFileProblems(gone)), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "037b b3a (c) ratchet must-not-fire: a comment, a doc cref, a block comment and a longer name are not references; the real files at their listed counts are not reported")]
    public void CreatorColumnRatchet_DoesNotFireOnCommentsOrListedCounts()
    {
        var real = ServerFiles().ToList();

        (string, string[])[] quiet =
        [
            ("src/server/api/Sprk.Bff.Api/Services/New/Quiet.cs",
            [
                "// var q = new QueryExpression(\"sprk_iprightlink\"); RecordCreatorPerson.Column",
                "/// <see cref=\"RecordCreatorPerson.Column\"/> and _sprk_createdbyperson_value",
                "/* RecordCreatorPersonColumn.LogicalName",
                "   still in the block: 'sprk_createdbyperson' */ var ok = 1;",
                "var r = Foo(/* cref=\"RecordCreatorPerson.ValueColumn\" */ 1);",
                "var other = \"sprk_createdbypersonid\" + MySprkCreatedByPersonCount + RecordCreatorPersonColumn.StampIfKnown;",
            ]),
        ];

        Assert.Empty(CreatorColumnFileProblems(real.Concat(quiet)));
        Assert.Empty(CreatorColumnCounts(quiet));
    }

    /// <summary>The lines with the first line that names the creator-person column removed.</summary>
    private static string[] DropFirstReference(string[] lines)
    {
        var at = Array.FindIndex(lines, l => CodeLines([l]).Any(c => CreatorColumnReference.IsMatch(c)));
        Assert.True(at >= 0);
        return lines.Where((_, i) => i != at).ToArray();
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: IsStamped as a method group or a Func is reported; a comment, a cref and the definition are not")]
    public void IsStampedGuard_FiresOnTheMethodGroupAndFuncForms()
    {
        var real = ServerFiles().ToList();

        (string, string[])[] fire =
        [
            ("src/server/A.cs", ["var linked = tables.Where(RecordCreatorPerson.IsStamped).ToList();"]),
            ("src/server/B.cs", ["Func<string, bool> f = RecordCreatorPerson.IsStamped;"]),
            ("src/server/C.cs", ["var name = nameof(RecordCreatorPerson.IsStamped);"]),
        ];
        Assert.Equal(["A.cs", "B.cs", "C.cs"], IsStampedCallerProblems(real.Concat(fire)).Select(p => p.Split(':')[0]));

        // Must not fire: a line, doc, block or cref mention, and the definition.
        Assert.Empty(IsStampedCallerProblems(real.Append(("src/server/Quiet.cs", new[]
        {
            "// tables.Where(RecordCreatorPerson.IsStamped)",
            "/// <see cref=\"RecordCreatorPerson.IsStamped\"/> decides it",
            "/* Func<string, bool> f = RecordCreatorPerson.IsStamped;",
            "   still inside the block: RecordCreatorPerson.IsStamped */ var ok = 1;",
            "var r = Foo(/* cref=\"IsStamped\" */ 1);",
            "public static bool IsStamped(string? t) => false;",
        }))).Where(p => p.StartsWith("Quiet.cs", StringComparison.Ordinal)));
    }

    [Fact(DisplayName = "037b b3a (c) must-fire: a direct read of a stamped-table set outside RecordCreatorPerson.cs is reported; a comment, a cref and the definition file are not")]
    public void StampedSetGuard_FiresOnADirectSetRead()
    {
        (string, string[])[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Access/SomeReader.cs", ["var ok = RecordCreatorPerson.StampedChildTables.Contains(x);"]),
            ("src/server/api/Sprk.Bff.Api/Services/Access/OtherReader.cs", ["foreach (var t in RecordCreatorPerson.StampedTables) { }"]),
        ];
        Assert.Equal(["SomeReader.cs", "OtherReader.cs"], StampedSetReads(fire).Select(r => Path.GetFileName(r.Split(':')[0])));

        (string, string[])[] quiet =
        [
            ("src/server/Comment.cs", ["// RecordCreatorPerson.StampedChildTables.Contains(x) is not a read", "/// <see cref=\"RecordCreatorPerson.StampedTables\"/>",
                "/* StampedTables */"]),
            ("src/server/api/Sprk.Bff.Api/Services/Dataverse/RecordCreatorPerson.cs", ["public static readonly IReadOnlySet<string> StampedTables = new HashSet<string>();",
                "var both = StampedTables.Contains(t) || StampedChildTables.Contains(t);"]),
            ("src/server/Longer.cs", ["var x = MyStampedTablesCount + OtherStampedChildTablesList;"]),
        ];
        Assert.Empty(StampedSetReads(quiet));
    }
}
