using System.Text.Json;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;

namespace Sprk.Bff.Api.Services.Records;

/// <summary>
/// The one owner, for the chat update tool and the Copilot record tools, of the rules an update of an existing Dataverse record
/// made AS THE CALLER obeys (<c>ChildRecordEndpoints.UpdateAsync</c> applies the same rules separately) (spaarkeai-mcp-bff-api-r3
/// task 041, spec FR-13; ADR-002 "one server-side owner per invariant"). Extracted unchanged from the Console chat's
/// <c>DataverseUpdateRecordHandler</c>, which is now a thin caller; the Copilot update tools (tasks 042/043) call the same
/// service.
/// </summary>
/// <remarks>
/// <para><b>What it owns.</b> The column checks asked before the confirm dialog (<see cref="CheckColumns"/>), the read-needing
/// pre-confirm refusal (<see cref="RefuseBeforeConfirmAsync"/>), and the write itself (<see cref="ApplyAsync"/>): the same
/// column checks again, the table metadata read, the inquiry To Do close check, the search-index drop, the item mapping, the
/// ADR-024 pair planner, the project filing core, the filing and secure-root checks, the re-file, the caller's PATCH and its
/// error mapping, and the after-write steps (core-ancestor re-stamp, the re-filed row's reconcile, the filed-communication Signal
/// trigger, securing under a secure root, the "Assigned *" access materializer). Column rules stay owned by
/// <see cref="RecordTableRules"/>; this class asks them and does not re-encode them. Refusals carry the same reason codes and
/// words the chat tool has always returned (FR-13a).</para>
/// <para><b>Concurrency (FR-12/FR-13).</b> An explicit <see cref="RecordUpdateConcurrency"/> on every write, never defaulted:
/// <see cref="RecordUpdateConcurrency.ChatUnconditional"/> sends the caller's PATCH with <c>If-Match: *</c>
/// (<see cref="IDataverseUserClient.PatchAsync(string, string, CancellationToken)"/>), exactly as before;
/// <see cref="RecordUpdateConcurrency.CopilotVersioned"/> sends <c>If-Match: W/"{version}"</c>
/// (<see cref="IDataverseUserClient.PatchAsync(string, string, long, CancellationToken)"/>) and a 412 answers
/// <see cref="RecordChangedReasonCode"/> with nothing else written. A versioned update that would be written by any other path
/// (a project's filing pair, a child row's re-file, an invoice-family locked column: each sends its own unconditional write) is
/// refused before anything is written (<see cref="VersionedUpdateUnsupportedReasonCode"/>), so a Copilot caller is never
/// silently written unconditionally.</para>
/// <para><b>ADR-028.</b> Every read and write of the caller's update runs through the caller's <see cref="IDataverseUserClient"/>
/// (OBO); the app-only steps are only those the chat tool already took under its recorded amendments (the re-stamp, the re-file's
/// owner step, the project filing pair write, the secure-root securing). No user token is held, logged or passed on.</para>
/// <para><b>ADR-015 / NFR-05.</b> Logs carry the table logical name, record id, counts, reason codes and correlation ids; never
/// column values.</para>
/// </remarks>
internal sealed class RecordUpdateService
{
    /// <summary>A versioned update whose row changed after the caller read its version (Dataverse 412). Nothing was written.</summary>
    internal const string RecordChangedReasonCode = "record.changed";

    /// <summary>A versioned update that only an unconditional write could apply. Nothing was written.</summary>
    internal const string VersionedUpdateUnsupportedReasonCode = "record.versioned_update_unsupported";

    internal const string RecordChangedMessage =
        "The update was NOT written: the record changed after it was read. Read it again and ask again (" + RecordChangedReasonCode + ").";

    private readonly IDataverseUserClient _dataverse;
    private readonly CoreAncestorAfterWriteRestamp _restamp;
    private readonly ILogger _logger;
    private readonly IServiceScopeFactory? _scopes;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly Sprk.Bff.Api.Services.Access.SecureRootFilingGate _rootFiling;
    private readonly Spaarke.Dataverse.IGenericEntityService? _appOnlyEntities;
    private readonly Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? _directOwner;
    private readonly IHttpContextAccessor? _requests;

    /// <summary>The renewals switch, for the re-file core's renewal Task check (rules-engine task 405b,
    /// <see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>). Registered by the host; absent, the check runs as if it were on.</summary>
    private readonly Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? _renewals;

    /// <summary>The rules release in force, for the same check (#4428). Registered by the host; absent, an engine Task that needs it is not completed.</summary>
    private readonly Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? _releases;

    /// <summary>The DI constructor (scoped, as the caller's <see cref="IDataverseUserClient"/> it holds).</summary>
    public RecordUpdateService(
        IDataverseUserClient dataverse,
        CoreAncestorAfterWriteRestamp restamp,
        ILogger<RecordUpdateService> logger,
        IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        IServiceScopeFactory? scopes = null,
        Spaarke.Dataverse.IGenericEntityService? appOnlyEntities = null,
        Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? directOwner = null,
        IHttpContextAccessor? requests = null,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals = null,
        Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? releases = null)
        : this(dataverse, restamp, (ILogger)logger, ownership, rootFiling, scopes, appOnlyEntities, directOwner, requests, renewals, releases)
    {
    }

    /// <summary>
    /// The chat handler's composition: the same dependencies it was constructed with, logging to the handler's own category so
    /// the chat tool's log lines are unchanged (FR-13a).
    /// </summary>
    internal RecordUpdateService(
        IDataverseUserClient dataverse,
        CoreAncestorAfterWriteRestamp restamp,
        ILogger logger,
        IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        IServiceScopeFactory? scopes,
        Spaarke.Dataverse.IGenericEntityService? appOnlyEntities,
        Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? directOwner,
        IHttpContextAccessor? requests,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals,
        Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? releases)
    {
        // ADR-028: the caller's own client, never an app-only fallback.
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _restamp = restamp ?? throw new ArgumentNullException(nameof(restamp));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _rootFiling = rootFiling ?? throw new ArgumentNullException(nameof(rootFiling));
        _scopes = scopes;
        _appOnlyEntities = appOnlyEntities;
        _directOwner = directOwner;
        _requests = requests;
        _renewals = renewals;
        _releases = releases;
    }

    // ── checks asked before the confirm dialog ───────────────────────────────

    /// <summary>
    /// The update's column checks, on the item's shape alone (no I/O): the core record pair and the BFF-owned columns fixed after
    /// create (<see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>), the tables changed only by their writers
    /// (<see cref="RecordTableRules.RefuseWriterOnlyTableUpdate"/>) and the columns only a table's typed writer sets
    /// (<see cref="RecordTableRules.RefuseWriterOnlyColumns"/>; only the column check: this update is written AS the person), and
    /// the message columns of a communication (<see cref="RecordTableRules.RefuseMessageColumns"/>).
    /// <see cref="ApplyAsync"/> asks them again, in the same words. Null when none refuses.
    /// </summary>
    internal static RecordUpdateRefusal? CheckColumns(string tablename, JsonElement item)
    {
        // The core record pair (RecordTableRules.RefuseFixedAfterCreateColumns, and fm task 054b's BFF-owned columns of a communication
        // and its thread) is asked before the confirm dialog too, so a proposal naming one is refused and never suspends.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } fixedRefusal)
            return new RecordUpdateRefusal(fixedRefusal.RefusalCode!, FixedAfterCreateMessage(fixedRefusal));

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers. Refused before the dialog too, as the create tool refuses them.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(tablename) is { } writerOnly)
            return new RecordUpdateRefusal(writerOnly.RefusalCode!, ChangedOnlyByItsWriterChatMessage(tablename));

        // ebilling-r1 task 165d fix round (EB-D-207; uac-r2 U1 option A): this update is written AS the person, so only the writer-only
        // COLUMN refusal is asked, never the full RefuseAppOnlyWrite (the document, owner and creator refusals are not a person's edit's).
        if (RecordTableRules.RefuseWriterOnlyColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } writerOnlyColumn)
            return new RecordUpdateRefusal(writerOnlyColumn.RefusalCode!, WriterOnlyColumnMessage(writerOnlyColumn));

        // The message columns of a communication are written only by the services that own message rows.
        if (RecordTableRules.RefuseMessageColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } messageColumn)
            return new RecordUpdateRefusal(messageColumn.RefusalCode!, MessageColumnMessage(messageColumn));

        return null;
    }

    /// <summary>
    /// DI-181 (#3291): the read-needing refusal <see cref="CheckColumns"/> cannot make (it does no I/O by design) — closing the
    /// "Record the outcome" To Do of an OPEN budget inquiry — asked before the confirm dialog, as the caller, with the SAME check
    /// <see cref="ApplyAsync"/> runs (<see cref="CheckInquiryTodoCloseAsync"/>) and in the same words. Only a definite
    /// "open inquiry" answer refuses (its message is returned); a read failure or an unavailable check passes (null), so the
    /// dialog is shown and the post-confirm check (which fails closed) decides. Nothing is written here.
    /// </summary>
    internal async ValueTask<string?> RefuseBeforeConfirmAsync(
        string tablename, Guid recordId, JsonElement item, CancellationToken cancellationToken)
    {
        if (!IsInquiryTodoClose(tablename, item))
        {
            return null;
        }

        // Task 011 (bff-performance-r1): the same metadata path ApplyAsync reads, asked once per request.
        var meta = await MetadataReads().GetAsync(
            $"EntityDefinitions(LogicalName='{tablename}')?$select=EntitySetName,PrimaryIdAttribute", cancellationToken).ConfigureAwait(false);
        if (!meta.IsSuccess || GetString(meta.Body!.Value, "EntitySetName") is not { } entitySetName)
        {
            return null;
        }

        var check = await CheckInquiryTodoCloseAsync(tablename, recordId, item, entitySetName, cancellationToken).ConfigureAwait(false);
        // Refuse before the dialog ONLY on the guard's definite 409 "record the outcome first"; anything else (a 503 "check
        // unavailable", or a result of another shape) shows the dialog and leaves the decision to the post-confirm check.
        return check.Refusal is Microsoft.AspNetCore.Http.IStatusCodeHttpResult { StatusCode: StatusCodes.Status409Conflict } refusal
            && InquiryTodoCloseRefusal((IResult)refusal) is { Code: DecisionCommitReasons.InquiryDispositionRequired } open
            ? open.Message
            : null;
    }

    /// <summary>The words of <see cref="RecordTableRules.RefuseWriterOnlyTableUpdate"/> on this update path (model-facing, as the
    /// create tool's <c>CreatedOnlyByItsWriterCreateBlockedMessage</c>); every other path answers with
    /// <see cref="RecordTableRules.ChangedOnlyByItsWriterMessage"/>, a plain sentence.</summary>
    internal static string ChangedOnlyByItsWriterChatMessage(string tablename) =>
        ChatMessageFor(RecordTableRules.Find(tablename)?.Table ?? tablename);

    // ── the write ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Applies one update of an existing record AS THE CALLER, under every update rule (see the class remarks), with the
    /// concurrency the caller states. Returns the outcome: written (with the mapped item), nothing to write (the item held only the
    /// server-set search index), or refused (reason code and message; nothing written unless the message says so). Throws only
    /// what the chat tool's own catch handled before (cancellation, an unexpected fault).
    /// </summary>
    internal async Task<RecordUpdateOutcome> ApplyAsync(
        RecordUpdateRequest request, RecordUpdateConcurrency concurrency, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(concurrency);
        var tablename = request.Table;
        var recordId = request.RecordId;
        var item = request.Item;
        var correlation = request.CorrelationId.ToString("N");

        // The core record pair (sprk_corerecordtype + sprk_corerecordid) is fixed after create on BFF update paths
        // (RecordTableRule.FixedAfterCreateColumns): an item of a Signal or a Decision Record that names either column is refused
        // whole, on its shape alone, before any read, re-file, index step or write. Nothing is written.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } fixedRefusal)
        {
            return RecordUpdateOutcome.Refused(FixedAfterCreateMessage(fixedRefusal), fixedRefusal.RefusalCode!);
        }

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter, the list the create tool refuses). Refused whole,
        // for any item and record, before any read, re-file, index step or write; CheckColumns already refuses it. Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(tablename) is { } writerOnly)
        {
            return RecordUpdateOutcome.Refused(ChangedOnlyByItsWriterChatMessage(tablename), writerOnly.RefusalCode!);
        }

        // ebilling-r1 task 165d fix round (EB-D-207; uac-r2 U1 option A): and a column only the table's typed writer sets, asked as
        // CheckColumns asks it (the column check alone: this update is written AS the person). Nothing is written.
        if (RecordTableRules.RefuseWriterOnlyColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } writerOnlyColumn)
        {
            return RecordUpdateOutcome.Refused(WriterOnlyColumnMessage(writerOnlyColumn), writerOnlyColumn.RefusalCode!);
        }

        // And a message column of a communication, as CheckColumns asks it. Nothing is written.
        if (RecordTableRules.RefuseMessageColumns(tablename, item.EnumerateObject().Select(p => p.Name)) is { } messageColumn)
        {
            return RecordUpdateOutcome.Refused(MessageColumnMessage(messageColumn), messageColumn.RefusalCode!);
        }

        // Entity-set resolution under the USER's token (read-handler pattern): a table invisible to the user 404s here, BEFORE any
        // write is attempted. Task 011 (bff-performance-r1): this call's metadata reads (this one and the write mapper's) are asked
        // once per request; every other read and the write stay on the caller's own client.
        var metadata = MetadataReads();
        var metaResponse = await metadata.GetAsync(
            $"EntityDefinitions(LogicalName='{tablename}')?$select=EntitySetName,PrimaryIdAttribute",
            cancellationToken).ConfigureAwait(false);
        if (!metaResponse.IsSuccess)
        {
            return ClientError(metaResponse);
        }
        var entitySetName = GetString(metaResponse.Body!.Value, "EntitySetName");
        var primaryIdAttribute = GetString(metaResponse.Body!.Value, "PrimaryIdAttribute");
        if (entitySetName is null)
        {
            return RecordUpdateOutcome.Refused($"Table '{tablename}' has no entity-set name.", ToolErrorCodes.InternalError);
        }

        // Ontology task 234 (#3279, D-233; #1984, D-111): an update that closes a To Do (completes or dismisses it) is checked for
        // an open budget inquiry with the browser route's own guard (CheckInquiryTodoCloseAsync: ChildRecordEndpoints.
        // InquiryTodoCloseRefusalAsync, the worklist's identification, as the caller). The "Record the outcome" To Do of an open
        // inquiry closes only by recording the inquiry's disposition: refused, nothing written. A lookup fault fails closed.
        // Asked here too, after the confirm dialog (DI-181 / #3291: RefuseBeforeConfirmAsync asks it BEFORE the dialog, but state
        // can change between the dialog and this write, and a fault there falls through to the dialog).
        var inquiryCheck = await CheckInquiryTodoCloseAsync(
            tablename, recordId, item, entitySetName, cancellationToken).ConfigureAwait(false);
        if (inquiryCheck.TodoReadFailure is { } todoReadFailure)
        {
            return ClientError(todoReadFailure);
        }

        if (inquiryCheck.Refusal is { } inquiryRefusal)
        {
            var (inquiryCode, inquiryMessage) = InquiryTodoCloseRefusal(inquiryRefusal);
            return RecordUpdateOutcome.Refused(inquiryMessage, inquiryCode);
        }

        // Task 039 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create writes them from
        // the owning business unit), so an item that names either has it dropped — never refused — and the row's index stays
        // as it is. Review R2 (NFR-07: drop, never refuse): an item that held ONLY the index is left with nothing to write and
        // answers a success that says so, with nothing written; an item that was empty to begin with keeps the mapper's
        // empty-update refusal.
        var indexDrop = RecordTableRules.DropSearchIndexFromUpdate(
            tablename, recordId, item, RecordTableRules.SearchIndexOriginCaller, _logger, correlation);
        item = indexDrop.Body;
        if (indexDrop.Emptied)
        {
            // Round 2 (S1): no PATCH is sent, so the row is read as the caller first — a missing or unreadable row
            // gets the error a normal update of that id gets, never "nothing to update".
            var rowRead = await _dataverse.GetAsync(
                $"{entitySetName}({recordId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"),
                cancellationToken).ConfigureAwait(false);
            if (!rowRead.IsSuccess)
            {
                return ClientError(rowRead);
            }

            return RecordUpdateOutcome.NothingToWrite;
        }

        var mapped = await DataverseWriteItemMapper.MapAsync(metadata, tablename, item, cancellationToken).ConfigureAwait(false);
        if (mapped.ValidationError is not null)
        {
            return RecordUpdateOutcome.Refused(mapped.ValidationError, ToolErrorCodes.ValidationFailed);
        }
        if (mapped.ClientFailure is not null)
        {
            return ClientError(mapped.ClientFailure);
        }

        // #1616: the ADR-024 pair is prepared BEFORE anything is checked — a project's half-pair completed from the row (so
        // the checks and the application's write see exactly one pair); on every other pair table the task 045b update
        // planner: a type-only pair filled or cleared, a pair kept in step with the agreement lookup this update moves.
        var prepared = await OwnedChildWrite.KeepPairInStepAsync(
                _dataverse, tablename, entitySetName, recordId, mapped.Item!, cancellationToken, _logger)
            .ConfigureAwait(false);
        if (prepared.Refusal is { } pairRefusal)
        {
            return RefileRefusal(tablename, pairRefusal);
        }
        mapped = mapped with { Item = prepared.Item };

        // spaarke-ip-module-r1 DEF-58 (#4661): an edit of an inventor link or ownership row marks it LOCAL in the same write, as the
        // browser's update does (ChildRecordEndpoints.UpdateAsync), so a later family push asks a Confirm. The mark is the server's
        // column, which a caller may not set: it stays APART from the caller's item, whose columns every check here judges, and is
        // added only to what is written (OwnedChildWrite.WithServerMarks). Other tables: nothing is added.
        var serverMarks = IpFieldOwnership.LocalMarksFor(
            tablename, mapped.Item!.Columns.Concat(mapped.Item.Lookups.Select(l => l.Column)));

        // Task 041 (FR-12/FR-13): a versioned update is written only by the caller's one conditional PATCH below. An update any
        // other path would write (each with its own unconditional write) is refused here, before anything is written.
        if (concurrency.Mode == RecordUpdateConcurrencyMode.CopilotVersioned
            && VersionedUpdateUnsupported(tablename, mapped.Item!) is { } unsupported)
        {
            _logger.LogInformation(
                "[record.update] versioned update of {Entity} refused before any write ({ReasonCode}) correlationId={CorrelationId}",
                tablename, VersionedUpdateUnsupportedReasonCode, correlation);
            return RecordUpdateOutcome.Refused(
                $"The update was NOT written: {unsupported} ({VersionedUpdateUnsupportedReasonCode}).", VersionedUpdateUnsupportedReasonCode);
        }

        // spaarkeai-word-add-in-r1 task 156c (invariant E-1; uac-r2 G1, G4, Q3): a change to a document's link columns is asked
        // THE email-document write gate before anything is written. An email document that moves with its communication is
        // re-filed through it (the filing route's own path, as the caller), never on its own; an identity link is refused. This
        // closes a gap older than task 156: the tool refused no link column of a document (only writer-only columns, above).
        if (IsDocument(tablename)
            && await GateDocumentWriteAsync(recordId, entitySetName, primaryIdAttribute, mapped.Item!, cancellationToken)
                .ConfigureAwait(false)
                is { } gated)
        {
            return gated;
        }

        // UAC-r2 task 195 (#2352): a project's pair — its only filing, field-secured so that only this server writes it —
        // goes through the ONE project filing core the browser route shares (ProjectMatterFiling): its caller checks, the
        // secure-root gate, the secure-record rules, the caller's own PATCH of any other column, the conditional
        // (If-Match on the version read) application write, the read-back and the inline securing.
        if (OwnedChildWrite.BffManagedPairColumnsOf(tablename).Count > 0 && OwnedChildWrite.PairOf(mapped.Item!).SetsEither)
        {
            return await FileProjectAsync(tablename, recordId, mapped.Item!, correlation, cancellationToken).ConfigureAwait(false);
        }

        // AppendTo AS THE CALLER on every record a work assignment or project is moved under — its typed regarding
        // lookups and the record its ADR-024 pair names — BEFORE the secure-root gate below reads anything about them:
        // the gate reads app-only, so a refusal of its own (an unreadable flag, a walled creator) would otherwise tell a
        // caller who may not file under the record that it exists and is secure.
        if (Sprk.Bff.Api.Services.Access.SecureRootInheritance.Inherits(tablename)
            && await CallerWriteAuthorization.CheckCallerMayFileRootUnderAsync(
                    _dataverse, tablename, entitySetName, recordId, mapped.Item!, cancellationToken)
                .ConfigureAwait(false) is { } filingRefusal)
        {
            return RefileRefusal(tablename, filingRefusal);
        }

        // Task 158 (owner round 6): re-filing a work assignment or project — whether the record it will be filed under
        // is secure must be readable, or nothing is written (an unreadable flag is never "not secure"). #1630: a secure
        // matter or project reached only through an invoice or event this update sets costs AppendTo as the caller too.
        if (await _rootFiling.CheckAsync(tablename, recordId, OwnedChildWrite.WritesOf(mapped.Item!), cancellationToken,
                    OwnedChildWrite.CallerMayFileRootUnderSecure(_dataverse))
                .ConfigureAwait(false) is { } rootRefusal)
        {
            return RecordUpdateOutcome.Refused(
                $"The update was NOT written: {rootRefusal.Reason} ({rootRefusal.RefusalCode}).",
                rootRefusal.RefusalCode ?? ToolErrorCodes.ValidationFailed);
        }

        // Task 147 r1c: a write that may move a CHILD row into or out of a secure record reads, BEFORE it, whether the
        // row is isolated — so a move OUT also takes the secure record's mirrored shares off (owner round 22) and
        // releases what is filed under it, exactly as the browser re-file routes do. One implementation:
        // SecureChildReconciler.AfterRefileAsync (round 36). #2091 round 5: the one read every re-file writer makes
        // (RefileIsolationRead — once more after a fault, a timeout included).
        using var shareScope = MayRefile(tablename, mapped.Item!) ? _scopes?.CreateScope() : null;
        var children = shareScope?.ServiceProvider.GetService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>();
        var wasIsolated = children is not null
            ? await Sprk.Bff.Api.Services.Access.RefileIsolationRead.BeforeWriteAsync(children, tablename, recordId, cancellationToken)
                .ConfigureAwait(false)
            : null;

        // Ontology D-48 / #1659: the matter a communication is filed to BEFORE this write (for the Signal trigger below).
        var matterBefore = IsCommunication(tablename) && MayRefile(tablename, mapped.Item!)
            ? await ReadCommunicationMatterAsync(recordId).ConfigureAwait(false)
            : default;

        // #2799 (uac-r2): the application writer of a locked invoice-family column (checked as the caller first). Absent, a
        // write of one is unanswered and nothing is written (fail closed); a write without one never uses it.
        using var lockedScope = _scopes?.CreateScope();
        var lockedFields = lockedScope?.ServiceProvider.GetService<Spaarke.Dataverse.IFieldMappingDataverseService>();

        // Task 146 r2 (verifier item 2): a change to the records the row is FILED under is a re-file.
        var refile = await RefileIfFiledAsync(
            tablename, recordId, entitySetName, primaryIdAttribute, mapped.Item!, serverMarks, request.CallerUserId, cancellationToken, lockedFields)
            .ConfigureAwait(false);
        if (refile.Result is { } refileResult)
        {
            return refileResult;
        }

        // (#1616 / task 195: an update that writes a project's pair returned above, through ProjectMatterFiling.)
        // Who the "Assigned *" grant records as its cause: the caller, for a Copilot save.
        var grantorOid = concurrency.Mode == RecordUpdateConcurrencyMode.CopilotVersioned ? request.CallerUserId : null;
        if (!refile.Written)
        {
            var written = OwnedChildWrite.WithServerMarks(tablename, mapped.Item!, serverMarks);
            if (concurrency.Mode == RecordUpdateConcurrencyMode.CopilotVersioned)
            {
                // FR-12/FR-13: If-Match on the version the caller read (W/"v"); a 412 is a concurrent change: nothing written, and
                // none of the after-write steps below runs. A failure that does not say whether Dataverse kept the write is outcome unknown;
                // any other failure is the caller's own error, as on the chat path.
                DataverseUserResponse versioned;
                try
                {
                    versioned = await _dataverse.PatchAsync(
                            $"{entitySetName}({recordId:D})", written.JsonBody, concurrency.ExpectedVersion!.Value, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await FollowCurrentRowAsync(tablename, recordId, mapped.Item!.Columns, grantorOid, correlation).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    // #4817: a contact or an organization carries a standing grant, so the request forgets what it read of it.
                    RequestAccessMemo.ForgetAfterRecordWrite(_requests?.HttpContext, tablename);
                }

                if (!versioned.IsSuccess)
                {
                    if (versioned.StatusCode == StatusCodes.Status412PreconditionFailed)
                    {
                        _logger.LogInformation(
                            "[record.update] versioned update of {Entity} {RecordId} not written: the row changed ({ReasonCode}) correlationId={CorrelationId}",
                            tablename, recordId, RecordChangedReasonCode, correlation);
                        return RecordUpdateOutcome.Refused(RecordChangedMessage, RecordChangedReasonCode);
                    }

                    if (MayHaveLanded(versioned))
                    {
                        _logger.LogWarning(
                            "[record.update] versioned update of {Entity} {RecordId} has an unknown outcome (status {StatusCode}) correlationId={CorrelationId}",
                            tablename, recordId, versioned.StatusCode, correlation);
                        await FollowCurrentRowAsync(tablename, recordId, mapped.Item!.Columns, grantorOid, correlation).ConfigureAwait(false);
                        return ClientError(versioned) with { OutcomeUnknown = true };
                    }

                    return ClientError(versioned);
                }
            }
            else
            {
                // PATCH carries If-Match: * (update-only) — see IDataverseUserClient.PatchAsync. #2799: a locked invoice-family
                // column in it is checked as the caller and written as the app (a body without one: the caller's PATCH as before).
                InvoiceFamilyLockedWrite.CallerPatch response;
                try
                {
                    response = await InvoiceFamilyLockedWrite.PatchAsCallerAsync(
                        _dataverse, lockedFields, tablename, entitySetName, recordId,
                        written.JsonBody,
                        _logger, traceId: null,
                        cancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await FollowCurrentRowAsync(tablename, recordId, mapped.Item!.Columns, grantorOid, correlation).ConfigureAwait(false);
                    throw;
                }
                finally
                {
                    // #4817: a contact or an organization carries a standing grant, so the request forgets what it read of it.
                    RequestAccessMemo.ForgetAfterRecordWrite(_requests?.HttpContext, tablename);
                }

                if (response.Kind == InvoiceFamilyLockedWrite.CallerPatchKind.ClientFailure)
                {
                    if (MayHaveLanded(response.ClientFailure!))
                    {
                        await FollowCurrentRowAsync(tablename, recordId, mapped.Item!.Columns, grantorOid, correlation).ConfigureAwait(false);
                    }

                    // Privilege-denied update surfaces the USER's own access error — never escalates.
                    return ClientError(response.ClientFailure!);
                }

                if (response.Kind != InvoiceFamilyLockedWrite.CallerPatchKind.Written)
                    return LockedWriteError(response.Kind);

                // Rules-engine task 405ag: written, so the engine rows of an Action this update changed are read once more. A versioned update is
                // refused for an event (VersionedUpdateUnsupported), so only this write can change one.
                Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SignalAfterWrite(refile.ActionChange, _logger);
            }
        }

        // Task 156, owner round 8 item 1 (§6.5 path B): the copies this write moved are re-stamped NOW, in the same operation,
        // after the caller's own update succeeded. A write that can move no stamp reads nothing. Never thrown: a child that fails
        // is logged and the reconciliation job repairs it, unless its table is held back there; the caller's update stands either way.
        var restamp = await _restamp
            .AfterWriteAsync(tablename, recordId, mapped.Item!.Columns)
            .ConfigureAwait(false);
        if (!restamp.Complete)
        {
            _logger.LogWarning(
                "[dataverse.update_record] the core-ancestor re-stamp after the update of {Entity} {RecordId} did not finish "
                + "(failures={Failures} truncated={Truncated}); the reconciliation job repairs it, unless the table is held back there",
                tablename, recordId, restamp.Failures.Count, restamp.Truncated);
        }

        // spaarkeai-word-add-in-r1 task 156c: after a written re-file, the row's inherited Access Permission follows its parents
        // now, as on the browser re-file routes (RefileCompletionStep). The restamper is scoped; a host without one says so.
        if (refile.Written)
        {
            using var refreshScope = _scopes?.CreateScope();
            if (refreshScope?.ServiceProvider.GetService<CoreAncestorRestamper>() is { } restamper)
            {
                await RefileCompletionStep.RefreshInheritedAccessPermissionAsync(tablename, recordId, restamper).ConfigureAwait(false);
            }
            else
            {
                _logger.LogError(
                    "[dataverse.update_record] re-filed {Entity} {RecordId} but no CoreAncestorRestamper is registered: its " +
                    "inherited Access Permission was NOT refreshed (the reconcile job corrects it)", tablename, recordId);
            }
        }

        // Task 147 r1c (round 36), AFTER the re-stamp (the stamps on the rows filed under it are lookups the ownership rule
        // reads): the re-filed row's mirror and task 148's pass over everything filed under it.
        // #2091 / fm 054 piece 3b: not when the reparent moved none of the row's parents (ParentsUnchanged — a clear of a link
        // that files nothing, a re-bind onto the record a column already holds): written, but no re-file, as on the route.
        if (refile.Written && refile.Resolution?.ParentsUnchanged != true && children is not null && wasIsolated is not null)
        {
            // #2143 round 7 (F1): with the caller the re-file's F3 check acted for, so the thread that follows moves on it.
            // #2159 slice 2: with the reparent's answer (its F3 permission), so a re-filed document's file release is recorded.
            await children.AfterRefileAsync(
                tablename, recordId, wasIsolated, Sprk.Bff.Api.Services.Access.RefileThreadStep.Reconcile,
                refile.SecureExitCaller, refile.Resolution, CancellationToken.None).ConfigureAwait(false);
        }

        // Ontology D-48 / #1659 (owner decision D-125, every server-side filing path): a communication this update re-filed
        // is a classified-then-filed email too, so it reaches the same association-confirmed Signal trigger as the
        // filing route and the Office reconcile. Additive: runs only after the re-file was written, and never changes
        // this update's result.
        if (refile.Written && IsCommunication(tablename))
        {
            await TriggerSignalForFiledCommunicationAsync(recordId, matterBefore).ConfigureAwait(false);
        }

        // Task 158 (owner round 6; §6.5 path B): a work assignment or project the caller's own update filed under a secure matter
        // or project is secured NOW, through provisioning's own steps, for the person who created it. Never thrown; an incomplete
        // securing is reported, not hidden.
        var secured = await _rootFiling
            .SecureAfterWriteAsync(tablename, recordId, mapped.Item!.Columns, correlation)
            .ConfigureAwait(false);

        // Task 142 (L1, owner Q5 + A4): an update that wrote a root's "Assigned *" column grants the new subject and
        // removes the previous one's unmodified auto access now. After the PATCH committed; never throws, never fails
        // this update (a non-root or a non-registry column is a no-op). CancellationToken.None, like AfterRefileAsync above: the
        // materializer rethrows OperationCanceledException, and a write that already landed must not surface as a cancelled call.
        // (Fix round 1, F1.)
        await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
            _scopes, tablename, recordId, mapped.Item!.Columns, grantorOid, _logger, CancellationToken.None)
            .ConfigureAwait(false);

        if (secured is { IsComplete: false })
        {
            return SecuringIncomplete(recordId, secured);
        }

        // spaarkeai-word-add-in-r1 task 154 (review M3): a re-filed email communication whose email documents could not all be
        // re-filed with it is a failed call (the communication's change stands; it is marked for task 158's pass). Names nothing.
        if (refile.Resolution?.DocumentFilingUnfinished == true)
        {
            return RecordUpdateOutcome.RefusedAfterWrite(
                Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage,
                Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode);
        }

        return RecordUpdateOutcome.Written(mapped.Item!);
    }

    /// <summary>
    /// The after-write steps for a PATCH whose outcome is unknown (its answer was lost, or it threw): the core-ancestor re-stamp, the
    /// securing under a secure parent and the "Assigned *" access. Each works from the row as it is now, so a PATCH that landed takes full
    /// effect and one that did not changes nothing. The PATCH is never sent again and the caller's answer stays the same: a step that fails is
    /// logged and left to its reconciliation job, as is a PATCH that commits after the row was read here. No caller token: the caller's may
    /// be the reason the answer was lost.
    /// </summary>
    private async Task FollowCurrentRowAsync(
        string tablename, Guid recordId, IReadOnlyCollection<string> columns, string? grantorOid, string correlation)
    {
        try
        {
            var restamp = await _restamp.AfterWriteAsync(tablename, recordId, columns).ConfigureAwait(false);
            if (!restamp.Complete)
            {
                _logger.LogWarning(
                    "[record.update] the core-ancestor re-stamp of {Entity} {RecordId} after an unknown outcome did not finish; the "
                    + "reconciliation job repairs it, unless the table is held back there correlationId={CorrelationId}", tablename, recordId, correlation);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(
                "[record.update] the core-ancestor re-stamp of {Entity} {RecordId} after an unknown outcome failed ({ExceptionType}); the "
                + "reconciliation job repairs it, unless the table is held back there correlationId={CorrelationId}",
                tablename, recordId, ex.GetType().Name, correlation);
        }

        // Neither throws: a failure is logged by the step and completed by its job.
        await _rootFiling.SecureAfterWriteAsync(tablename, recordId, columns, correlation).ConfigureAwait(false);
        await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
            _scopes, tablename, recordId, columns, grantorOid, _logger, CancellationToken.None).ConfigureAwait(false);
    }

    // ── inquiry To Do close (task 234) ─────────────────────────────────────────

    private static bool IsInquiryTodoClose(string tablename, JsonElement item) =>
        string.Equals(tablename, InquiryDispositionService.TodoTable, StringComparison.OrdinalIgnoreCase)
        && InquiryDispositionService.ClosesTodo(item);

    /// <summary>The outcome of <see cref="CheckInquiryTodoCloseAsync"/>: both null when the update does not close a To Do or the
    /// To Do's inquiry (if any) is not open.</summary>
    private readonly record struct InquiryTodoCloseCheck(DataverseUserResponse? TodoReadFailure, IResult? Refusal);

    /// <summary>
    /// The ONE inquiry check of an update that closes a To Do (task 234; shared by the pre-confirm and post-confirm legs): reads the
    /// To Do as the caller, then asks the browser route's own guard (<c>ChildRecordEndpoints.InquiryTodoCloseRefusalAsync</c>, the
    /// worklist's identification). The row read failing is reported as <see cref="InquiryTodoCloseCheck.TodoReadFailure"/>; the
    /// guard's 409 / 503 as <see cref="InquiryTodoCloseCheck.Refusal"/>.
    /// </summary>
    private async Task<InquiryTodoCloseCheck> CheckInquiryTodoCloseAsync(
        string tablename, Guid recordId, JsonElement item, string entitySetName, CancellationToken cancellationToken)
    {
        if (!IsInquiryTodoClose(tablename, item))
        {
            return default;
        }

        var todoRow = await _dataverse.GetAsync(
            $"{entitySetName}({recordId:D})?$select={SignalReadService.TodoNotesColumn},{SignalReadService.TodoMatterColumn}",
            cancellationToken).ConfigureAwait(false);
        if (!todoRow.IsSuccess)
        {
            return new InquiryTodoCloseCheck(todoRow, null);
        }

        return new InquiryTodoCloseCheck(
            null,
            await Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryTodoCloseRefusalAsync(
                _dataverse, recordId, todoRow.Body, _logger, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The reason code and words of the guard's refusal (<see cref="Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryTodoCloseRefusalAsync"/>:
    /// 409 <c>inquiry.disposition_required</c>, or 503 <c>child_record.inquiry_check_unavailable</c>): the same on both legs.</summary>
    private static (string Code, string Message) InquiryTodoCloseRefusal(IResult refusal)
    {
        var problem = (refusal as Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult)?.ProblemDetails;
        var code = problem?.Extensions.TryGetValue("reasonCode", out var c) == true && c is string reason
            ? reason
            : DecisionCommitReasons.InquiryDispositionRequired;
        var detail = problem?.Detail ?? Sprk.Bff.Api.Api.ChildRecordEndpoints.InquiryDispositionRequiredDetail;
        var message = code == DecisionCommitReasons.InquiryDispositionRequired
            ? $"The update was NOT written: record the outcome on the inquiry first. {detail} Do NOT retry this update ({code})."
            : $"The update was NOT written: {detail} ({code}).";
        return (code, message);
    }

    private static bool IsDocument(string tablename) =>
        string.Equals(tablename, "sprk_document", StringComparison.OrdinalIgnoreCase);

    // ── email documents (spaarkeai-word-add-in-r1 task 156c) ─────────────────────

    /// <summary>
    /// Task 156c: THE email-document write gate (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate"/>) for an
    /// update of document <paramref name="documentId"/>. <see langword="null"/>: the tool's own path goes on (no link column, or a
    /// document that keeps its own re-file). Otherwise the finished result, with nothing written unless the delegated re-file wrote.
    /// </summary>
    /// <remarks>
    /// <para><b>Decisions</b>, as <c>PUT /api/v1/documents/{id}</c> takes them (<see cref="Sprk.Bff.Api.Api.DocumentPutEmailRefile"/>):
    /// an identity link is refused (a parent document only after the caller's AppendTo on it, uac-r2 condition 4); a write the gate
    /// cannot read as one re-file of C, and an unfile of C, are refused as a record the update names that is not available; a re-file
    /// with other columns is refused; otherwise THE delegated re-file (<see cref="Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegateToCommunicationAsync"/>):
    /// G1 as the caller before any write, C moved through the filing route's handler, C confirmed when it was not (owner D1).</para>
    /// <para><b>Words.</b> No result names C, its noun or its id: a C-side refusal reads as the refusal of the record the update
    /// files the document under (the tool's AppendTo denial), and a re-file written but not finished (G4) is the tool's unfinished
    /// failure. A host with no gate, or no request to act in, refuses a link-column change (fail closed).</para>
    /// </remarks>
    private async Task<RecordUpdateOutcome?> GateDocumentWriteAsync(
        Guid documentId, string entitySetName, string? primaryIdAttribute, DataverseWriteItemMapper.MappedItem item,
        CancellationToken ct)
    {
        // Keyed by the NORMALIZED column (task 156 review). The mapper already refuses a column named twice (MapCoreAsync); a
        // duplicate that reached here anyway is refused, never decided on one of its two values.
        var changes = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        var duplicate = false;
        foreach (var column in item.Columns)
            duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(changes, column, null);
        foreach (var lookup in item.Lookups)
        {
            changes[Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(lookup.Column)] =
                new Microsoft.Xrm.Sdk.EntityReference(lookup.RelatedTable, lookup.RecordId);
        }

        if (!changes.Keys.Any(Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains))
            return null;

        if (duplicate)
        {
            _logger.LogWarning("[dataverse.update_record] document {DocumentId}: the item names a column twice; refused", documentId);
            return RecordUpdateOutcome.Refused(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                DataverseUserClientErrorCodes.AccessDenied);
        }

        // The row is read AS THE CALLER before the gate reads anything app-only: a document the caller cannot see gets the error a
        // normal update of that id gets (their own), never an answer about what the document is or what it is linked to.
        var rowRead = await _dataverse.GetAsync(
            $"{entitySetName}({documentId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"), ct)
            .ConfigureAwait(false);
        if (!rowRead.IsSuccess)
            return ClientError(rowRead);

        var request = _requests?.HttpContext;
        using var scope = request is null ? _scopes?.CreateScope() : null;
        var services = request?.RequestServices ?? scope?.ServiceProvider;
        if (services?.GetService<Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate>() is not { } gate)
        {
            _logger.LogError(
                "[dataverse.update_record] no email-document write gate is registered: a change to the links of document {DocumentId} " +
                "is refused (fail closed)", documentId);
            return RecordUpdateOutcome.Refused(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                DataverseUserClientErrorCodes.AccessDenied);
        }

        // Uac-r2 condition 4 (and review A3, 2026-12-15): a parent-document change asks the caller's AppendTo on the new parent
        // FIRST, before the gate reads anything app-only. A parent the caller may not file under answers with the denial an ordinary
        // re-file under it gets, and the gate is never asked: its reads differ for an email archive, an ordinary document and a
        // missing row, so asking it would tell them apart.
        if (item.Lookups.FirstOrDefault(l => string.Equals(
                Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(l.Column),
                Sprk.Bff.Api.Services.Communication.EmailDocumentCommunicationLink.ParentDocumentColumn,
                StringComparison.OrdinalIgnoreCase)) is { } parent)
        {
            var me = await CallerWriteAuthorization.WhoAmIAsync(_dataverse, ct).ConfigureAwait(false);
            if (me.Failure is { } whoAmIFailure)
                return ClientError(whoAmIFailure);
            var appendTo = await CallerWriteAuthorization.CheckCallerMayAppendToAsync(_dataverse, me.SystemUserId, [parent], ct)
                .ConfigureAwait(false);
            if (appendTo.Denied is { } hidden)
                return RecordUpdateOutcome.Refused(hidden, DataverseUserClientErrorCodes.AccessDenied);
        }

        // Task 156 review: the source type's new value, as the body the tool sends carries it (the gate refuses one not given).
        var sourceType = default(Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite);
        if (changes.ContainsKey(Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn))
        {
            using var body = System.Text.Json.JsonDocument.Parse(item.JsonBody);
            if (body.RootElement.TryGetProperty(Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn, out var sent))
                sourceType = new Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite(sent.Clone());
        }

        var decision = await gate.DecideAsync(documentId, changes, ct, sourceType).ConfigureAwait(false);
        switch (decision.Decision)
        {
            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Unchanged:
            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.OwnRefile:
                return null;

            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.RefuseIdentityLink:
                // A parent document the caller may not file under was answered above, before the gate.
                _logger.LogWarning("[dataverse.update_record] document {DocumentId}: the item names the identity link {Column} ({Refusal}); refused",
                    documentId, decision.Column, decision.Refusal);
                return RecordUpdateOutcome.Refused(IdentityLinkMessage(decision.Column!),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode);

            case Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.DelegateToCommunication
                when decision is { CommunicationId: { } communicationId, Move: { Unfiles: false, Target: { } target } move }
                     && request is not null:
                if (changes.Keys.Any(c => !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains(
                        Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(c))))
                {
                    return RecordUpdateOutcome.Refused("The update was NOT written: " + Sprk.Bff.Api.Api.DocumentPutEmailRefile.MixedChangeDetail,
                        ToolErrorCodes.ValidationFailed);
                }

                var delegated = await Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegateToCommunicationAsync(
                    documentId, communicationId, move, decision.CommunicationConfirmed, changes, request, _ownership,
                    services.GetRequiredService<CoreAncestorRestamper>(),
                    services.GetRequiredService<Sprk.Bff.Api.Services.Access.SecureChildReconciler>(),
                    services.GetRequiredService<Spaarke.Core.Auth.AuthorizationService>(),
                    services.GetRequiredService<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(),
                    _logger, ct).ConfigureAwait(false);
                return delegated.Kind switch
                {
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.Done => RecordUpdateOutcome.Written(item),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.Denied => TargetDenied(target),
                    Sprk.Bff.Api.Api.DocumentPutEmailRefile.DelegationKind.CommunicationSide =>
                        CommunicationSideResult(target, delegated.CommunicationSide!),
                    _ => DelegationUnfinished(),
                };

            default:
                // Refuse, an unfile of C, or a delegation with no request to act in: nothing written.
                _logger.LogWarning(
                    "[dataverse.update_record] document {DocumentId}: the update cannot be read as one re-file of communication " +
                    "{CommunicationId} ({Decision}, {Refusal}, unfiles={Unfiles}, request={HasRequest}); refused",
                    documentId, decision.CommunicationId, decision.Decision, decision.Refusal, decision.Move?.Unfiles, request is not null);
                return RecordUpdateOutcome.Refused(Sprk.Bff.Api.Services.RecordCreation.RecordCreationService.NotAvailableToFileUnder,
                    DataverseUserClientErrorCodes.AccessDenied);
        }
    }

    /// <summary>Task 156c: the identity-link refusal (names the column only).</summary>
    private static string IdentityLinkMessage(string column) =>
        $"The update was NOT written: a document's email links are set only by the server. Remove '{column}' from the item and do NOT " +
        $"retry it ({Sprk.Bff.Api.Api.DocumentPutEmailRefile.IdentityLinkRefusedReasonCode}).";

    /// <summary>Task 156c (uac-r2 Q3): a refusal of the delegated re-file, in the words the tool's AppendTo check uses for the record
    /// the update files the document under (<see cref="CallerWriteAuthorization.CheckCallerMayAppendToAsync"/>): it never tells a
    /// refusal about C from a refusal about that record.</summary>
    private static RecordUpdateOutcome TargetDenied(Microsoft.Xrm.Sdk.EntityReference target) =>
        RecordUpdateOutcome.Refused($"You do not have permission to file this record under the {target.LogicalName} it names.",
            DataverseUserClientErrorCodes.AccessDenied);

    /// <summary>Task 156c (uac-r2 Q3): C's re-file answer by KIND (never by reading its words): a written-but-unfinished one is the
    /// unfinished failure; a refusal reads as the record's denial; a 400 and a 503 have fixed words; anything else is the tool's
    /// unexpected failure. None names C.</summary>
    private static RecordUpdateOutcome CommunicationSideResult(
        Microsoft.Xrm.Sdk.EntityReference target, IResult result)
    {
        if (Sprk.Bff.Api.Api.DocumentPutEmailRefile.IsWrittenButUnfinished(result))
            return DelegationUnfinished();

        return Sprk.Bff.Api.Api.DocumentPutEmailRefile.StatusOf(result) switch
        {
            StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound or StatusCodes.Status409Conflict =>
                TargetDenied(target),
            StatusCodes.Status400BadRequest => RecordUpdateOutcome.Refused("The update was NOT written: " + Sprk.Bff.Api.Api.DocumentPutEmailRefile.InvalidRefileDetail,
                ToolErrorCodes.ValidationFailed),
            StatusCodes.Status503ServiceUnavailable => RecordUpdateOutcome.Refused("The update was NOT written: the document could not be filed now. Nothing was saved; try again.",
                DataverseUserClientErrorCodes.ServiceError),
            _ => RecordUpdateOutcome.Refused("dataverse.update_record failed unexpectedly.", ToolErrorCodes.InternalError),
        };
    }

    /// <summary>Task 156c (G4): the delegated re-file was written but is not finished; names no record.</summary>
    private static RecordUpdateOutcome DelegationUnfinished() =>
        RecordUpdateOutcome.RefusedAfterWrite(Sprk.Bff.Api.Api.DocumentPutEmailRefile.UnfinishedDetail,
            Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode);

    // ── re-file (task 146 r2, verifier item 2) ─────────────────────────────────

    /// <summary>What the re-file step decided: a finished refusal (<c>Result</c>), or <c>Written</c> when the caller's PATCH already
    /// ran inside the re-file. Neither = an ordinary update, with the change of an event the engine-event lock let through (<c>ActionChange</c>).</summary>
    private readonly record struct RefileStep(
        RecordUpdateOutcome? Result, bool Written, Sprk.Bff.Api.Services.Access.SecureRemovalCaller? SecureExitCaller = null,
        RecordOwnerResolution? Resolution = null, Sprk.Bff.Api.Services.Rules.Execution.EngineEventAcceptedChange? ActionChange = null);

    /// <summary>
    /// Task 146 r2 (verifier item 2). The re-file itself is <see cref="OwnedChildWrite.RefileAsync"/> — since task 147 r1
    /// the ONE re-file core, shared with the browser re-file routes (owner round 28 item 1). This maps its outcome onto an
    /// update outcome with the messages the chat tool has always returned.
    /// </summary>
    private async Task<RefileStep> RefileIfFiledAsync(
        string tablename, Guid recordId, string entitySetName, string? primaryIdAttribute,
        DataverseWriteItemMapper.MappedItem item, IReadOnlyDictionary<string, object?> serverMarks, string? callerUserId, CancellationToken ct,
        Spaarke.Dataverse.IFieldMappingDataverseService? lockedFields)
    {
        var callerOid = Guid.TryParse(callerUserId, out var oid) && oid != Guid.Empty ? oid : (Guid?)null;
        var outcome = await OwnedChildWrite.RefileAsync(
            _dataverse, _ownership, tablename, recordId, entitySetName, primaryIdAttribute, item, callerOid, ct, _appOnlyEntities,
            _directOwner, lockedFields, _logger, serverMarks: serverMarks, renewals: _renewals, releases: _releases)
            .ConfigureAwait(false);

        // rules-engine 408b, uac-r2 pass 1 (F1-a): a row the engine-event lock's read did not find gets the tool error a normal update of
        // that id gets: the row is read as the caller (as the index-only update above does) and its failure is the answer. A row the
        // caller can read after all keeps the lock's refusal (nothing was written either way).
        if (outcome.OwnerRefusal?.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound)
        {
            var rowRead = await _dataverse.GetAsync(
                $"{entitySetName}({recordId:D})" + (primaryIdAttribute is null ? string.Empty : $"?$select={primaryIdAttribute}"),
                ct).ConfigureAwait(false);
            if (!rowRead.IsSuccess)
                return new RefileStep(ClientError(rowRead), false);
        }

        return outcome switch
        {
            { NotARefile: true } => new RefileStep(null, false, ActionChange: outcome.ActionChange),
            { Written: true } => new RefileStep(null, true, outcome.SecureExitCaller, outcome.Resolution),
            _ => new RefileStep(RefileRefusal(tablename, outcome), false),
        };
    }

    /// <summary>
    /// UAC-r2 task 195 (#2352): an update that writes a project's ADR-024 pair — through the ONE project filing core
    /// (<see cref="ProjectMatterFiling.FileAsync"/>), shared with <c>PATCH /api/v1/child-records/sprk_project/{id}</c>. The
    /// core runs the caller checks, the secure-root gate and the secure-record rules, sends the caller's own PATCH of any other
    /// column, writes the pair as the application conditional on the version it read, reads it back, then (its after-write
    /// step) the core-ancestor re-stamp, and secures inline. The task 142 "Assigned *" step follows, as after any update.
    /// </summary>
    private async Task<RecordUpdateOutcome> FileProjectAsync(
        string tablename, Guid recordId, DataverseWriteItemMapper.MappedItem item, string correlation, CancellationToken ct)
    {
        using var scope = _scopes?.CreateScope();
        var outcome = await ProjectMatterFiling.FileAsync(
                _dataverse, scope?.ServiceProvider.GetService<Spaarke.Dataverse.IFieldMappingDataverseService>(), _rootFiling,
                recordId, item, _logger, correlation, ct,
                // An update that names a matter is the user's explicit request to file (or move) the project there.
                move: true,
                afterWrite: async () =>
                {
                    var restamp = await _restamp.AfterWriteAsync(tablename, recordId, item.Columns).ConfigureAwait(false);
                    if (!restamp.Complete)
                    {
                        _logger.LogWarning(
                            "[dataverse.update_record] the core-ancestor re-stamp after the update of {Entity} {RecordId} did not finish "
                            + "(failures={Failures} truncated={Truncated}); the reconciliation job repairs it, unless the table is held back there",
                            tablename, recordId, restamp.Failures.Count, restamp.Truncated);
                    }
                })
            .ConfigureAwait(false);

        if (!outcome.Wrote)
        {
            return outcome switch
            {
                { Kind: ProjectMatterFiling.OutcomeKind.ClientFailure, ClientFailure: { } failure } => ClientError(failure),
                { Kind: ProjectMatterFiling.OutcomeKind.NotFound or ProjectMatterFiling.OutcomeKind.Denied } =>
                    RecordUpdateOutcome.Refused(outcome.Detail ?? "You do not have permission to change what this project is filed under.",
                        DataverseUserClientErrorCodes.AccessDenied),
                { Kind: ProjectMatterFiling.OutcomeKind.Refused, Refusal: { } refusal } =>
                    RecordUpdateOutcome.Refused($"The update was NOT written: {refusal.Reason} ({refusal.RefusalCode}).",
                        refusal.RefusalCode ?? ToolErrorCodes.ValidationFailed),
                { Kind: ProjectMatterFiling.OutcomeKind.NotAMatter } =>
                    RecordUpdateOutcome.Refused($"The update was NOT written: {outcome.Detail}", ProjectMatterFiling.NotAMatterCode),
                { Kind: ProjectMatterFiling.OutcomeKind.SecureMatter } =>
                    RecordUpdateOutcome.Refused($"The update was NOT written: {outcome.Detail}", ProjectMatterFiling.SecureMatterCode),
                { Kind: ProjectMatterFiling.OutcomeKind.Conflict } =>
                    RecordUpdateOutcome.Refused(outcome.Detail!, ProjectMatterFiling.ChangedConcurrentlyCode),
                { Kind: ProjectMatterFiling.OutcomeKind.Invalid } =>
                    RecordUpdateOutcome.Refused($"The update was NOT written: {outcome.Detail}", ToolErrorCodes.ValidationFailed),
                // F3: after the caller's own PATCH of the other columns, the detail says those were saved.
                { OtherColumnsSaved: true } =>
                    RecordUpdateOutcome.RefusedAfterWrite(outcome.Detail!, DataverseUserClientErrorCodes.ServiceError),
                _ => RecordUpdateOutcome.Refused($"The update was NOT written: {outcome.Detail}", DataverseUserClientErrorCodes.ServiceError),
            };
        }

        // Task 142 (L1, owner Q5 + A4): an "Assigned *" column the caller's own PATCH wrote (never throws, never fails this).
        await Sprk.Bff.Api.Services.ExternalAccess.AssignedAccessMaterializer.RunAfterWriteAsync(
            _scopes, tablename, recordId, item.Columns, grantorOid: null, _logger, CancellationToken.None)
            .ConfigureAwait(false);

        if (outcome.Secured is { IsComplete: false } secured)
        {
            return SecuringIncomplete(recordId, secured);
        }

        return RecordUpdateOutcome.Written(item);
    }

    /// <summary>The refusal for a re-file the core refused (nothing was written).</summary>
    private static RecordUpdateOutcome RefileRefusal(string tablename, OwnedChildWrite.RefileOutcome outcome) =>
        outcome switch
        {
            { ClientFailure: { } failure } => ClientError(failure),
            { Invalid: { } invalid } => RecordUpdateOutcome.Refused($"The update was NOT written: {invalid}", ToolErrorCodes.ValidationFailed),
            // ebilling-r1 FR-05 (ISS-010): the invoice-family guard, run by the re-file core — its stable code.
            { InvoiceFamilyRefusal: { } family } => RecordUpdateOutcome.Refused(
                $"The update was NOT written: {family.Reason} ({family.RefusalCode}).",
                family.RefusalCode ?? ToolErrorCodes.ValidationFailed),
            { LockedWrite: { } locked } => LockedWriteError(locked),
            { Denied: { } denied } => RecordUpdateOutcome.Refused(denied, DataverseUserClientErrorCodes.AccessDenied),
            { SecureFilingRefused: { } owner } => RecordUpdateOutcome.Refused(
                $"A '{tablename}' record cannot be filed under a secure record from chat; the update was NOT written" +
                (owner.IsRefused ? $" ({owner.RefusalCode})." : ".") + " Change it from the record itself.",
                owner.RefusalCode ?? ToolErrorCodes.ValidationFailed),
            // F3 (owner round 10 item 7): the caller may not move the row out of a secure root — the unsecure endpoint's
            // message and reason code, not an owner refusal.
            { Forbidden: { } forbidden } => RecordUpdateOutcome.Refused(
                $"The update was NOT written. {forbidden.Reason}",
                forbidden.RefusalCode ?? DataverseUserClientErrorCodes.AccessDenied),
            // rules-engine 408b, uac-r2 pass 1 (F1-b): the engine-event lock and the private-message guard are no owner question, so
            // their refusals are worded as what they are: the reason and the code, never "the record's owner could not be decided".
            { OwnerRefusal: { RefusalCode: { } code } refused } when IsRowRuleRefusal(code) => RecordUpdateOutcome.Refused(
                $"The update was NOT written: {refused.Reason} ({code}).", code),
            { OwnerRefusal: { } refused } => RecordUpdateOutcome.Refused(
                $"The update was NOT written: the record's owner could not be decided — {refused.Reason} ({refused.RefusalCode}).",
                refused.RefusalCode ?? ToolErrorCodes.ValidationFailed),
            _ => throw new InvalidOperationException("A re-file outcome with no decision."),
        };

    /// <summary>
    /// rules-engine 408b, uac-r2 pass 1 (F1-b): whether a re-file core refusal is a row rule's, not an owner decision's: the engine-event
    /// lock (every code extending <see cref="Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.LockedReasonCode"/>), the
    /// renewal-task check (task 405b, <see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>) or the
    /// private-message guard (<see cref="RecordOwnerRefusal.PrivateMessageNotFileable"/>, its unavailable code).
    /// </summary>
    private static bool IsRowRuleRefusal(string code) =>
        code.StartsWith(Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.LockedReasonCode, StringComparison.Ordinal)
        || code.StartsWith(Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UseClosureRouteCode, StringComparison.Ordinal)
        || code == RecordOwnerRefusal.PrivateMessageNotFileable
        || code == Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.CheckUnavailable;

    /// <summary>
    /// #2799 (uac-r2): a locked invoice-family column the caller's update wrote. Denied (one answer for a record they may not use
    /// and one that does not exist) is the access-denied error; an unanswered check is the invoice-family "could not be read" code;
    /// nothing is written on either. Partly saved (K-1) is a service error with fixed text.
    /// </summary>
    private static RecordUpdateOutcome LockedWriteError(InvoiceFamilyLockedWrite.CallerPatchKind kind) =>
        kind switch
        {
            InvoiceFamilyLockedWrite.CallerPatchKind.Denied => RecordUpdateOutcome.Refused(
                "The update was NOT written: you do not have permission to change what this record is filed under.",
                DataverseUserClientErrorCodes.AccessDenied),
            InvoiceFamilyLockedWrite.CallerPatchKind.PartlySaved => RecordUpdateOutcome.RefusedAfterWrite(
                InvoiceFamilyLockedWrite.PartlySavedMessage, DataverseUserClientErrorCodes.ServiceError),
            _ => RecordUpdateOutcome.Refused(
                $"The update was NOT written: whether you may change what this record is filed under could not be checked ({InvoiceFamilyCoreRecordGuard.ReadFailedCode}).",
                InvoiceFamilyCoreRecordGuard.ReadFailedCode),
        };

    /// <summary>The update was written, but the record now filed under a secure record could not be secured yet.</summary>
    private static RecordUpdateOutcome SecuringIncomplete(Guid recordId, Sprk.Bff.Api.Services.Access.SecureRootInheritResult secured) =>
        RecordUpdateOutcome.RefusedAfterWrite(
            $"The update was written, but record {recordId:D} is now filed under a secure record and could not be made " +
            $"secure yet ({secured.ReasonCode}). " +
            (secured.CompletesAutomatically
                ? "It is retried automatically within a few minutes."
                : "Retrying will not change that on its own, so an administrator needs to review it."),
            secured.ReasonCode ?? ToolErrorCodes.InternalError);

    // ── filed-communication Signal trigger (ontology D-48 / #1659) ─────────────

    /// <summary>
    /// Ontology D-48 / #1659 (owner decision D-125): after this update re-filed a communication, queues the matter's Signal
    /// re-evaluation when the communication is classified and on a matter — the one check the filing route and the Office
    /// reconcile call (<see cref="FiledCommunicationSignalTrigger"/>). Both services come from a fresh scope (same as the
    /// re-file's other scoped services); absent either, nothing happens. Never throws and never changes the outcome: the re-file
    /// is already written and the nightly pass remains the backstop.
    /// </summary>
    private async Task TriggerSignalForFiledCommunicationAsync(
        Guid communicationId, FiledCommunicationSignalTrigger.MatterBefore matterBefore)
    {
        try
        {
            using var scope = _scopes?.CreateScope();
            var provider = scope?.ServiceProvider;
            var entities = provider?.GetService<Spaarke.Dataverse.IGenericEntityService>();
            if (entities is null)
                return;

            await FiledCommunicationSignalTrigger
                .EnqueueIfClassifiedOnMatterAsync(
                    entities, provider!.GetService<SignalEvaluationTrigger>(),
                    communicationId, _logger, matterBefore)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(SignalTriggerEvents.FilingReadFailed, ex,
                "[dataverse.update_record] could not queue the Signal trigger for re-filed communication {CommunicationId}; " +
                "the nightly pass will pick it up ({ExceptionType}).",
                communicationId, ex.GetType().Name);
        }
    }

    /// <summary>The matter a communication is filed to before this update's write (bounded app-only read; unknown when it
    /// cannot be read or no trigger is registered). Never throws.</summary>
    private async Task<FiledCommunicationSignalTrigger.MatterBefore> ReadCommunicationMatterAsync(Guid communicationId)
    {
        try
        {
            using var scope = _scopes?.CreateScope();
            var entities = scope?.ServiceProvider.GetService<Spaarke.Dataverse.IGenericEntityService>();
            return entities is null
                ? default
                : await FiledCommunicationSignalTrigger
                    .ReadMatterAsync(
                        entities, scope!.ServiceProvider.GetService<SignalEvaluationTrigger>(),
                        communicationId, _logger)
                    .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(SignalTriggerEvents.FilingReadFailed, ex,
                "[dataverse.update_record] could not read the matter of communication {CommunicationId} before the update; " +
                "the Signal trigger will queue its current matter only ({ExceptionType}).",
                communicationId, ex.GetType().Name);
            return default;
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>bff-performance-r1 task 011: the request whose table-metadata reads are shared (per request, per caller).</summary>
    private CallerMetadataReadMemo MetadataReads() =>
        CallerMetadataReadMemo.For(_dataverse, CallerMetadataReadMemo.RequestScope.Of(_requests?.HttpContext));

    /// <summary>
    /// Task 041: why a versioned update cannot be written by the caller's one conditional PATCH, or null when it can. Each case is
    /// a path that sends its own unconditional write: the project filing core (<see cref="ProjectMatterFiling"/>), the re-file core
    /// of a child row (<see cref="OwnedChildWrite.RefileAsync"/> writes only for a reparentable child) and the invoice-family
    /// locked write (<see cref="InvoiceFamilyLockedWrite"/>).
    /// </summary>
    private static string? VersionedUpdateUnsupported(string tablename, DataverseWriteItemMapper.MappedItem item)
    {
        if (OwnedChildWrite.BffManagedPairColumnsOf(tablename).Count > 0 && OwnedChildWrite.PairOf(item).SetsEither)
            return "what this record is filed under cannot be changed here";
        if (RecordOwnershipResolver.IsReparentableChild(tablename))
            return $"a '{tablename}' record cannot be updated here";
        if (InvoiceFamilyLockedWrite.LockedColumnsOf(tablename).Count > 0)
            return $"a '{tablename}' record cannot be updated here";
        return null;
    }

    /// <summary>
    /// Task 147 r1c: whether the update could be a RE-FILE of a child row (a set or cleared lookup on a reparentable child
    /// table) — the case <see cref="OwnedChildWrite.RefileAsync"/> decides, and the only one worth the pre-write isolation read.
    /// The ONE predicate every re-file writer shares (<see cref="RecordReparent.MayRefile(string, IEnumerable{string}, IEnumerable{string})"/>, #2091 round 3).
    /// </summary>
    private static bool MayRefile(string tablename, DataverseWriteItemMapper.MappedItem item) =>
        RecordReparent.MayRefile(tablename, item.Lookups.Select(l => l.RelatedTable), item.ClearedColumns);

    private static bool IsCommunication(string tablename) =>
        string.Equals(tablename, "sprk_communication", StringComparison.OrdinalIgnoreCase);

    /// <summary>The caller's own Dataverse error, as the chat tool has always surfaced it.</summary>
    private static RecordUpdateOutcome ClientError(DataverseUserResponse response) =>
        RecordUpdateOutcome.Refused(response.ErrorMessage ?? "Dataverse request failed.", response.ErrorCode);

    /// <summary>
    /// Whether a failed PATCH may still have been committed: the connection failed after the send (status 0), the request timed out (408), a
    /// server or gateway fault (5xx), or a success whose body could not be read. A sign-in failure also carries status 0 but its own error
    /// code, and every other 4xx is Dataverse's definite refusal.
    /// </summary>
    private static bool MayHaveLanded(DataverseUserResponse failed) =>
        string.Equals(failed.ErrorCode, DataverseUserClientErrorCodes.ServiceError, StringComparison.Ordinal)
        && failed.StatusCode is 0 or StatusCodes.Status408RequestTimeout or (>= 200 and < 300) or >= 500;

    /// <summary>The words of <see cref="RecordTableRules.RefuseFixedAfterCreateColumns"/>, before the confirm dialog and after it.</summary>
    private static string FixedAfterCreateMessage(RecordOwnerResolution refusal) =>
        $"The update was NOT written: {refusal.Reason} ({refusal.RefusalCode}).";

    /// <summary>The words of <see cref="RecordTableRules.RefuseWriterOnlyColumns"/>: the same in both legs, with the code.</summary>
    private static string WriterOnlyColumnMessage(RecordOwnerResolution refused) =>
        $"The update was NOT written: {refused.Reason} ({refused.RefusalCode}).";

    /// <summary>The words of <see cref="RecordTableRules.RefuseMessageColumns"/>: the same in both legs, with the code.</summary>
    private static string MessageColumnMessage(RecordOwnerResolution refused) =>
        $"The update was NOT written: {refused.Reason} ({refused.RefusalCode}).";

    private static string ChatMessageFor(string tablename) =>
        $"'{tablename}' records can't be changed from chat — this update was REJECTED and nothing was written. They are changed " +
        "only by Spaarke itself: a signal by its evaluation and its lifecycle, a decision record or a budget revision when a " +
        $"decision is committed. Do NOT retry this update — {tablename} is blocked on every general update unconditionally and no " +
        $"argument change makes it valid; work from the signal or its decision instead ({RecordTableRules.ChangedOnlyByItsWriterReasonCode}).";

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}

/// <summary>How an update's write is conditioned (task 041, FR-12/FR-13). Stated by every caller; there is no default.</summary>
internal enum RecordUpdateConcurrencyMode
{
    /// <summary>The Console chat: <c>If-Match: *</c> (update-only, never creates), unchanged.</summary>
    ChatUnconditional = 1,

    /// <summary>Copilot: <c>If-Match: W/"{version}"</c> on the version the caller read; a 412 is <see cref="RecordUpdateService.RecordChangedReasonCode"/>.</summary>
    CopilotVersioned = 2,
}

/// <summary>The concurrency of one update. Built only through <see cref="ChatUnconditional"/> or <see cref="CopilotVersioned"/>,
/// so a versioned mode always carries its version and no caller gets the unconditional write by default.</summary>
internal sealed record RecordUpdateConcurrency
{
    private RecordUpdateConcurrency(RecordUpdateConcurrencyMode mode, long? expectedVersion)
    {
        Mode = mode;
        ExpectedVersion = expectedVersion;
    }

    /// <summary>The mode.</summary>
    public RecordUpdateConcurrencyMode Mode { get; }

    /// <summary>The row version the write is conditional on (versioned mode only).</summary>
    public long? ExpectedVersion { get; }

    /// <summary>The Console chat's write: <c>If-Match: *</c>.</summary>
    public static RecordUpdateConcurrency ChatUnconditional { get; } = new(RecordUpdateConcurrencyMode.ChatUnconditional, null);

    /// <summary>Copilot's write, conditional on <paramref name="expectedVersion"/> (the row's <c>versionnumber</c> as read).</summary>
    public static RecordUpdateConcurrency CopilotVersioned(long expectedVersion) =>
        new(RecordUpdateConcurrencyMode.CopilotVersioned, expectedVersion);
}

/// <summary>One update of an existing record: the table's logical name (trimmed, lower case), the record, the item of column
/// logical names to values (the <c>dataverse.update_record</c> item contract), the caller's object id (may be null) and the
/// correlation id the update's logs and traces carry.</summary>
internal sealed record RecordUpdateRequest(string Table, Guid RecordId, JsonElement Item, string? CallerUserId, Guid CorrelationId);

/// <summary>A refusal of <see cref="RecordUpdateService.CheckColumns"/>: its reason code and words.</summary>
internal sealed record RecordUpdateRefusal(string ReasonCode, string Message);

/// <summary>What <see cref="RecordUpdateService.ApplyAsync"/> did.</summary>
internal enum RecordUpdateOutcomeKind
{
    /// <summary>The update was written; <see cref="RecordUpdateOutcome.Item"/> holds what was sent.</summary>
    Written,

    /// <summary>The item held only the server-set search index: nothing to write, the row was read as the caller.</summary>
    NothingToWrite,

    /// <summary>Refused or failed, with a reason code and message. Nothing was written unless <see cref="RecordUpdateOutcome.Wrote"/> says so.</summary>
    Refused,
}

/// <summary>The outcome of <see cref="RecordUpdateService.ApplyAsync"/>.</summary>
internal sealed record RecordUpdateOutcome(
    RecordUpdateOutcomeKind Kind, string? ReasonCode, string? Message, DataverseWriteItemMapper.MappedItem? Item)
{
    internal static RecordUpdateOutcome NothingToWrite { get; } = new(RecordUpdateOutcomeKind.NothingToWrite, null, null, null);

    internal static RecordUpdateOutcome Written(DataverseWriteItemMapper.MappedItem item) =>
        new(RecordUpdateOutcomeKind.Written, null, null, item);

    internal static RecordUpdateOutcome Refused(string message, string? reasonCode) =>
        new(RecordUpdateOutcomeKind.Refused, reasonCode, message, null);

    /// <summary>
    /// Task 043 (task 041 review note a): a <see cref="RecordUpdateOutcomeKind.Refused"/> outcome whose update WAS written (the securing
    /// after a re-file did not finish, a re-filed email's documents did not all follow it, a locked invoice-family write saved only part,
    /// or the project filing core saved the other columns). The chat tool reads the message, which says so; a Copilot caller reads this
    /// flag to know the write landed. False for every other outcome.
    /// </summary>
    internal bool Wrote { get; init; }

    /// <summary>
    /// Versioned mode only: the PATCH failed in a way that does not say whether Dataverse kept it (a lost connection, a gateway fault). The
    /// caller must not say that nothing was written, nor write again. The chat path does not set it.
    /// </summary>
    internal bool OutcomeUnknown { get; init; }

    /// <summary>A refusal whose update was written (<see cref="Wrote"/>); the words are the caller's as before.</summary>
    internal static RecordUpdateOutcome RefusedAfterWrite(string message, string? reasonCode) =>
        Refused(message, reasonCode) with { Wrote = true };
}
