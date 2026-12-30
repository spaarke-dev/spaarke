using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// THE step that completes a re-file once it is written (spaarkeai-word-add-in-r1 task 156, uac-r2 build ruling Q4): the
/// core-ancestor re-stamp, the inherited Access Permission refresh and the <see cref="SecureChildReconciler"/> follow-up
/// (<see cref="AfterWriteAsync"/>), and for a communication C the association-confirmed Signal trigger (<see cref="ReadBeforeAsync"/>
/// before the write, <see cref="SignalAsync"/> after it). Moved here unchanged from <c>ChildRecordEndpoints.UpdateAsync</c> and
/// <c>CommunicationEndpoints.RefileCommunicationAsync</c>, which call it as before; the delegated re-file of an email document
/// (PUT <c>/api/v1/documents/{id}</c>) reaches it through <c>RefileCommunicationAsync</c>, and the AI paths call it after their
/// own committed re-file of C (task 156c).
/// </summary>
/// <remarks>
/// <para><b>Only after a committed write.</b> A caller runs <see cref="AfterWriteAsync"/> only when its write was made
/// (<see cref="OwnedChildWrite.RefileOutcome.Written"/>, or a plain update written); it reads the outcome for what follows. Every
/// part runs with <see cref="CancellationToken.None"/> and never throws for a child that fails (the re-stamp logs and the
/// reconciliation job repairs it, unless its table is held back there), so a failure here never undoes the
/// write; each route keeps its own answer for a re-file that is written but not finished (the mirror's 409 <c>refile_unfinished</c>).</para>
/// <para>Component Justification (CLAUDE.md §11): (1) Existing — the three after-write steps were inline in
/// <c>ChildRecordEndpoints.UpdateAsync</c>, the Signal trigger inline in <c>RefileCommunicationAsync</c>, and the chat tool holds its
/// own copy. (2) Extension — the code is moved, not rewritten; no new behaviour. (3) Cost of doing nothing — the delegated re-file
/// of C from a document writer (PUT, the chat tool, the playbook node) would need a second copy of the step to leave C's records
/// stamped, its shares mirrored and its matter's Signal queued as the filing route does (Q4).</para>
/// </remarks>
internal static class RefileCompletionStep
{
    /// <summary>
    /// Before the write: the matter <paramref name="communicationId"/> is filed to, so <see cref="SignalAsync"/> queues only a real
    /// change and both ends of a move. A bounded app-only read, skipped without a trigger; never throws.
    /// </summary>
    internal static Task<FiledCommunicationSignalTrigger.MatterBefore> ReadBeforeAsync(
        IGenericEntityService entities, SignalEvaluationTrigger? signalTrigger, Guid communicationId, ILogger logger) =>
        FiledCommunicationSignalTrigger.ReadMatterAsync(entities, signalTrigger, communicationId, logger);

    /// <summary>
    /// After the committed write of <paramref name="entity"/> <paramref name="id"/>: the core-ancestor re-stamp of what
    /// <paramref name="columnsWritten"/> moved; the inherited Access Permission refresh (after a re-file, or a write of the column
    /// itself); and, when the re-file moved a parent, the row's own mirror and the pass over what is filed under it.
    /// </summary>
    /// <param name="wasIsolated">Whether the row was owned by a secure team BEFORE the write (read as the caller before it).</param>
    /// <param name="ownerLookups">Task 166: the communication filing request's configuration cache, for the step after the re-file;
    /// <see langword="null"/> (every other caller): it reads as before.</param>
    /// <param name="parallelFamilyProbes">Task 166: that route's opt-in to the family walk's parallel probes.</param>
    /// <param name="deferredWalks">Task 166: that request's documents whose family is walked with this row's.</param>
    internal static async Task AfterWriteAsync(
        string entity,
        Guid id,
        IReadOnlyCollection<string> columnsWritten,
        OwnedChildWrite.RefileOutcome outcome,
        Func<Task<bool>> wasIsolated,
        CoreAncestorRestamper restamper,
        SecureChildReconciler children,
        ILogger logger,
        RecordOwnerLookupCache? ownerLookups = null,
        bool parallelFamilyProbes = false,
        DeferredFamilyWalks? deferredWalks = null)
    {
        RecordOwnerLookupCache.RequireRequestScoped(ownerLookups);
        var restamp = await restamper.AfterWriteAsync(entity, id, columnsWritten, CancellationToken.None).ConfigureAwait(false);
        if (!restamp.Complete)
        {
            logger.LogWarning(
                "[CHILD-RECORD] updated {Entity} {Id}, but the core-ancestor re-stamp did not finish (failures={Failures}); " +
                "the reconciliation job repairs it, unless the table is held back there", entity, id, restamp.Failures.Count);
        }

        // Task 173 (owner rounds 81/84): after a re-file, or a caller's own update of the column on a record that has a
        // parent (locked on the form), the row shows what its parents give it now. A parentless row is left as written.
        // Task 189: a document shows max(its own narrowing, what its parents give it); its own narrowing is never widened.
        if (outcome.Written || columnsWritten.Contains(InheritedAccessPermission.Column, StringComparer.OrdinalIgnoreCase))
            await restamper.RefreshInheritedAccessPermissionAsync(entity, id, CancellationToken.None).ConfigureAwait(false);

        // #2091: not when the reparent moved none of the row's parents (ParentsUnchanged — a re-bind onto the record a column
        // already holds): written, but no re-file.
        if (outcome.Written && !outcome.ParentsUnchanged)
        {
            // After the re-file, inline (task 147; round 36): the row's own mirror (moved under a secure record → shared with
            // its sharees now; moved OUT → its mirror goes now, only from a row that WAS isolated), then task 148's pass over
            // everything filed under it when it moved under, out of or between secure records. One implementation for every
            // re-file writer (it also lets a re-filed communication's thread follow the filing — spaarkeai-word-add-in-r1 task
            // 129). #2143 round 7 (F1): with the caller the re-file's F3 check acted for, so the thread that follows moves on it.
            await children.AfterRefileAsync(
                entity, id, wasIsolated, RefileThreadStep.Reconcile, outcome.SecureExitCaller, outcome.Resolution,
                CancellationToken.None, ownerLookups, parallelFamilyProbes, deferredWalks).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The inherited Access Permission refresh of <see cref="AfterWriteAsync"/> alone, after a committed re-file of
    /// <paramref name="entity"/> <paramref name="id"/>: the row shows what its parents give it now (a document: max(own narrowing,
    /// inherited)). Task 156c: for the AI writers (the chat tool <c>dataverse.update_record</c> and <c>UpdateRecordActionCore</c>),
    /// which keep their own re-stamp and secure-child step but had no refresh, so a document they re-filed kept the Access
    /// Permission of the parent it left. Never throws (cancellation aside); the reconcile job corrects a failure.
    /// <see cref="AfterWriteAsync"/> makes the same call inline (RefileWriterAfterRefileGuardTests reads that method's own IL).
    /// </summary>
    internal static Task<int?> RefreshInheritedAccessPermissionAsync(string entity, Guid id, CoreAncestorRestamper restamper) =>
        restamper.RefreshInheritedAccessPermissionAsync(entity, id, CancellationToken.None);

    /// <summary>
    /// After C's filing changed (ontology D-48, issue #1659): queues the association-confirmed Signal re-evaluation of its matter
    /// (and the matter it left) when C is classified. Never throws and never fails the re-file.
    /// </summary>
    internal static Task SignalAsync(
        IGenericEntityService entities,
        SignalEvaluationTrigger? signalTrigger,
        Guid communicationId,
        FiledCommunicationSignalTrigger.MatterBefore before,
        ILogger logger) =>
        FiledCommunicationSignalTrigger.EnqueueIfClassifiedOnMatterAsync(entities, signalTrigger, communicationId, logger, before);
}
