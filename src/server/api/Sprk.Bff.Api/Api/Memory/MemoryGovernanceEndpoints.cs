using Sprk.Bff.Api.Infrastructure.Authentication;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Sprk.Bff.Api.Services.Ai.Audit;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Api.Memory;

/// <summary>
/// Minimal memory-governance surface (task AIR2-052, FR-B-03 — RESCOPED to MINIMAL by operator ruling
/// 2026-07-09). Exposes the ADR-015 Tier-3 user controls over the generalized
/// <see cref="IMemoryItemStore"/> (task 050).
///
/// <para><b>Routes</b> (4):</para>
/// <list type="bullet">
///   <item><c>GET    /api/memory/user</c> — review the caller's OWN User-scope memory (what's remembered).</item>
///   <item><c>POST   /api/memory/user/seed</c> — user-INITIATED seed of ONE User-scope MemoryItem
///   (<c>source=user</c>), keyed by the SERVER-RESOLVED caller systemuserid (FR-F3 / D-042-01). Upsert-by-
///   (Type,Key) so re-seeding updates rather than duplicates. This is the ONLY user-initiated memory WRITE
///   path — <c>memory.write</c> (task 057) is AI-initiated-only and writes <c>source=ai-derived</c>.</item>
///   <item><c>DELETE /api/memory/user/{itemId}</c> — point-delete one User-scope item (GDPR erasure preserved).</item>
///   <item><c>DELETE /api/memory/user</c> — GDPR Art. 17 erasure of ALL the caller's User-scope memory.</item>
/// </list>
///
/// <para><b>RETIRED 2026-10-03 — <c>GET /api/memory/records/{entityLogicalName}/{id:guid}</c></b>
/// (unified-access-control-r2 task 166, route-authorization sweep finding S-42, owner round 10 item 1).
/// It read any record's AI memory app-only from Cosmos behind an ENTITY-TYPE Read privilege check that
/// ignored the record id (<c>IDataversePrivilegeChecker.HasReadPrivilegeAsync</c>), so any caller with
/// Read on <c>sprk_matter</c> at any depth could read the record memory of any matter by GUID, secure
/// matters included. It had NO caller anywhere in the repository and is in no published API description
/// (the Copilot OpenAPI does not list it), so per round 10 item 1 it was DELETED rather than gated, with
/// <c>IMemoryAccessAuthorizer.CanCallerReadRecordAsync</c> — the table-privilege check only it used.
/// Record memory is still read in-process by chat recall, which runs inside the caller's own session.
/// Absence is asserted by <c>tests/integration/regression/RouteAuthorization/DeadRouteRetirementTests.cs</c>.
/// Do not re-add a record-memory read route without a per-RECORD caller check
/// (<c>RecordRouteAccessAuthorizationFilter</c>).</para>
///
/// <para>
/// <b>Placement Justification (CLAUDE.md §10 / §11)</b> — the seed route is NEW hot-path BFF surface:
/// (1) <i>Existing</i> — no user-initiated memory-WRITE path exists; <see cref="MemoryWriteHandler"/>
/// (<c>memory.write</c>) is AI-initiated only (needs a <c>ChatInvocationContext</c> + the confirmation gate,
/// writes <c>source=ai-derived</c>), and this governance surface previously exposed only GET/DELETE.
/// (2) <i>Extension</i> — this EXTENDS the existing governance endpoint group and REUSES
/// <see cref="IMemoryItemStore"/> (ADR-042 — no second memory store) + the existing
/// <see cref="IMemoryAccessAuthorizer"/> subject resolver; it adds no new store, no AI-internal dependency,
/// no new package. (3) <i>Cost-of-doing-nothing</i> — FR-F3 requires the My Assistant questionnaire to SEED
/// User-scope memory (<c>source=user</c>) so the stated profile becomes the learned-memory baseline; without
/// this route the questionnaire cannot write user memory at all (the AI-only <c>memory.write</c> cannot be
/// invoked by a form submit).
///
/// <para>
/// <b>Ownership is STRUCTURAL for User scope</b>: the subject partition IS the caller's canonical
/// <c>systemuserid</c> (resolved from the token oid via <see cref="IMemoryAccessAuthorizer"/>), so a
/// caller can only ever list/delete their OWN memory — cross-user access is impossible by construction,
/// no ownership comparison needed.
/// </para>
///
/// <para>
/// Litigation-hold is NOT implemented (deferred 2026-07-08) — no hold code path gates any read or
/// delete here.
/// </para>
///
/// <para>
/// <b>Audit (NFR-07)</b>: every DELETE + ERASE emits a Tier-2 audit event via the EXISTING
/// <see cref="IAuditLogService"/> carrying identifiers/counts ONLY — never memory content. (Memory
/// WRITES are audited at the store chokepoint; see <see cref="MemoryItemStore"/>.)
/// </para>
///
/// <para>
/// <b>INERT envelope fields</b>: <c>sensitivity</c> and <c>deletionPolicy</c> are surfaced in the review
/// DTO for transparency but participate in NO deny path here (operator ruling 2026-07-09 — no
/// enforcement machinery).
/// </para>
///
/// <para><b>Placement</b> (CLAUDE.md §10): consumes memory plumbing + existing authorization only — zero
/// AI-internal types, zero new CRUD→AI dep. <b>Wiring</b> (ADR-010): mapped via
/// <c>EndpointMappingExtensions.MapDomainEndpoints</c>; auth = group-level <c>RequireAuthorization</c> +
/// per-handler claim/subject resolution (mirrors <see cref="PinnedMemoryEndpoints"/>).</para>
/// </summary>
public static class MemoryGovernanceEndpoints
{
    /// <summary>Registers the four memory-governance endpoints. Called from <c>EndpointMappingExtensions.MapDomainEndpoints</c>.</summary>
    public static IEndpointRouteBuilder MapMemoryGovernanceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/memory")
            .RequireAuthorization()
            .RequireRateLimiting("ai-context")
            .WithTags("Memory Governance");

        group.MapGet("/user", ListUserMemoryAsync)
            .WithName("ListUserMemory")
            .WithSummary("Review the caller's own User-scope memory (FR-B-03).")
            .WithDescription("Returns every User-scope MemoryItem for the caller (subject = the caller's systemuserid). Read is free (no audit); the response shows what the AI has remembered about the user.")
            .Produces<MemoryListResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapPost("/user/seed", SeedUserMemoryAsync)
            .WithName("SeedUserMemory")
            .WithSummary("Seed one User-scope MemoryItem (source=user) for the caller (FR-F3).")
            .WithDescription("User-initiated write of ONE User-scope MemoryItem keyed by the SERVER-RESOLVED caller systemuserid (never from the body). Upsert-by-(factType,key): re-seeding updates rather than duplicates. The caller can only seed their OWN memory. A text that is not passed for saving gives 422 and nothing is stored; 503 means that there was no answer yet.")
            .Produces<MemoryItemDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/user/{itemId}", DeleteUserMemoryItemAsync)
            .WithName("DeleteUserMemoryItem")
            .WithSummary("Delete one of the caller's User-scope memory items (GDPR erasure).")
            .WithDescription("Idempotent point-delete. The subject partition is the caller's systemuserid, so only the caller's own memory can be reached. Emits a Tier-2 audit event (identifiers only).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        group.MapDelete("/user", EraseUserMemoryAsync)
            .WithName("EraseUserMemory")
            .WithSummary("Erase ALL of the caller's User-scope memory and pins (GDPR Art. 17).")
            .WithDescription("Hard-deletes every User-scope MemoryItem in the caller's subject partition and every pin that the caller owns. Emits a Tier-2 audit event (identifiers + count only).")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        // GET /records/{entityLogicalName}/{id:guid} RETIRED by unified-access-control-r2 task 166 — see the
        // class summary. Do not re-add it without a per-record caller check.

        return app;
    }

    // =========================================================================
    // GET /api/memory/user
    // =========================================================================
    internal static async Task<IResult> ListUserMemoryAsync(
        HttpContext httpContext,
        IMemoryItemStore store,
        IMemoryAccessAuthorizer authorizer,
        ILogger<MemoryListResponse> logger,
        CancellationToken ct)
    {
        if (!TryGetOid(httpContext, out _, out var oidProblem))
        {
            return oidProblem!;
        }

        var (subject, subjectProblem) = await ResolveSubjectAsync(httpContext, authorizer, logger, ct);
        if (subject is null)
        {
            return subjectProblem!;
        }

        var items = await store.GetForUserAsync(subject.Value.ToString(), ct);
        logger.LogDebug("[MEMORY-GOV] user list subject={Subject} count={Count}", subject, items.Count);

        return Results.Ok(MemoryListResponse.From(items));
    }

    // =========================================================================
    // POST /api/memory/user/seed  (user-initiated stated-profile seed, FR-F3 / D-042-01)
    // =========================================================================
    internal static async Task<IResult> SeedUserMemoryAsync(
        MemorySeedRequest? request,
        HttpContext httpContext,
        IMemoryItemStore store,
        IMemoryAccessAuthorizer authorizer,
        SavedTextCheck textCheck,
        ILogger<MemoryListResponse> logger,
        CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Key) || string.IsNullOrWhiteSpace(request.Value))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                detail: "A user-memory seed requires non-empty 'key' and 'value' fields.");
        }

        // Closed factType vocabulary — REUSE the memory.write wire→enum map (no second vocabulary).
        // Absent factType defaults to 'keyFact' (the natural type for a stated-preference fact).
        var factWire = string.IsNullOrWhiteSpace(request.FactType) ? "keyFact" : request.FactType!.Trim();
        if (!MemoryWriteHandler.SupportedFactTypes.TryGetValue(factWire, out var factType))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                detail: $"'factType' must be one of: {string.Join(", ", MemoryWriteHandler.SupportedFactTypes.Keys)}. Received: '{factWire}'.");
        }

        if (!TryGetTenantAndOid(httpContext, out var tenantId, out var oid, out var problem))
        {
            return problem!;
        }

        // The subject-partitioned store forwards TenantId as document metadata (ADR-014); a seed with no
        // tenant identity cannot be attributed, so treat a missing 'tid' claim as unauthorized.
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized",
                detail: "Tenant identity ('tid' claim) not found in authentication token.");
        }

        // SERVER-RESOLVED subject — the caller's OWN canonical systemuserid (resolved from the token oid,
        // never from the request body). A caller can therefore only ever seed their OWN user memory;
        // cross-user seeding is impossible by construction (mirrors the task-052 authZ discipline).
        var (subject, subjectProblem) = await ResolveSubjectAsync(httpContext, authorizer, logger, ct);
        if (subject is null)
        {
            return subjectProblem!;
        }

        var subjectKey = subject.Value.ToString();
        var confidence = request.Confidence is { } c ? Math.Clamp(c, 0.0, 1.0) : 1.0;

        var item = new MemoryItem
        {
            Version = MemoryItemContract.SchemaVersion,
            Scope = MemoryScope.User,
            UserId = subjectKey,
            Fact = new MemoryFact
            {
                Type = factType,
                Key = request.Key.Trim(),
                Value = request.Value.Trim(),
                Source = MemoryOrigin.User,   // user-STATED (not ai-derived)
                ConfirmedByUser = true,       // explicit user entry — enters recall without a confidence gate
                Confidence = confidence,
            },
            // Provenance envelope: source=user is the whole point of the un-deferral (FR-F3). No BindingId /
            // SessionId — this is a form submit, not a loop-executed tool capture.
            Source = MemoryOrigin.User,
            CreatedBy = oid,
            DeletionPolicy = "user-erasable",
            RetentionClass = "tier-3-user-owned",
        };

        if (await PinnedMemoryEndpoints.RefuseTextAsync(textCheck, item.Fact.Key, item.Fact.Value, httpContext, logger, ct) is { } textRefused)
        {
            return textRefused;
        }

        // Upsert-by-(scope,Type,Key) supersession at the store chokepoint → a re-submitted questionnaire
        // UPDATES the same seed fact rather than accumulating duplicates. The store ALSO emits the Tier-2
        // memory-WRITE audit (identifiers/counts only, NFR-07) — no endpoint-level audit needed here.
        var persisted = await store.UpsertAsync(item, tenantId, ct);

        logger.LogInformation(
            "[MEMORY-GOV] user seed subject={Subject} itemId={ItemId} factType={FactType} superseded={Superseded}",
            subjectKey, persisted.Id, persisted.Fact.Type, persisted.UpdatedAt is not null);

        return Results.Ok(MemoryItemDto.From(persisted));
    }

    // =========================================================================
    // DELETE /api/memory/user/{itemId}
    // =========================================================================
    internal static async Task<IResult> DeleteUserMemoryItemAsync(
        string itemId,
        HttpContext httpContext,
        IMemoryItemStore store,
        IMemoryAccessAuthorizer authorizer,
        IAuditLogService auditLog,
        ILogger<MemoryListResponse> logger,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Bad Request",
                detail: "'itemId' route parameter is required.");
        }

        if (!TryGetTenantAndOid(httpContext, out var tenantId, out var oid, out var problem))
        {
            return problem!;
        }

        var (subject, subjectProblem) = await ResolveSubjectAsync(httpContext, authorizer, logger, ct);
        if (subject is null)
        {
            return subjectProblem!;
        }

        var subjectKey = subject.Value.ToString();

        // Structural ownership: the partition IS the caller's subject — only the caller's own item is reachable.
        await store.DeleteItemAsync(subjectKey, itemId, ct);

        await auditLog.LogInteractionAsync(
            MemoryAuditEvents.Build(MemoryAuditEvents.ActionDelete, tenantId, oid, subjectKey, new[] { itemId }), ct);

        logger.LogInformation("[MEMORY-GOV] user delete subject={Subject} itemId={ItemId}", subjectKey, itemId);
        return Results.NoContent();
    }

    // =========================================================================
    // DELETE /api/memory/user  (GDPR erase all)
    // =========================================================================
    internal static async Task<IResult> EraseUserMemoryAsync(
        HttpContext httpContext,
        IMemoryItemStore store,
        IPinnedContextRepository pins,
        IMemoryAccessAuthorizer authorizer,
        IAuditLogService auditLog,
        ILogger<MemoryListResponse> logger,
        CancellationToken ct)
    {
        if (!TryGetTenantAndOid(httpContext, out var tenantId, out var oid, out var problem))
        {
            return problem!;
        }

        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized",
                detail: "Tenant identity ('tid' claim) not found in authentication token.");
        }

        var (subject, subjectProblem) = await ResolveSubjectAsync(httpContext, authorizer, logger, ct);
        if (subject is null)
        {
            return subjectProblem!;
        }

        var subjectKey = subject.Value.ToString();

        // Capture the affected ids BEFORE erasure so the audit trail records identifiers + count (NFR-07).
        var existing = await store.GetForUserAsync(subjectKey, ct);
        // Pins are kept in another store, under the Entra object id.
        var ownPins = await pins.GetByUserAsync(tenantId, oid, ct);
        var itemIds = new List<string>();
        try
        {
            foreach (var pin in ownPins)
            {
                await pins.DeleteAsync(tenantId, PinnedMemoryEndpoints.PinIdOf(pin), ct);
                itemIds.Add(pin.Id);
            }

            foreach (var item in existing)
            {
                await store.DeleteItemAsync(subjectKey, item.Id, ct);
                itemIds.Add(item.Id);
            }

            // Whatever was stored since the list was read.
            await store.EraseSubjectAsync(subjectKey, ct);
        }
        catch when (itemIds.Count > 0)
        {
            // What is gone is recorded, also when the rest is not. The same call again erases the rest.
            await auditLog.LogInteractionAsync(
                MemoryAuditEvents.Build(MemoryAuditEvents.ActionErase, tenantId, oid, subjectKey, itemIds), CancellationToken.None);
            throw;
        }

        await auditLog.LogInteractionAsync(
            MemoryAuditEvents.Build(MemoryAuditEvents.ActionErase, tenantId, oid, subjectKey, itemIds), CancellationToken.None);

        logger.LogInformation("[MEMORY-GOV] user erase subject={Subject} count={Count}", subjectKey, itemIds.Count);
        return Results.NoContent();
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    /// <summary>The caller's key, or what the caller is told: there is none, or there was no answer. Nothing is read or written without it.</summary>
    private static async Task<(Guid? Subject, IResult? Problem)> ResolveSubjectAsync(
        HttpContext httpContext, IMemoryAccessAuthorizer authorizer, ILogger logger, CancellationToken ct)
    {
        try
        {
            var subject = await authorizer.ResolveCallerUserSubjectAsync(httpContext.User, ct);
            return subject is null ? (null, NotADataverseUser()) : (subject, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "[MEMORY-GOV] the caller could not be resolved");
            return (null, Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Service Unavailable",
                detail: "Your memory is not available right now. Try again shortly."));
        }
    }

    private static bool TryGetOid(HttpContext httpContext, out string oid, out IResult? problem)
        => TryGetTenantAndOid(httpContext, out _, out oid, out problem);

    private static bool TryGetTenantAndOid(HttpContext httpContext, out string tenantId, out string oid, out IResult? problem)
    {
        tenantId = string.Empty;
        oid = string.Empty;
        problem = null;

        var tid = httpContext.User.FindFirst("tid")?.Value
            ?? httpContext.User.FindFirst("http://schemas.microsoft.com/identity/claims/tenantid")?.Value;
        var oidValue = CallerResolution.ResolveObjectId(httpContext.User);

        if (string.IsNullOrWhiteSpace(oidValue))
        {
            problem = Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "Unauthorized",
                detail: "User identity ('oid' claim) not found in authentication token.");
            return false;
        }

        tenantId = tid ?? string.Empty;
        oid = oidValue;
        return true;
    }

    private static IResult NotADataverseUser() => Results.Problem(
        statusCode: StatusCodes.Status403Forbidden,
        title: "Forbidden",
        detail: "Caller is not a Dataverse user in this environment; no memory subject could be resolved.");
}

// =========================================================================
// DTOs — the review contract (the caller sees their own memory content by design)
// =========================================================================

/// <summary>
/// Request body for <c>POST /api/memory/user/seed</c> (FR-F3). Carries ONLY the fact content — the SUBJECT
/// (the caller's systemuserid) is server-resolved from the auth context and is deliberately NOT part of this
/// contract, so a caller can never target another user's memory.
/// </summary>
public sealed record MemorySeedRequest(
    [property: JsonPropertyName("factType")] string? FactType,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("confidence")] double? Confidence);

/// <summary>One memory item as surfaced to the review/delete UI. Includes the INERT governance fields for transparency.</summary>
public sealed record MemoryItemDto(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("scope")] string Scope,
    [property: JsonPropertyName("subjectType")] string? SubjectType,
    [property: JsonPropertyName("subjectId")] string? SubjectId,
    [property: JsonPropertyName("factType")] string FactType,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("confidence")] double Confidence,
    [property: JsonPropertyName("confirmedByUser")] bool ConfirmedByUser,
    [property: JsonPropertyName("sensitivity")] string? Sensitivity,
    [property: JsonPropertyName("retentionClass")] string? RetentionClass,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset? UpdatedAt)
{
    /// <summary>Projects a <see cref="MemoryItem"/> to the review DTO.</summary>
    public static MemoryItemDto From(MemoryItem item) => new(
        Id: item.Id,
        Scope: item.Scope,
        SubjectType: item.SubjectType,
        SubjectId: item.SubjectId,
        FactType: item.Fact.Type.ToString(),
        Key: item.Fact.Key,
        Value: item.Fact.Value,
        Source: item.Source,
        Confidence: item.Fact.Confidence,
        ConfirmedByUser: item.Fact.ConfirmedByUser,
        Sensitivity: item.Sensitivity,
        RetentionClass: item.RetentionClass,
        CreatedAt: item.CreatedAt,
        UpdatedAt: item.UpdatedAt);
}

/// <summary>List response for the review + record-read endpoints.</summary>
public sealed record MemoryListResponse(
    [property: JsonPropertyName("items")] IReadOnlyList<MemoryItemDto> Items,
    [property: JsonPropertyName("count")] int Count)
{
    /// <summary>Projects a set of <see cref="MemoryItem"/> into the list response.</summary>
    public static MemoryListResponse From(IReadOnlyList<MemoryItem> items)
    {
        var dtos = items.Select(MemoryItemDto.From).ToList();
        return new MemoryListResponse(dtos, dtos.Count);
    }
}
