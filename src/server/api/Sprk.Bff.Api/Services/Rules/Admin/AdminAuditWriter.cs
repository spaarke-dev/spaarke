namespace Sprk.Bff.Api.Services.Rules.Admin;

/// <summary>The event ids of the docketing settings audit (the rules admin range is 50560-50569).</summary>
public static class RulesAdminEvents
{
    /// <summary>Information (audit): version 1 of the settings was seeded from the default settings.</summary>
    public static readonly EventId SettingsSeeded = new(50560, nameof(SettingsSeeded));

    /// <summary>Information (audit): a settings proposal (a version not in force) was saved.</summary>
    public static readonly EventId SettingsProposed = new(50561, nameof(SettingsProposed));

    /// <summary>Information (audit): a settings proposal was put in force.</summary>
    public static readonly EventId SettingsApplied = new(50562, nameof(SettingsApplied));
}

/// <summary>
/// The audit entry of every docketing settings change (spaarke-rules-engine-r1 task 418, FR-26: "every change is audited"): one structured
/// event per change, naming who did it (the caller's systemuser and Entra object id), what (the policy, the version and its number, the
/// version it replaced, the impact preview it was applied with) and when. Ids and numbers only, never the settings body (ADR-015).
/// </summary>
/// <remarks>
/// <para>The durable record of WHAT changed is the immutable version row itself: each change is a new <c>sprk_policyversion</c> with its
/// body, <c>sprk_authoredby</c> (the person) and <c>sprk_inforcefrom</c> / <c>sprk_inforceto</c> (when it was in force), as the Ontology
/// change history reads its versions. This event adds who applied it and with which preview, which the version row does not hold.</para>
/// <para>§11: (1) Existing: the AI audit log (<c>Services/Ai/Audit</c>, Cosmos, AI turns only) and the version rows. (2) Extension: the AI
/// audit's entry shape is an AI turn's; a new table for one event per settings change is not justified. (3) Cost of doing nothing: an
/// apply leaves no record of who applied it or with which preview (FR-26).</para>
/// </remarks>
public sealed class AdminAuditWriter
{
    private readonly ILogger<AdminAuditWriter> _logger;

    public AdminAuditWriter(ILogger<AdminAuditWriter> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Version 1 was seeded from the default settings.</summary>
    public void Seeded(Guid policyId, Guid versionId, Guid actingSystemUserId, Guid? actingObjectId) =>
        _logger.LogInformation(RulesAdminEvents.SettingsSeeded,
            "[RULES-ADMIN-AUDIT] settings seeded: policy {PolicyId} version {VersionId} (1) by systemuser {SystemUserId} (oid {ObjectId})",
            policyId, versionId, actingSystemUserId, actingObjectId);

    /// <summary>A proposal was saved (not in force).</summary>
    public void Proposed(Guid policyId, Guid versionId, int versionNumber, Guid basedOnVersionId, bool previewRequired, Guid actingSystemUserId, Guid? actingObjectId) =>
        _logger.LogInformation(RulesAdminEvents.SettingsProposed,
            "[RULES-ADMIN-AUDIT] settings proposed: policy {PolicyId} version {VersionId} ({VersionNumber}) based on {BasedOnVersionId}, preview required {PreviewRequired}, by systemuser {SystemUserId} (oid {ObjectId})",
            policyId, versionId, versionNumber, basedOnVersionId, previewRequired, actingSystemUserId, actingObjectId);

    /// <summary>A proposal was put in force.</summary>
    public void Applied(Guid policyId, Guid versionId, int versionNumber, Guid replacedVersionId, Guid? previewId, Guid actingSystemUserId, Guid? actingObjectId) =>
        _logger.LogInformation(RulesAdminEvents.SettingsApplied,
            "[RULES-ADMIN-AUDIT] settings applied: policy {PolicyId} version {VersionId} ({VersionNumber}) replaces {ReplacedVersionId}, preview {PreviewId}, by systemuser {SystemUserId} (oid {ObjectId})",
            policyId, versionId, versionNumber, replacedVersionId, previewId, actingSystemUserId, actingObjectId);
}
