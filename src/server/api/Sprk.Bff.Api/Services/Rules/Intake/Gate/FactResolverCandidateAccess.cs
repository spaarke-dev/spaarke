using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip.Reading;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Intake.ReviewQueue;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Rules.Intake.Gate;

/// <summary>
/// The caller checks of a candidate (tasks 500 and 500b). The read check of one right is answered by the fact resolver's own record-security stance (task 400, ADR-003): the
/// IP module checks the signed-in user's access to the right and answers "not found" for a right the user cannot read, the same value as one
/// that does not exist.
/// </summary>
/// <remarks>
/// <para><b>Lazy.</b> The resolver is taken from the service provider on use, not in the constructor: the fact selector refuses to be built
/// outside Development and Testing while the IP fact source (IP task 061) is not wired (<c>FactResolverSelector</c>), and a constructor
/// dependency would fail every consumer of the gate at build time. A resolver that cannot be built here is "unavailable" to the dispositions,
/// never "readable".</para>
/// <para><b>Many rights (task 500b).</b> A list asks which rights the caller can read by one Dataverse query as the caller, <see cref="RightsPerQuery"/> rights
/// at a time, and one more for the families they name: a right counts when the caller can read it and its family. Of a right that
/// was read and names no family it is not known. Dataverse applies its own record security.
/// Only a set that is known to be whole is an answer; for anything else each right it was asked about is
/// "not answered". Only the internal callers a route admits get here (<c>RequireInternalCallerAsync</c>). A card and a disposition ask the resolver for their one
/// right.</para>
/// <para><b>To record (task 500b).</b> <see cref="CandidateAuthorization.DecideRecordAsync"/>, the ordinary create's check, for the request that is running. It
/// answers no without one, or when that request is not <c>caller</c>'s.</para>
/// <para><b>The Actions already there (task 500b)</b> are looked for as the caller, so one they cannot read is not found. Up to <see cref="MaxActions"/> are
/// answered; more is "unavailable", never a part of them.</para>
/// <para><b>By user id (task 500b).</b> <see cref="CanUserReadAsync"/> answers for the user it names, never for the caller: an enabled, internal person
/// (<see cref="InternalShareEndpoints.ClassifyEligibility"/>), whom <see cref="NotificationRecipientAccess.CheckAsync"/> lets read the right and its family, and whom
/// no list keeps from a family of the right, a parent right or a family of a parent right (<see cref="NotificationRecipientAccess.CheckNoAccessAsync"/>, over the
/// walk of <see cref="IpRightParents"/>). One refusal is no, whatever else could not be asked. Without one, anything that could not be asked is "unavailable",
/// and so is a right of the walk that names no family.</para>
/// </remarks>
internal sealed class FactResolverCandidateAccess : ICandidateAccess
{
    /// <summary>The most rights one query names.</summary>
    internal const int RightsPerQuery = 100;

    /// <summary>The most Actions of one type and date on one right that are answered: more than a person compares, and about 2 KB of the payload.</summary>
    internal const int MaxActions = 50;

    private const string FamilyLookup = "sprk_familyid";
    private const string FamilyColumn = $"_{FamilyLookup}_value";
    private const string UserTable = "systemuser";

    /// <summary>What the eligibility rule reads of a user.</summary>
    private static readonly string[] UserColumns = ["isdisabled", "accessmode", "applicationid", "sprk_isexternal"];

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;

    public FactResolverCandidateAccess(IServiceProvider services, TimeProvider time)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<bool> CanCallerReadAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (rightId == Guid.Empty)
            return false;

        IFactResolver resolver;
        try
        {
            resolver = _services.GetRequiredService<IFactResolver>();
        }
        catch (Exception ex) when (ex is InvalidOperationException)
        {
            throw new CandidateUnavailableException("The fact resolver cannot be built here.");
        }

        var result = await resolver.ResolveAsync(new FactRequest
        {
            RightId = rightId,
            AsOf = Instant.FromDateTimeOffset(_time.GetUtcNow()),
            Caller = FactCaller.ForUser(caller),
        }, ct).ConfigureAwait(false);
        return result.Status == FactResolutionStatus.Resolved;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadManyAsync(IReadOnlyCollection<Guid> rightIds, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rightIds);
        ArgumentNullException.ThrowIfNull(caller);
        var answers = new Dictionary<Guid, bool?>();
        foreach (var chunk in rightIds.Distinct().Chunk(RightsPerQuery))
        {
            var rights = await ReadableAsync("sprk_iprights", "sprk_iprightid", chunk, caller, FamilyColumn, ct).ConfigureAwait(false);
            var families = rights?.Values.OfType<Guid>().Distinct().ToArray() ?? [];
            var readable = families.Length == 0
                ? new Dictionary<Guid, Guid?>()
                : await ReadableAsync("sprk_ipfamilies", "sprk_ipfamilyid", families, caller, null, ct).ConfigureAwait(false);
            foreach (var id in chunk)
            {
                answers[id] = rights is null ? null
                    : !rights.TryGetValue(id, out var family) ? false
                    : family is { } named ? readable?.ContainsKey(named) : null;
            }
        }

        return answers;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, bool?>> CanCallerReadTasksAsync(IReadOnlyCollection<Guid> taskIds, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(taskIds);
        ArgumentNullException.ThrowIfNull(caller);
        var answers = new Dictionary<Guid, bool?>();
        foreach (var chunk in taskIds.Distinct().Chunk(RightsPerQuery))
        {
            var readable = await ReadableAsync("sprk_events", EngineEventColumns.Table + "id", chunk, caller, null, ct).ConfigureAwait(false);
            foreach (var id in chunk)
                answers[id] = readable?.ContainsKey(id);
        }

        return answers;
    }

    /// <inheritdoc />
    public async Task<bool> CanCallerRecordAsync(Guid rightId, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return rightId != Guid.Empty && RequestOf(caller) is { } http
               && await CandidateAuthorization.DecideRecordAsync(http, rightId, ct).ConfigureAwait(false)
               == RecordRouteAccessAuthorizationFilter.DeclaredTargetAccess.Allowed;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> FindReadableActionsAsync(CandidateKey key, ClaimsPrincipal caller, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(caller);
        if (!DocketCandidate.IsWellFormedCode(key.ActionTypeCode))
            throw new ArgumentException("The Action type code is not well formed.", nameof(key));

        // A cancelled Action does not count: another of its type and date takes its place.
        var date = key.OfficeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var filter = $"{EngineEventRegardingLock.TypeCodeColumn} eq '{key.ActionTypeCode}' and {EngineEventColumns.BaseDate} eq {date}"
                     + $" and (_{EngineEventRegardingLock.RightColumn}_value eq {key.RightId:D} or _{EngineEventColumns.EngineRight}_value eq {key.RightId:D})"
                     + $" and statuscode ne {EventStatusCode.Cancelled}";
        var rows = await ReadAsCallerAsync(
                $"sprk_events?$select={EngineEventColumns.Table}id&$filter={Uri.EscapeDataString(filter)}&$orderby=createdon,{EngineEventColumns.Table}id&$top={MaxActions + 1}",
                caller, ct).ConfigureAwait(false)
            ?? throw new CandidateUnavailableException("The right's Actions could not be read.");
        if (rows.Count > MaxActions)
        {
            _services.GetService<ILogger<FactResolverCandidateAccess>>()?
                .LogWarning("[RULES-REVIEW] right {RightId}: more Actions of one type and date than are answered ({MaxActions}); the candidate is not recorded.", key.RightId, MaxActions);
            throw new CandidateUnavailableException("The right has more Actions of the type and date than are answered.");
        }

        return rows.Select(row => IdOf(row, EngineEventColumns.Table + "id") ?? throw new CandidateUnavailableException("An Action of the right was answered without its id."))
            .Distinct().ToList();
    }

    /// <summary>Which of <paramref name="ids"/> the caller can read, each with the lookup <paramref name="lookup"/> names; null when that is not known.</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid?>?> ReadableAsync(
        string entitySet, string idColumn, IReadOnlyCollection<Guid> ids, ClaimsPrincipal caller, string? lookup, CancellationToken ct)
    {
        IReadOnlyList<JsonElement>? rows;
        try
        {
            var select = lookup is null ? idColumn : $"{idColumn},{lookup}";
            rows = await ReadAsCallerAsync($"{entitySet}?$select={select}&$filter={Uri.EscapeDataString(SignalReadService.InFilter(idColumn, ids))}", caller, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _services.GetService<ILogger<FactResolverCandidateAccess>>()?
                .LogWarning("[RULES-REVIEW] the read of {EntitySet} as the caller faulted ({ExceptionType}).", entitySet, ex.GetType().Name);
            return null;
        }

        var readable = new Dictionary<Guid, Guid?>();
        foreach (var row in rows ?? [])
        {
            // Every row must carry what was selected: a right without its family column is not a right without a family.
            if (IdOf(row, idColumn) is not { } id || (lookup is not null && !row.TryGetProperty(lookup, out _)))
                return null;
            readable[id] = lookup is null ? null : IdOf(row, lookup);
        }

        return rows is null ? null : readable;
    }

    /// <summary>The rows of one read as <paramref name="caller"/>. No Read on the table is no rows; any other answer that is not a whole list is null.</summary>
    private async Task<IReadOnlyList<JsonElement>?> ReadAsCallerAsync(string path, ClaimsPrincipal caller, CancellationToken ct)
    {
        if (RequestOf(caller) is null)
            return null;
        var response = await _services.GetRequiredService<IDataverseUserClient>().GetAsync(path, ct).ConfigureAwait(false);
        if (!response.IsSuccess)
            return response.ErrorCode == DataverseUserClientErrorCodes.AccessDenied ? [] : null;
        return response.Body is { ValueKind: JsonValueKind.Object } body
               && body.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array
               && !body.TryGetProperty("@odata.nextLink", out _)
            ? [.. value.EnumerateArray()]
            : null;
    }

    /// <summary>The running request, when it is <paramref name="caller"/>'s own: the reads and checks above run on its token.</summary>
    private HttpContext? RequestOf(ClaimsPrincipal caller) =>
        _services.GetService<IHttpContextAccessor>()?.HttpContext is { } http && ReferenceEquals(http.User, caller) ? http : null;

    private static Guid? IdOf(JsonElement row, string column) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(column, out var value) && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty
            ? id
            : null;

    /// <inheritdoc />
    public async Task<bool> CanUserReadAsync(Guid rightId, Guid userId, CancellationToken ct)
    {
        if (rightId == Guid.Empty || userId == Guid.Empty)
            return false;

        try
        {
            var entities = _services.GetRequiredService<IGenericEntityService>();
            return await IsInternalPersonAsync(entities, userId, ct).ConfigureAwait(false)
                   && await ReadsRightAndNothingAboveRefusesAsync(entities, rightId, userId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not CandidateUnavailableException && (ex is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            _services.GetService<ILogger<FactResolverCandidateAccess>>()?
                .LogWarning("[RULES-REVIEW] whether a named user can read right {RightId} could not be told ({ExceptionType}).", rightId, ex.GetType().Name);
            throw new CandidateUnavailableException("Whether the user can read the right could not be told.");
        }
    }

    /// <summary>Whether the user is there, enabled, a person and not external.</summary>
    private static async Task<bool> IsInternalPersonAsync(IGenericEntityService entities, Guid userId, CancellationToken ct) =>
        await RowAsync(entities, UserTable, userId, UserColumns, ct).ConfigureAwait(false) is { } user
        && InternalShareEndpoints.ClassifyEligibility(
            user.GetAttributeValue<bool?>("isdisabled"),
            user.GetAttributeValue<OptionSetValue>("accessmode")?.Value,
            user.GetAttributeValue<Guid?>("applicationid") is { } application && application != Guid.Empty ? application : null,
            user.GetAttributeValue<bool?>("sprk_isexternal"),
            rootIsRestricted: true) == InternalShareEndpoints.ShareEligibility.Eligible;

    private async Task<bool> ReadsRightAndNothingAboveRefusesAsync(IGenericEntityService entities, Guid rightId, Guid userId, CancellationToken ct)
    {
        var lookups = SecureChildLineage.Children[IpRightParents.RightTable].Lookups;
        if (await RowAsync(entities, IpRightParents.RightTable, rightId, [.. lookups.Keys], ct).ConfigureAwait(false) is not { } right)
            return false;

        var access = _services.GetRequiredService<NotificationRecipientAccess>();
        var asked = new HashSet<(string Table, Guid Id)>();
        var told = true;
        async Task<bool> RefusedAsync(string table, Guid id, bool toRead)
        {
            if (!asked.Add((table, id)))
                return false;
            var decision = toRead
                ? await access.CheckAsync(userId, table, id, ct).ConfigureAwait(false)
                : await access.CheckNoAccessAsync(userId, table, id, ct).ConfigureAwait(false);
            told &= decision is NotificationRecipientDecision.Allowed or NotificationRecipientDecision.Refused;
            return decision == NotificationRecipientDecision.Refused;
        }

        if (await RefusedAsync(IpRightParents.RightTable, rightId, toRead: true).ConfigureAwait(false))
            return false;
        if (NamedBy(right, FamilyLookup) is { } family && await RefusedAsync(lookups[FamilyLookup], family, toRead: true).ConfigureAwait(false))
            return false;

        var parents = await IpRightParents.ReadAsync(entities, [right], ct).ConfigureAwait(false);
        var walk = parents.From(right);
        bool? moved;
        do
        {
            told &= NamedBy(walk.Current, FamilyLookup) is not null;
            foreach (var (column, table) in lookups)
            {
                if (table == IpRightParents.RightTable || NamedBy(walk.Current, column) is not { } named)
                    continue;
                told &= parents.Find(table, named) is not null;
                if (await RefusedAsync(table, named, toRead: false).ConfigureAwait(false))
                    return false;
            }

            moved = walk.Up();
            if (moved == true && await RefusedAsync(IpRightParents.RightTable, walk.Current.Id, toRead: false).ConfigureAwait(false))
                return false;
        }
        while (moved == true);

        if (moved is null || !told)
        {
            _services.GetService<ILogger<FactResolverCandidateAccess>>()?
                .LogWarning("[RULES-REVIEW] whether a named user can read right {RightId} could not be told; whole walk: {Whole}.", rightId, moved is not null);
            throw new CandidateUnavailableException("Whether the user can read the right could not be told.");
        }

        return true;
    }

    private static Guid? NamedBy(Entity row, string column) =>
        row.GetAttributeValue<EntityReference>(column) is { } named && named.Id != Guid.Empty ? named.Id : null;

    /// <summary>One row read as the application, or null when there is none.</summary>
    internal static async Task<Entity?> RowAsync(IGenericEntityService entities, string table, Guid id, string[] columns, CancellationToken ct)
    {
        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(columns), TopCount = 1 };
        query.Criteria.AddCondition(table + "id", ConditionOperator.Equal, id);
        var rows = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        return rows.Entities.FirstOrDefault(row => row.Id == id);
    }
}
