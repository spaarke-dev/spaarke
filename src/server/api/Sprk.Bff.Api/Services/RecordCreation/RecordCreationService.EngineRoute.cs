using System.Text.Json;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.RecordCreation;

/// <summary>
/// spaarke-rules-engine-r1 task 402 (FR-14, FR-17; owner question Q-305-1; unified-access-control-r2 conditions C2 and C3 of 2026-12-09):
/// the engine's create of an <c>sprk_event</c> row through this service, and the origin refusal every other create asks.
/// </summary>
/// <remarks>
/// <para><b>The exemption is narrow (C2).</b> A create whose request carries a KNOWN <see cref="RecordCreationRequest.EngineRoute"/>
/// (a defined run kind and a run id), from the system principal, of <c>sprk_event</c>, is not refused the engine's stamp columns
/// (<see cref="EngineEventColumns.WriterOnly"/>) and may name the origin Engine (<c>sprk_source</c> = 5). Nothing else changes for it:
/// the table's server-owned columns, the app-only document refusal, step 4½ to step 12 (the owner through the ownership resolver, the
/// core-ancestor stamp, the filing rules, the Access Permission floor, secure-if-filed-under-secure) all run as for any system create.</para>
/// <para><b>Keyed on a typed route, never on the payload (C3).</b> The exemption reads only the request's <see cref="EngineRunRoute"/>,
/// which no HTTP body, header or column can carry: the request type is internal and only <see cref="EngineEventWriter"/> sets it
/// (ArchTest <c>EngineEventWriterCallerGuardTests</c> pins who may call the writer and who may name the route). A create from any other
/// route that names a stamp column is refused as before (task 305), and one naming the origin Engine is refused here (Q-305-1).</para>
/// <para><b>The claim (task 402).</b> An engine create carries <c>sprk_intentkey</c>, which holds the alternate key
/// <c>sprk_event_intentkey</c>. A second create of the same intent is refused whole by Dataverse; for an engine create that duplicate
/// is the answer "already claimed" (<see cref="EngineClaimHeldCode"/>), never a fault, and nothing is written.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the system principal of this service, and the
/// route-authorised lookups (<c>RecordCreationService.RouteAuthorized.cs</c>), the precedent for a typed, route-set exemption. (2)
/// Extension: one optional request field and one column filter extend the one server create instead of a second create path, so the
/// engine's rows get every ownership and access rule the other creates get. (3) Cost of doing nothing: the engine cannot create its
/// stamped Tasks (FR-14) without a create path that skips the ownership and access rules, and a chat create can still name the origin
/// Engine (Q-305-1).</para>
/// </remarks>
internal sealed partial class RecordCreationService
{
    /// <summary>The refusal code of an engine create whose intent key another create already holds (the claim is taken).</summary>
    internal const string EngineClaimHeldCode = "record_creation.engine_claim_held";

    /// <summary>The refusal code of a non-engine create that names the origin Engine (Q-305-1).</summary>
    internal const string EngineOriginRefusedCode = "record_creation.engine_origin_refused";

    /// <summary>
    /// <see cref="RecordCreationRequest.EngineRoute"/>'s argument rule: the system principal's create of <c>sprk_event</c>, with a known
    /// route. Anything else is the caller's defect, thrown before anything is read.
    /// </summary>
    internal static void ValidateEngineRoute(string table, RecordCreationRequest request, RecordCreationPrincipal principal)
    {
        if (request.EngineRoute is not { } route)
            return;

        if (!string.Equals(table, EngineEventColumns.Table, StringComparison.Ordinal))
            throw new ArgumentException($"An engine route creates an {EngineEventColumns.Table} only, never a {NounOf(table)}.", nameof(request));

        if (principal is not RecordCreationPrincipal.SystemPrincipal)
            throw new ArgumentException("An engine route is the system principal's create only: a caller never writes the engine's stamps.", nameof(request));

        if (!route.IsKnown)
            throw new ArgumentException("An engine route must name a known run kind and a run id.", nameof(request));
    }

    /// <summary>
    /// The columns of <paramref name="columns"/> the writer-only refusal is asked about: all of them, except, for a known engine route's
    /// <c>sprk_event</c> create, the engine's own stamp columns (C2: only those are lifted).
    /// </summary>
    internal static IEnumerable<string> WriterOnlyColumnsAsked(string table, RecordCreationRequest request, IEnumerable<string> columns)
    {
        if (request.EngineRoute is not { IsKnown: true } || !string.Equals(table, EngineEventColumns.Table, StringComparison.Ordinal))
            return columns;

        var stamps = new HashSet<string>(EngineEventColumns.WriterOnly, StringComparer.OrdinalIgnoreCase);
        return columns.Where(c => !stamps.Contains(SecureRootInheritance.NormalizeColumn(c).Trim()));
    }

    /// <summary>
    /// Q-305-1: a create of <c>sprk_event</c> naming the origin Engine (<c>sprk_source</c> = 5) from anything but a known engine route is
    /// refused (blocked column, nothing written). Read from the payload's own value; any other origin value is not this check's.
    /// </summary>
    internal static RecordCreationRefusal? EngineOriginRefusal(
        string table, RecordCreationRequest request, DataverseWriteItemMapper.MappedItem item, string noun)
    {
        if (!string.Equals(table, EngineEventColumns.Table, StringComparison.Ordinal) || request.EngineRoute is { IsKnown: true })
            return null;

        if (!item.Columns.Any(c => string.Equals(SecureRootInheritance.NormalizeColumn(c).Trim(), EngineEventColumns.Source, StringComparison.OrdinalIgnoreCase)))
            return null;

        return NamesEngineOrigin(item.JsonBody)
            ? new RecordCreationRefusal(RecordCreationRefusalKind.BlockedColumn, EngineOriginRefusedCode,
                $"The {noun} was not created: its origin Engine is set only by Spaarke's rules engine.")
            : null;
    }

    /// <summary>
    /// <see cref="EngineClaimHeldAsync"/> inside step 11's catch, with its own fault traced (rules-engine task 403, uac-r2 review of 402, K):
    /// a read that faults is recorded as the create step's failure and logged by exception type (never the message, ADR-015), then
    /// rethrown; the engine executor maps the exception to a claim fault and the run is retried.
    /// </summary>
    private async Task<bool> EngineClaimHeldTracedAsync(DataverseWriteItemMapper.MappedItem item, StepTrace trace, CancellationToken ct)
    {
        try
        {
            return await EngineClaimHeldAsync(item, ct).ConfigureAwait(false);
        }
        catch (Exception readFault) when (readFault is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            trace.Record(RecordCreationStep.Create, RecordCreationStepState.Failed, "the engine claim read faulted after a duplicate key");
            _logger.LogWarning("[RECORD-CREATE] An engine create hit a duplicate key and the claim read faulted ({ExceptionType}); nothing was created.",
                readFault.GetType().Name);
            throw;
        }
    }

    /// <summary>
    /// Step 11, after an engine create was refused as a duplicate: whether a row already holds the create's intent key (the claim is
    /// taken), as opposed to the event number's key. Read app-only; a create with no intent key holds no claim.
    /// </summary>
    private async Task<bool> EngineClaimHeldAsync(DataverseWriteItemMapper.MappedItem item, CancellationToken ct)
    {
        if (StringValueOf(item.JsonBody, EngineEventColumns.IntentKey) is not { Length: > 0 } intentKey)
            return false;

        var query = new Microsoft.Xrm.Sdk.Query.QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet(false),
            TopCount = 1,
        };
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, intentKey);
        return (await _entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.Count > 0;
    }

    /// <summary>The text value of <paramref name="column"/> (any case) in a mapped body, or <see langword="null"/>.</summary>
    private static string? StringValueOf(string jsonBody, string column)
    {
        try
        {
            using var document = JsonDocument.Parse(jsonBody);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject()
                    .Where(p => string.Equals(p.Name.Trim(), column, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    .Select(p => p.Value.GetString())
                    .FirstOrDefault()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the body's <c>sprk_source</c> (any case) holds the Engine value, as a number or as numeric text. Fails closed: a body
    /// that cannot be read names it.</summary>
    private static bool NamesEngineOrigin(string jsonBody)
    {
        try
        {
            using var document = JsonDocument.Parse(jsonBody);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!string.Equals(property.Name.Trim(), EngineEventColumns.Source, StringComparison.OrdinalIgnoreCase))
                    continue;

                var value = property.Value;
                // Review K1: any numeric form of 5 (5, 5.0, 5e0, "5", " 5.0 ") names it.
                if (value.ValueKind == JsonValueKind.Number)
                    return value.TryGetDouble(out var number) && number == EngineEventColumns.EngineSourceValue;
                if (value.ValueKind == JsonValueKind.String)
                    return double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                           && parsed == EngineEventColumns.EngineSourceValue;
                return false;
            }

            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }
}
