using Spaarke.Rules.Bundles;
namespace Sprk.Bff.Api.Services.Rules.Store;

/// <summary>What a handler is told when a rules release has been imported and applied (or was already applied and is imported again).</summary>
/// <param name="RuleSetId">The release's <c>sprk_ruleset</c> row (<c>ReleaseManifestRow.RuleSetIdFor</c>).</param>
/// <param name="ReleaseId">The release id (<c>docketing/us/2027.Q1.1</c>).</param>
/// <param name="VersionLabel">The human version label.</param>
/// <param name="ContentHash">The canonical bundle hash, <c>sha256:</c> and 64 lower-case hex digits.</param>
/// <param name="Content">The release's loaded content (the bundle was loaded once to validate it: nothing re-reads it).</param>
public sealed record ReleaseImportedContext(Guid RuleSetId, string ReleaseId, string VersionLabel, string ContentHash, ReleaseBundleContent Content);

/// <summary>
/// The seam by which later rules tasks act on an applied release without editing the importer or <c>RulesModule.Store.cs</c>
/// (task 210 notes; task 301 syncs the catalog into the policy store through it). Register an implementation in the area's own
/// <c>RulesModule.{Area}.cs</c>; every registered handler runs after each successful import.
/// </summary>
/// <remarks>
/// <para>A handler MUST be idempotent: it also runs when a release that is already applied is imported again (a handler that failed the
/// first time is thereby retried by the same request), and two handlers run in registration order with no order guarantee between areas.
/// A handler that throws does not undo the apply (the release is already the applied one): the importer logs the fault by release id
/// and counts it in the result's <c>HandlerFailures</c>, so the administrator re-posts the same bundle.</para>
/// <para>Component justification (CLAUDE.md section 11). (1) Existing: none (no import event exists in the BFF). (2) Extension: a
/// call to the catalog sync from the importer would make the store depend on a later area. (3) Cost of doing nothing: task 301 edits
/// the importer's file and <c>RulesModule.Store.cs</c>, the hotspot the skeleton exists to avoid.</para>
/// </remarks>
public interface IReleaseImportedHandler
{
    Task HandleAsync(ReleaseImportedContext context, CancellationToken ct);
}
