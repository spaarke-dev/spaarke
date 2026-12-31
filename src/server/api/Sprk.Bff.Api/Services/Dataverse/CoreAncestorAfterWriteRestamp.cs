namespace Sprk.Bff.Api.Services.Dataverse;

/// <summary>
/// The ONE app-only step the user-OBO AI update tool (<c>dataverse.update_record</c>,
/// <c>DataverseUpdateRecordHandler</c>) may take: after the caller's own update succeeded, re-stamp the core-ancestor
/// copies that update moved (unified-access-control-r2 task 156; owner decisions round 8 item 1, CLAUDE.md §6.5 path B).
/// </summary>
/// <remarks>
/// <para><b>Why it exists.</b> The tool's spec rule is "User-OBO ONLY": the caller's update runs under the caller's own
/// token so Dataverse authorizes it. The core-ancestor stamp is a SERVER-owned invariant written app-only (ADR-002 WP-1),
/// and AC1 of task 156 requires every BFF re-file path to re-stamp the children IN THE SAME OPERATION. The owner amended
/// the rule for this one helper only (round 8 item 1, the same reasoning as round 7 item 3 for the two AI create tools):
/// the update stays the user's; the re-stamp runs inline, here.</para>
/// <para><b>Narrow by construction.</b> This type's only public member is <see cref="AfterWriteAsync"/>, and
/// <see cref="RestampAfterCreateAsync"/> is that same call with a time limit and a log line. It holds the restamper
/// and the clock of that time limit, nothing else: no <see cref="IServiceProvider"/> (so nothing can be resolved through it), no Dataverse client
/// exposed, no entry point onto an arbitrary child or intermediate (<see cref="CoreAncestorRestamper.RestampChildAsync"/>
/// and <see cref="CoreAncestorRestamper.RestampChildrenOfAsync"/> stay out of the tool's reach). It writes ONLY the stamp
/// columns, and only values derived from the data (the source's current root) — never a value from the caller, the
/// owner or a direct, user-chosen link. The worst a caller could do with it is make a stamp correct.</para>
/// <para><b>Runs to completion once the caller's record is written.</b> It takes no cancellation token, like every
/// other after-write call site (the document PUT, the field-mapping push, the playbook update node; associate-record and
/// the event PUT were deleted by tasks 164 and 159): an update that landed must not be reported as cancelled with its children half re-stamped. A child that
/// fails is in the report and the log, never thrown; the reconciliation job repairs it, unless its table is held back there.</para>
/// <para><b>After a create (#4948).</b> A row created directly runs the same after-create step: the writers that do not create through
/// <c>RecordCreationService</c> await <see cref="RestampAfterCreateAsync"/> after their create (or commit), with the columns they wrote. The time
/// limit, the catch and the log are here, once, so the create's result never changes. Enforced by: <c>DirectCreateRestampGuardTests</c>.</para>
/// <para><b>ADR-010.</b> A concrete class, not an interface: the narrowness is its single public member, and there is
/// one implementation. Registered beside the restamper (<c>AddCoreAncestorResolver</c>), unconditionally, so every
/// composition that has the tool framework has it too (CLAUDE.md §10 F.1; ADR-032: no flag, no Null-Object).</para>
/// </remarks>
public sealed class CoreAncestorAfterWriteRestamp
{
    /// <summary>#4948: how long a writer waits for the step after a create of its own, as a whole and not per Dataverse call. Past it the writer
    /// goes on, and the step finishes by itself.</summary>
    internal static readonly TimeSpan AfterCreateTimeLimit = TimeSpan.FromSeconds(2);

    private readonly CoreAncestorRestamper _restamper;
    private readonly TimeProvider _time;

    /// <param name="time">The clock <see cref="AfterCreateTimeLimit"/> runs on; the system clock when not given.</param>
    public CoreAncestorAfterWriteRestamp(CoreAncestorRestamper restamper, TimeProvider? time = null)
    {
        _restamper = restamper ?? throw new ArgumentNullException(nameof(restamper));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Re-stamp what the caller's write of <paramref name="writtenColumns"/> to <paramref name="entityLogicalName"/>
    /// <paramref name="recordId"/> moved: the record's own copy when it changed what the record is filed under, and the
    /// copies of every record filed under it when it changed the record's root. Reads and writes nothing for a write that
    /// can move no stamp.
    /// </summary>
    public Task<RestampReport> AfterWriteAsync(
        string entityLogicalName, Guid recordId, IReadOnlyCollection<string> writtenColumns) =>
        _restamper.AfterWriteAsync(entityLogicalName, recordId, writtenColumns, CancellationToken.None);

    /// <summary>
    /// #4948: THE after-create step of a writer that creates its row directly: <see cref="AfterWriteAsync"/> for the row just created, awaited for
    /// at most <see cref="AfterCreateTimeLimit"/>. It takes no caller token and never throws: the row is committed, so the step's outcome never
    /// changes the create's result or id. What does not finish is one Warning in the caller's own log, with ids, counts and the exception's type,
    /// never its message; a fault after the time limit is one more.
    /// </summary>
    /// <param name="writtenColumns">The columns the create wrote.</param>
    /// <param name="logger">The calling writer's logger: the lines keep its category.</param>
    /// <param name="rowName">What the writer calls the row in its log, e.g. "Signal".</param>
    /// <param name="correlationId">The request's correlation id, where the writer logs one.</param>
    internal async Task RestampAfterCreateAsync(
        string entityLogicalName, Guid recordId, IReadOnlyCollection<string> writtenColumns, ILogger logger, string rowName,
        string? correlationId = null)
    {
        var step = AfterWriteAsync(entityLogicalName, recordId, writtenColumns);
        try
        {
            var report = await step.WaitAsync(AfterCreateTimeLimit, _time, CancellationToken.None).ConfigureAwait(false);
            if (!report.Complete)
            {
                logger.LogWarning(
                    "{RowName} {RecordId} was created; its core-ancestor stamp did not finish (failures={Failures}) | CorrelationId: {CorrelationId}",
                    rowName, recordId, report.Failures.Count, correlationId);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "{RowName} {RecordId} was created; the step for its core-ancestor stamp failed ({ExceptionType}) | CorrelationId: {CorrelationId}",
                rowName, recordId, ex.GetType().Name, correlationId);

            // A time-out that is not the step's own fault: the wait ended first, the step still runs, and nobody else awaits it.
            if (ex is TimeoutException && !ReferenceEquals(step.Exception?.InnerException, ex))
                _ = LogLateFaultAsync(step, recordId, logger, rowName, correlationId);
        }
    }

    /// <summary>Observes the step the writer no longer waits for, so its fault is logged and never reaches <c>UnobservedTaskException</c>.</summary>
    private static async Task LogLateFaultAsync(Task step, Guid recordId, ILogger logger, string rowName, string? correlationId)
    {
        try
        {
            await step.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "{RowName} {RecordId} was created; the step for its core-ancestor stamp failed after the time limit ({ExceptionType}) | CorrelationId: {CorrelationId}",
                rowName, recordId, ex.GetType().Name, correlationId);
        }
    }
}
