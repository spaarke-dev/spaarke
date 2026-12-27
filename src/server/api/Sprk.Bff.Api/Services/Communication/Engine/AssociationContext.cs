using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication.Engine;

/// <summary>
/// Ambient context passed to each <see cref="IAssociationRung"/> alongside the normalized envelope.
/// Carries channel/mailbox/caller context that is NOT part of the message itself, so rungs stay pure
/// over the envelope while still seeing authoritative caller signals (e.g. an outbound send request's
/// regarding, or the add-in save-pane selection).
/// </summary>
public sealed record AssociationContext
{
    /// <summary>
    /// The communication account (shared mailbox) the message was received on, when known. Currently
    /// unused by the deterministic rungs (the inbound path has no mailbox-context fallback rung);
    /// available for future direction/mailbox-aware rungs.
    /// </summary>
    public CommunicationAccount? Account { get; init; }

    /// <summary>
    /// Caller-supplied regarding associations (rung 0, highest determinism): the authoritative
    /// entities the caller explicitly linked — the outbound send request's <c>Associations</c>, or the
    /// Outlook add-in save-pane selection. Empty on the plain inbound path (no caller signal).
    /// </summary>
    public IReadOnlyList<CommunicationAssociation> CallerSuppliedRegarding { get; init; } =
        Array.Empty<CommunicationAssociation>();

    /// <summary>
    /// Optional opaque tenant key for the ADR-018 per-tenant auto-file kill-switch (task 015). Null on
    /// single-org deployments (the global <c>Communication:AutoFile</c> flag applies). A multi-tenant
    /// deployment sets this so <see cref="AutoFileGate"/> can resolve a per-tenant override.
    /// </summary>
    public string? TenantKey { get; init; }

    /// <summary>
    /// spaarkeai-word-add-in-r1 task 167: leave rung 5 (AI classification) out of this evaluation; the caller has
    /// <see cref="IncomingAssociationResolver.AddDeferredClassificationAsync"/> add its labels afterwards. Rung 5 names no record,
    /// so the filing decision is the same either way. Rung 4 (semantic match) proposes records and always runs. False: every
    /// caller but the Outlook save.
    /// </summary>
    public bool DeferClassification { get; init; }

    /// <summary>
    /// Told by a rung that its matches are not all there are (intake-pipeline-r1 task 040): a lookup of its own failed, a cap left something
    /// out, or a record it found cannot be proposed. The rung's answer does not change; the trail then says
    /// <see cref="AssociationProvenance.Incomplete"/>.
    /// Set by the engine.
    /// </summary>
    public Action? ReportFailedLookup { get; init; }
}
