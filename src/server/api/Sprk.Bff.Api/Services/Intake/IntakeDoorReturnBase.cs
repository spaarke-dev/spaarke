using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The release half of every door's Return (spaarke-intake-pipeline-r1 tasks 021b and 022, FR-13 b/c, FR-14): on the Return stage of an
/// approved run, the approved ReturnRoles outputs become visible to the requester on the request, all or nothing. A door adds only what it
/// does after the release (the Front Door posts one message; the Console sends its submitter one in-app notification).
/// </summary>
/// <remarks>
/// <para><b>Which documents.</b> Only the run's <see cref="IntakeReturnContext.ReturnDocumentRoles"/>, each a role the NDA harness returns
/// (<see cref="NdaIntakeHarness.ReturnRoles"/>: external and clean, never the internal redline, owner 2026-12-02), each at the harness's
/// deterministic id for the run (<see cref="NdaIntakeHarness.OutputDocumentIdFor"/>), filed on this request, created by the BFF identity
/// (the harness's provenance), approved (an <see cref="IntakeReturnContext.ApprovedVersions"/> entry) and still at its approved SPE
/// version. Anything else holds the run (<see cref="IntakeRunCodes.ReturnReleaseFailed"/>) and releases nothing. Task 021c-3: a run with
/// several subject documents returns those roles for EVERY subject, in the one release.</para>
/// <para><b>The release</b> is uac-r2's shape (notes/021b-release-shape-uac-r2.md): the decision is
/// <see cref="CoreAncestorResolver.PlanReturnReleaseAsync"/> (only the until-return hold is lifted, to the parents' floor), and the write is
/// <see cref="CoreAncestorResolver.ExecuteReturnReleaseAsync"/> (one transaction, If-Match on each row). A held plan or a failed write holds
/// the run and releases nothing. A re-run counts rows already released as done. No grant, share or SPE permission is written.</para>
/// <para>Logs carry ids and codes only (ADR-015). <paramref name="label"/> is the door as a log line names it.</para>
/// <para>§11: <i>Existing</i> - the code of <c>FrontDoorReturn</c> steps 1 and 2, moved here unchanged. <i>Extension</i> - this IS the
/// extension: a Console return without it would copy the release (an F2 finding). <i>Cost of doing nothing</i> - a Console run is held
/// <c>intake.return_unavailable</c> at Return and its outputs never come back on the request (FR-14).</para>
/// </remarks>
public abstract class IntakeDoorReturnBase : IIntakeDoorReturn
{
    private const string CreatedByColumn = "createdby";

    private readonly string _label;
    private readonly IntakeRunStore _store;
    private readonly ISpeFileOperations _files;
    private readonly CoreAncestorResolver _release;
    private readonly RecordContainerResolver _containers;
    private readonly IGenericEntityService _entities;
    private readonly ILogger _logger;

    protected IntakeDoorReturnBase(
        string label,
        IntakeRunStore store,
        ISpeFileOperations files,
        CoreAncestorResolver release,
        RecordContainerResolver containers,
        IGenericEntityService entities,
        ILogger logger)
    {
        _label = label;
        _store = store;
        _files = files;
        _release = release;
        _containers = containers;
        _entities = entities ?? throw new ArgumentNullException(nameof(entities));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public abstract int Channel { get; }

    /// <inheritdoc />
    public abstract Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Releases the run's approved outputs to the requester (select, plan, execute). Null when the outputs are released (or were already);
    /// otherwise the held outcome the door returns, with nothing released.
    /// </summary>
    /// <param name="context">The run's return context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="beforeRelease">Optional (task 043), a door's own last check before anything is written: it is given the selected
    /// output ids and how many of them do not have the ordinary level (Standard) after the release, whether a person or a parent narrowed
    /// them. A held outcome from it stops the release.</param>
    protected async Task<IntakeDoorReturnOutcome?> ReleaseOutputsAsync(
        IntakeReturnContext context, CancellationToken cancellationToken,
        Func<IReadOnlyList<Guid>, int, Task<IntakeDoorReturnOutcome?>>? beforeRelease = null)
    {
        var selected = await SelectOutputsAsync(context, cancellationToken).ConfigureAwait(false);
        if (selected.Refusal is { } refusal)
        {
            return HoldRelease(context, refusal);
        }

        var plan = await _release.PlanReturnReleaseAsync(selected.DocumentIds, cancellationToken).ConfigureAwait(false);
        if (plan.Held is { } held)
        {
            return HoldRelease(context, held);
        }

        if (beforeRelease is not null
            && await beforeRelease(selected.DocumentIds, plan.Rows.Count(IsNarrowedAfterRelease)).ConfigureAwait(false) is { } stopped)
        {
            return stopped;
        }

        int released;
        try
        {
            released = await _release.ExecuteReturnReleaseAsync(plan, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("{Door} return of run {RunId}: the release write failed ({ExceptionType}); nothing was released",
                _label, context.RunId, ex.GetType().Name);
            return HoldRelease(context, "release_write_failed");
        }

        _logger.LogInformation(
            "{Door} return of run {RunId}: {Released} output(s) released, {Done} already released, {Kept} kept narrowed by hand",
            _label, context.RunId, released,
            plan.Rows.Count(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.AlreadyReleased),
            plan.Rows.Count(r => r.Kind == CoreAncestorResolver.ReturnReleaseKind.KeptByHand));
        return null;
    }

    /// <summary>A person's narrowing counts whatever its level is.</summary>
    private static bool IsNarrowedAfterRelease(CoreAncestorResolver.ReturnReleaseRow row) =>
        row.Kind == CoreAncestorResolver.ReturnReleaseKind.KeptByHand || row.LevelAfter != InheritedAccessPermission.Standard;

    private sealed record Selection(IReadOnlyList<Guid> DocumentIds, string? Refusal);

    /// <summary>The run's approved ReturnRoles outputs, by deterministic id, with the harness's provenance; or the closed reason why not.</summary>
    private async Task<Selection> SelectOutputsAsync(IntakeReturnContext context, CancellationToken ct)
    {
        if (context.ReturnDocumentRoles.Count == 0)
        {
            return new Selection([], "no_return_outputs");
        }

        var ids = new List<Guid>();
        foreach (var (subject, role) in ReturnSlots(context))
        {
            // Owner 2026-12-02: external + clean only. A role outside the harness's ReturnRoles (the internal redline) is never released.
            if (!NdaIntakeHarness.ReturnRoles.Contains(role, StringComparer.Ordinal))
            {
                return new Selection([], "role_not_returnable");
            }

            if (!context.DocumentIdsByRole.TryGetValue(IntakeSubjectKeys.Scope(role, subject), out var documentId)
                || documentId != NdaIntakeHarness.OutputDocumentIdFor(context.RunId, role, subject))
            {
                _logger.LogWarning("{Door} return of run {RunId}: subject {Subject}'s {Role} output is not at the harness's id",
                    _label, context.RunId, subject, role);
                return new Selection([], "output_id_mismatch");
            }

            if (!context.ApprovedVersions.TryGetValue(documentId, out var approved) || string.IsNullOrWhiteSpace(approved))
            {
                return new Selection([], "output_not_approved");
            }

            try
            {
                var row = await _entities.RetrieveAsync(
                    IntakeRunStore.DocumentEntity, documentId, [IntakeRunStore.DocumentRequest, CreatedByColumn], ct).ConfigureAwait(false);
                if (row.GetAttributeValue<EntityReference>(IntakeRunStore.DocumentRequest)?.Id != context.RequestId
                    || !await IsCreatedByTheBffIdentityAsync(row, ct).ConfigureAwait(false))
                {
                    return new Selection([], "output_provenance");
                }

                var current = await ReadCurrentVersionAsync(documentId, ct).ConfigureAwait(false);
                if (!string.Equals(current, approved, StringComparison.Ordinal))
                {
                    return new Selection([], current is null ? "output_version_unreadable" : "output_version_changed");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogWarning("{Door} return of run {RunId}: output {DocumentId} could not be checked ({ExceptionType})",
                    _label, context.RunId, documentId, ex.GetType().Name);
                return new Selection([], "output_unreadable");
            }

            ids.Add(documentId);
        }

        return new Selection(ids, null);
    }

    /// <summary>
    /// Task 021c-3: every (subject, role) the release must cover, subject by subject. The subjects are 0 to
    /// <see cref="IntakeReturnContext.SubjectCount"/> - 1, the run's own subject count (task 021 review: never derived from the stored keys,
    /// so a subject with no stored output at all holds the whole run as <c>output_id_mismatch</c> instead of being missed); each subject's
    /// roles are the run's <see cref="IntakeReturnContext.ReturnDocumentRoles"/>. One subject: exactly the roles, in order, at today's keys
    /// and ids.
    /// </summary>
    private static IEnumerable<(int Subject, string Role)> ReturnSlots(IntakeReturnContext context)
    {
        var roles = context.ReturnDocumentRoles.Distinct(StringComparer.Ordinal).ToList();
        return Enumerable.Range(0, Math.Max(1, context.SubjectCount)).SelectMany(subject => roles.Select(role => (subject, role)));
    }

    private IntakeDoorReturnOutcome HoldRelease(IntakeReturnContext context, string reason)
    {
        _logger.LogWarning("{Door} return of run {RunId}: nothing released ({ReasonCode}); the run is held", _label, context.RunId, reason);
        return IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnReleaseFailed, reason);
    }

    /// <summary>The output's current SPE version id (the one task 017 recorded at approval), or null when it has none.</summary>
    internal virtual async Task<string?> ReadCurrentVersionAsync(Guid documentId, CancellationToken ct)
    {
        var location = await _store.ReadDocumentLocationAsync(documentId, ct).ConfigureAwait(false);
        return location is { } at ? await _files.GetCurrentVersionIdAsync(at.DriveId, at.ItemId, ct).ConfigureAwait(false) : null;
    }

    /// <summary>The harness's provenance: the row was created by the BFF identity.</summary>
    internal virtual Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) =>
        _containers.IsRowCreatedByTheBffIdentityAsync(row, ct);
}
