using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// Maps a regarding-target entity logical name to its primary display-name attribute.
/// Single source of truth (§11 reuse) shared by the denorm writer
/// (<see cref="IncomingAssociationResolver"/>, which resolves the FILED primary's
/// <c>sprk_regardingrecordname</c>), the add-in suggestion preview and the communication suggest route
/// (<see cref="SuggestionCandidateAccess"/> — which reads each candidate AS THE CALLER), and the communication
/// routes that authorize a caller-named regarding record (<c>CommunicationRecordAuthorizationFilter</c>, task 161).
/// Returns <c>null</c> for entity types with no known primary-name attribute (the caller falls back to the id).
/// <para>
/// Also the name source of <c>TaskActionCore</c>'s ADR-024 regarding pair (unified-access-control-r2 task 156, owner
/// decisions round 8 item 2), which is why <c>sprk_communication</c> is listed in <see cref="PrimaryNameField"/>: a
/// playbook or communication follow-up task is most often filed under the email it follows up. It is a NAME-ONLY entry —
/// deliberately absent from <see cref="EntitySetName"/>, which the task 161 routes use as their regarding allow-list
/// (a record thread, a template merge, an association or an ad-hoc task can name only an addressable ADR-024 target;
/// <c>RegardingFieldMap</c> does not list <c>sprk_communication</c>, so a thread "regarding" an email would be written
/// with no typed regarding lookup). <c>TaskActionCore</c> reads the name by logical name, so it needs no entity set.
/// Reconciled at the sweep integration of 156 with 161; <c>RegardingNameFieldsTests</c> pins the one exception.
/// </para>
/// </summary>
/// <remarks>
/// <para><b>Every value here is LIVE-VERIFIED</b> (spaarkedev1, read-only <c>EntityDefinitions</c> and
/// <c>Attributes</c> GETs, 2026-10-03, task 161 note §2) and pinned by <c>RegardingNameFieldsTests</c>. Task 161 found
/// and corrected two values that had been written from convention rather than metadata:</para>
/// <list type="bullet">
///   <item><c>sprk_organization</c>'s display name is <c>sprk_organizationname</c>. <c>sprk_name</c> does NOT exist on
///   that table, so every read that selected it failed with a 400 — the denorm writer recorded no name, and the
///   suggestion previews dropped every organization candidate's name.</item>
///   <item><c>sprk_analysis</c>'s entity set is <c>sprk_analysises</c>, not <c>sprk_analyses</c>. A wrong set name
///   fails as a 404, which a delegated read cannot tell apart from "the caller may not read this record" — so an
///   analysis candidate the caller WAS entitled to see was silently treated as hidden.</item>
/// </list>
/// <para>Both functions are case-SENSITIVE: callers normalize a caller-supplied type with
/// <c>ToLowerInvariant()</c> first (the regarding writers accept any case).</para>
/// </remarks>
public static class RegardingNameFields
{

    /// <summary>The <c>sprk_communication</c> column that names the regarding record's TYPE: a LOOKUP to <c>sprk_recordtype_ref</c>, not a string.</summary>
    private const string CommunicationRegardingTypeField = "sprk_regardingrecordtype";

    /// <summary>
    /// Reads <c>sprk_communication.sprk_regardingrecordtype</c> as a display LABEL for the outbox row's
    /// <c>sprk_regardingrecordtype</c> text column. Shared by the notice producers (<c>CommunicationRiActionService</c>,
    /// <c>CommunicationArrivedProducer</c>), moved here from the RI action service (#4177).
    /// </summary>
    /// <remarks>
    /// 🔴 <b>Added 2026-09-29 — do not "simplify" this back to <c>GetAttributeValue&lt;string&gt;</c>.</b> That
    /// attribute is a <b>lookup to <c>sprk_recordtype_ref</c></b>, so a <c>&lt;string&gt;</c> read throws
    /// <see cref="InvalidCastException"/> the moment it is populated — and a producer's outer swallow-and-log
    /// guard (NFR-05) turns that throw into a silent no-op (the RI action on 2026-09-29; the arrived producer, found at #4177 review).
    /// <para>
    /// Uses the reference's formatted <c>Name</c> (e.g. "Matter"), which is what the reconciliation surfaces
    /// already display via <c>sprk_regardingrecordtypename</c> — the outbox column is a display/type label, not
    /// an entity logical name. Tolerates a raw string too, so an environment that models the attribute
    /// differently degrades to the value rather than throwing. Absent/empty → <c>null</c>, which
    /// <c>OutboxService.WriteAsync</c> already accepts.
    /// </para>
    /// </remarks>
    internal static string? ReadRegardingTypeLabel(Entity communication)
    {
        ArgumentNullException.ThrowIfNull(communication);
        if (!communication.Contains(CommunicationRegardingTypeField))
        {
            return null;
        }

        return communication[CommunicationRegardingTypeField] switch
        {
            EntityReference reference => string.IsNullOrWhiteSpace(reference.Name) ? null : reference.Name,
            string text => string.IsNullOrWhiteSpace(text) ? null : text,
            _ => null,
        };
    }
    /// <summary>The primary display-name attribute for <paramref name="entityLogicalName"/>, or <c>null</c>.</summary>
    /// <remarks>
    /// Delegates to the ONE map, <see cref="RegardingRecordType.GetPrimaryNameField"/> in the shared library — the
    /// Spaarke.Dataverse analysis stager needs it too and cannot reference this class (task 097 round 9: the two copies had
    /// drifted — the shared one lacked sprk_communication and sprk_reportcard).
    /// </remarks>
    public static string? PrimaryNameField(string entityLogicalName) =>
        RegardingRecordType.GetPrimaryNameField(entityLogicalName);

    /// <summary>
    /// The OData entity-set (collection) name for <paramref name="entityLogicalName"/>, or <c>null</c>
    /// for a type this catalogue does not cover.
    /// </summary>
    /// <remarks>
    /// Added by unified-access-control-r2 task 127 (#1020), which needed to read candidate records
    /// through the DELEGATED Dataverse client — that client speaks OData, which addresses collections
    /// by entity-set name rather than by logical name.
    /// <para>
    /// Written as an explicit map rather than by pluralising the logical name, because Dataverse's
    /// pluralisation is not a simple suffix rule (<c>sprk_analysis</c> → <c>sprk_analysises</c>), and a
    /// wrong guess here fails as a 404 that would be indistinguishable from "the caller may not read
    /// this record" — silently dropping a candidate the caller was entitled to see.
    /// </para>
    /// <para>
    /// ⚠️ Keep the key set identical to <see cref="PrimaryNameField"/>'s, except the name-only entries
    /// <c>sprk_communication</c> (see the class summary) and, since spaarke-ip-module-r1 task 032, <c>sprk_ipfamily</c> and
    /// <c>sprk_ipright</c> (a task, To Do, memo or analysis filed under one takes its name from the map; the routes keep refusing
    /// them until the association-engine vocabulary <c>RegardingFieldMap</c> admits them): a type that has a display name must
    /// otherwise also be addressable, and <c>RegardingNameFieldsTests</c> pins that agreement and its exceptions.
    /// </para>
    /// </remarks>
    public static string? EntitySetName(string entityLogicalName) => entityLogicalName switch
    {
        "sprk_matter" => "sprk_matters",
        "sprk_project" => "sprk_projects",
        "sprk_invoice" => "sprk_invoices",
        "sprk_event" => "sprk_events",
        "sprk_workassignment" => "sprk_workassignments",
        "sprk_servicerequest" => "sprk_servicerequests",
        "sprk_budget" => "sprk_budgets",
        "sprk_reportcard" => "sprk_reportcards",
        "sprk_analysis" => "sprk_analysises",
        "sprk_organization" => "sprk_organizations",
        "contact" => "contacts",
        "account" => "accounts",
        _ => null,
    };
}
