using System.Collections.Concurrent;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Fields;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The rows one delivery of a rules run met and did not use because they are not verified (spaarke-rules-engine-r1 task 405h, slice 5).
/// <see cref="EngineRowSeal.LogRefused"/> notes each row here, and <see cref="RunRecorder"/> puts the count in the run's result
/// (<see cref="RulesRunState.RefusedRows"/>, <see cref="ExecutorCodes.SealRefused"/>) with every write of the run.
/// </summary>
/// <remarks>
/// <para><b>Once.</b> A row counts once in a run, however often and by whichever check it is met, and one check logs it once. A delivery that takes the run up
/// again adds only rows the run does not have yet.</para>
/// <para><b>The rule for secure rows</b> (uac-r2 K3, F4-1). A row is counted only after <see cref="UpdateFieldHandler.HeldSecureAsync"/> answered that it is
/// an ordinary one, and is not in the result otherwise. When the answer cannot be read, the row is not counted; the next write of the run asks again.</para>
/// <para><b>Outside a run</b> (a close, a confirmation, a sweep, a recalculation) nothing is collected: those have an answer or a count of their own.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the log event, and the run's diagnostics, which hold what a plan could not decide.
/// (2) Extension: the rows are met by the creator, the writer, the open-block reader, the period guard and others, each with its own result; the one thing they
/// share is the log call, which this extends. A diagnostic can be cut by the cap, and would need each of those results to carry the row. (3) Cost of doing
/// nothing: a run's result does not say that rows were left out, and only the log does.</para>
/// </remarks>
internal sealed class EngineSealRefusals : IDisposable
{
    private static readonly AsyncLocal<EngineSealRefusals?> Current = new();

    private readonly Func<Guid, CancellationToken, Task<HeldSecureAnswer>> _heldSecure;
    private readonly ConcurrentDictionary<(Guid EventId, string Path), bool> _logged = new();
    private readonly ConcurrentDictionary<Guid, bool?> _rows = new();
    private readonly EngineSealRefusals? _outer;

    private EngineSealRefusals(Func<Guid, CancellationToken, Task<HeldSecureAnswer>> heldSecure, EngineSealRefusals? outer) =>
        (_heldSecure, _outer) = (heldSecure, outer);

    /// <summary>Collects from here until the result is disposed, for the calling flow only.</summary>
    /// <param name="heldSecure"><see cref="UpdateFieldHandler.HeldSecureAsync"/>. Asked only when a row was refused.</param>
    internal static EngineSealRefusals Begin(Func<Guid, CancellationToken, Task<HeldSecureAnswer>> heldSecure)
    {
        ArgumentNullException.ThrowIfNull(heldSecure);
        return Current.Value = new EngineSealRefusals(heldSecure, Current.Value);
    }

    /// <summary>Notes a refused row. False when the same check has logged this row in this delivery already.</summary>
    internal static bool Met(Guid eventId, string path)
    {
        if (Current.Value is not { } here)
            return true;
        here._rows.TryAdd(eventId, null);
        return here._logged.TryAdd((eventId, path), true);
    }

    /// <summary>Puts the rows met so far in <paramref name="state"/>. Asked before every write of a run; asking again changes nothing.</summary>
    internal static async Task CountAsync(RulesRunState state, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(logger);
        if (Current.Value is not { } here)
            return;

        try
        {
            foreach (var row in here._rows.Where(r => r.Value is null).Select(r => r.Key).Order().ToList())
                here._rows[row] = (await here._heldSecure(row, ct).ConfigureAwait(false)).Reason is null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // The run's own result comes first: what is not known is left out of the count, and says nothing about a row.
            logger.LogWarning("[RULES-SEAL] run {RunId}: the count of {Code} is not complete ({ExceptionType}).", state.RunId, ExecutorCodes.SealRefused, ex.GetType().Name);
        }

        state.RefusedRows = RunRefusedRows.Of(state.RefusedRows, here._rows.Where(r => r.Value == true).Select(r => r.Key));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (ReferenceEquals(Current.Value, this))
            Current.Value = _outer;
    }
}
