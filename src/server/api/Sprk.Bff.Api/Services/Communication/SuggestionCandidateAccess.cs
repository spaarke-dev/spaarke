using System.Text.Json;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;

namespace Sprk.Bff.Api.Services.Communication;

/// <summary>
/// The Association Engine's suggestion preview, scoped to what the CALLER may read (unified-access-control-r2
/// task 161). Shared by <c>POST /api/communications/{id}/suggest-associations</c> and
/// <c>GET /api/office/communications/by-message-id/{internetMessageId}/suggestions</c>, so the two previews of the
/// same engine cannot disagree about what a caller is shown.
/// </summary>
/// <remarks>
/// <para><b>MOVED, not copied</b>, from <c>OfficeCommunicationsEndpoints.ResolveCandidateNamesAsync</c> (task 127,
/// #1020), which read each candidate's display name through the DELEGATED client and dropped the NAME of a record
/// the caller could not read — but still returned that record's id, entity, confidence and provenance in the
/// payload. Task 127's criterion ("the suggestions response contains no candidate the caller cannot read — neither
/// name nor id") was therefore not met by the code. Here an unreadable candidate is removed from the decision
/// itself.</para>
/// <para><b>Trimmed before the ladder, not after.</b> The candidates are admitted through
/// <see cref="IncomingAssociationResolver.EvaluateAsync(NormalizedMessage, AssociationContext, Func{IReadOnlyList{EntityReference}, CancellationToken, Task{IReadOnlyCollection{EntityReference}}}, CancellationToken)"/>,
/// so <c>Status</c>, <c>AutoFileEligible</c> and each candidate's <c>Conflict</c> / <c>Written</c> flag are computed
/// over the readable set only — an "Ambiguous" status cannot reveal a hidden second candidate. The engine's
/// evaluate path is not forked (ADR-045): the same rungs and ladder run; only the target set the final decision
/// sees is restricted.</para>
/// <para><b>Reads.</b> Each distinct candidate is read once, AS THE CALLER, exactly as task 127 did:
/// <c>{entitySet}({id})?$select={primaryName}</c> through <see cref="IDataverseUserClient"/> (OBO, no app-only
/// fallback). A candidate whose read does not succeed, or whose type has no entity set in
/// <see cref="RegardingNameFields"/>, is removed. A missing caller context (no bearer token / no OBO) fails the
/// whole request — never an empty, plausible-looking list.</para>
/// <para><b>Record numbers.</b> Provenance stores ids, not display values, so the record number a reader sees is read
/// here, at display time, in the SAME request: when the caller passes the record-type catalog, the read selects the
/// table's reference-number column too (<c>$select={primaryName},{numberColumn}</c>). The column comes from the
/// table's <c>sprk_recordtype_ref</c> row (<see cref="RegardingRecordType.RecordNumberFieldOf"/>, the source every
/// regarding writer uses), read once per table per request; a table whose row names no column gets no number. The
/// catalog row is configuration (which column holds the number), read app-only as every writer reads it; the number
/// VALUE comes only from the caller's own read, so a record the caller cannot read has no number. If Dataverse rejects
/// the combined read as malformed (400 — a catalog naming a column this environment does not have), the name is read
/// again on its own, so a bad catalog row costs the number, never the candidate.</para>
/// <para><b>No id survives elsewhere.</b> A structural signal or a contributor whose provenance text names a
/// removed candidate's id is removed with it, so a string search of the serialized response finds no removed id.</para>
/// <para><b>§11.</b> Existing: <c>ResolveCandidateNamesAsync</c> (private to the Office endpoints file). Extension:
/// this IS that method, moved so two endpoint files can share it — leaving it private would force a second copy in
/// <c>CommunicationEndpoints.cs</c>. Cost of doing nothing: the suggest route returns, and the Office route keeps
/// returning, the engine's suggested matters for records the caller cannot open.</para>
/// </remarks>
internal static class SuggestionCandidateAccess
{
    /// <summary>
    /// The caller-scoped preview: the trimmed engine projection plus the display names and record numbers, each keyed
    /// by candidate id (<c>targetId</c>, GUID "D" form). Both come only from the caller's own read.
    /// </summary>
    internal sealed record CallerScopedSuggestions(
        SuggestAssociationsResponse Suggestions,
        IReadOnlyDictionary<string, string> Names,
        IReadOnlyDictionary<string, string> Numbers);

    /// <summary>
    /// Evaluates the engine for <paramref name="message"/> restricted to the regarding records the caller can read,
    /// and returns the projection with their display names and record numbers.
    /// </summary>
    /// <param name="recordTypes">
    /// The record-type catalog that names each table's reference-number column, or <c>null</c> for a caller that shows
    /// no numbers (the read then selects the name only, as before).
    /// </param>
    /// <exception cref="SdapProblemException">403 when the caller has no user context for the delegated reads.</exception>
    internal static async Task<CallerScopedSuggestions> EvaluateForCallerAsync(
        Guid communicationId,
        NormalizedMessage message,
        AssociationContext context,
        IncomingAssociationResolver associationResolver,
        IDataverseUserClient userClient,
        ICommunicationDataverseService? recordTypes,
        ILogger logger,
        CancellationToken ct)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var numbers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var numberFields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var removedIds = new HashSet<Guid>();

        var decision = await associationResolver.EvaluateAsync(
            message,
            context,
            async (proposed, innerCt) =>
            {
                var admitted = new List<EntityReference>(proposed.Count);
                foreach (var target in proposed)
                {
                    var numberField = await NumberFieldAsync(recordTypes, target, numberFields, logger, innerCt);
                    var (readable, name, number) = await ReadAsCallerAsync(userClient, target, numberField, logger, innerCt);
                    if (!readable)
                    {
                        removedIds.Add(target.Id);
                        continue;
                    }

                    admitted.Add(target);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names[target.Id.ToString("D")] = name;
                    }

                    if (!string.IsNullOrWhiteSpace(number))
                    {
                        numbers[target.Id.ToString("D")] = number;
                    }
                }

                return admitted;
            },
            ct);

        var projection = SuggestAssociationsResponse.FromDecision(communicationId, decision);
        return new CallerScopedSuggestions(Scrub(projection, removedIds), names, numbers);
    }

    /// <summary>
    /// The reference-number column the record-type catalog names for <paramref name="target"/>'s table, or <c>null</c>
    /// (no catalog passed, a table the preview cannot read, no catalog row, a row naming no column, or a catalog read
    /// that faulted). Read once per table per request (<paramref name="cache"/>).
    /// </summary>
    private static async Task<string?> NumberFieldAsync(
        ICommunicationDataverseService? recordTypes,
        EntityReference target,
        Dictionary<string, string?> cache,
        ILogger logger,
        CancellationToken ct)
    {
        if (recordTypes is null)
        {
            return null;
        }

        var logicalName = (target.LogicalName ?? string.Empty).Trim().ToLowerInvariant();
        if (RegardingNameFields.EntitySetName(logicalName) is null)
        {
            return null; // the candidate is removed without a read, so no column is needed
        }

        if (cache.TryGetValue(logicalName, out var cached))
        {
            return cached;
        }

        string? numberField = null;
        try
        {
            numberField = RegardingRecordType.RecordNumberFieldOf(await recordTypes.QueryRecordTypeRefAsync(logicalName, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Non-fatal: the candidates of this table are shown without a number.
            logger.LogWarning(ex, "sprk_recordtype_ref read failed for {Entity}; suggestion candidates get no record number", logicalName);
        }

        cache[logicalName] = numberField;
        return numberField;
    }

    /// <summary>
    /// Reads one candidate AS THE CALLER, selecting its name and, when <paramref name="numberField"/> is given, its
    /// reference number in the same request. <c>(true, name, number)</c> when the read succeeds (either may be blank);
    /// <c>(false, null, null)</c> when the type has no entity set, the id is empty, or Dataverse refuses or cannot find
    /// the row. Throws when there is no caller context at all.
    /// </summary>
    private static async Task<(bool Readable, string? Name, string? Number)> ReadAsCallerAsync(
        IDataverseUserClient userClient, EntityReference target, string? numberField, ILogger logger, CancellationToken ct)
    {
        var logicalName = (target.LogicalName ?? string.Empty).Trim().ToLowerInvariant();
        var entitySet = RegardingNameFields.EntitySetName(logicalName);
        var nameField = RegardingNameFields.PrimaryNameField(logicalName);
        if (entitySet is null || nameField is null || target.Id == Guid.Empty)
        {
            logger.LogDebug("Suggestion candidate type {Entity} has no live-verified entity set; removing it", logicalName);
            return (false, null, null);
        }

        if (string.Equals(numberField, nameField, StringComparison.Ordinal))
        {
            numberField = null;
        }

        var select = numberField is null
            ? Uri.EscapeDataString(nameField)
            : $"{Uri.EscapeDataString(nameField)},{Uri.EscapeDataString(numberField)}";
        var response = await userClient.GetAsync($"{entitySet}({target.Id})?$select={select}", ct);

        if (!response.IsSuccess && numberField is not null && response.StatusCode == StatusCodes.Status400BadRequest)
        {
            // A malformed query, not a refusal: the catalog names a column this table does not have. Read the name on
            // its own so the catalog costs the number, never the candidate.
            logger.LogWarning(
                "Suggestion candidate read rejected for {Entity} with number column '{NumberField}'; reading the name alone",
                logicalName, numberField);
            numberField = null;
            response = await userClient.GetAsync(
                $"{entitySet}({target.Id})?$select={Uri.EscapeDataString(nameField)}", ct);
        }

        if (response.IsSuccess)
        {
            return response.Body is { } row
                ? (true, ReadString(row, nameField), numberField is null ? null : ReadString(row, numberField))
                : (true, null, null);
        }

        if (response.ErrorCode is DataverseUserClientErrorCodes.UserContextRequired
            or DataverseUserClientErrorCodes.OboNotConfigured
            or DataverseUserClientErrorCodes.OboExchangeFailed)
        {
            // Fail closed: without the caller's own context nothing can be shown — never an empty list that reads
            // as "the engine found nothing".
            throw new SdapProblemException(
                code: "SUGGESTIONS_CALLER_CONTEXT_REQUIRED",
                title: "Forbidden",
                detail: "The suggestions cannot be evaluated without the caller's own Dataverse context.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        // 403/404 (and any other refusal) is the control working: the caller may not read this candidate.
        logger.LogDebug(
            "Suggestion candidate {Entity} {Id} not readable by caller (HTTP {StatusCode}); removing it",
            logicalName, target.Id, response.StatusCode);
        return (false, null, null);
    }

    /// <summary>
    /// Removes every candidate whose target was removed, and every signal and contributor whose text names a removed
    /// candidate's id. An <c>attachment-document:</c> contributor names its target through <c>targetid=</c>, so it is
    /// removed with its target wherever it appears. Contributor strings carry ids, not display values, so nothing
    /// else in a kept contributor can name a removed candidate.
    /// </summary>
    internal static SuggestAssociationsResponse Scrub(SuggestAssociationsResponse response, IReadOnlySet<Guid> removedIds)
    {
        if (removedIds.Count == 0)
        {
            return response;
        }

        var needles = removedIds
            .SelectMany(id => new[] { id.ToString("D"), id.ToString("N") })
            .ToArray();

        bool Mentions(string? text) =>
            !string.IsNullOrEmpty(text) && needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));

        return response with
        {
            Candidates = response.Candidates
                .Where(c => !Guid.TryParse(c.TargetId, out var id) || !removedIds.Contains(id))
                .Select(c => c with
                {
                    Contributors = c.Contributors.Where(k => !Mentions(k.Provenance)).ToArray(),
                })
                .ToArray(),
            Signals = response.Signals
                .Where(s => !Mentions(s.Provenance) && !Mentions(s.Category) && !s.Obligations.Any(Mentions))
                .ToArray(),
        };
    }

    private static string? ReadString(JsonElement row, string property)
        => row.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
