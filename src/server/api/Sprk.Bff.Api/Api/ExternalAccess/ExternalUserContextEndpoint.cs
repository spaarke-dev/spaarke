using Sprk.Bff.Api.Api.ExternalAccess.Dtos;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;

namespace Sprk.Bff.Api.Api.ExternalAccess;

/// <summary>
/// GET /api/v1/external/me
///
/// Called by the external SPA and the Teams workforce host on startup to retrieve the caller's own
/// project access context: the projects the caller can READ (possibly none) with a level string each,
/// so the client can build its navigation (and, R4 task 008, its readable matters/work assignments). Principal-agnostic.
///
/// Authentication: the ExternalCollaboration policy (the Ciam, default and WorkforceHome schemes), then the
/// group-level CallerPrincipalAuthorizationFilter, which resolves the token to a CallerPrincipal.
/// A refusal is the resolver's own answer (e.g. 403 registration_required, 500 owner_unconfigured).
///
/// Follows ADR-001: Minimal API — no controllers.
/// Follows ADR-008: authorization applied at the route group (policy plus principal filter), not per handler.
/// Follows ADR-028: one collaboration group serves both planes; this handler does not branch on plane.
/// </summary>
public static class ExternalUserContextEndpoint
{
    /// <summary>
    /// Handles GET /api/v1/external/me.
    ///
    /// The CallerPrincipalAuthorizationFilter (applied at the group level in ExternalAccessEndpoints.cs,
    /// teams-app-r1 task 025) has already authenticated the caller on EITHER plane (CIAM external
    /// contact or workforce user) and stored the resolved CallerPrincipal on HttpContext.Items before
    /// this handler runs.
    /// </summary>
    /// <param name="httpContext">The current HTTP context (used to retrieve the CallerPrincipal).</param>
    /// <param name="logger">Logger for request tracing.</param>
    /// <returns>
    /// 200 OK with ExternalUserContextResponse containing the projects the caller can READ; the list may be empty.
    /// 401/403/500 are answered before this handler by the policy and the principal filter: the resolver's
    /// deny reasons (e.g. 403 registration_required, 500 owner_unconfigured). 500 here if no principal is set.
    /// </returns>
    public static IResult Handle(
        HttpContext httpContext,
        ILogger<Program> logger)
    {
        // CallerPrincipalAuthorizationFilter (task 025) has already run and set the principal —
        // for EITHER plane (CIAM external contact or workforce user). Principal-agnostic: this handler
        // does not branch on plane; it projects the resolved principal's project access uniformly.
        var caller = httpContext.Items[CallerPrincipal.HttpContextItemsKey] as CallerPrincipal;

        if (caller is null)
        {
            // Should not happen if the filter is correctly applied, but guard defensively
            logger.LogError(
                "[EXT-ME] CallerPrincipal not found in HttpContext.Items. " +
                "Ensure AddCallerPrincipalAuthorizationFilter() is applied to this group. TraceId={TraceId}",
                httpContext.TraceIdentifier);

            return Results.Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Internal Server Error",
                detail: "Authentication context not available",
                type: "https://tools.ietf.org/html/rfc7231#section-6.6.1");
        }

        // ONLY projects the caller can READ (unified-access-control-r2 task 136 · defect C2).
        //
        // This used to project every ProjectAccess entry and emit the level string "None" for an entry with
        // no rights. That told the client the GUID of a record the caller holds nothing on — a Secure project
        // reached only through an organization grant, for instance — which is a disclosure in itself. The
        // principal no longer carries such entries (both strategies prune them), and ReadableProjects filters
        // again here, so no level below can be null and "None" is never emitted.
        //
        // The /me contract is a level STRING, so this is the one place the lossy rights→level display
        // projection is used (task 033 — CallerProjectAccess stores AccessRights and derives the level;
        // see ExternalAccessLevels.ToDisplayLevel). Read alone projects to ViewOnly.
        var projects = new List<ProjectAccessEntry>();
        foreach (var project in caller.ReadableProjects)
        {
            if (project.AccessLevel is { } level)
            {
                projects.Add(new ProjectAccessEntry(project.ProjectId, level.ToString()));
            }
        }

        // R4 task 008 (uac-r2 review 2026-11-13, A): the matters and work assignments the caller can READ, each with its display
        // level, from the principal's own MatterAccess / WorkAssignmentAccess (CallerPrincipal.ReadableRecordLevels — the dictionaries
        // the read routes' RightsForRoot reads). Additive: `projects` is unchanged and nothing new is read.
        var records = caller.ReadableRecordLevels
            .Select(r => new RecordAccessEntry(SecureRecordRoot.For(r.RootType).WireToken, r.RecordId, r.Level.ToString()))
            .ToList();

        logger.LogInformation(
            "[EXT-ME] Caller {ContactId} ({Plane}) requested context: {Count} readable projects, {RecordCount} readable matters/work assignments. TraceId={TraceId}",
            caller.ContactId, caller.Plane, projects.Count, records.Count, httpContext.TraceIdentifier);

        var response = new ExternalUserContextResponse(
            caller.ContactId,
            caller.Email,
            projects,
            // The caller's own systemuser id (same property IsCreatedByCaller reads). Null for a CIAM or
            // contact-only caller; an empty id is never emitted.
            caller.SystemUserId is { } systemUserId && systemUserId != Guid.Empty ? systemUserId : null,
            // Task 036 fix round 1 (F4): the levels above are the composed rights. For a caller whose access Dataverse
            // decides they say only what the caller may see; write affordances are then asked of the record (its list's
            // canCreate). No per-record call here. Omitted (false) for every other caller.
            WriteAccessPerRecord: caller.DataverseConfirmsWrites,
            Records: records);

        return Results.Ok(response);
    }

    /// <summary>
    /// The handler mapped to GET /api/v1/external/me: <see cref="Handle"/> unchanged, plus the additive
    /// <see cref="ExternalUserContextResponse.Firms"/> list (ebilling-r1 task 051, owner decision 2026-10-17: the SPA's invoice
    /// submission has a "Choose firm" step when the caller belongs to several firms).
    /// </summary>
    /// <remarks>
    /// <para>The firms are the caller contact's CONFERRING organization memberships, read through
    /// <see cref="ExternalInvoiceSubmissionAuthorizationFilter.ReadCallerFirmsAsync"/> — the one definition the submission routes validate
    /// <c>firmId</c> against — so the SPA is never offered a firm the submission would refuse as foreign. Only the caller's own ids are ever
    /// looked up, and only id and name leave.</para>
    /// <para><b>Cost.</b> With eBilling off (<c>Firms = null</c>, omitted from the JSON) the extra work is the flag read and nothing else: the
    /// firm services are resolved from the request's service provider only AFTER the flag check, so they are not built, and nothing is read.
    /// With eBilling on, a caller with a contact costs one live contact-state read (remembered for the request: the principal's own composition
    /// already made it), one membership read, and — when there is at least one firm — ONE query for all the firm names. A workforce systemuser
    /// costs nothing extra (<c>Firms = []</c>: internal users submit through the internal route). A fault in
    /// the membership or name read leaves <c>null</c> — an additive field never fails /me, and "unknown" is not "no firm".</para>
    /// <para><b>The action flags</b> (spaarke-SPA-external-access-platform-r4, #3576 / #3159). Each <c>projects</c> and <c>records</c> entry
    /// also carries <c>canInvite</c>, <c>canListIssuedGrants</c>, <c>canRevokeIssuedGrants</c> and (eBilling on) <c>canSubmitInvoice</c>:
    /// whether the route(s) behind the SPA's action would admit the caller on that record, decided by THE routes' own decisions — the
    /// Workforce-role ceiling each route declares (<see cref="WorkforceRoleCeilingGate.AdmitsAsync"/>, asked first, as the group's ceiling
    /// filter runs first), then <see cref="ContactGrantorAuthorizationFilter.DecideGrantorAsync"/> or
    /// <see cref="ExternalInvoiceSubmissionAuthorizationFilter.DecideSubmitCallerAsync"/>. The flags authorize nothing; the routes re-check.
    /// Reads, at most once per request: the caller contact's memberships (shared by the firm list and the grant decision), the caller's
    /// firms (shared by the firm list and the submit decision), and the Workforce role (one read for the whole request, shared by every
    /// ceiling; <see cref="OneRoleReadPerRequest"/>). A systemuser and a CIAM partner make no role read. An unavailable role — including
    /// one whose read failed, which the checker reports as unavailable rather than throwing — makes every ceiling-held flag
    /// <see langword="false"/>, as the routes answer it 403. A read that faults (a membership or firm read, or an unexpected exception
    /// from the privilege checker, e.g. a DI fault) leaves the flags it decides <c>null</c> (omitted); a membership fault omits
    /// <c>canInvite</c> and <c>canSubmitInvoice</c> on every entry. Nothing here fails /me.</para>
    /// </remarks>
    public static async Task<IResult> HandleAsync(
        HttpContext httpContext,
        ILogger<Program> logger,
        Microsoft.Extensions.Options.IOptionsMonitor<Sprk.Bff.Api.Configuration.EbillingOptions> ebilling,
        CancellationToken ct)
    {
        // Fully qualified: a `using` here would shift the line numbers the route ledger cites (:46, :75, :86).
        var result = Handle(httpContext, logger);
        if (result is not Microsoft.AspNetCore.Http.HttpResults.Ok<ExternalUserContextResponse> { Value: { } response }
            || httpContext.Items[CallerPrincipal.HttpContextItemsKey] is not CallerPrincipal caller)
        {
            return result;
        }

        var ebillingOn = ebilling.CurrentValue.Enabled;
        var reads = new CallerActionReads(httpContext, caller, logger, ct);

        IReadOnlyList<ExternalFirmEntry>? firms = null;
        if (ebillingOn && ExternalInvoiceSubmissionAuthorizationFilter.IsSystemUser(caller))
        {
            // A systemuser is refused on the external submission routes (ExternalInvoiceSubmissionAuthorizationFilter), so it is offered no firm.
            firms = Array.Empty<ExternalFirmEntry>();
        }
        else if (ebillingOn)
        {
            try
            {
                // The firm ids are the shared firm read (the submit decision below reads the same answer), then ONE name query.
                var (firmIds, unreadable) = await reads.FirmsAsync(ct);
                if (!unreadable)
                {
                    // Resolved here, after the flag check: with eBilling off nothing below is built (the services are not parameters of the handler).
                    var named = firmIds.Count == 0
                        ? Array.Empty<(Guid FirmId, string Name)>()
                        : await httpContext.RequestServices
                            .GetRequiredService<Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionService>()
                            .ReadActiveFirmNamesAsync(firmIds, ct);
                    firms = named?.Select(f => new ExternalFirmEntry(f.FirmId, f.Name)).ToList();
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "[EXT-ME] Firm list unavailable. TraceId={TraceId}", httpContext.TraceIdentifier);
            }
        }

        var projects = new List<ProjectAccessEntry>(response.Projects.Count);
        foreach (var project in response.Projects)
        {
            var flags = await ActionFlagsAsync(reads, ExternalGrantRootType.Project, project.ProjectId, ebillingOn);
            projects.Add(project with
            {
                CanInvite = flags.CanInvite,
                CanListIssuedGrants = flags.CanListIssuedGrants,
                CanSubmitInvoice = flags.CanSubmitInvoice,
                CanRevokeIssuedGrants = flags.CanRevokeIssuedGrants,
            });
        }

        var records = new List<RecordAccessEntry>(response.Records?.Count ?? 0);
        foreach (var record in response.Records ?? Array.Empty<RecordAccessEntry>())
        {
            if (!Sprk.Bff.Api.Infrastructure.ExternalAccess.ExternalGrantRoot.TryParse(record.RecordType, out var rootType))
            {
                records.Add(record); // Handle writes only the wire tokens; an entry it did not write carries no flag (hidden).
                continue;
            }

            var flags = await ActionFlagsAsync(reads, rootType, record.RecordId, ebillingOn);
            records.Add(record with
            {
                CanInvite = flags.CanInvite,
                CanListIssuedGrants = flags.CanListIssuedGrants,
                CanSubmitInvoice = flags.CanSubmitInvoice,
                CanRevokeIssuedGrants = flags.CanRevokeIssuedGrants,
            });
        }

        // UAC review rule 3: a membership read that faulted makes the invite AND the submit unknown, on every entry (omitted, never false).
        if (reads.MembershipsFaulted)
        {
            logger.LogWarning(
                "[EXT-ME] The caller's organization memberships could not be read; canInvite and canSubmitInvoice are omitted. TraceId={TraceId}",
                httpContext.TraceIdentifier);
            projects = projects.Select(p => p with { CanInvite = null, CanSubmitInvoice = null }).ToList();
            records = records.Select(r => r with { CanInvite = null, CanSubmitInvoice = null }).ToList();
        }

        return Results.Ok(response with
        {
            Projects = projects,
            Records = response.Records is null ? null : records,
            Firms = firms,
        });
    }

    /// <summary>The four action flags of one readable record (see <see cref="ActionFlagsAsync"/>).</summary>
    private readonly record struct ActionFlags(
        bool? CanInvite, bool? CanListIssuedGrants, bool? CanRevokeIssuedGrants, bool? CanSubmitInvoice);

    /// <summary>
    /// The action flags of one readable record, each the route's own answer: the ceiling the route declares, then the route's
    /// filter decision. <see langword="true"/> only when both admit; <see langword="null"/> when a read either needs faulted.
    /// </summary>
    private static async Task<ActionFlags> ActionFlagsAsync(
        CallerActionReads reads, ExternalGrantRootType rootType, Guid recordId, bool ebillingOn)
    {
        var caller = reads.Caller;
        var ct = reads.Ct;

        // The request the SPA sends for this record ({ recordType, recordId }), resolved by the route's own resolver.
        var wire = SecureRecordRoot.For(rootType).WireToken;
        var root = GrantExternalAccessEndpoint.ResolveExplicitRoot(wire, recordId);

        // POST /contact-grants: RequireWorkforceCeiling(GrantAsContact(recordType)), then the grantor filter with an organization.
        var canInvite = await reads.CeilingAdmitsAsync($"grant:{wire}", WorkforceRoleCeilingGate.GrantAsContact(wire));
        if (canInvite is true)
        {
            canInvite = GrantorFlag(await ContactGrantorAuthorizationFilter.DecideGrantorAsync(
                caller, root, requireOrganization: true, reads.MembershipsAsync, ct));
        }

        // GET /contact-grants: RequireWorkforceCeiling(ListIssuedGrants), then the grantor filter without an organization.
        var canList = await reads.CeilingAdmitsAsync("list", WorkforceRoleCeilingGate.ListIssuedGrants);
        if (canList is true)
        {
            canList = GrantorFlag(await ContactGrantorAuthorizationFilter.DecideGrantorAsync(
                caller, root, requireOrganization: false, reads.MembershipsAsync, ct));
        }

        // POST /contact-grants/revoke (the list's per-row Revoke): RequireWorkforceCeiling(RevokeIssuedGrant), then
        // EvaluateRevokerAsync, whose record decision after its row read (a row the caller issued, on THIS record) is
        // DecideRevokerOnRecord — the same function, called here with this record.
        var canRevoke = await reads.CeilingAdmitsAsync("revoke", WorkforceRoleCeilingGate.RevokeIssuedGrant);
        if (canRevoke is true)
        {
            canRevoke = ContactGrantorAuthorizationFilter.DecideRevokerOnRecord(caller, rootType, recordId).Outcome
                        == ContactGrantorOutcome.Allowed;
        }

        // The submission FLOW (eBilling only): GET /invoice-submissions/firm-records (RequireWorkforceCeiling(ListInvoiceFirmRecords);
        // every SPA submit path reads it first), POST /{core}/{id}/invoice-submissions (SubmitInvoiceTo{core}) and the status view the
        // wizard shows after it, GET /invoice-submissions/{id} (ReadInvoiceSubmissionsWithInvoice) — all three ceilings — then the submit
        // filter's caller-and-record decision on the shared firm read.
        bool? canSubmit = null;
        if (ebillingOn)
        {
            // A root type no invoice can be submitted against (none today) is a plain no: /me never fails over it.
            if (InvoiceKindOf(rootType) is not { } kind)
                return new ActionFlags(canInvite, canList, canRevoke, false);
            var core = new Sprk.Bff.Api.Services.Finance.Submission.InvoiceCoreRecord(kind, recordId);
            canSubmit = await reads.CeilingAdmitsAsync(
                $"submit:{core.EntityLogicalName}", SubmitFlowCeiling(core.EntityLogicalName));
            if (canSubmit is true)
            {
                var (outcome, _) = await ExternalInvoiceSubmissionAuthorizationFilter.DecideSubmitCallerAsync(caller, core, reads.FirmsAsync, ct);
                canSubmit = outcome switch
                {
                    SubmitCallerOutcome.Allowed => true,
                    SubmitCallerOutcome.FirmsUnreadable => null,
                    _ => false,
                };
            }
        }

        return new ActionFlags(canInvite, canList, canRevoke, canSubmit);
    }

    /// <summary>
    /// The ceiling of the whole submission flow the SPA runs for one core table: the firm-records read, the submit, and the status read
    /// after it (see <see cref="ActionFlagsAsync"/>). One set, so the gate asks once and every requirement must hold.
    /// </summary>
    /// <remarks>
    /// Read on the core table is named explicitly (ebilling-r1, PR #3632): that PR narrows <c>ListInvoiceFirmRecords</c> to Create on the
    /// submission table and moves the per-kind Read into a new <c>SubmitInvoiceFlowTo(table)</c>, which the record picker then uses. With
    /// the Read stated here, this set equals <c>SubmitInvoiceFlowTo(table)</c> + <c>ReadInvoiceSubmissionsWithInvoice</c> whichever PR
    /// lands first, so the flag never says yes for a kind the picker leaves out. Switch to the member once it is on master.
    /// </remarks>
    internal static IReadOnlyList<WorkforceCeilingRequirement> SubmitFlowCeiling(string coreTable) =>
        WorkforceRoleCeilingGate.ListInvoiceFirmRecords
            .Concat(WorkforceRoleCeilingGate.SubmitInvoiceTo(coreTable))
            .Append(new WorkforceCeilingRequirement(coreTable, Spaarke.Dataverse.AccessRights.Read))
            .Concat(WorkforceRoleCeilingGate.ReadInvoiceSubmissionsWithInvoice)
            .ToArray();

    /// <summary>
    /// A grantor decision as a flag: allowed is <see langword="true"/>; a membership read that could not be completed is unknown; every
    /// other refusal (the principal kind included: the helper decides it) is <see langword="false"/>.
    /// </summary>
    private static bool? GrantorFlag(ContactGrantorDecision decision) => decision.Outcome switch
    {
        ContactGrantorOutcome.Allowed => true,
        ContactGrantorOutcome.MembershipUnreadable => null,
        _ => false,
    };

    /// <summary>
    /// The invoice core-record kind of a grant root, or <see langword="null"/> for a root type with none. Every arm is explicit so a new
    /// root type is not silently treated as a work assignment; <c>ExternalUserContextActionFlagsTests</c> maps every enum value, so a new
    /// one fails the build's tests until it is given an arm here (enforcement: unit test).
    /// </summary>
    internal static Sprk.Bff.Api.Services.Finance.Submission.InvoiceCoreRecordKind? InvoiceKindOf(ExternalGrantRootType rootType) => rootType switch
    {
        ExternalGrantRootType.Matter => Sprk.Bff.Api.Services.Finance.Submission.InvoiceCoreRecordKind.Matter,
        ExternalGrantRootType.Project => Sprk.Bff.Api.Services.Finance.Submission.InvoiceCoreRecordKind.Project,
        ExternalGrantRootType.WorkAssignment => Sprk.Bff.Api.Services.Finance.Submission.InvoiceCoreRecordKind.WorkAssignment,
        _ => null,
    };

    /// <summary>
    /// The reads behind /me's action flags and firm list, each made at most ONCE for the request and shared (no caching beyond it):
    /// the caller contact's organization memberships, the caller's firms (over that same membership read) and one ceiling answer per
    /// requirement set. Services are resolved from the request only when a read is first needed.
    /// </summary>
    private sealed class CallerActionReads(HttpContext httpContext, CallerPrincipal caller, ILogger logger, CancellationToken ct)
    {
        private readonly Dictionary<string, bool?> _ceilings = new(StringComparer.Ordinal);
        private Task<ActiveOrgMemberships>? _memberships;
        private Task<(IReadOnlyList<Guid> Firms, bool Unreadable)>? _firms;
        private ExternalParticipationService? _participations;
        private Sprk.Bff.Api.Services.Dataverse.Privileges.IDataversePrivilegeChecker? _privileges;

        public CallerPrincipal Caller => caller;

        public CancellationToken Ct => ct;

        private bool _membershipReadFailed;

        /// <summary>True when the membership read was made and faulted (thrown, or reported unreadable).</summary>
        public bool MembershipsFaulted => _membershipReadFailed
                                          || (_memberships is { IsCompleted: true } read
                                              && (!read.IsCompletedSuccessfully || read.Result.Unreadable));

        private ExternalParticipationService Participations =>
            _participations ??= httpContext.RequestServices.GetRequiredService<ExternalParticipationService>();

        /// <summary>The ONE membership read of the caller's own contact (raw: a fault propagates to each reader, which handles it).</summary>
        private Task<ActiveOrgMemberships> ReadMembershipsOnceAsync(CancellationToken token) =>
            _memberships ??= Participations.ReadOrganizationMembershipsAsync(caller.ContactId, token);

        /// <summary>The membership read for the grantor decision: a fault is <see cref="ActiveOrgMemberships.Failed"/>, never "none".</summary>
        public async Task<ActiveOrgMemberships> MembershipsAsync(CancellationToken token)
        {
            try
            {
                return await ReadMembershipsOnceAsync(token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                // The route logs this fault (ContactGrantorAuthorizationFilter.ReadMembershipsAsync); /me logs it too, by type and code
                // only — no contact id, message or body (#3313 hygiene). HandleAsync adds the flags-omitted line (MembershipsFaulted).
                if (!_membershipReadFailed)
                {
                    logger.LogError(
                        "[EXT-ME] The caller's organization memberships could not be read: {ExceptionType}, {ErrorCode}. TraceId={TraceId}",
                        ex.GetType().Name, ContactGrantorAuthorizationFilter.MembershipUnreadableReasonCode, httpContext.TraceIdentifier);
                }

                _membershipReadFailed = true;
                return ActiveOrgMemberships.Failed;
            }
        }

        /// <summary>The caller's firms (the submission filter's definition), over the shared membership read.</summary>
        public Task<(IReadOnlyList<Guid> Firms, bool Unreadable)> FirmsAsync(CancellationToken token) =>
            _firms ??= ReadFirmsAsync(token);

        private async Task<(IReadOnlyList<Guid> Firms, bool Unreadable)> ReadFirmsAsync(CancellationToken token)
        {
            try
            {
                return await ExternalInvoiceSubmissionAuthorizationFilter.ReadCallerFirmsAsync(
                    caller, Participations, ReadMembershipsOnceAsync, logger, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(ex, "[EXT-ME] The caller's firms could not be read. TraceId={TraceId}", httpContext.TraceIdentifier);
                return (Array.Empty<Guid>(), true);
            }
        }

        /// <summary>
        /// Whether the route's ceiling would admit the caller (<see cref="WorkforceRoleCeilingGate.AdmitsAsync"/>; no role read for a
        /// systemuser or a CIAM partner, and ONE for the whole request otherwise — <see cref="OneRoleReadPerRequest"/>), asked at most once
        /// per <paramref name="key"/>. An unavailable role (also one whose read failed: the checker answers
        /// <c>Unavailable("read_failed")</c>, it does not throw) is <see langword="false"/>, the route's 403; only an exception — the
        /// checker could not be resolved, or threw — is <see langword="null"/>. A <see langword="null"/> requirement set (an unparseable
        /// record type) is the gate's empty set, refused.
        /// </summary>
        public async Task<bool?> CeilingAdmitsAsync(string key, IReadOnlyList<WorkforceCeilingRequirement>? required)
        {
            if (_ceilings.TryGetValue(key, out var known))
            {
                return known;
            }

            bool? answer;
            try
            {
                _privileges ??= new OneRoleReadPerRequest(httpContext.RequestServices
                    .GetRequiredService<Sprk.Bff.Api.Services.Dataverse.Privileges.IDataversePrivilegeChecker>());
                answer = await WorkforceRoleCeilingGate.AdmitsAsync(
                    caller, _privileges, required ?? Array.Empty<WorkforceCeilingRequirement>(), ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "[EXT-ME] The workforce ceiling for {Requirement} could not be decided; the flag is omitted. TraceId={TraceId}",
                    key, httpContext.TraceIdentifier);
                answer = null;
            }

            _ceilings[key] = answer;
            return answer;
        }
    }

    /// <summary>
    /// The request's privilege checker, keeping the FIRST Workforce-role read (its task, faulted or not) for every later ceiling question
    /// of the same /me, so a workforce contact costs one role read however many requirement sets the flags ask. Everything else is passed
    /// through. Private to this request: nothing is registered or shared.
    /// </summary>
    private sealed class OneRoleReadPerRequest(Sprk.Bff.Api.Services.Dataverse.Privileges.IDataversePrivilegeChecker inner)
        : Sprk.Bff.Api.Services.Dataverse.Privileges.IDataversePrivilegeChecker
    {
        private Task<Sprk.Bff.Api.Services.Dataverse.Privileges.WorkforceRoleCeiling>? _ceiling;

        public Task<Sprk.Bff.Api.Services.Dataverse.Privileges.WorkforceRoleCeiling> GetWorkforceRoleCeilingAsync(CancellationToken ct) =>
            _ceiling ??= ReadCeilingAsync(ct);

        // Awaited inside an async method, so a checker that throws synchronously is kept as a faulted task too (still one read).
        private async Task<Sprk.Bff.Api.Services.Dataverse.Privileges.WorkforceRoleCeiling> ReadCeilingAsync(CancellationToken ct) =>
            await inner.GetWorkforceRoleCeilingAsync(ct).ConfigureAwait(false);

        public Task<bool> HasReadPrivilegeAsync(Guid userOid, string entityLogicalName, CancellationToken ct) =>
            inner.HasReadPrivilegeAsync(userOid, entityLogicalName, ct);

        public Task<IReadOnlySet<string>> GetReadableEntitiesAsync(Guid userOid, CancellationToken ct) =>
            inner.GetReadableEntitiesAsync(userOid, ct);

        public Task<bool> TeamHasReadPrivilegeAsync(Guid teamId, string entityLogicalName, bool fresh, CancellationToken ct) =>
            inner.TeamHasReadPrivilegeAsync(teamId, entityLogicalName, fresh, ct);
    }
}
