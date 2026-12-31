using System.Globalization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Connectors;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>
/// A key-field change of what the right is filed under: one that sets, replaces or clears its parent, or gives it another family. The application's transaction runs
/// inside the ONE reparent (<see cref="IRecordOwnershipResolver.ReparentAsync"/>), which decides the owner before it, assigns it after it, and asks the person's
/// permission to leave a secure record. Every other change is sent directly (<see cref="ApplyAsync"/>).
/// </summary>
internal static partial class IpKeyFieldChange
{
    /// <summary>The log code of a change of the parent or the family the owner decision refused before anything was written; the column and the resolver's own code go
    /// beside it.</summary>
    internal const string ParentNotMovedCode = "ip_key_change.parent_not_moved";

    /// <summary>The log code of a change of the parent or the family whose owner was not settled after the write.</summary>
    internal const string ParentOwnerUnsettledCode = "ip_key_change.parent_owner_unsettled";

    /// <summary>The log code of a second change request that could not be recorded (Error): an administrator looks at the rights it was for.</summary>
    internal const string SecondRequestNotRecordedCode = "ip_key_change.second_request_not_recorded";

    /// <summary>The log code of a right that is not in the family it was moved to while that family names it as its first filing right, or was not read (Error): an
    /// administrator looks at the first filing right of that family.</summary>
    internal const string FirstFilingToCheckCode = "ip_key_change.first_filing_to_check";

    /// <summary>The log code of a new parent with more parents above it than are followed (<see cref="IpRightParents.MaxParentRights"/>). A limit, not a fault.</summary>
    internal const string ParentChainOverLimitCode = "ip_key_change.parent_chain_over_limit";

    /// <summary>The log code of a new parent whose parents were not read to the end: one is missing, they are a loop, or a read failed.</summary>
    internal const string ParentChainNotReadCode = "ip_key_change.parent_chain_not_read";

    /// <summary>The answer of a new parent that is the right itself or is filed below it: the whole text, the same in every case.</summary>
    internal const string ParentNotPossibleDetail =
        "This IP right can't be filed under the right you chose, so nothing was changed. Choose another parent.";

    /// <summary>The answer of a right that is the first filing right of the family it would leave: the whole text.</summary>
    internal const string FirstFilingOfFamilyDetail =
        "This IP right is the first filing right of the family it is in, so nothing was changed. Another first filing right has to be chosen for that family first. Ask your administrator.";

    /// <summary>The answer of a change of the parent or the family whose owner was not settled: the whole text, before what is left to look at.</summary>
    internal const string OwnerUnsettledDetail =
        "Who owns this IP right could not be settled after the change, so the change may or may not be saved. Reload the record and check it.";

    /// <summary>What <see cref="OwnerUnsettledDetail"/> goes on with when the second change request of a parent change could not be recorded.</summary>
    internal const string AdministratorDetail = "Please ask your administrator to check the IP rights filed under it.";

    /// <summary>The same for a change of the family, which is about the right itself.</summary>
    internal const string FamilyAdministratorDetail = "Please ask your administrator to check this IP right.";

    /// <summary>One change of a right's parent or family, as <see cref="ApplyAsync"/> has decided it.</summary>
    /// <param name="Requests">The application's transaction, the right's row first; with another family, the family the right leaves is among them.</param>
    /// <param name="Column">What moves: the parent or the family.</param>
    /// <param name="Target">The new parent or family; <c>null</c>: the parent is cleared.</param>
    /// <param name="Earlier">The parent or family the right had; <c>null</c>: none.</param>
    /// <param name="Facts">The kinds of the change request.</param>
    /// <param name="Before">The filing date the right held; read only when <paramref name="DateChanges"/>.</param>
    /// <param name="After">The filing date the change gives the right; read only when <paramref name="DateChanges"/>.</param>
    /// <param name="ActionMoves">Whether the transaction moves the right's creating Action.</param>
    /// <param name="TypeThatRaises">The new filing type, where the change calls for its creating Action; <c>null</c>: it calls for none.</param>
    /// <param name="ChangeId">The id of the change request in <paramref name="Requests"/>, made before anything is sent. Every move has one.</param>
    /// <param name="SecondChangeId">The id of the second change request, should one be needed.</param>
    private sealed record ParentMove(
        Guid RightId, List<OrganizationRequest> Requests, string Column, Guid? Target, Guid? Earlier, IReadOnlyList<IpFactsChangeKind> Facts, bool DateChanges, DateOnly? Before, DateOnly? After,
        bool ActionMoves, Guid? TypeThatRaises, Guid? OwningTeamBefore, Guid Person, Guid ChangeId, Guid SecondChangeId)
    {
        internal bool OfFamily => Column == IpFamilyInvariant.FamilyColumn;

        /// <summary>What moves, as the reparent takes it: the family with its stamp, or the parent alone.</summary>
        internal IReadOnlyDictionary<string, EntityReference?> ParentChanges()
        {
            var target = Target is { } id ? new EntityReference(OfFamily ? IpFamilyInvariant.FamilyTable : IpFamilyInvariant.RightTable, id) : null;
            return OfFamily
                ? new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase) { [Column] = target, [IpFamilyInvariant.StampColumn] = target }
                : new Dictionary<string, EntityReference?>(StringComparer.OrdinalIgnoreCase) { [Column] = target };
        }

        /// <summary>Whether the right is known to be back under what it had: <paramref name="now"/> was read and says so.</summary>
        internal bool IsUndone(RightNow? now) => now is not null && (OfFamily ? now.Family : now.Parent) == Earlier;
    }

    /// <summary>
    /// The columns the reparent puts back beside the parent, or the family and its stamp, when the owner can't be assigned: every other column <paramref name="right"/>, the row of the
    /// transaction, writes. Left out is the column that names the person: it goes on naming who made the change.
    /// Enforced by: <c>IpKeyFieldApplicationWriteGuardTests</c>.
    /// </summary>
    internal static IReadOnlyList<string> AttachColumnsOf(Entity right) =>
        [.. right.Attributes.Keys.Where(c => c is not (IpClassificationRules.ParentColumn or IpFamilyInvariant.FamilyColumn or IpFamilyInvariant.StampColumn or IpKeyChangePerson.Column))];

    /// <summary>
    /// Whether the right can leave <paramref name="earlier"/>, the family it is in: not while that family names it as its first filing right. <c>null</c>: it can. Else 409
    /// <see cref="IpErrorCodes.FirstFilingOfFamily"/>, or 500 <see cref="IpErrorCodes.CheckFailed"/> when the family was not read. Nothing has been written. The family is
    /// read as the application, after the person's own rights, Read on that family among them (<see cref="CallerMayMakeChangeAsync"/>).
    /// </summary>
    /// <remarks>The move is tied to the family as it is read here: <paramref name="beside"/> gets that family with the version of this same read and
    /// its first filing right as read, for <see cref="ApplyAsync"/> to write back in the move's transaction on that version. So this move and a first
    /// filing right that is chosen at the same moment (<see cref="FirstFilingChoiceRefusalAsync"/>) are never both saved, and of two moves out of one family at the
    /// same moment one is saved: the other is answered like any version conflict.</remarks>
    private static async Task<IResult?> FirstFilingRefusalAsync(
        Guid id, Guid earlier, List<Entity> beside, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        Entity? family = null;
        var fault = "no row";
        try
        {
            family = await entities.RetrieveAsync(IpFamilyInvariant.FamilyTable, earlier, [FirstFilingColumn, VersionColumn], ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        if (family is null || ApplicationVersionOf(family) is not { } version)
        {
            if (family is not null)
                fault = "no version";
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the family the right is in was not read ({ExceptionType}); nothing was changed (traceId={TraceId})", id, fault, traceId);
            return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, "A check could not be completed, so nothing was changed.", traceId);
        }

        var firstFiling = family.GetAttributeValue<EntityReference>(FirstFilingColumn)?.Id;
        if (firstFiling != id)
        {
            beside.Add(new Entity(IpFamilyInvariant.FamilyTable, earlier)
            {
                RowVersion = version.ToString(CultureInfo.InvariantCulture),
                [FirstFilingColumn] = firstFiling is { } named ? new EntityReference(IpFamilyInvariant.RightTable, named) : null,
            });
            return null;
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, IpErrorCodes.FirstFilingOfFamily, traceId);
        return Problem(StatusCodes.Status409Conflict, IpErrorCodes.FirstFilingOfFamily, FirstFilingOfFamilyDetail, traceId);
    }

    /// <summary>
    /// Whether the right can be filed under <paramref name="newParent"/>: that is neither the right itself nor a right filed below it. The parents are followed up from
    /// <paramref name="newParent"/>, read as the application, active or not (<see cref="IpRightParents"/>). <c>null</c>: the top was reached without meeting the right.
    /// Meeting it is 400 <see cref="IpErrorCodes.ParentNotPossible"/>, with one text wherever it is met; parents that are not followed to the top are 500
    /// <see cref="IpErrorCodes.CheckFailed"/>. Nothing has been written. Asked after the person's own rights (<see cref="CallerMayMakeChangeAsync"/>).
    /// Enforced by: <c>IpKeyFieldApplicationWriteGuardTests</c>.
    /// </summary>
    /// <remarks>The check goes by the parents as they are read here. Two parent changes made at the same moment can each pass it and together file rights in a loop;
    /// that is accepted.</remarks>
    private static async Task<IResult?> ParentChainRefusalAsync(
        Guid id, Guid newParent, IGenericEntityService entities, ILogger logger, string traceId, CancellationToken ct)
    {
        static Guid? ParentOf(Entity row) => row.GetAttributeValue<EntityReference>(IpClassificationRules.ParentColumn)?.Id;

        var code = ParentChainNotReadCode;
        var fault = "none";
        try
        {
            var asWillBe = new Entity(IpFamilyInvariant.RightTable, id)
            {
                [IpClassificationRules.ParentColumn] = new EntityReference(IpFamilyInvariant.RightTable, newParent),
            };
            var walk = (await IpRightParents.ReadAsync(entities, [asWillBe], ct).ConfigureAwait(false)).From(asWillBe);
            var passed = new HashSet<Guid>();
            bool? moved = true;
            while (moved == true)
            {
                if (ParentOf(walk.Current) == id)
                {
                    logger.LogWarning("[IP-KEY-CHANGE] {Id} refused: {Code} (traceId={TraceId})", id, IpErrorCodes.ParentNotPossible, traceId);
                    return Problem(StatusCodes.Status400BadRequest, IpErrorCodes.ParentNotPossible, ParentNotPossibleDetail, traceId);
                }

                moved = walk.Up();
                if (moved == true)
                    passed.Add(walk.Current.Id);
            }

            if (moved == false)
                return null;

            // The walk doesn't say why it stopped: one more parent, not met before, above as many as are followed is the limit.
            if (passed.Count == IpRightParents.MaxParentRights && ParentOf(walk.Current) is { } above && !passed.Contains(above))
                code = ParentChainOverLimitCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            fault = ex.GetType().Name;
        }

        logger.LogWarning("[IP-KEY-CHANGE] {Id}: the parents above the new parent were not followed to the top; nothing was changed | Code: {Code} | ExceptionType: {ExceptionType} (traceId={TraceId})",
            id, code, fault, traceId);
        return Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, "A check could not be completed, so nothing was changed.", traceId);
    }

    /// <summary>
    /// The change inside the reparent. <c>null</c>: written, the owner settled and the step after a re-file run. Else the answer. A write that was refused, met a
    /// conflict or got no answer is thrown, for <see cref="ApplyAsync"/>'s own answers; the same holds for one that was too late. One that is stored although its send ended
    /// in a fault, whatever it says, is written like any other (<see cref="IpProcessingJobStore.EnsureLandedAsync"/>): the reparent settles the owner by the parent and the family the right
    /// holds then, and everything after it runs.
    /// </summary>
    /// <remarks>
    /// <para>The person's own rights on the right, on the new parent or family and on the one the right has are asked before (<see cref="CallerMayMakeChangeAsync"/>). What the
    /// reparent says of a parent or a family, its reason and its code, goes into no answer: the refusals here have one text each.</para>
    /// <para>After another family the rows filed under the right get its stamp (<see cref="RestampRowsUnderAsync"/>), the owner settled or not, before the step after a
    /// re-file.</para>
    /// <para>From the reparent on nothing carries the request's token: the owner is settled and the steps after it run, whether the person is still there or not.</para>
    /// </remarks>
    private static async Task<IResult?> MoveParentAsync(
        ParentMove change, FamilyMove move, WriteTimeLimit? limit, IDataverseUserClient user, IGenericEntityService entities, IConfiguration configuration,
        TimeProvider clock, ILogger logger, string traceId)
    {
        var id = change.RightId;
        var right = ((UpdateRequest)change.Requests[0]).Target;
        var secureExitCaller = SecureExitCallerOf(user, change.Person);
        var sent = false;
        var written = false;
        string? unsettled = null;
        RecordOwnerResolution? resolution = null;
        try
        {
            resolution = await move.Ownership.ReparentAsync(
                new RecordReparent
                {
                    // The literal keeps this call off sprk_document's single core (DocumentReparentSingleCoreGuardTests).
                    EntityLogicalName = "sprk_ipright",
                    RecordId = id,
                    ParentChanges = change.ParentChanges(),
                    AttachColumns = AttachColumnsOf(right),
                    CallerObjectId = move.CallerObjectId,
                    CallerSystemUserId = change.Person,
                    SecureExitCaller = secureExitCaller,
                },
                async token =>
                {
                    using var send = limit?.StartSend(token);
                    sent = true;
                    try
                    {
                        await entities.ExecuteTransactionAsync(change.Requests, send?.Token ?? token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        await IpProcessingJobStore.EnsureLandedAsync(ex, change.ChangeId, id, entities, clock, logger, "[IP-KEY-CHANGE]", traceId).ConfigureAwait(false);
                    }

                    written = true;
                },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (written)
        {
            unsettled = ex.GetType().Name;
        }
        catch (Exception ex) when (!sent && ex is not WriteTooLateException)
        {
            return NotMoved(ex.GetType().Name, denied: false);
        }

        if (!written)
        {
            // Refused before the write.
            return NotMoved(resolution!.RefusalCode, denied: resolution.SecureRemovalRefusal is { StatusCode: StatusCodes.Status403Forbidden });
        }

        if (change.OfFamily)
            await RestampRowsUnderAsync(IpFamilyInvariant.RightTable, id, move.Restamper, logger, traceId).ConfigureAwait(false);
        if (resolution is not { IsRefused: false })
            return await OwnerUnsettledAsync(change, move, secureExitCaller, unsettled ?? resolution?.RefusalCode, user, entities, configuration, clock, logger, traceId).ConfigureAwait(false);

        await AfterMoveAsync(id, change.OwningTeamBefore, move, secureExitCaller, resolution).ConfigureAwait(false);
        return null;

        IResult NotMoved(string? why, bool denied)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the change was refused before the write; nothing was changed | Code: {Code} | Column: {Column} | Reason: {Reason} (traceId={TraceId})",
                id, ParentNotMovedCode, change.Column, why, traceId);
            return denied
                ? CallerFailure(DataverseUserResponse.Fail(StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode, "The change was refused."), traceId)
                : Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, "A check could not be completed, so nothing was changed.", traceId);
        }
    }

    /// <summary>
    /// The ONE after-re-file step every re-file writer runs (#2091), after a move under another parent or to another family: the right's own mirror and the
    /// descendants' pass when it moved into, out of or between secure records. Never throws; the move stands either way. The rows' stamps are not its part.
    /// </summary>
    private static async Task AfterMoveAsync(
        Guid rightId, Guid? owningTeamBefore, FamilyMove move, Access.SecureRemovalCaller? secureExitCaller, RecordOwnerResolution? resolution)
    {
        await move.Children.AfterRefileAsync(
            IpFamilyInvariant.RightTable, rightId,
            async () => owningTeamBefore is { } team
                        && await move.Children.IsSecureOwnerTeamAsync(team, CancellationToken.None).ConfigureAwait(false),
            Access.RefileThreadStep.Reconcile, secureExitCaller, resolution, CancellationToken.None).ConfigureAwait(false);

        // The right's own inherited Access Permission, where its table takes one (none today: a no-op until then).
        await move.Restamper.RefreshInheritedAccessPermissionAsync(IpFamilyInvariant.RightTable, rightId, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// The transaction was written and the owner was not settled: the reparent has put the right's columns back, or has left them. Two steps go by the right as it
    /// is now, each on its own and each within a time of its own: its creating Action gets the date the right holds, and a second change request sends the
    /// follow-up over the rights below, or for another family over the right, once more. Then the step after a re-file, unless the right is known to be back under its
    /// earlier parent, or in its earlier family (<see cref="ParentMove.IsUndone"/>): under a third one it runs. No Action is raised:
    /// one the change calls for is spoken of, unless the right is known not to have the new filing type. Last, a right that is not known to be in the new family is looked for
    /// as that family's first filing right (<see cref="FirstFilingToCheckAsync"/>).
    /// </summary>
    private static async Task<IResult> OwnerUnsettledAsync(
        ParentMove change, FamilyMove move, Access.SecureRemovalCaller secureExitCaller, string? why, IDataverseUserClient user, IGenericEntityService entities,
        IConfiguration configuration, TimeProvider clock, ILogger logger, string traceId)
    {
        var id = change.RightId;
        logger.LogError("[IP-KEY-CHANGE] {Id}: the change was written and the right's owner was not settled | Code: {Code} | Column: {Column} | Reason: {Reason} (traceId={TraceId})",
            id, ParentOwnerUnsettledCode, change.Column, why, traceId);

        var now = await RightNowAsync(id, entities, clock, logger, traceId).ConfigureAwait(false);
        var actionLeft = await ActionAfterUnsettledAsync(change, now, user, entities, configuration, clock, logger, traceId).ConfigureAwait(false);
        var recorded = await RecordSecondChangeAsync(change, entities, configuration, clock, logger, traceId).ConfigureAwait(false);
        if (!change.IsUndone(now))
            await AfterMoveAsync(id, change.OwningTeamBefore, move, secureExitCaller, null).ConfigureAwait(false);
        var toCheck = change.OfFamily && change.Target is { } newFamily && now?.Family != newFamily
            && await FirstFilingToCheckAsync(id, newFamily, entities, clock, logger, traceId).ConfigureAwait(false);

        return Infrastructure.Errors.ProblemDetailsHelper.RecordOwnerUnsettled("IP right", traceId, detail: string.Join(' ', (string[])
        [
            OwnerUnsettledDetail,
            .. actionLeft ? [KeyChangeNotice.ActionOtherDate.Message] : (string[])[],
            .. change.TypeThatRaises is { } raises && (now is null || now.FilingType == raises) ? [KeyChangeNotice.ActionNotCreated.Message] : (string[])[],
            .. recorded && !toCheck ? (string[])[] : [change.OfFamily ? FamilyAdministratorDetail : AdministratorDetail],
        ]));
    }

    /// <summary>
    /// Whether <paramref name="family"/>, which <paramref name="right"/> was moved to and is not known to be in, names it as its first filing right, or could not be read: the
    /// first filing right belongs to the family, and it can have been chosen while the right was there. Logged for an administrator; nothing is written. Never throws.
    /// </summary>
    private static async Task<bool> FirstFilingToCheckAsync(
        Guid right, Guid family, IGenericEntityService entities, TimeProvider clock, ILogger logger, string traceId)
    {
        var why = "named";
        try
        {
            using var time = new CancellationTokenSource(WriteTimeLimit.MaxCommitTime, clock);
            var row = await entities.RetrieveAsync(IpFamilyInvariant.FamilyTable, family, [FirstFilingColumn], time.Token).ConfigureAwait(false);
            if (row is null)
                why = "no row";
            else if (row.GetAttributeValue<EntityReference>(FirstFilingColumn)?.Id != right)
                return false;
        }
        catch (Exception ex)
        {
            why = ex.GetType().Name;
        }

        logger.LogError("[IP-KEY-CHANGE] {Id}: the first filing right of the family the right was moved to has to be checked | Code: {Code} | Reason: {Reason} (traceId={TraceId})",
            right, FirstFilingToCheckCode, why, traceId);
        return true;
    }

    /// <summary>The right after an unsettled owner, read as the application.</summary>
    private sealed record RightNow(Guid? Parent, Guid? Family, Guid? FilingType, DateOnly? FilingDate);

    /// <summary><c>null</c>: it could not be read. Never throws.</summary>
    private static async Task<RightNow?> RightNowAsync(Guid id, IGenericEntityService entities, TimeProvider clock, ILogger logger, string traceId)
    {
        try
        {
            using var time = new CancellationTokenSource(WriteTimeLimit.MaxCommitTime, clock);
            var row = await entities.RetrieveAsync(IpFamilyInvariant.RightTable, id,
                [IpClassificationRules.ParentColumn, IpFamilyInvariant.FamilyColumn, IpIdentity.FilingTypeColumn, IpBaseDateMap.FilingDateColumn, VersionColumn], time.Token).ConfigureAwait(false);
            if (row is not null && Spaarke.Dataverse.Ip.IpInternationalFilingDate.TryReadDate(row.Attributes.TryGetValue(IpBaseDateMap.FilingDateColumn, out var held) ? held : null, out var date))
                return new(
                    ApplicationValue(row, IpClassificationRules.ParentColumn) as Guid?, ApplicationValue(row, IpFamilyInvariant.FamilyColumn) as Guid?,
                    ApplicationValue(row, IpIdentity.FilingTypeColumn) as Guid?, date);
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the right was not read after the change (traceId={TraceId})", id, traceId);
        }
        catch (Exception ex)
        {
            logger.LogWarning("[IP-KEY-CHANGE] {Id}: the right was not read after the change ({ExceptionType}) (traceId={TraceId})", id, ex.GetType().Name, traceId);
        }

        return null;
    }

    /// <summary>
    /// The creating Action the transaction gave the new date, where the right holds it no longer: back on the earlier date, it gets that one
    /// (<see cref="IpLateActionMove.MoveLateActionAsync"/>). Then, whatever came of that, one last look at every change of the date: the right's Actions may also have
    /// been created or moved by others since the write. <c>true</c>: one may run from another date than <paramref name="now"/> has. Never throws.
    /// </summary>
    private static async Task<bool> ActionAfterUnsettledAsync(
        ParentMove change, RightNow? now, IDataverseUserClient user, IGenericEntityService entities, IConfiguration configuration, TimeProvider clock, ILogger logger,
        string traceId)
    {
        if (!change.DateChanges)
            return false;
        if (now is null)
            return true;
        if (now.FilingType is not { } filingType)
            return change.ActionMoves;

        var read = IpInternationalFilingDateRule.CallerReads(user);
        if (change is { ActionMoves: true, Before: { } before, After: { } after } && now.FilingDate == before)
        {
            try
            {
                using var time = new CancellationTokenSource(WriteTimeLimit.MaxCommitTime, clock);
                await IpLateActionMove.MoveLateActionAsync(
                    read, entities, configuration,
                    new IpSavedDate(change.RightId, filingType, IpBaseDateMap.FilingDateColumn, Replaced: after, Date: before, change.Person),
                    WriteTimeLimit.Starting(clock, WriteTimeLimit.MaxCommitTime), logger, time.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning("[IP-KEY-CHANGE] {Id}: the right's creating action was not set to the right's date ({ExceptionType}) (traceId={TraceId})",
                    change.RightId, ex.GetType().Name, traceId);
            }
        }

        using var look = new CancellationTokenSource(WriteTimeLimit.MaxCommitTime, clock);
        return await IpLateActionMove.ActionOnAnotherDateAsync(
            read, entities, change.RightId, filingType, IpBaseDateMap.FilingDateColumn, now.FilingDate, logger, look.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// The second change request of a change whose owner was not settled: the kinds of the first, an id of its own, and the date the change gave the right as the one
    /// that was replaced, so the follow-up looks at the rights below that took it. <c>false</c>: it is not recorded. Never throws.
    /// </summary>
    private static async Task<bool> RecordSecondChangeAsync(
        ParentMove change, IGenericEntityService entities, IConfiguration configuration, TimeProvider clock, ILogger logger, string traceId)
    {
        var changeId = change.SecondChangeId;
        string? why;
        try
        {
            using var time = new CancellationTokenSource(WriteTimeLimit.MaxCommitTime, clock);
            var content = new IpFactsChange(change.RightId, change.Facts, change.Person, change.DateChanges ? change.After : null).ToContent();
            var answer = await IpProcessingJobStore.KeepBeforeChangeAsync(
                entities, configuration, Models.ProcessingJobType.IpFactsChanged, changeId, content, time.Token).ConfigureAwait(false);

            // A row that is there already is this request's own only when it is still open and says the same.
            if (answer.Outcome == IpJobRowOutcome.Created
                || (answer is { Outcome: IpJobRowOutcome.Found, Row: { Status: Models.ProcessingJobStatus.Pending } row }
                    && string.Equals(row.Content, content, StringComparison.Ordinal)))
            {
                logger.LogInformation("[IP-KEY-CHANGE] {Id}: a second change request recorded | ChangeId: {ChangeId} (traceId={TraceId})", change.RightId, changeId, traceId);
                return true;
            }

            why = answer.Code ?? IpProcessingJobStore.NotTrusted;
        }
        catch (Exception ex)
        {
            why = ex.GetType().Name;
        }

        logger.LogError("[IP-KEY-CHANGE] {Id}: the second change request could not be recorded; an administrator has to look at the rights it was for | Code: {Code} | Reason: {Reason} | ChangeId: {ChangeId} (traceId={TraceId})",
            change.RightId, SecondRequestNotRecordedCode, why, changeId, traceId);
        return false;
    }
}
