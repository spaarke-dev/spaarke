using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.RecordCreation;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// Handles Dataverse entity updates with optimistic concurrency and retry logic.
/// </summary>
public class DataverseUpdateHandler : IDataverseUpdateHandler
{
    private readonly IFieldMappingDataverseService _fieldMappingService;
    private readonly IGenericEntityService _genericEntityService;
    private readonly CoreAncestorRestamper _restamper;
    private readonly IRecordOwnershipResolver _ownership;
    private readonly Sprk.Bff.Api.Services.Access.SecureRootFilingGate _rootFiling;
    private readonly ILogger<DataverseUpdateHandler> _logger;
    private readonly Sprk.Bff.Api.Services.Access.SecureChildReconciler _children;
    private readonly Sprk.Bff.Api.Services.Access.IDataverseRecordShareService? _shares;
    private readonly Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery? _readAsPerson;
    private readonly Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? _directOwner;
    private readonly Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe? _lockedWriteProbe;
    private readonly Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror? _mirror;
    private readonly Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate? _emailDocumentGate;

    /// <summary>Task 156c: the code of a link change on an email document this handler refuses (notes D4).</summary>
    internal const string EmailDocumentLinkRefusedCode = "document.filing_change_refused";

    /// <summary>The renewals switch, for <see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/> (rules-engine task 405b).</summary>
    private readonly Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? _renewals;

    /// <summary>The rules release in force, for the same check (#4428).</summary>
    private readonly Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? _releases;

    /// <param name="children">#2091: the ONE step after a re-file (<see cref="Sprk.Bff.Api.Services.Access.SecureChildReconciler.AfterRefileAsync"/>).
    /// REQUIRED: without it a re-file into a Secure record would silently leave the row business-unit readable. Scoped, like
    /// this handler (ExternalAccessModule registers it unconditionally). It also lets a re-filed communication's thread follow
    /// the filing (spaarkeai-word-add-in-r1 task 129), which this handler used to ask the thread resolver for itself.</param>
    /// <param name="shares">#2257: the record-access seam a write made AS a person asks for that person's rights when it moves a
    /// row out of a secure root (<see cref="Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser"/>), as the
    /// Update Record core does. Optional: without it that question faults, and such a move is refused (fail closed).</param>
    /// <param name="readAsPerson">#2257 fix round 1 (K3): the existing impersonated OData read (<c>MSCRMCallerID</c>; registered
    /// unconditionally by CommunicationModule), through which an Optimistic update made AS a person reads the row's
    /// <c>versionnumber</c> AS that person, so a row they cannot read looks the same as a missing one. Optional: without it
    /// such an update writes nothing (fail closed); it never reads app-only for a person.</param>
    /// <param name="directOwner">fm task 054 piece 3b: the step that returns an unfiled Direct message to the Direct team
    /// (<see cref="Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.AfterReparentAsync"/>). Registered by
    /// CommunicationModule; absent, an unfiled communication keeps its owner.</param>
    /// <param name="lockedWriteProbe">#2799: the rights question a person's write of a locked invoice-family column is checked
    /// with, naming that person (<see cref="InvoiceFamilyLockedWrite.RightsOfPrincipal"/>). Optional: without it such a write is
    /// unanswered (<see cref="InvoiceFamilyCoreRecordGuard.ReadFailedCode"/>) and nothing is written (fail closed).</param>
    /// <param name="emailDocumentGate">spaarkeai-word-add-in-r1 task 156c: THE email-document write gate (Scoped, registered by
    /// CommunicationModule) a document's link change is asked before anything is written. Optional: without it every such change is
    /// refused (fail closed).</param>
    /// <param name="mirror">spaarkeai-word-add-in-r1 task 158 part 3e: the email-document mirror (Scoped, registered by
    /// CommunicationModule) a plain write of a communication's filing runs its session through
    /// (<see cref="Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.AroundPlainWriteAsync"/>). Optional: without it
    /// such a write is the write alone, as on every other plain writer.</param>
    /// <param name="renewals">rules-engine task 405b: the renewals switch, for the renewal Task check
    /// (<see cref="Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard"/>). Registered by the host; absent, the check runs as if it were on.</param>
    /// <param name="releases">#4428: the rules release in force, for the same check. Registered by the host; absent, an engine Task that needs it is not completed.</param>
    public DataverseUpdateHandler(
        IFieldMappingDataverseService fieldMappingService,
        IGenericEntityService genericEntityService,
        CoreAncestorRestamper restamper,
        IRecordOwnershipResolver ownership,
        Sprk.Bff.Api.Services.Access.SecureRootFilingGate rootFiling,
        ILogger<DataverseUpdateHandler> logger,
        Sprk.Bff.Api.Services.Access.SecureChildReconciler children,
        Sprk.Bff.Api.Services.Access.IDataverseRecordShareService? shares = null,
        Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery? readAsPerson = null,
        Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep? directOwner = null,
        Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe? lockedWriteProbe = null,
        Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror? mirror = null,
        Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate? emailDocumentGate = null,
        Microsoft.Extensions.Options.IOptions<Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip.IpRenewalsOptions>? renewals = null,
        Sprk.Bff.Api.Services.Rules.Closures.ClosureReleaseInForce? releases = null)
    {
        _renewals = renewals;
        _releases = releases;
        _emailDocumentGate = emailDocumentGate;
        _mirror = mirror;
        _directOwner = directOwner;
        _lockedWriteProbe = lockedWriteProbe;
        _children = children ?? throw new ArgumentNullException(nameof(children));
        _shares = shares;
        _readAsPerson = readAsPerson;
        _fieldMappingService = fieldMappingService ?? throw new ArgumentNullException(nameof(fieldMappingService));
        _genericEntityService = genericEntityService ?? throw new ArgumentNullException(nameof(genericEntityService));
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _ownership = ownership ?? throw new ArgumentNullException(nameof(ownership));
        _rootFiling = rootFiling ?? throw new ArgumentNullException(nameof(rootFiling));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    /// <exception cref="RecordOwnerUnresolvedException">
    /// The update re-files a child record (an <see cref="Microsoft.Xrm.Sdk.EntityReference"/> value or an <c>@odata.bind</c>
    /// onto a parent) whose new owner cannot be resolved, or binds a filing lookup to something that names no row of its
    /// target. Nothing was written (task 146; #2091 round 3).
    /// </exception>
    public async Task UpdateAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        ConcurrencyMode concurrencyMode,
        int maxRetries,
        CancellationToken ct,
        Guid? impersonateSystemUserId = null)
    {
        // Task 039 (FR-38): on a search-indexed table both index columns are the SERVER's (step 8 of the create writes them from
        // the owning business unit). A playbook output mapping that names either has it dropped — never refused, and not written —
        // so the row's index stays as it is. Dropped from a copy: the caller's dictionary is not changed.
        if (RecordTableRules.OwnsSearchIndex(entityLogicalName)
            && fields.Keys.Any(k => RecordTableRules.SearchIndexColumnOf(k) is not null))
        {
            fields = new Dictionary<string, object?>(fields, fields.Comparer);
        }

        // Round 2 (S5): nothing left to write means no write is asked of Dataverse (not even an empty one) and none of the reads
        // or after-write steps run; a mapping that was empty before the drop is not affected (DropSearchIndexFromUpdate).
        if (RecordTableRules.DropSearchIndexFromUpdate(
                entityLogicalName, recordId, fields, RecordTableRules.SearchIndexOriginMapping, _logger).Emptied)
        {
            return;
        }

        // unified-access-control-r2 task 189 fix round C (K5): this handler writes a playbook's output mapping (the output
        // orchestrator; app-only for a System run, as the runner for a person's run since #2257), so it never writes a document's Access Permission or its own-narrowing record; only the
        // document rule's writers do. Refused before anything is read or written. Task 188 round 4e: nor its D7 link columns
        // (sprk_parentdocument, sprk_relatedcommunication), set, cleared or bound (InheritedAccessPermission.DocumentLinkColumns).
        // #2251: nor any row of a table whose rows are access (grants, membership, ethical walls; AccessTables), nor a secure
        // root's secure flag, access columns or container (SecureRootColumns). Asked before the secure-root filing gate.
        // #2257 fix round 1 (main-session decision): asked whatever identity the write runs as. A person's run now writes AS
        // that person, but the mapping is the playbook's configuration (its author, who may not be the runner), never theirs.
        // Master merge after #2253: so it is asked as WriteIdentity.AppOnly (every set, AccessColumns included) even when the
        // write impersonates the runner; WriteIdentity.Caller is the field-mapping push's only.
        // #2250 (owner decision, option 2): asked as WriteIdentity.Playbook (every AppOnly set, plus a root's Assigned-To
        // columns), so a playbook's output mapping never causes an Assigned-To grant.
        if (InheritedAccessPermission.RefuseAppOnlyWrite(
                entityLogicalName, fields.Keys, InheritedAccessPermission.WriteIdentity.Playbook, _logger) is { } documentRefusal)
        {
            // Every refusal here is about an update to an existing row (EB-D-207's writer-only column, an access column, an
            // access table...): not the owner constructor, whose message is about a create's owner (DEF-057). The update's own
            // words, the same as the fixed-after-create refusal below.
            throw RecordOwnerUnresolvedException.UpdateNotWritten(entityLogicalName, documentRefusal);
        }

        // The core record pair (sprk_corerecordtype + sprk_corerecordid) is fixed after create on BFF update paths
        // (RecordTableRule.FixedAfterCreateColumns): a playbook's output mapping is a configuration payload for any table, so it
        // is asked on its shape alone, before any read or write. On a Signal the refusal above answers first.
        if (RecordTableRules.RefuseFixedAfterCreateColumns(entityLogicalName, fields.Keys) is { } fixedRefusal)
        {
            // Not the owner constructor: its message is about a create's owner. The update's own words, the same as the chat tool's.
            throw new RecordOwnerUnresolvedException(entityLogicalName, fixedRefusal.RefusalCode!,
                $"The update was NOT written: {fixedRefusal.Reason} ({fixedRefusal.RefusalCode}).");
        }

        // Task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision Record and a Budget Revision are
        // changed only by their writers (RecordTableRule.CreatedOnlyByItsWriter, the list the general create refuses). A
        // playbook's output mapping is refused whole for them, app-only or as the run's user, before any row is read or written.
        if (RecordTableRules.RefuseWriterOnlyTableUpdate(entityLogicalName) is { } writerOnly)
        {
            throw new RecordOwnerUnresolvedException(entityLogicalName, writerOnly.RefusalCode!, writerOnly.Reason!);
        }

        // The message columns of a communication are written only by the services that own message rows: a mapping that names one
        // is refused whole, before any row is read or written.
        if (RecordTableRules.RefuseMessageColumns(entityLogicalName, fields.Keys) is { } messageColumn)
        {
            throw RecordOwnerUnresolvedException.UpdateNotWritten(entityLogicalName, messageColumn);
        }

        // spaarkeai-word-add-in-r1 task 156c (notes D4): a playbook output mapping never moves an email document. A link change on
        // a document is asked THE email-document write gate before anything else is read or written; only a document that is no
        // email document (OwnRefile) or a write that changes no link (Unchanged) goes on. Everything else is refused, with words
        // that name no communication. No gate in the host refuses too (fail closed).
        if (await RefuseEmailDocumentLinkChangeAsync(entityLogicalName, recordId, fields, impersonateSystemUserId, ct)
                .ConfigureAwait(false) is { } linkRefusal)
        {
            throw linkRefusal;
        }

        // ebilling-r1 DEF-022 (#2056): an invoice or invoice line names exactly one core record, a line regards its invoice's,
        // and an invoice re-file keeps its lines (D-96). Decided on the stored lookups overlaid with this write, before it.
        // #2257 (master merge): a person's write answers "not found" as "could not be read" (the guard reads as the app).
        // Task 045b: asked BEFORE the pair planner below, so a family row's refusal keeps its own code; the planner never writes
        // a lookup this guard decides on (it writes the pair and its display columns only), so the decision is the same.
        if (await InvoiceFamilyCoreRecordGuard.CheckGenericUpdateAsync(
                    entityLogicalName, recordId, fields, _genericEntityService, ct,
                    writeIsImpersonated: impersonateSystemUserId is not null,
                    // Task 045g: on a person's write, a refusal of rules 1-3 is decided on the rows as that person reads them.
                    asPerson: OwnedChildWrite.PersonRowReader(_readAsPerson, _genericEntityService, impersonateSystemUserId))
                .ConfigureAwait(false) is { RefusalCode: { } familyCode })
        {
            // Code only: the guard read as the app, so its reason can name records the caller has not read.
            throw InvoiceFamilyCoreRecordGuard.RefusalException(entityLogicalName, familyCode);
        }

        // Task 045b (owner decision 4 of 2026-11-04; rulings Q2, Q4, Q7): the ADR-024 pair is kept whole and in step (the update
        // planner, with this handler's own app-only reader) BEFORE the filing gate below and the write, so they see the pair as it
        // will be written. The planner adds no check (UAC-r2, 2026-11-07); the same call then decides a sent regarding record URL
        // (task 045f; on a person's write, on the row as that person reads it). The caller's dictionary is not changed; a failed
        // read refuses.
        fields = await OwnedChildWrite.KeepRegardingPairWholeAppOnlyAsync(
                _genericEntityService, entityLogicalName, recordId, fields, "OUTPUT-MAPPING", _logger, ct,
                movedDisplayRecord: OwnedChildWrite.MovedDisplayReader(_readAsPerson, _genericEntityService, impersonateSystemUserId),
                storedRowAsPerson: OwnedChildWrite.PersonStoredRowReader(
                    _readAsPerson, _genericEntityService, impersonateSystemUserId, entityLogicalName, recordId))
            .ConfigureAwait(false);

        // Task 045d (owner ruling Q8 (a); owner, 2026-11-12, option (b)): an invoice-family row whose own core lookup this write
        // sets or clears takes the resolver fields of the record it will name, in this same write (after the pair planner so
        // they win). The stored row and the catalog are read app-only; the name and number as the planner reads a moved pair's
        // display (MovedDisplayReader): as the person the write runs for, cleared when they may not read it, and cleared with
        // no person (never derived app-only). A derive that cannot be done is refused as the guard above refuses: its code only.
        var familyFields = await OwnedChildWrite.KeepInvoiceFamilyResolverFieldsAppOnlyAsync(
                _genericEntityService, entityLogicalName, recordId, fields, "OUTPUT-MAPPING",
                OwnedChildWrite.MovedDisplayReader(_readAsPerson, _genericEntityService, impersonateSystemUserId),
                _logger, ct, writeIsImpersonated: impersonateSystemUserId is not null)
            .ConfigureAwait(false);
        if (familyFields.RefusalCode is { } derivedCode)
            throw InvoiceFamilyCoreRecordGuard.RefusalException(entityLogicalName, derivedCode);
        fields = familyFields.Payload;

        // Task 158 (owner round 6): a work assignment or project filed under a secure matter or project is secured. Whether
        // the record this write files it under is secure must be readable, or nothing is written (fail closed).
        if (await _rootFiling.CheckAsync(entityLogicalName, recordId, fields, ct).ConfigureAwait(false) is { } rootRefusal)
        {
            throw new RecordOwnerUnresolvedException(entityLogicalName, rootRefusal);
        }

        // Task 146: an EntityReference value or an @odata.bind onto a parent FILES a child table under a record — a reparent.
        // The child's owner is re-derived over every parent it will have (secure-if-any) BEFORE the write, and reassigned when
        // it moves. A root's own lookups never reassign it (provisioning owns a root's ownership). A filing lookup bound to
        // something that names no row of its target is refused here, before anything is read or written (#2091 round 3).
        //
        // A NULL value may CLEAR a lookup — moving the child OUT of a parent — so every null is passed as a candidate
        // clear (verifier item 8). This handler cannot tell a lookup from a text column; the resolver reads the row and
        // treats a null for a column that holds no parent as no parent change (the write then decides no owner).
        // #2110 (ontology K3): with the lineage lookups it sets that are no ownership parent (a message's thread), so the reparent
        // can tell whether it moved one (ParentsUnchanged); but for a message's thread (#2143 round 7c, a re-file on its own)
        // they never make a write a reparent on their own.
        var parentChanges = RecordOwnershipResolver.IsReparentableChild(entityLogicalName)
            ? RecordReparent.WithLineageLookupsIn(
                entityLogicalName, RecordReparent.ParentChangesWithClearsIn(entityLogicalName, fields), fields)
            : new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>();

        // fm task 056 (owner 2026-11-22, Q5): a private message is never filed or moved to another thread. An update that sets only
        // a typed regarding that is no ownership parent, or only the regarding pair, is either a plain write or a reparent the
        // reparent's own rule does not see as a filing, so the rule is asked here, on the columns this write sends, for both
        // paths, after the bind check above and before anything is written (app-only read; a fault refuses).
        if (await Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.RefuseUpdateAsync(
                _genericEntityService, entityLogicalName, recordId, fields.Keys, _logger, ct).ConfigureAwait(false) is { } privateRefusal)
        {
            throw Sprk.Bff.Api.Services.Communication.Access.PrivateMessageWriteGuard.UpdateRefused(entityLogicalName, privateRefusal);
        }

        // rules-engine task 408b (uac-r2 ruling 2026-12-11): an engine or system event's right, family and type are fixed after create,
        // asked on the columns this write sends, for both paths, before anything is written (app-only read; a fault refuses). uac-r2
        // pass 1 (F1-a): a row the lock's read did not find is answered as this handler's update-only write answers one (RecordMissing).
        // Task 405ag: and an Action deadlines were made from keeps them too. On a person's write a row they cannot read gets no such answer: Dataverse
        // answers the write. This handler writes on no row version, so it gives no way back.
        var accepted = new Sprk.Bff.Api.Services.Rules.Execution.EngineEventAcceptedChange();
        if (await Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.RefuseUpdateAsync(
                _genericEntityService, entityLogicalName, recordId, fields,
                Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.AsPerson(
                    _readAsPerson, _genericEntityService, impersonateSystemUserId, entityLogicalName, recordId),
                _logger, ct, accepted: accepted).ConfigureAwait(false) is { } lockRefusal)
        {
            throw lockRefusal.RefusalCode == Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.NotFound
                ? RecordNotFoundRefusal(entityLogicalName, impersonateSystemUserId, CarriesLookupBind(fields.Keys))
                : Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.UpdateRefused(entityLogicalName, lockRefusal);
        }

        // rules-engine task 405b (#4428, uac-r2 ruling 2026-12-22): a renewal due or grace Task, and an engine Task whose type records an Action when it is
        // completed, is completed on the closure route only. On a person's write a row they cannot read is not refused here: Dataverse answers the write, as before. A write that completes no event reads nothing.
        if (await Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.RefuseUpdateAsync(
                _genericEntityService, _renewals, _releases, entityLogicalName, recordId, fields,
                Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.AsPerson(
                    _readAsPerson, _genericEntityService, impersonateSystemUserId, entityLogicalName, recordId),
                _logger, ct).ConfigureAwait(false) is { } renewalRefusal)
        {
            throw Sprk.Bff.Api.Services.Rules.Execution.RenewalTaskCloseGuard.UpdateRefused(entityLogicalName, renewalRefusal);
        }

        // The one write of the plain update and of the re-file. Task 405ag: once it is done, the engine rows of an Action it changed are read once more.
        async Task Write(CancellationToken token)
        {
            await WriteAsync(entityLogicalName, recordId, fields, concurrencyMode, maxRetries, token, impersonateSystemUserId).ConfigureAwait(false);
            Sprk.Bff.Api.Services.Rules.Execution.EngineEventRegardingLock.SignalAfterWrite(accepted, _logger);
        }

        // #2091: a write that may re-file the row (the ONE predicate, RecordReparent.MayRefile) runs the ONE step after a
        // re-file (SecureChildReconciler.AfterRefileAsync), as every other re-file writer does. Whether the row was isolated
        // is read BEFORE the write (once more after a fault — a timeout included — then handed to the step as a fault): a move
        // OUT releases only from a row that was. Only the caller's own cancellation ends the write here.
        var refiledTable = entityLogicalName.Trim().ToLowerInvariant();
        var mayRefile = RecordReparent.MayRefile(refiledTable, parentChanges);
        var wasIsolated = mayRefile
            ? await Sprk.Bff.Api.Services.Access.RefileIsolationRead.BeforeWriteAsync(_children, refiledTable, recordId, ct)
                .ConfigureAwait(false)
            : null;

        // #2091 round 4: the reparent reads the row; a change that moves none of its parents (a rebind onto the parent it
        // holds) is written and is no re-file, so the step does not run.
        var refiled = false;
        RecordOwnerResolution? refiledBy = null;
        Sprk.Bff.Api.Services.Access.SecureRemovalCaller? secureExitCaller = null;
        RecordOwnerResolution? plainFiling = null;
        if (parentChanges.Count == 0)
        {
            // Task 158 part 3e (owner 2026-12-06, option A): a write of a communication's filing that moves no parent — a regarding
            // lookup that is no ownership parent, the regarding pair, or the association status — runs the email-document mirror's
            // session around it, with the person this write runs AS (none for an app-only write: the mirror's no-person rule).
            var regardingLinks = RecordReparent.RegardingLinksSetIn(entityLogicalName, fields);
            var status = RecordReparent.AssociationStatusSetIn(entityLogicalName, fields);
            var pair = RecordReparent.RegardingPairWrittenIn(entityLogicalName, fields);
            if (_mirror is not null
                && Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.AppliesTo(entityLogicalName)
                && (regardingLinks.Count > 0 || status is not null || pair.SetsEither))
            {
                plainFiling = await _mirror.AroundPlainWriteAsync(
                    new RecordReparent
                    {
                        EntityLogicalName = entityLogicalName,
                        RecordId = recordId,
                        ParentChanges = parentChanges,
                        RegardingLinksSet = regardingLinks,
                        AssociationStatusSet = status,
                        RegardingPairWritten = pair,
                        SecureExitCaller = impersonateSystemUserId is { } person
                            ? Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(person, _shares)
                            : null,
                    },
                    current: null,
                    async token =>
                    {
                        await Write(token).ConfigureAwait(false);
                        return true;
                    },
                    ct).ConfigureAwait(false);
                if (plainFiling.IsRefused)
                {
                    // As the re-file below answers the mirror's refusal: nothing was written.
                    throw plainFiling.MirrorTargetUnavailable
                        ? RecordNotFoundRefusal(entityLogicalName, impersonateSystemUserId, refersToOtherRecord: true)
                        : new RecordOwnerUnresolvedException(entityLogicalName, plainFiling);
                }
            }
            else
            {
                await Write(ct).ConfigureAwait(false);
            }
        }
        else
        {
            var reparent = await _ownership.ReparentAsync(
                new RecordReparent
                {
                    EntityLogicalName = entityLogicalName,
                    RecordId = recordId,
                    ParentChanges = parentChanges,
                    // #2257: as the Update Record core — a move out of a secure root (F3) is asked of the person this write
                    // runs AS; an app-only write passes no caller and is refused such a move.
                    CallerSystemUserId = impersonateSystemUserId,
                    // fm task 054 piece 3b: the one unfile rule every re-file writer takes (an eligible Direct message returns
                    // to the Direct team; any other communication linked to nothing goes to its creator's team or keeps its owner, #2722). An app-only write keeps the
                    // acting-user rule, so with no person named it is refused as before.
                    WhenUnfiled = Sprk.Bff.Api.Services.Communication.Access.DirectMessageOwnerStep.UnfiledOwnershipFor(
                        entityLogicalName, actsForAPerson: impersonateSystemUserId is not null, _directOwner),
                    RegardingLinksSet = RecordReparent.RegardingLinksSetIn(entityLogicalName, fields),
                    UnfileRuleColumnsWritten = RecordReparent.UnfileRuleColumnsWrittenIn(entityLogicalName, fields),
                    // Task 158 part 3d: the regarding pair the update writes (a switch of the primary runs the mirror).
                    RegardingPairWritten = RecordReparent.RegardingPairWrittenIn(entityLogicalName, fields),
                    // Task 158 fix round 2 (item G): a null status is passed as a candidate clear, so a status CLEAR reaches this
                    // branch; it carries the filing PATCH's signal, so the mirror runs and finishes (a marker C carries is cleared).
                    // Task 158 (review): the status the write SETS is carried too — a write that sets Resolved and sends any null (or
                    // re-sends the parent it holds) takes this branch, and the mirror judges the row with the status it is saved with.
                    AssociationStatusSet = RecordReparent.AssociationStatusSetIn(entityLogicalName, fields),
                    AssociationStatusCleared = RecordReparent.AssociationStatusClearedIn(entityLogicalName, fields),
                    SecureExitCaller = secureExitCaller = impersonateSystemUserId is { } person
                        ? Sprk.Bff.Api.Services.Access.SecureRemovalCaller.ForImpersonatedUser(person, _shares)
                        : null,
                },
                Write,
                ct);
            if (reparent.IsRefused)
            {
                // Task 154 (review M5, R1-K2): a record the communication's email documents would be filed to that the person may
                // not read or append to is answered as a record this update refers to that is not found (the body a missing bind
                // target gets), as the field-mapping push answers it.
                throw reparent.MirrorTargetUnavailable
                    ? RecordNotFoundRefusal(entityLogicalName, impersonateSystemUserId, refersToOtherRecord: true)
                    : new RecordOwnerUnresolvedException(entityLogicalName, reparent);
            }

            // Piece 3b: an unfiled Direct message returns to the Direct team now, before the step after the re-file below.
            if (_directOwner is not null)
                await _directOwner.AfterReparentAsync(recordId, reparent, CancellationToken.None).ConfigureAwait(false);

            refiled = !reparent.ParentsUnchanged;
            refiledBy = reparent;
        }

        // Task 156 (owner round 4 item 5, option b): this generic update can write what a to-do / event / communication /
        // analysis is filed under, or the matter / project of a record others are filed under — so the affected copies
        // are re-stamped in the same operation, after whichever path wrote it (the plain write, or the re-file once its
        // owner is settled; batch 4 integration). A write that cannot move a stamp reads nothing. Never thrown: a child
        // that fails is logged and the reconciliation job repairs it, unless its table is held back there; this record's own update stands.
        await _restamper.AfterWriteAsync(entityLogicalName, recordId, fields.Keys, CancellationToken.None)
            .ConfigureAwait(false);
        // Task 158: a work assignment or project this write filed under a secure record is secured now (never thrown; an
        // incomplete securing is logged and the secure-root inheritance job completes it).
        await _rootFiling.SecureAfterWriteAsync(entityLogicalName, recordId, fields.Keys, traceId: null);

        // #2091, AFTER the re-stamp (the stamps on the rows filed under it are lookups the ownership rule reads): the re-filed
        // row's mirror and the pass over everything filed under it — and a communication's thread follows the filing (task
        // 129). Never throws; the write stands.
        if (refiled && wasIsolated is not null)
        {
            await _children.AfterRefileAsync(
                refiledTable, recordId, wasIsolated, Sprk.Bff.Api.Services.Access.RefileThreadStep.Reconcile,
                secureExitCaller, refiledBy, CancellationToken.None).ConfigureAwait(false);
        }

        // spaarkeai-word-add-in-r1 task 154 (review M3): a re-filed email communication whose email documents could not all be
        // re-filed with it fails the call AFTER every step above ran (its change stands; it is marked for task 158's pass). On the
        // refusal contract the callers already report (a stable code and a fixed sentence that names no record).
        if (refiledBy?.DocumentFilingUnfinished == true || plainFiling?.DocumentFilingUnfinished == true)
        {
            throw new RecordOwnerUnresolvedException(
                entityLogicalName, Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedReasonCode,
                Sprk.Bff.Api.Services.Communication.EmailDocumentFilingMirror.UnfinishedMessage);
        }
    }

    private async Task WriteAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        ConcurrencyMode concurrencyMode,
        int maxRetries,
        CancellationToken ct,
        Guid? impersonateSystemUserId)
    {
        // spaarke-ip-module-r1 DEF-60 (#4666): an edit of an inventor link or ownership row marks it LOCAL in the same write, as every
        // other update path does. The mark is the server's column: UpdateAsync judged the caller's fields without it, and it joins only
        // what is written here (the one write of the plain update and of the re-file, with and without concurrency control).
        fields = OwnedChildWrite.WithServerMarks(entityLogicalName, fields);

        if (concurrencyMode == ConcurrencyMode.Optimistic)
        {
            await UpdateWithOptimisticConcurrencyAsync(
                entityLogicalName, recordId, fields, maxRetries, ct, impersonateSystemUserId);
        }
        else
        {
            // Simple update - last write wins
            await PatchAsync(entityLogicalName, recordId, fields, ct, impersonateSystemUserId);

            _logger.LogInformation(
                "Updated {EntityType} {RecordId} with {FieldCount} fields (no concurrency control)",
                entityLogicalName, recordId, fields.Count);
        }
    }

    /// <summary>
    /// The write. An invoice or line is written UPDATE-ONLY (If-Match: *): the guard at the top of <see cref="UpdateAsync"/>
    /// checked that the row exists, and a row deleted since must not be re-created by the upsert (ebilling-r1 #2081). It is
    /// refused like the guard, nothing created. #2257 (master merge): every write runs as <paramref name="impersonateSystemUserId"/>
    /// when the run has one (a person's run writes AS that person) and app-only otherwise. Every other table is written
    /// update-only as well: an unknown id is refused, nothing is written, and a person's answer uses the "not found or could
    /// not be read" wording (<see cref="RecordNotFoundRefusal"/>).
    /// </summary>
    /// <param name="expectedVersion">#2799 review 1 (F4): the Optimistic update's row version (also in <paramref name="fields"/>
    /// as <c>versionnumber</c>), so a split whose person part is only that version sends one application write on it.</param>
    private async Task PatchAsync(
        string entityLogicalName, Guid recordId, Dictionary<string, object?> fields, CancellationToken ct, Guid? impersonateSystemUserId,
        long? expectedVersion = null)
    {
        if (InvoiceFamilyCoreRecordGuard.IsUpdateOnlyTarget(entityLogicalName))
        {
            // #2799 (uac-r2): on a person's run, a locked invoice-family column is checked AS THAT PERSON (the probe, naming
            // them) and written AS THE APP; a run with no person, or a write with no locked column, keeps its single write.
            if (await InvoiceFamilyLockedWrite.UpdateExistingSplitAsync(
                    _fieldMappingService, entityLogicalName, recordId, fields, impersonateSystemUserId,
                    notFoundAsReadFailed: impersonateSystemUserId is not null,
                    InvoiceFamilyLockedWrite.RightsOfPrincipal(_lockedWriteProbe, impersonateSystemUserId ?? Guid.Empty),
                    _logger, ct, expectedVersion: expectedVersion) is { } gone)
            {
                throw InvoiceFamilyLockedWrite.RefusalException(entityLogicalName, gone);
            }

            return;
        }

        // Every other table is written UPDATE-ONLY too: this handler updates an existing record and never creates one. An id
        // that names no row writes nothing and is refused (RecordMissing, the code the re-file path gives a missing row).
        try
        {
            await _fieldMappingService.UpdateExistingRecordFieldsAsync(entityLogicalName, recordId, fields, impersonateSystemUserId, ct);
        }
        catch (KeyNotFoundException)
        {
            throw RecordNotFoundRefusal(entityLogicalName, impersonateSystemUserId, CarriesLookupBind(fields.Keys));
        }
    }

    /// <summary>
    /// Task 156c (notes D4): the refusal of a <c>sprk_document</c> link change the email-document write gate does not leave to this
    /// handler, or <see langword="null"/> when the write goes on (another table; no link column; a document that is no email
    /// document). A value this handler cannot read as a clear, a record or a <c>/set(id)</c> bind is refused, as is a host
    /// without the gate and a gate fault. The words name no communication.
    /// <para>Task 156c (uac-r2 ruling on the gate's app-only read): on a write AS a person, the document is first read AS that person
    /// (<see cref="DocumentVisibleToPersonAsync"/>), before the gate reads anything app-only. A document they cannot see, and one
    /// whose visibility cannot be told, get the update-only write's own not-found (<see cref="RecordNotFoundRefusal"/>), so the
    /// answer never tells an email document from an ordinary one.</para>
    /// </summary>
    private async Task<RecordOwnerUnresolvedException?> RefuseEmailDocumentLinkChangeAsync(
        string entityLogicalName, Guid recordId, IReadOnlyDictionary<string, object?> fields, Guid? impersonateSystemUserId,
        CancellationToken ct)
    {
        if (!string.Equals(entityLogicalName.Trim(), "sprk_document", StringComparison.OrdinalIgnoreCase))
            return null;

        // Keyed by the NORMALIZED column (task 156 review); a column the mapping names twice (a plain key beside its bind) is
        // refused, as the gate refuses it, never decided on one of its two values.
        var changes = new Dictionary<string, Microsoft.Xrm.Sdk.EntityReference?>(StringComparer.OrdinalIgnoreCase);
        var unreadable = false;
        var duplicate = false;
        var sourceType = default(Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite);
        foreach (var (key, value) in fields)
        {
            var column = Sprk.Bff.Api.Services.Access.SecureRootInheritance.NormalizeColumn(key);
            if (!Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TriggerColumns.Contains(column))
                continue;

            // Task 156 review: the source type's new value goes to the gate (which refuses one not given).
            if (string.Equals(column, Sprk.Bff.Api.Services.Communication.EmailDocumentClassifier.SourceTypeColumn, StringComparison.Ordinal))
                sourceType = new Sprk.Bff.Api.Services.Communication.EmailDocumentSourceTypeWrite(value);

            var target = DocumentLinkFields.All
                .FirstOrDefault(f => string.Equals(f.LogicalName, column, StringComparison.OrdinalIgnoreCase))?.TargetEntityLogicalName;
            Microsoft.Xrm.Sdk.EntityReference? change;
            switch (value)
            {
                case null:
                    change = null;
                    break;
                case Microsoft.Xrm.Sdk.EntityReference reference:
                    change = reference;
                    break;
                case string bind when target is not null
                    && bind.LastIndexOf('(') is var open and >= 0 && bind.EndsWith(')')
                    && Guid.TryParse(bind.AsSpan(open + 1, bind.Length - open - 2), out var id):
                    change = new Microsoft.Xrm.Sdk.EntityReference(target, id);
                    break;
                default:
                    // sprk_isemailarchive (a flag) or a value of a shape no lookup has: the gate does not read it.
                    change = null;
                    unreadable |= target is not null;
                    break;
            }

            duplicate |= !Sprk.Bff.Api.Services.Communication.EmailDocumentWriteGate.TryAddChange(changes, key, change);
        }

        if (changes.Count == 0)
            return null;

        if (impersonateSystemUserId is { } person
            && !await DocumentVisibleToPersonAsync(
                _readAsPerson, _genericEntityService, recordId, person, _logger, "OUTPUT-MAPPING", ct).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "OUTPUT-MAPPING: a link change on document {DocumentId} was refused: the person the write runs as cannot see it",
                recordId);
            return RecordNotFoundRefusal(entityLogicalName, impersonateSystemUserId, CarriesLookupBind(fields.Keys));
        }

        Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision decision;
        if (unreadable || duplicate || _emailDocumentGate is null)
        {
            decision = Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Refuse;
        }
        else
        {
            try
            {
                decision = (await _emailDocumentGate.DecideAsync(recordId, changes, ct, sourceType).ConfigureAwait(false)).Decision;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex,
                    "OUTPUT-MAPPING: the email-document write gate faulted for document {DocumentId}; the link change was refused",
                    recordId);
                decision = Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Refuse;
            }
        }

        if (decision is Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.Unchanged
            or Sprk.Bff.Api.Services.Communication.EmailDocumentWriteDecision.OwnRefile)
        {
            return null;
        }

        _logger.LogWarning(
            "OUTPUT-MAPPING: a link change on document {DocumentId} was refused by the email-document write gate ({Decision})",
            recordId, decision);
        return new RecordOwnerUnresolvedException(entityLogicalName, EmailDocumentLinkRefusedCode,
            "The update was NOT written: this document's filing can only be changed by re-filing it in Spaarke, "
            + $"not by a playbook output mapping ({EmailDocumentLinkRefusedCode}).");
    }

    /// <summary>
    /// Task 156c: whether <paramref name="person"/> can see document <paramref name="documentId"/>, read AS them through the
    /// impersonated read (<see cref="Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery"/>). Fail closed: an empty
    /// person, no reader, no entity service, a 403/404 and any fault are "not visible". Only the caller's own cancellation is
    /// rethrown. The ONE copy (task 156d): this handler and <c>UpdateRecordActionCore</c> (which resolves both readers from a scope)
    /// ask it; <paramref name="logSource"/> is the prefix each writes its warning with.
    /// </summary>
    internal static async Task<bool> DocumentVisibleToPersonAsync(
        Sprk.Bff.Api.Services.Communication.IImpersonatedCommunicationQuery? readAsPerson,
        IGenericEntityService? entities,
        Guid documentId,
        Guid person,
        ILogger logger,
        string logSource,
        CancellationToken ct)
    {
        if (person == Guid.Empty || readAsPerson is null || entities is null)
            return false;

        try
        {
            var entitySet = await entities.GetEntitySetNameAsync("sprk_document", ct).ConfigureAwait(false);
            var rows = await readAsPerson.QueryAsync(
                entitySet, $"$select=sprk_documentid&$filter=sprk_documentid eq {documentId:D}", person, ct).ConfigureAwait(false);
            return rows.Count > 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Source}: whether the person can see document {DocumentId} could not be read ({ErrorType})",
                logSource, documentId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// The refusal for an update that found no row (the update-only write got a 404; nothing was written). Dataverse also
    /// answers 404 when a row named by an <c>@odata.bind</c> lookup does not exist, so a payload that carries a bind says
    /// "the record, or a record this update refers to" (<paramref name="refersToOtherRecord"/>, from <see cref="CarriesLookupBind"/>).
    /// A write made AS a person says "not found or could not be read", as the invoice path does for one
    /// (<c>notFoundAsReadFailed</c>).
    /// </summary>
    internal static RecordOwnerUnresolvedException RecordNotFoundRefusal(
        string entityLogicalName, Guid? impersonateSystemUserId, bool refersToOtherRecord = false) =>
        new(entityLogicalName, RecordOwnerRefusal.RecordMissing,
            $"The {RecordNotFoundPhrase(impersonateSystemUserId is not null, refersToOtherRecord)}; nothing was updated ({RecordOwnerRefusal.RecordMissing}).");

    /// <summary>
    /// The not-found answer after "the", in lower case so each path adds its own lead and tail: "record was not found"
    /// (app-only) or "record was not found or could not be read" (a person); a bind in the payload makes the subject
    /// "record, or a record this update refers to,".
    /// </summary>
    internal static string RecordNotFoundPhrase(bool personWording, bool refersToOtherRecord) =>
        (refersToOtherRecord ? "record, or a record this update refers to, was not found" : "record was not found")
        + (personWording ? " or could not be read" : string.Empty);

    /// <summary>True when a payload carries an <c>{navigation}@odata.bind</c> key, so a 404 may name a row it refers to.</summary>
    internal static bool CarriesLookupBind(IEnumerable<string> payloadKeys) =>
        payloadKeys.Any(k => k.EndsWith("@odata.bind", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Update record with optimistic concurrency control.
    /// Reads current row version, includes it in update, retries on conflict.
    /// </summary>
    private async Task UpdateWithOptimisticConcurrencyAsync(
        string entityLogicalName,
        Guid recordId,
        Dictionary<string, object?> fields,
        int maxRetries,
        CancellationToken ct,
        Guid? impersonateSystemUserId)
    {
        var attempt = 0;
        Exception? lastException = null;

        while (attempt < maxRetries)
        {
            try
            {
                attempt++;

                _logger.LogDebug(
                    "Optimistic concurrency update attempt {Attempt}/{MaxRetries} for {EntityType} {RecordId}",
                    attempt, maxRetries, entityLogicalName, recordId);

                // 1. Read current record to get row version, AS the person a person's write runs as (#2257 fix round 1, K3)
                var readVersion = impersonateSystemUserId is { } person
                    ? await ReadVersionAsPersonAsync(entityLogicalName, recordId, person, ct)
                    : (await _genericEntityService.RetrieveAsync(
                        entityLogicalName, recordId, new[] { "versionnumber" }, ct))?.GetAttributeValue<long>("versionnumber");

                if (readVersion is not { } currentVersion)
                {
                    throw new InvalidOperationException(
                        $"Record {entityLogicalName} {recordId} not found for optimistic concurrency update");
                }

                _logger.LogDebug(
                    "Current version for {EntityType} {RecordId} is {Version}",
                    entityLogicalName, recordId, currentVersion);

                // 2. Add row version to update request
                var fieldsWithVersion = new Dictionary<string, object?>(fields)
                {
                    ["versionnumber"] = currentVersion
                };

                // 3. Update with version check
                await PatchAsync(entityLogicalName, recordId, fieldsWithVersion, ct, impersonateSystemUserId, expectedVersion: currentVersion);

                _logger.LogInformation(
                    "Updated {EntityType} {RecordId} with optimistic concurrency (version {Version}, {FieldCount} fields)",
                    entityLogicalName, recordId, currentVersion, fields.Count);

                return; // Success - exit retry loop
            }
            catch (Exception ex) when (IsConcurrencyException(ex))
            {
                lastException = ex;

                if (attempt >= maxRetries)
                {
                    _logger.LogError(
                        ex,
                        "Optimistic concurrency failed after {MaxRetries} attempts for {EntityType} {RecordId}",
                        maxRetries, entityLogicalName, recordId);
                    throw new InvalidOperationException(
                        $"Optimistic concurrency update failed after {maxRetries} attempts for {entityLogicalName} {recordId}",
                        ex);
                }

                _logger.LogWarning(
                    "Concurrency conflict on {EntityType} {RecordId}, retrying (attempt {Attempt}/{MaxRetries})",
                    entityLogicalName, recordId, attempt, maxRetries);

                // Exponential backoff: 100ms, 200ms, 400ms, 800ms...
                var delayMs = (int)Math.Pow(2, attempt - 1) * 100;
                await Task.Delay(delayMs, ct);
            }
        }

        // Should not reach here due to throw inside loop, but handle defensively
        throw new InvalidOperationException(
            $"Optimistic concurrency update failed for {entityLogicalName} {recordId}",
            lastException);
    }

    /// <summary>
    /// #2257 fix round 1 (K3): the row's <c>versionnumber</c>, read AS <paramref name="person"/> through the same impersonation
    /// (<c>MSCRMCallerID</c>) the write uses, or <see langword="null"/> when no row comes back. A row the person cannot read
    /// comes back as none, so it is reported exactly as a missing row: the update is no existence oracle. Never read app-only
    /// for a person: without the impersonated read nothing is written.
    /// </summary>
    private async Task<long?> ReadVersionAsPersonAsync(string entityLogicalName, Guid recordId, Guid person, CancellationToken ct)
    {
        if (_readAsPerson is null)
        {
            throw new InvalidOperationException(
                $"The row version of {entityLogicalName} {recordId} cannot be read as the run's user here, so nothing was written");
        }

        // The name is pasted into OData below: a bare logical name only (fail closed).
        var table = entityLogicalName.Trim().ToLowerInvariant();
        if (table.Length is 0 or > 128 || !table.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new InvalidOperationException($"'{entityLogicalName}' is not a table name, so nothing was written");
        }

        // The table's entity set and primary key (table metadata, which every user reads), then the row, both AS the person.
        var definitions = await _readAsPerson.QueryAsync(
            "EntityDefinitions", $"$select=EntitySetName,PrimaryIdAttribute&$filter=LogicalName eq '{table}'", person, ct);
        var definition = definitions.FirstOrDefault();
        if (definition is null
            || !definition.TryGetValue("EntitySetName", out var set) || set.ValueKind != System.Text.Json.JsonValueKind.String
            || !definition.TryGetValue("PrimaryIdAttribute", out var key) || key.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            throw new InvalidOperationException($"Table {entityLogicalName} has no entity set or primary key, so nothing was written");
        }

        var rows = await _readAsPerson.QueryAsync(
            set.GetString()!, $"$select=versionnumber&$filter={key.GetString()} eq {recordId:D}", person, ct);
        var row = rows.FirstOrDefault();
        if (row is null || !row.TryGetValue("versionnumber", out var version))
        {
            return null;
        }

        return version.ValueKind switch
        {
            System.Text.Json.JsonValueKind.Number when version.TryGetInt64(out var number) => number,
            System.Text.Json.JsonValueKind.String when long.TryParse(version.GetString(), out var text) => text,
            _ => throw new InvalidOperationException(
                $"The row version of {entityLogicalName} {recordId} is unreadable, so nothing was written"),
        };
    }

    /// <summary>
    /// Check if an exception is a Dataverse concurrency error.
    /// </summary>
    private static bool IsConcurrencyException(Exception ex)
    {
        // Dataverse concurrency error codes:
        // - 0x80060882: ConcurrencyVersionMismatch
        // - 0x80060883: ConcurrencyVersionNotProvided
        var message = ex.Message;

        // #2799 review 1 (F4): the conditional application write of a locked invoice-family column throws the typed conflict
        // (IFieldMappingDataverseService.UpdateRecordFieldsIfUnchangedAsync, HTTP 412).
        return ex is System.Data.DBConcurrencyException ||
               message.Contains("0x80060882", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("0x80060883", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("ConcurrencyVersionMismatch", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("ConcurrencyVersionNotProvided", StringComparison.OrdinalIgnoreCase) ||
               message.Contains("OptimisticConcurrency", StringComparison.OrdinalIgnoreCase);
    }
}
