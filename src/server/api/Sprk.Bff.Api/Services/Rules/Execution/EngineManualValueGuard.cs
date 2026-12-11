using Microsoft.Xrm.Sdk;

namespace Sprk.Bff.Api.Services.Rules.Execution;

/// <summary>
/// The manual-value hook of the engine route (spaarke-rules-engine-r1 task 305; FR-17, FR-26: a value a person set is never silently
/// overwritten, and that cannot be turned off). <see cref="EngineEventWriter"/> asks it for every field it is about to change on an existing
/// row; a <see cref="EngineFieldDecisionKind.Hold"/> leaves the field unwritten and reports it, so the caller writes a held change instead.
/// Task 404 implements the provenance-based decision (trust order U-05, <c>sprk_fieldprovenance</c>) and registers it.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> (1) Existing: no held-change or field-provenance decision exists in the BFF
/// (<c>notes/block-id-and-field-writes.md</c> section 5). (2) Extension: the decision depends on the trust order the owner has not set (U-05)
/// and on provenance task 404 builds, so the writer takes it as a seam rather than hard-coding a rule 404 would have to replace.
/// (3) Cost of doing nothing: the engine writer would either overwrite a person's value (FR-17 breach) or carry 404's rule twice.
/// </remarks>
internal interface IEngineManualValueGuard
{
    /// <summary>Whether the engine may write <see cref="EngineFieldWrite.ProposedValue"/> over the stored value. Never writes.</summary>
    Task<EngineFieldDecision> DecideAsync(EngineFieldWrite write, CancellationToken ct);
}

/// <summary>One field the engine route is about to change on a stored row.</summary>
/// <param name="EventId">The event.</param>
/// <param name="Column">The column (lower case).</param>
/// <param name="CurrentValue">The stored value as read (null when empty).</param>
/// <param name="ProposedValue">The value the engine would write.</param>
/// <param name="StoredRow">The row as the writer read it (its stamps and <c>sprk_fieldprovenance</c>), for the provenance decision.</param>
/// <param name="Route">The engine run asking.</param>
internal sealed record EngineFieldWrite(
    Guid EventId, string Column, object? CurrentValue, object? ProposedValue, Entity StoredRow, EngineRunRoute Route);

/// <summary>What the guard decided for one field.</summary>
internal enum EngineFieldDecisionKind
{
    /// <summary>The engine may write the field.</summary>
    Write,

    /// <summary>The stored value may be a person's: not written; the caller records a held change.</summary>
    Hold,
}

/// <summary>The guard's answer and, for a hold, a reason code (ids and codes only, never values: ADR-015).</summary>
internal sealed record EngineFieldDecision(EngineFieldDecisionKind Kind, string? ReasonCode = null)
{
    internal static readonly EngineFieldDecision Write = new(EngineFieldDecisionKind.Write);

    internal static EngineFieldDecision Hold(string reasonCode) => new(EngineFieldDecisionKind.Hold, reasonCode);
}

/// <summary>
/// The default until task 404 registers its own: fail closed. The engine writes a field only when it is empty or already holds the value;
/// any other stored value is held, because without provenance it may be a person's.
/// </summary>
internal sealed class FailClosedManualValueGuard : IEngineManualValueGuard
{
    /// <summary>The hold reason: the stored value's writer cannot be determined yet.</summary>
    internal const string ProvenanceUnknownCode = "engine_write.provenance_unknown";

    internal static readonly FailClosedManualValueGuard Instance = new();

    public Task<EngineFieldDecision> DecideAsync(EngineFieldWrite write, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(write);
        return Task.FromResult(write.CurrentValue is null || Equals(write.CurrentValue, write.ProposedValue)
            ? EngineFieldDecision.Write
            : EngineFieldDecision.Hold(ProvenanceUnknownCode));
    }
}
