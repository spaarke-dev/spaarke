using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the seal of a Task that this application created says.</summary>
internal enum RenewalSealState
{
    /// <summary>The seal cannot be asked now. Nothing is concluded about the Task, and the read is repeated.</summary>
    NotAvailable = 0,

    /// <summary>The seal is there and matches.</summary>
    Verified,

    /// <summary>The seal is there and does not match.</summary>
    Mismatch,

    /// <summary>No seal, and the Task was created before the recorded start of sealing.</summary>
    MadeBeforeSeal,

    /// <summary>No seal on a newer Task, or no valid start of sealing is recorded.</summary>
    HasNoSeal,
}

/// <summary>The answer about one row.</summary>
/// <param name="AppCreated">This application created the row for nobody. False: a look-alike, and nothing more is asked of it.</param>
/// <param name="State">What its seal says; null for a row this application did not create.</param>
/// <param name="Verified">The verified row; set only with <see cref="RenewalSealState.Verified"/>.</param>
internal readonly record struct RenewalSealAnswer(bool AppCreated, RenewalSealState? State, VerifiedEngineRow? Verified = null)
{
    /// <summary>The state as the comparison takes it; null for a look-alike.</summary>
    /// <exception cref="InvalidOperationException">The seal could not be asked: such a Task is never compared.</exception>
    internal RenewalTaskSeal? ForComparison => State switch
    {
        null => null,
        RenewalSealState.Verified => RenewalTaskSeal.Verified,
        RenewalSealState.Mismatch => RenewalTaskSeal.Mismatch,
        RenewalSealState.MadeBeforeSeal => RenewalTaskSeal.MadeBeforeSeal,
        RenewalSealState.HasNoSeal => RenewalTaskSeal.HasNoSeal,
        _ => throw new InvalidOperationException("The seal of the Task could not be asked."),
    };
}

/// <summary>
/// spaarke-rules-engine-r1 task 405l: the one place where the renewal check asks about the seal of an engine Task, for one tick. The answers are
/// <see cref="EngineRowSeal"/>'s and the start of sealing is <see cref="EngineSealStart"/>'s; it decides nothing itself.
/// </summary>
/// <remarks>
/// <para>The start of sealing is read once, when the tick begins. One that cannot be read names no Task without a seal: the answer is
/// <see cref="RenewalSealState.NotAvailable"/>. A Task that has a seal is judged without it. With no valid start recorded, no Task is older than it.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <see cref="EngineRowSeal.Verify"/> and <see cref="EngineRowSeal.MissingSealKind"/>, both
/// called here. (2) Extension: the first grants trust to a write and the second only names a refusal, so neither gives the check's one answer. (3) Cost of doing nothing:
/// every read of the check would put the two together itself.</para>
/// <para><b>Enforced by</b> <c>RenewalTaskSealSeamGuardTests</c>: every event read of this folder selects <see cref="Columns"/>, and no other type of it asks the seal.</para>
/// </remarks>
internal sealed class RenewalTaskSealCheck
{
    private readonly Guid _app;
    private readonly EngineSealStart? _start;

    private RenewalTaskSealCheck(Guid app, EngineSealStart? start) => (_app, _start) = (app, start);

    /// <summary>What a read of a Task selects: all that the seal covers, who created and changed it, how it ended, its dates and its version.</summary>
    internal static readonly IReadOnlyList<string> Columns = EngineRowSeal.With([.. new ColumnSet(
        RunRecorder.ModifiedByColumn, RunRecorder.ModifiedOnBehalfByColumn, RunRecorder.VersionNumberColumn,
        EventStateColumns.StatusCode, EventStateColumns.StateCode, EventStateColumns.DueDate, EngineEventColumns.CompletionOutcome,
        EngineEventColumns.FieldProvenance, EngineEventColumns.RunId, EngineRowSeal.CreatedOnColumn, EngineRowSeal.OverriddenCreatedOnColumn).Columns]);

    /// <summary>Whether the start of sealing could be read for this tick. When not, a Task without a seal is <see cref="RenewalSealState.NotAvailable"/>.</summary>
    internal bool StartIsKnown => _start is not null;

    /// <summary>The recorded start of sealing; null when it could not be read, and when no valid one is recorded.</summary>
    internal DateTimeOffset? StartedOn => _start?.StartedOn;

    /// <summary>The check for one tick: reads the start of sealing, once. A read that faults is logged there and kept as "not known".</summary>
    /// <param name="dataverse">Reads as the application.</param>
    /// <param name="identity">The tick's answer about this application's identity; only "not changed" is accepted.</param>
    /// <param name="logger">The caller's log.</param>
    /// <param name="ct">The caller's cancellation, which is thrown.</param>
    internal static async Task<RenewalTaskSealCheck> ForTickAsync(
        IGenericEntityService dataverse, RenewalIdentityAnswer identity, ILogger logger, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(identity);
        var app = identity.Confirmed();
        try
        {
            return new RenewalTaskSealCheck(app, await EngineSealStart.ReadAsync(dataverse, logger, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new RenewalTaskSealCheck(app, null);
        }
    }

    /// <summary>What <paramref name="row"/>, read with <see cref="Columns"/>, is. Pure.</summary>
    internal RenewalSealAnswer Ask(Entity row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (EngineRowSeal.Verify(row, _app).Verified is { } verified)
            return new RenewalSealAnswer(AppCreated: true, RenewalSealState.Verified, verified);
        if (!EngineTaskRow.IsAppCreated(row, _app))
            return new RenewalSealAnswer(AppCreated: false, null);
        if (EngineRowSeal.HasSeal(row))
            return new RenewalSealAnswer(AppCreated: true, RenewalSealState.Mismatch);
        if (_start is null)
            return new RenewalSealAnswer(AppCreated: true, RenewalSealState.NotAvailable);
        return new RenewalSealAnswer(AppCreated: true, EngineRowSeal.MissingSealKind(row, _start) switch
        {
            EngineRowSeal.MadeBeforeSeal => RenewalSealState.MadeBeforeSeal,
            _ => RenewalSealState.HasNoSeal,
        });
    }
}
