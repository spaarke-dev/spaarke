// -----------------------------------------------------------------------------
// BffRequiredAncestor.cs
//
// P3 (uac-r2 ruling 5, 2026-12-08): one entry of the BFF artifact manifest's requiredAncestors map, as
// .github/workflows/publish-bff-artifact.yml computes it from config/bff-required-ancestors.json
// (git merge-base --is-ancestor <Sha> <the build's commit>). H9 saves the map in InterStepState
// (BffRequiredAncestors); H11c reads the "placement-job-3786" entry.
// -----------------------------------------------------------------------------

using System.Text.Json.Serialization;

namespace Sprk.Provisioning.ControlPlane.Models;

/// <summary>One named commit the deployed BFF build must contain, and whether CI found it an ancestor of the build's commit.</summary>
/// <param name="Sha">The required commit (full 40-character id), as the manifest carries it.</param>
/// <param name="IsAncestor">True only when CI's <c>git merge-base --is-ancestor</c> answered yes (an error fails the publish).</param>
public sealed record BffRequiredAncestor(
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("isAncestor")] bool IsAncestor);
