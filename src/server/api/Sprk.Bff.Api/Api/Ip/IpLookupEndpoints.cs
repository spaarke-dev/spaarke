using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using static Sprk.Bff.Api.Api.Rules.RulesEndpoints;

namespace Sprk.Bff.Api.Api.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 028 (FR-13, FR-19 step 3, FR-25): the read routes the IP create wizard and the family wizard fill their
/// pickers from, under <c>/api/ip/lookups</c> (ADR-001), behind authorization on the group (ADR-008; root CLAUDE.md §9),
/// for internal users only.
/// </summary>
/// <remarks>
/// <para><b>Routes (all GET).</b> <c>offices?ipType=</c>: the offices where at least one filing type of that IP type is valid
/// (<c>&amp;filingType=CODE</c> narrows to the offices where that one filing type is). <c>filing-types?ipType=&amp;office=</c>: the filing
/// types valid for the type at the office, with the firm's names applied and the firm's hidden ones left out. <c>allowed-parents?filingType=&amp;familyId=</c>
/// (<c>&amp;office=</c> when the filing type's parent must sit at the same office and the filing type is valid at more than one): the rights of the family the caller can read that the
/// filing type allows as a parent. <c>POST inventor-matches</c> with a body of <c>name</c> (and <c>employerId</c>): the existing inventors of that employer whose
/// name matches.</para>
/// <para><b>One definition of "valid".</b> The office, IP type, generic-shadow and parent rules are the classification rules the write
/// path runs (<see cref="IpClassificationRules.OfficeAndType"/>, <see cref="IpClassificationRules.GenericShadowed"/>,
/// <see cref="IpClassificationRules.ParentRule"/>), called on rows read here, so a list and a save cannot disagree. The BFF holds these
/// rules, which is why the filtered lists come from it and not from <c>Xrm.WebApi</c> (docs/standards/DATA-ACCESS-DECISION-CRITERIA.md).
/// A lookup narrows what a picker offers; it is not the check: a save runs the rules again.</para>
/// <para><b>As the caller (ADR-008).</b> Every read goes through the caller's own client (<see cref="IDataverseUserClient"/>), so Dataverse
/// applies the caller's table privileges and row access: a parent candidate or an inventor the caller cannot read is not in the list.
/// <c>allowed-parents</c> additionally runs the family-scoped record filter (<see cref="RecordRouteAccessAuthorizationFilterExtensions"/>,
/// operation <c>read</c>, entity set <c>sprk_ipfamilies</c>): a caller who cannot read the family, and a family that does not exist, are the
/// same 403 before the handler runs. The group is for internal users only (<see cref="RequireInternalCallerAsync"/>, 403 before any
/// lookup, as on every group under <c>/api/ip</c>): the external collaboration scheme is not accepted here, and an IP family is a secure root no external grant can name (<c>SecureChildLineage.NonGrantRoots</c>), so the external
/// plane never reaches IP.</para>
/// <para><b>Fail closed (ADR-002).</b> A read that fails keeps the caller's own status (403, 404, 429) or is 503; a list that is too long
/// to read in one page, or a reference row the rules cannot parse, is 500 <see cref="IpErrorCodes.CheckFailed"/>, never a shorter list
/// presented as complete. An unknown office code is an empty list, not an error.</para>
/// <para><b>People data (NFR-04, ADR-015).</b> The inventor route selects the inventor's name, employer and status only: none of the
/// four column-secured personal columns is asked, so column security (the profile) is neither needed nor bypassed. Nothing here logs a
/// name; logs carry counts and ids. The name travels in the query string, as a search term does on every other BFF search route; the
/// response is <c>Cache-Control: no-store</c>.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <c>IpEndpoints</c> (the typed IP changes, a different group and verb),
/// <c>IpClassificationRules</c> and <c>IpFilingTypeReader</c> (reused, not copied), <c>TimekeeperMatcher</c> (pattern, see
/// <see cref="IpInventorMatcher"/>). Extension: <c>IpEndpoints</c> holds write operations; the lookups are a read group of their own
/// with one authorization shape, and the group stays out of the file task 027 edits. Cost of doing nothing: the wizards would show filing
/// types and parents the BFF refuses at save (FR-25), and duplicate inventors would be created (FR-13).</para>
/// </remarks>
public static class IpLookupEndpoints
{
    /// <summary>The <c>errorCode</c> of a request whose parameters are missing or malformed (400).</summary>
    internal const string ParameterInvalidCode = "ip_lookup_parameter_invalid";

    private const string FamilyEntitySet = "sprk_ipfamilies";
    private const string RightEntitySet = "sprk_iprights";
    private const string OfficeEntitySet = "sprk_countryregion_refs";
    private const string FilingTypeEntitySet = "sprk_ipfilingtype_refs";
    private const string InventorEntitySet = "sprk_ipinventors";

    private const string OfficeIdColumn = "sprk_countryregion_refid";
    private const string OfficeNameColumn = "sprk_countryregionname";
    private const string FilingTypeIdColumn = "sprk_ipfilingtype_refid";
    private const string RightIdColumn = "sprk_iprightid";
    private const string InventorIdColumn = "sprk_ipinventorid";
    private const string InventorEmployerColumn = "sprk_employerid";
    private const string InventorStatusColumn = "sprk_inventorstatus";

    /// <summary>The longest name the inventor lookup takes (the column is 400 characters).</summary>
    private const int MaxNameLength = 400;

    private static readonly Regex OfficeCode = new("^[A-Za-z0-9]{1,10}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FilingTypeCode = new("^[A-Za-z0-9-]{1,50}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The IP type words a request may use besides the choice value (<c>sprk_iptype</c>, global choice from 659490000).</summary>
    private static readonly IReadOnlyDictionary<string, long> IpTypeByWord = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
    {
        ["patent"] = 659490000,
        ["utilitymodel"] = 659490001,
        ["design"] = 659490002,
        ["trademark"] = 659490003,
        ["spc"] = 659490004,
    };

    private static readonly string[] FilingTypeListColumns = [.. IpFilingTypeReader.FilingTypeColumns, "sprk_name", "sprk_firmnameoverride"];
    private static readonly string[] OfficeListColumns = [.. IpFilingTypeReader.OfficeColumns, OfficeNameColumn];

    public static void MapIpLookupEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/ip/lookups")
            .WithTags("IP")
            .RequireRateLimiting("dataverse-query")
            .RequireAuthorization()
            .AddEndpointFilter(RequireInternalCallerAsync);

        group.MapGet("/offices", OfficesAsync)
            .WithName("GetIpLookupOffices")
            .WithSummary("Offices where a filing type of an IP type is valid")
            .WithDescription("Query: ipType (a choice value or patent, utilityModel, design, trademark, spc), optional filingType (a code). " +
                "Returns the active offices at which at least one live filing type of the IP type is valid (office list or treaty group, " +
                "and not a generic filing type where the office has its own); with filingType, the offices where that filing type is valid.")
            .Produces<IpLookupOfficesResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        group.MapGet("/filing-types", FilingTypesAsync)
            .WithName("GetIpLookupFilingTypes")
            .WithSummary("Filing types valid for an IP type at an office")
            .WithDescription("Query: ipType (a choice value or a word), office (an ST.3 code). Returns the live filing types of the IP type that " +
                "are valid at the office, with the firm's name where it set one; filing types the firm hid or that are inactive are left out, and " +
                "so is a generic filing type at an office that has its own. An unknown office code is an empty list.")
            .Produces<IpLookupFilingTypesResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        group.MapGet("/allowed-parents", AllowedParentsAsync)
            .AddEndpointFilter(ValidateParentLookupAsync)
            .AddRecordRouteAccessAuthorizationFilter("read", ResolveFamilyAsync)
            .WithName("GetIpLookupAllowedParents")
            .WithSummary("Rights of a family a filing type allows as its parent")
            .WithDescription("Query: filingType (a code), familyId, and office (an ST.3 code; required when the filing type's parent must be at " +
                "the same office and the filing type is valid at more than one office). Returns the family's rights the caller can read whose filing type (and office, when the rule says so) " +
                "the filing type allows as a parent; empty when the filing type takes no parent. The caller must be able to read the family: " +
                "otherwise 403, the same for a family that does not exist.")
            .Produces<IpLookupAllowedParentsResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError);

        group.MapPost("/inventor-matches", InventorMatchesAsync)
            .WithName("PostIpLookupInventorMatches")
            .WithSummary("Existing inventors matching an employer and a name")
            .WithDescription("Body: name, optional employerId (none = inventors with no employer recorded). POST, not GET, so the inventor's name never " +
                "appears in a URL and so never in request telemetry or server logs (NFR-04, ADR-015). Returns the inventors the caller can " +
                "read at that employer whose name is the same apart from case and spacing (kind exact) or the same person under name " +
                "normalisation (kind normalized), strongest first. Only id, name, employer and status are returned; the column-secured personal " +
                "columns are never read.")
            .Produces<IpLookupInventorMatchesResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status500InternalServerError);
    }

    // =====================================================================================
    // Response shapes
    // =====================================================================================

    /// <summary>One office a picker offers.</summary>
    public sealed record IpLookupOffice(Guid Id, string Code, string? Name, long Kind);

    /// <summary>The offices route's answer.</summary>
    public sealed record IpLookupOfficesResponse(IReadOnlyList<IpLookupOffice> Items);

    /// <summary>One filing type a picker offers: its code, display name (the firm's when set), and its parent rule.</summary>
    public sealed record IpLookupFilingType(Guid Id, string Code, string Name, string ParentRule, bool ParentSameOffice);

    /// <summary>The filing-types route's answer.</summary>
    public sealed record IpLookupFilingTypesResponse(IReadOnlyList<IpLookupFilingType> Items);

    /// <summary>One right a picker offers as a parent: its numbers (never its title), filing type code and office.</summary>
    public sealed record IpLookupParent(Guid Id, string? ReferenceNumber, string? ApplicationNumber, string? FilingTypeCode, Guid? OfficeId);

    /// <summary>The allowed-parents route's answer.</summary>
    public sealed record IpLookupAllowedParentsResponse(IReadOnlyList<IpLookupParent> Items);

    /// <summary>One existing inventor offered as a match: <c>MatchKind</c> is <c>exact</c> or <c>normalized</c>.</summary>
    public sealed record IpLookupInventorMatch(Guid Id, string Name, Guid? EmployerId, long? Status, string MatchKind);

    /// <summary>The inventor-matches route's answer.</summary>
    public sealed record IpLookupInventorMatchesResponse(IReadOnlyList<IpLookupInventorMatch> Items);

    // =====================================================================================
    // Handlers
    // =====================================================================================

    internal static async Task<IResult> OfficesAsync(
        [FromQuery] string? ipType,
        [FromQuery] string? filingType,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;
        if (!TryParseIpType(ipType, out var type))
            return Invalid("ipType is required: a choice value or patent, utilityModel, design, trademark or spc.", traceId);
        if (!string.IsNullOrWhiteSpace(filingType) && !FilingTypeCode.IsMatch(filingType.Trim()))
            return Invalid("filingType is not a filing type code.", traceId);

        var live = await ReadLiveFilingTypesAsync(user, type, traceId, ct).ConfigureAwait(false);
        if (live.Failure is not null)
            return live.Failure;

        var offices = await ReadAsync(user,
            $"{OfficeEntitySet}?$select={OfficeIdColumn},{string.Join(",", OfficeListColumns)}&$filter=statecode eq 0 and sprk_st3code ne null",
            OfficeEntitySet, IpFilingTypeReader.OfficeTable, OfficeIdColumn, OfficeListColumns, traceId, ct).ConfigureAwait(false);
        if (offices.Failure is not null)
            return offices.Failure;

        var candidates = string.IsNullOrWhiteSpace(filingType)
            ? live.Types!
            : live.Types!.Where(f => string.Equals(f.Code, filingType.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

        var items = new List<IpLookupOffice>();
        foreach (var row in offices.Rows!)
        {
            var office = IpFilingTypeReader.ParseOffice(row);
            if (office.Code.Length > 0 && ValidAt(live.Types!, candidates, office, type).Count > 0)
                items.Add(new IpLookupOffice(office.Id, office.Code, IpFilingTypeReader.TextOf(row, OfficeNameColumn), office.Kind));
        }

        items.Sort((a, b) => string.Compare(a.Code, b.Code, StringComparison.OrdinalIgnoreCase));
        logger.LogInformation("[IP-LOOKUP] offices: {Count} returned (traceId={TraceId})", items.Count, traceId);
        return Results.Ok(new IpLookupOfficesResponse(items));
    }

    internal static async Task<IResult> FilingTypesAsync(
        [FromQuery] string? ipType,
        [FromQuery] string? office,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;
        if (!TryParseIpType(ipType, out var type))
            return Invalid("ipType is required: a choice value or patent, utilityModel, design, trademark or spc.", traceId);
        if (string.IsNullOrWhiteSpace(office))
            return Invalid("office is required: an ST.3 office code.", traceId);

        var live = await ReadLiveFilingTypesAsync(user, type, traceId, ct).ConfigureAwait(false);
        if (live.Failure is not null)
            return live.Failure;

        var officeRead = await ReadOfficeByCodeAsync(user, office.Trim(), traceId, ct).ConfigureAwait(false);
        if (officeRead.Failure is not null)
            return officeRead.Failure;

        // An unknown office code is an empty list (a picker with nothing to offer), not an error.
        var items = officeRead.Office is null
            ? new List<IpLookupFilingType>()
            : ValidAt(live.Types!, live.Types!, officeRead.Office, type)
                .Select(f => new IpLookupFilingType(f.Id, f.Code, live.Names[f.Id], ParentRuleWord(f.ParentRule), f.ParentSameOffice))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

        logger.LogInformation("[IP-LOOKUP] filing-types: {Count} returned (traceId={TraceId})", items.Count, traceId);
        return Results.Ok(new IpLookupFilingTypesResponse(items));
    }

    internal static async Task<IResult> AllowedParentsAsync(
        [FromQuery] string? filingType,
        [FromQuery] string? familyId,
        [FromQuery] string? office,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;
        if (string.IsNullOrWhiteSpace(filingType) || !FilingTypeCode.IsMatch(filingType.Trim()))
            return Invalid("filingType is required: a filing type code.", traceId);
        if (!Guid.TryParse(familyId, out var family) || family == Guid.Empty)
            return Invalid("familyId is required: the id of the family.", traceId);

        // ── The filing type (live ones only: a hidden or inactive filing type is not one the wizard can be on) ────────────
        var filingTypeRead = await ReadAsync(user,
            $"{FilingTypeEntitySet}?$select={FilingTypeIdColumn},{string.Join(",", FilingTypeListColumns)}" +
            $"&$filter=sprk_code eq '{filingType.Trim().ToUpperInvariant()}'",
            FilingTypeEntitySet, IpIdentity.FilingTypeTable, FilingTypeIdColumn, FilingTypeListColumns, traceId, ct).ConfigureAwait(false);
        if (filingTypeRead.Failure is not null)
            return filingTypeRead.Failure;
        var parsedFilingTypes = IpFilingTypeReader.ParseLiveFilingTypes(filingTypeRead.Rows!);
        if (parsedFilingTypes is null)
            return Unreadable("The filing type could not be read, so the list could not be decided.", traceId);
        if (parsedFilingTypes.Count != 1)
            return IpKeyFieldChange.Problem(StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound, "The filing type was not found.", traceId);
        var requested = parsedFilingTypes[0];

        if (requested.ParentRule == IpParentRule.None)
            return Results.Ok(new IpLookupAllowedParentsResponse([]));

        // ── The office, when the rule is "the parent sits at the same office" ───────────────────────────────────────────
        // A filing type valid at exactly one office (US-PAT-CON: "US") names the office itself, so the caller need not.
        IpOffice? officeRow = null;
        var officeCode = !string.IsNullOrWhiteSpace(office) ? office.Trim()
            : requested is { ParentSameOffice: true, OfficeCodes.Count: 1 } ? requested.OfficeCodes[0] : null;
        if (officeCode is not null)
        {
            var officeRead = await ReadOfficeByCodeAsync(user, officeCode, traceId, ct).ConfigureAwait(false);
            if (officeRead.Failure is not null)
                return officeRead.Failure;
            officeRow = officeRead.Office;
        }

        if (requested.ParentSameOffice && officeRow is null)
        {
            return Invalid(string.IsNullOrWhiteSpace(office)
                ? "office is required: this filing type's parent must be at the same office."
                : "office is not a known office, and this filing type's parent must be at the same office.", traceId);
        }

        // ── The family's rights the caller can read (closed ones too: the write path allows them as a parent), and their filing-type codes ──────────────────────────────
        string[] rightColumns = ["sprk_referencenumber", "sprk_applicationnumber", IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn),
            IpFilingTypeReader.LookupSelect(IpIdentity.OfficeColumn)];
        var rights = await ReadAsync(user,
            $"{RightEntitySet}?$select={RightIdColumn},{string.Join(",", rightColumns)}" +
            $"&$filter={IpFilingTypeReader.LookupSelect(IpFamilyInvariant.FamilyColumn)} eq {family:D}",
            RightEntitySet, IpFamilyInvariant.RightTable, RightIdColumn, rightColumns, traceId, ct).ConfigureAwait(false);
        if (rights.Failure is not null)
            return rights.Failure;

        var codes = await ReadAsync(user, $"{FilingTypeEntitySet}?$select={FilingTypeIdColumn},sprk_code",
            FilingTypeEntitySet, IpIdentity.FilingTypeTable, FilingTypeIdColumn, ["sprk_code"], traceId, ct).ConfigureAwait(false);
        if (codes.Failure is not null)
            return codes.Failure;
        var codeById = codes.Rows!.ToDictionary(r => r.Id, r => IpFilingTypeReader.TextOf(r, "sprk_code"));

        var items = new List<IpLookupParent>();
        foreach (var right in rights.Rows!)
        {
            var parentFilingTypeId = IpFilingTypeReader.LookupOf(right, IpIdentity.FilingTypeColumn);
            var parentOfficeId = IpFilingTypeReader.LookupOf(right, IpIdentity.OfficeColumn);
            var parentCode = parentFilingTypeId is { } id && codeById.TryGetValue(id, out var code) ? code : null;

            // The one parent rule of the write path, on a parent named: no finding = the filing type allows it.
            if (IpClassificationRules.ParentRule(requested, officeRow, parentNamed: true,
                    new IpClassificationRules.ParentInput(parentCode, parentOfficeId)) is not null)
            {
                continue;
            }

            items.Add(new IpLookupParent(right.Id, IpFilingTypeReader.TextOf(right, "sprk_referencenumber"),
                IpFilingTypeReader.TextOf(right, "sprk_applicationnumber"), parentCode, parentOfficeId));
        }

        items = items.OrderBy(i => i.ReferenceNumber, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Id).ToList();
        logger.LogInformation("[IP-LOOKUP] allowed-parents: {Count} of {Considered} rights of family {FamilyId} (traceId={TraceId})",
            items.Count, rights.Rows!.Count, family, traceId);
        return Results.Ok(new IpLookupAllowedParentsResponse(items));
    }

    /// <summary>The inventor-matches route's body. The name travels in the body, never the URL, so it reaches no request log (NFR-04, ADR-015).</summary>
    public sealed record IpLookupInventorMatchesRequest(string? Name, string? EmployerId);

    internal static Task<IResult> InventorMatchesAsync(
        [FromBody] IpLookupInventorMatchesRequest? request,
        [FromServices] IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct) =>
        MatchInventorsAsync(request?.Name, request?.EmployerId, user, httpContext, logger, ct);

    internal static async Task<IResult> MatchInventorsAsync(
        string? name,
        string? employerId,
        IDataverseUserClient user,
        HttpContext httpContext,
        ILogger<Program> logger,
        CancellationToken ct)
    {
        var traceId = httpContext.TraceIdentifier;
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength)
            return Invalid($"name is required (at most {MaxNameLength} characters).", traceId);

        Guid? employer = null;
        if (!string.IsNullOrWhiteSpace(employerId))
        {
            if (!Guid.TryParse(employerId, out var parsed) || parsed == Guid.Empty)
                return Invalid("employerId is not an id.", traceId);
            employer = parsed;
        }

        // Only the columns that are not column-secured: the name, employer and status. The caller's own read, so a caller with no read on
        // the table gets Dataverse's 403 and a row they cannot read is not in the answer.
        var employerSelect = IpFilingTypeReader.LookupSelect(InventorEmployerColumn);
        string[] columns = ["sprk_name", employerSelect, InventorStatusColumn];
        var read = await ReadAsync(user,
            $"{InventorEntitySet}?$select={InventorIdColumn},{string.Join(",", columns)}" +
            $"&$filter=statecode eq 0 and {employerSelect} eq {(employer is { } e ? e.ToString("D") : "null")}",
            InventorEntitySet, "sprk_ipinventor", InventorIdColumn, columns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return read.Failure;

        var candidates = read.Rows!.Select(row => new IpInventorCandidate(
            row.Id, IpFilingTypeReader.TextOf(row, "sprk_name") ?? string.Empty,
            IpFilingTypeReader.LookupOf(row, InventorEmployerColumn), IpFilingTypeReader.NumberOf(row, InventorStatusColumn)));
        var matches = IpInventorMatcher.Match(name, employer, candidates);

        // ADR-015: a count and the employer's id, never the name or a match.
        logger.LogInformation("[IP-LOOKUP] inventor-matches: {Count} of {Considered} inventors of employer {EmployerId} (traceId={TraceId})",
            matches.Count, read.Rows!.Count, employer, traceId);
        httpContext.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new IpLookupInventorMatchesResponse(matches
            .Select(m => new IpLookupInventorMatch(m.Inventor.Id, m.Inventor.Name, m.Inventor.EmployerId, m.Inventor.Status,
                m.Kind == IpInventorMatchKind.Exact ? "exact" : "normalized"))
            .ToList()));
    }

    // =====================================================================================
    // Shape filter and family target (allowed-parents)
    // =====================================================================================

    /// <summary>The shape filter of <c>allowed-parents</c>: a malformed request is a 400 before the family check, so it never becomes a 403.</summary>
    private static ValueTask<object?> ValidateParentLookupAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var query = context.HttpContext.Request.Query;
        var traceId = context.HttpContext.TraceIdentifier;
        if (string.IsNullOrWhiteSpace(query["filingType"]) || !FilingTypeCode.IsMatch(query["filingType"].ToString().Trim()))
            return ValueTask.FromResult<object?>(Invalid("filingType is required: a filing type code.", traceId));
        if (!Guid.TryParse(query["familyId"], out var family) || family == Guid.Empty)
            return ValueTask.FromResult<object?>(Invalid("familyId is required: the id of the family.", traceId));
        return next(context);
    }

    /// <summary>The record <c>allowed-parents</c> is authorized on: the family in the query. A request that names none is denied (a throw denies).</summary>
    private static ValueTask<(string EntitySet, Guid RecordId)?> ResolveFamilyAsync(EndpointFilterInvocationContext context) =>
        Guid.TryParse(context.HttpContext.Request.Query["familyId"], out var family) && family != Guid.Empty
            ? ValueTask.FromResult<(string, Guid)?>((FamilyEntitySet, family))
            : throw new InvalidOperationException("The request names no family.");

    // =====================================================================================
    // Pure helpers
    // =====================================================================================

    /// <summary>
    /// The filing types among <paramref name="candidates"/> valid for <paramref name="ipType"/> at <paramref name="office"/>: the write path's
    /// office and IP type rule, and its generic-shadow rule over <paramref name="live"/> (all the live filing types of the type). Pure; the
    /// two list routes both use it, so they cannot disagree.
    /// </summary>
    internal static IReadOnlyList<IpFilingType> ValidAt(
        IReadOnlyList<IpFilingType> live, IEnumerable<IpFilingType> candidates, IpOffice office, long ipType) =>
        candidates
            .Where(f => IpClassificationRules.OfficeAndType(f, office, ipType) is null
                        && IpClassificationRules.GenericShadowed(f, office, live) is null)
            .ToList();

    /// <summary>An IP type from a request: the choice value (659490000 to 659490004) or its word.</summary>
    internal static bool TryParseIpType(string? text, out long ipType)
    {
        ipType = 0;
        var trimmed = text?.Trim().Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty);
        if (string.IsNullOrEmpty(trimmed))
            return false;
        if (IpTypeByWord.TryGetValue(trimmed, out ipType))
            return true;
        return long.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out ipType) && IpTypeByWord.Values.Contains(ipType);
    }

    private static string ParentRuleWord(IpParentRule rule) => rule switch
    {
        IpParentRule.Required => "required",
        IpParentRule.Optional => "optional",
        _ => "none",
    };

    // =====================================================================================
    // Reads, as the caller
    // =====================================================================================

    internal sealed record ListRead(List<Entity>? Rows, IResult? Failure);

    private sealed record LiveFilingTypes(IReadOnlyList<IpFilingType>? Types, IReadOnlyDictionary<Guid, string> Names, IResult? Failure);

    private sealed record OfficeRead(IpOffice? Office, IResult? Failure);

    /// <summary>
    /// The live (active, not hidden) filing types of <paramref name="ipType"/> as the caller reads them, parsed, and each one's display name
    /// (the firm's name where it set one). A live row the rules cannot parse is a reference-data fault: 500, never a shorter list.
    /// </summary>
    private static async Task<LiveFilingTypes> ReadLiveFilingTypesAsync(IDataverseUserClient user, long ipType, string traceId, CancellationToken ct)
    {
        var read = await ReadAsync(user,
            $"{FilingTypeEntitySet}?$select={FilingTypeIdColumn},{string.Join(",", FilingTypeListColumns)}" +
            $"&$filter=statecode eq 0 and sprk_iptype eq {ipType.ToString(CultureInfo.InvariantCulture)}",
            FilingTypeEntitySet, IpIdentity.FilingTypeTable, FilingTypeIdColumn, FilingTypeListColumns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new LiveFilingTypes(null, new Dictionary<Guid, string>(), read.Failure);

        var live = IpFilingTypeReader.ParseLiveFilingTypes(read.Rows!);
        if (live is null)
        {
            return new LiveFilingTypes(null, new Dictionary<Guid, string>(),
                Unreadable("A filing type could not be read, so the list could not be decided.", traceId));
        }

        var names = new Dictionary<Guid, string>();
        foreach (var row in read.Rows!)
        {
            var firm = IpFilingTypeReader.TextOf(row, "sprk_firmnameoverride");
            names[row.Id] = !string.IsNullOrWhiteSpace(firm) ? firm.Trim() : IpFilingTypeReader.TextOf(row, "sprk_name")?.Trim() ?? string.Empty;
        }

        return new LiveFilingTypes(live, names, null);
    }

    /// <summary>The active office with ST.3 code <paramref name="code"/>; <c>null</c> when none (an unknown code, or one of the wrong shape: never put in a filter).</summary>
    private static async Task<OfficeRead> ReadOfficeByCodeAsync(IDataverseUserClient user, string code, string traceId, CancellationToken ct)
    {
        if (!OfficeCode.IsMatch(code))
            return new OfficeRead(null, null);

        var read = await ReadAsync(user,
            $"{OfficeEntitySet}?$select={OfficeIdColumn},{string.Join(",", OfficeListColumns)}&$filter=statecode eq 0 and sprk_st3code eq '{code.ToUpperInvariant()}'",
            OfficeEntitySet, IpFilingTypeReader.OfficeTable, OfficeIdColumn, OfficeListColumns, traceId, ct).ConfigureAwait(false);
        if (read.Failure is not null)
            return new OfficeRead(null, read.Failure);
        return new OfficeRead(read.Rows!.Count == 0 ? null : IpFilingTypeReader.ParseOffice(read.Rows[0]), null);
    }

    /// <summary>
    /// One list read as the caller, as entities in the caller reader's text form. A failed read keeps the caller's own status; an answer that
    /// is not a list, a row with no id, or a list that continues on another page (this route reads one page and never presents it as the
    /// whole) is 500 <see cref="IpErrorCodes.CheckFailed"/>.
    /// </summary>
    internal static async Task<ListRead> ReadAsync(
        IDataverseUserClient user, string url, string entitySet, string table, string idColumn, IEnumerable<string> columns, string traceId,
        CancellationToken ct)
    {
        var answer = await user.GetAsync(url, ct).ConfigureAwait(false);
        if (!answer.IsSuccess)
            return new ListRead(null, ReadFailure(answer, traceId));

        if (answer.Body is not { ValueKind: JsonValueKind.Object } body
            || !body.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array
            || body.TryGetProperty("@odata.nextLink", out _)
            || IpCallerFilingTypeReads.ToEntities(value, table, idColumn, columns) is not { } entities)
        {
            return new ListRead(null, Unreadable($"A read of {entitySet} could not be completed in one page, so the list could not be decided.", traceId));
        }

        return new ListRead(entities, null);
    }

    /// <summary>The caller's own Dataverse failure on a read: 401/403 as 403, 404, 429 kept; a bad query is our fault (500); anything else 503. Never its text.</summary>
    private static IResult ReadFailure(DataverseUserResponse failure, string traceId) => failure.StatusCode switch
    {
        StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => Problem(StatusCodes.Status403Forbidden,
            failure.ErrorCode ?? IpErrorCodes.CheckFailed, "You do not have permission to read this data.", traceId),
        StatusCodes.Status404NotFound => IpKeyFieldChange.NotFound(traceId),
        StatusCodes.Status429TooManyRequests => Problem(StatusCodes.Status429TooManyRequests, failure.ErrorCode ?? IpErrorCodes.CheckFailed,
            "Dataverse is busy. Try again in a moment.", traceId),
        StatusCodes.Status400BadRequest => Unreadable("The list could not be read.", traceId),
        _ => Problem(StatusCodes.Status503ServiceUnavailable, failure.ErrorCode ?? IpErrorCodes.CheckFailed,
            "Dataverse could not be reached. Try again in a few minutes.", traceId),
    };

    private static IResult Invalid(string detail, string traceId) =>
        Problem(StatusCodes.Status400BadRequest, ParameterInvalidCode, detail, traceId);

    internal static IResult Unreadable(string detail, string traceId, string? title = null) =>
        Problem(StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed, detail, traceId, title);

    /// <summary>
    /// ProblemDetails with the IP code as <c>errorCode</c> and <c>reasonCode</c> (ADR-019), like the IP write path's. <paramref name="title"/>
    /// names a 500 for a caller that is not a lookup (the family wizard, task 036); the other statuses keep their fixed titles.
    /// </summary>
    internal static IResult Problem(int status, string code, string detail, string traceId, string? title = null) =>
        Results.Problem(statusCode: status, title: status switch
        {
            StatusCodes.Status400BadRequest => "Invalid request",
            StatusCodes.Status403Forbidden => "Not permitted",
            StatusCodes.Status404NotFound => "Not found",
            StatusCodes.Status429TooManyRequests => "Too many requests",
            StatusCodes.Status501NotImplemented => "Not implemented",
            StatusCodes.Status503ServiceUnavailable => "Service unavailable",
            _ => title ?? "Lookup failed",
        }, detail: detail, extensions: new Dictionary<string, object?>
        {
            ["errorCode"] = code,
            ["reasonCode"] = code,
            ["correlationId"] = traceId,
        });
}
