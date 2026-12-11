namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>
/// The body of a successful <c>POST /api/rules/releases</c> (an OUTBOUND record: it lives outside <c>Api/**</c>, so the inbound-body guard
/// does not mistake it for a request body). Ids and the hash only.
/// </summary>
/// <param name="Status"><c>applied</c> (200), <c>alreadyApplied</c> (200, nothing written) or <c>pendingScan</c> (202: stored, not applied until the malware scan finishes; post the same bundle again).</param>
/// <param name="ReleaseId">The release id.</param>
/// <param name="VersionLabel">The human version label.</param>
/// <param name="ContentHash">The canonical bundle hash.</param>
/// <param name="RuleSetId">The release's <c>sprk_ruleset</c> row.</param>
/// <param name="BundleFileId">The stored bundle's <c>sprk_storedfile</c> row.</param>
/// <param name="AppliedOn">When the release became the applied one (UTC); null while <c>pendingScan</c>.</param>
/// <param name="HandlerFailures">How many after-apply handlers failed (the release is applied regardless; post the same bundle again to retry them).</param>
public sealed record ReleaseImportResponse(
    string Status, string? ReleaseId, string? VersionLabel, string? ContentHash, Guid? RuleSetId, Guid? BundleFileId, DateTime? AppliedOn, int HandlerFailures);

/// <summary>The body of <c>GET /api/rules/releases/current</c> (an OUTBOUND record): the applied release's manifest row.</summary>
public sealed record AppliedReleaseResponse(
    Guid RuleSetId, string ReleaseId, string? VersionLabel, string ContentHash, string? SchemaVersion, DateTime AppliedOn, Guid? AppliedBy, DateTime? EffectiveFrom);
