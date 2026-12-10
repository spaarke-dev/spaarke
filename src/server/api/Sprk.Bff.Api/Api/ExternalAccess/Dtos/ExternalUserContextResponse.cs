namespace Sprk.Bff.Api.Api.ExternalAccess.Dtos;

/// <summary>
/// Response for GET /api/v1/external/me — the authenticated portal user's project access summary.
/// </summary>
/// <param name="ContactId">The Dataverse Contact ID for the authenticated external user.</param>
/// <param name="Email">The external user's email address from the portal token.</param>
/// <param name="Projects">List of projects the Contact has access to, with access levels.</param>
/// <param name="SystemUserId">
/// The caller's OWN Dataverse systemuserid (<see cref="Infrastructure.ExternalAccess.CallerPrincipal.SystemUserId"/>),
/// or <see langword="null"/> when the caller is not a licensed workforce systemuser (a CIAM partner or a
/// workforce contact). Never <see cref="Guid.Empty"/>. The SPA compares it with a row's
/// <c>sprk_createdbyperson</c> stamp to decide whether to offer Delete (FR-26); the server's delete check
/// (<c>ExternalDataService.IsCreatedByCaller</c>) stays the authority. It is the caller's own id only, so it
/// discloses nothing new.
/// </param>
/// <param name="Firms">
/// ebilling-r1 task 051 (additive; the fields above are unchanged). The firms the caller can submit invoices for: the
/// caller contact's CONFERRING organization memberships, id and name only, the same set the invoice submission routes
/// resolve <c>firmId</c> from. Empty when the caller belongs to no firm, and for a workforce systemuser (internal users submit
/// through the internal route). <see langword="null"/>, and then OMITTED from the JSON (<c>WhenWritingNull</c>, so ordinary /me
/// responses do not carry <c>"firms":null</c>), when it is not known: eBilling is off (the list is not read at all), or the
/// memberships or names could not be read. A reader treats an absent field as "eBilling off, not applicable, or unknown",
/// never as "no firm". Only the caller's own firms are ever listed.
/// </param>
/// <param name="WriteAccessPerRecord">
/// <see langword="true"/> for a caller whose access Dataverse decides (<c>CallerPrincipal.DataverseConfirmsWrites</c>,
/// unified-access-control-r2 task 036 fix round 1, F4). Their <see cref="Projects"/> levels then say only what they may
/// SEE (the impersonated set confers Read, so most read as ViewOnly); whether they may create under a record is decided
/// per record, as Dataverse decides it in MDA. The client then takes its create/upload controls from the record's own
/// list (<c>canCreate</c>) instead of the level. Omitted when <see langword="false"/>, so every other caller's response
/// is byte-for-byte what it was.
/// </param>
/// <param name="Records">
/// spaarke-SPA-external-access-platform-r4 task 008 (additive; uac-r2 review 2026-11-13, condition A). The matters and work
/// assignments the caller can READ, each with its display level, exactly as <see cref="Projects"/> does for projects
/// (<c>CallerPrincipal.ReadableRecordLevels</c>). The handler always sets it (an empty list when there are none); omitted only
/// when a response is built without it. Display only: a level never authorizes anything, and for a
/// <see cref="WriteAccessPerRecord"/> caller it is the READ view.
/// </param>
public record ExternalUserContextResponse(
    Guid ContactId,
    string Email,
    IReadOnlyList<ProjectAccessEntry> Projects,
    Guid? SystemUserId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ExternalFirmEntry>? Firms = null,
    [property: System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool WriteAccessPerRecord = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<RecordAccessEntry>? Records = null);

/// <summary>One firm the caller belongs to (see <see cref="ExternalUserContextResponse.Firms"/>).</summary>
/// <param name="FirmId">The Dataverse <c>sprk_organizationid</c>; the value to send as <c>firmId</c> when submitting.</param>
/// <param name="Name">The organization's display name.</param>
public record ExternalFirmEntry(Guid FirmId, string Name);

/// <summary>
/// A single project access entry in the external user context response. The action flags are those of
/// <see cref="RecordAccessEntry"/>: they authorize nothing, and the routes still enforce every check.
/// </summary>
/// <param name="ProjectId">The Dataverse Project (sprk_project) ID.</param>
/// <param name="AccessLevel">The access level string: "ViewOnly", "Collaborate", or "FullAccess".</param>
/// <param name="CanInvite">See <see cref="RecordAccessEntry.CanInvite"/>.</param>
/// <param name="CanListIssuedGrants">See <see cref="RecordAccessEntry.CanListIssuedGrants"/>.</param>
/// <param name="CanSubmitInvoice">See <see cref="RecordAccessEntry.CanSubmitInvoice"/>.</param>
/// <param name="CanRevokeIssuedGrants">See <see cref="RecordAccessEntry.CanRevokeIssuedGrants"/>.</param>
public record ProjectAccessEntry(
    Guid ProjectId,
    string AccessLevel,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanInvite = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanListIssuedGrants = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanSubmitInvoice = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanRevokeIssuedGrants = null);

/// <summary>
/// One matter or work-assignment access entry in the external user context response (task 008).
/// </summary>
/// <remarks>
/// <para><b>The action flags</b> (spaarke-SPA-external-access-platform-r4, #3576 / #3159; additive, the fields above are unchanged). Each
/// says whether the route behind one SPA action would admit THIS caller on THIS record, computed by the same decision the route's own
/// filters run (<c>ContactGrantorAuthorizationFilter.DecideGrantorAsync</c>, <c>ContactGrantorAuthorizationFilter.DecideRevokerOnRecord</c>,
/// <c>ExternalInvoiceSubmissionAuthorizationFilter.DecideSubmitCallerAsync</c>) behind the same Workforce-role ceiling
/// (<c>WorkforceRoleCeilingGate.AdmitsAsync</c>). <b>They authorize nothing</b>: they decide only what the client OFFERS, and every route
/// still enforces its own checks on every call. <see langword="null"/> — OMITTED from the JSON — when a read the decision needs faulted
/// (the caller's organization memberships or firms), or the privilege checker threw (an unexpected fault, e.g. it could not be resolved);
/// a reader treats an absent flag exactly as <see langword="false"/>.</para>
/// <para><b>The Workforce role</b> (a workforce contact only; a CIAM partner and a systemuser are not held to it). A role that is
/// unavailable — missing, ambiguous, OR one whose read failed: the checker answers that as unavailable (<c>read_failed</c>) rather than
/// throwing, and <c>AdmitsAsync</c> cannot tell the cases apart — makes every flag the ceiling holds <see langword="false"/>, never
/// omitted. The route answers 403 in the same case. <b>So a failed role read is <see langword="false"/>, not omitted</b>: an accepted
/// deviation from "omit on a read fault" (uac-r2 review of #3630, condition 4), because <c>AdmitsAsync</c> keeps its signature. The
/// SPA shows the same thing either way (the action is hidden, and the route would answer 403).</para>
/// </remarks>
/// <param name="RecordType">The wire root token: <c>"matter"</c> or <c>"workassignment"</c> (the tokens the grant routes accept).</param>
/// <param name="RecordId">The Dataverse record id.</param>
/// <param name="AccessLevel">The display level string, as for projects: "ViewOnly", "Collaborate" or "FullAccess".</param>
/// <param name="CanInvite">
/// <c>POST /contact-grants</c> for this record would pass its checks: the caller is a contact principal (a systemuser, even with a
/// linked contact, is <see langword="false"/>), holds Collaborate or Full Access, belongs to a conferring organization, and — a
/// workforce contact — its role holds the route's ceiling. Authorizes nothing; the route re-checks.
/// </param>
/// <param name="CanListIssuedGrants">
/// <c>GET /contact-grants</c> for this record would pass its checks (as <paramref name="CanInvite"/>, without the organization).
/// Authorizes nothing; the route re-checks.
/// </param>
/// <param name="CanSubmitInvoice">
/// eBilling only (omitted when it is off). The SPA's submission FLOW for this record would pass its caller-and-record checks. The
/// route ceilings it covers (a workforce contact only), all of which the role must hold: <c>GET /invoice-submissions/firm-records</c>
/// (<c>ListInvoiceFirmRecords</c>, read first on every SPA submit path), <c>POST /{core}/{id}/invoice-submissions</c>
/// (<c>SubmitInvoiceTo(core table)</c>) and the status view after it, <c>GET /invoice-submissions/{id}</c>
/// (<c>ReadInvoiceSubmissionsWithInvoice</c>). Then the submit filter's caller-and-record decision: not a systemuser, Read and Create
/// on the record, at least one firm. The firm the request names and that firm's link to the record are decided per request (the SPA's
/// firm-records read). Authorizes nothing; the routes re-check.
/// </param>
/// <param name="CanRevokeIssuedGrants">
/// <c>POST /contact-grants/revoke</c> for a grant row the caller issued on this record would pass its checks: the route's ceiling
/// (<c>RevokeIssuedGrant</c>, Write on the grant row; a workforce contact only) and the record part of the revoker filter,
/// <c>ContactGrantorAuthorizationFilter.DecideRevokerOnRecord</c> — the same function the route calls after its row read (a contact
/// principal with Collaborate or Full Access on the record). Whether a given
/// row exists and is the caller's is decided per request. Authorizes nothing; the route re-checks.
/// </param>
public record RecordAccessEntry(
    string RecordType,
    Guid RecordId,
    string AccessLevel,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanInvite = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanListIssuedGrants = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanSubmitInvoice = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    bool? CanRevokeIssuedGrants = null);
