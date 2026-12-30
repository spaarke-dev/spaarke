// -----------------------------------------------------------------------------
// GateState.cs
//
// Gate state enum + per-gate state-transition entry for ProvisioningRun.gateStates.
//
// DESIGN REF:
//   - projects/customer-provisioning-orchestration-r1/design.md §6.2 field `gateStates`:
//       object of { [gateId]: { status: "Pending" | "Verified" | "Cleared",
//                               verifiedAt, verifierHandler, evidence: {...} } }
//   - Evidence is gate-specific (Graph query result for admin-consent, Dataverse
//     query result for app-user, etc.) — modeled as JsonElement to keep the shape
//     open while remaining strongly typed at the entry boundary.
// -----------------------------------------------------------------------------

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sprk.Provisioning.ControlPlane.Models;

/// <summary>
/// Lifecycle state of a single provisioning gate. Serialized as the enum name
/// verbatim (e.g. "Pending", "Verified", "Cleared") per design.md §6.2.
/// </summary>
/// <remarks>
/// DUAL-ATTRIBUTED (2026-08-19, task 106 / DS-5 §C4.5): the Cosmos SDK's
/// default serializer is Newtonsoft-based (CosmosModule.cs registers no
/// custom STJ <c>CosmosSerializer</c>), so the STJ
/// <see cref="JsonStringEnumConverter"/> below is silently ignored on the
/// actual write path. The Newtonsoft <c>StringEnumConverter</c> attribute is
/// the load-bearing one at runtime; the STJ attribute is kept defensively
/// (matches the already-landed #20 dual-attribute precedent + the identical
/// fix applied to <see cref="Models.RunStatus"/> / <see cref="Models.QuarantineState"/>).
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter))]
[Newtonsoft.Json.JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
public enum GateState
{
    /// <summary>
    /// Gate exists but has not yet been verified. Default on first write.
    /// </summary>
    Pending,

    /// <summary>
    /// Gate was verified successfully by a handler; evidence recorded.
    /// </summary>
    Verified,

    /// <summary>
    /// Gate was explicitly cleared (e.g. operator override, no-longer-required,
    /// or advanced past by state-machine transition).
    /// </summary>
    Cleared,
}

/// <summary>
/// Single-gate entry stored inside <see cref="ProvisioningRun.GateStates"/> keyed
/// by <c>gateId</c> (the handler-authored gate identifier such as
/// <c>admin-consent</c>, <c>app-user-created</c>, <c>spe-consent</c>).
/// </summary>
public sealed class GateEntry
{
    /// <summary>Current lifecycle state of this gate.</summary>
    [JsonPropertyName("status")]
    public GateState Status { get; set; } = GateState.Pending;

    /// <summary>
    /// UTC timestamp at which the gate transitioned to <see cref="GateState.Verified"/>
    /// or <see cref="GateState.Cleared"/>. Null while <see cref="GateState.Pending"/>.
    /// </summary>
    [JsonPropertyName("verifiedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? VerifiedAt { get; set; }

    /// <summary>
    /// Handler identifier (e.g. <c>H3</c>, <c>H0.5</c>) that transitioned this
    /// gate — the "verifier". Null until first transition.
    /// </summary>
    [JsonPropertyName("verifierHandler")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VerifierHandler { get; set; }

    /// <summary>
    /// Gate-specific evidence payload (Graph query result for admin-consent,
    /// Dataverse query result for app-user-created, etc.). Kept as an open JSON
    /// document so gate shapes can evolve without a POCO change per gate.
    /// </summary>
    /// <remarks>
    /// The Newtonsoft converter is LOAD-BEARING (unified-access-control-r2 task 165, owner round 49 item 2): the Cosmos
    /// SDK's default serializer is Newtonsoft-based and, without it, persisted every <see cref="JsonElement"/> as
    /// <c>{"valueKind":1}</c> — the evidence was lost and a run read back from Cosmos could not be serialized by
    /// <c>GET /api/runs/{id}</c>. Evidence is an operator record; no handler resumes from it (H8's resume record is the
    /// typed <see cref="InterStepState.SpeContainerCreation"/>).
    /// </remarks>
    [JsonPropertyName("evidence")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonConverter(typeof(NewtonsoftJsonElementConverter))]
    public JsonElement? Evidence { get; set; }

    /// <summary>
    /// Set ONLY on a handler-failure marker (written by <see cref="ProvisioningRun.RecordFailureGate"/>): the id of the
    /// handler whose failure this entry records. A real operator/manual gate (admin-consent, B2B consent, plan approval,
    /// the T6 / upgrade-compat gates ...) never carries it. When that handler later succeeds,
    /// <see cref="ProvisioningRun.MarkPhaseSucceeded"/> moves every still-Pending marker with this id to
    /// <see cref="GateState.Cleared"/> (ISS-035), so a recovered run does not keep showing failures as owed.
    /// Null on every other gate and on runs persisted before ISS-035 (those markers are left as they were).
    /// </summary>
    [JsonPropertyName("failureOfHandler")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureOfHandler { get; set; }

    /// <summary>
    /// UTC time an operator last advanced THIS gate (<c>POST /api/runs/{id}/gates/{gateId}/advance</c>, set by
    /// <c>RunControlService.AdvanceGateAsync</c> while the gate is <see cref="GateState.Pending"/>). A handler that writes
    /// the gate Pending again writes a new entry, so the mark never outlives the gate it was given for. Most gates ignore
    /// it (their verifier re-checks its own condition); a gate whose approval IS the operator's advance reads it — H11b's
    /// <c>h11b-other-tenant-guests-review</c> — because a re-dispatch of the verifier alone (a crash recovery, or the
    /// advance of a different gate) is not that approval. Null until advanced.
    /// </summary>
    [JsonPropertyName("advanceRequestedAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? AdvanceRequestedAt { get; set; }
}
