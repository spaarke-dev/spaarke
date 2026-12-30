using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>What <see cref="CandidateActionCheck.CompareAsync"/> found.</summary>
internal enum CandidateActionVerdict
{
    /// <summary>The Action has the type, the base date and the right its candidate was confirmed with.</summary>
    Equal,

    /// <summary>The Action is about another right than the one it was confirmed for.</summary>
    Moved,

    /// <summary>Any other difference: the type or the date, or a candidate that is gone, is not confirmed by a person, or has another Action.</summary>
    NotAsConfirmed,

    /// <summary>The candidate could not be read. Asked again later; never one of the others.</summary>
    Unavailable,
}

/// <summary>The answer of <see cref="CandidateActionCheck.CompareAsync"/>, and with <see cref="CandidateActionVerdict.Unavailable"/> what kept the candidate from being read.</summary>
internal readonly record struct CandidateActionAnswer(CandidateActionVerdict Verdict, string? FaultType = null);

/// <summary>What a read of one candidate gave.</summary>
/// <param name="Confirmed">The candidate, when it is there and a person has confirmed or corrected it; null when it is not.</param>
/// <param name="FaultType">Why it could not be read; null when it was read.</param>
internal readonly record struct CandidateReading(DocketCandidate? Confirmed, string? FaultType = null);

/// <summary>Reads the candidate of a proven Action as the application (<paramref name="app"/>, its own systemuser). A fault is an answer; only the caller's cancellation is thrown.</summary>
internal delegate Task<CandidateReading> CandidateReader(Guid candidateId, Guid app, CancellationToken ct);

/// <summary>
/// Whether an Action is the one a confirmed docket candidate recorded, and whether it still is what was confirmed (spaarke-rules-engine-r1 task 500b). The
/// evaluation asks this before it plans anything from such an Action (<see cref="Evaluation.Ip.IpActionEntry.CheckBaseDateAsync"/>).
/// </summary>
/// <remarks>
/// <para><b>Whose Action it is</b> (<see cref="CandidateOf"/>): its id is one of the ids derived from the candidate its claim names, whatever the entry, the claim is written as
/// <see cref="CandidateActionRecorder.ClaimOf"/> writes it, its origin is System, and this application created it on nobody's behalf. All of that is asked of columns
/// the caller did read: a column that was not read proves nothing. Nothing of a candidate is read before.</para>
/// <para><b>What it is compared with</b>: the payload of the candidate, read as the application by the store's own check (<see cref="CandidateRow.Check"/>). The
/// candidate's Action id is this Action's or empty: the recorder enqueues the evaluation before that id is stored.</para>
/// </remarks>
internal static class CandidateActionCheck
{
    /// <summary>The columns <see cref="CandidateOf"/> reads.</summary>
    private static readonly string[] ProofColumns =
        [RunRecorder.CreatedByColumn, RunRecorder.CreatedOnBehalfByColumn, EngineEventColumns.Source, EngineEventColumns.IntentKey];

    /// <summary>What <see cref="ReadAsync"/> selects: the store's list, and the copy of the state beside the payload.</summary>
    private static readonly string[] CandidateColumns = [.. CandidateRow.ReadColumns, EngineEventColumns.ConfirmationState];

    /// <summary>The candidate whose Action <paramref name="action"/> is, or null when it is not proven to be one's.</summary>
    /// <param name="action">The Action's row.</param>
    /// <param name="selected">The columns its read selected: an empty column comes with no row, so the row alone cannot say whether it was read.</param>
    /// <param name="app">This application's own systemuser.</param>
    internal static Guid? CandidateOf(Entity action, IReadOnlyCollection<string> selected, Guid app)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(selected);
        if (!ProofColumns.All(selected.Contains))
            return null;

        return action.GetAttributeValue<EntityReference>(RunRecorder.CreatedByColumn)?.Id == app
               && action.GetAttributeValue<EntityReference>(RunRecorder.CreatedOnBehalfByColumn) is null
               && action.GetAttributeValue<OptionSetValue>(EngineEventColumns.Source)?.Value == EngineEventRegardingLock.SystemSourceValue
               && CandidateActionRecorder.CandidateOfClaim(action.GetAttributeValue<string>(EngineEventColumns.IntentKey)) is { } candidate
               && CandidateActionRecorder.ActionIdsOf(candidate).Contains(action.Id)
            ? candidate
            : null;
    }

    /// <summary>
    /// Compares the Action <paramref name="actionId"/> of candidate <paramref name="candidateId"/> (<see cref="CandidateOf"/>) with what was confirmed.
    /// <paramref name="typeCode"/>, <paramref name="baseDate"/> and <paramref name="rightId"/> are what the Action is about to be evaluated on.
    /// </summary>
    internal static async Task<CandidateActionAnswer> CompareAsync(
        CandidateReader read, Guid candidateId, Guid actionId, string? typeCode, LocalDate baseDate, Guid rightId, Guid app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(read);
        var reading = await read(candidateId, app, ct).ConfigureAwait(false);
        if (reading.FaultType is { } fault)
            return new CandidateActionAnswer(CandidateActionVerdict.Unavailable, fault);
        if (reading.Confirmed is not { } candidate || (candidate.ActionEventId is { } recorded && recorded != actionId))
            return new CandidateActionAnswer(CandidateActionVerdict.NotAsConfirmed);
        if (candidate.RightId != rightId)
            return new CandidateActionAnswer(CandidateActionVerdict.Moved);
        return new CandidateActionAnswer(
            string.Equals(candidate.Resolution.ActionTypeCode.Trim(), typeCode?.Trim(), StringComparison.Ordinal) && LocalDate.FromDateOnly(candidate.OfficeDate) == baseDate
                ? CandidateActionVerdict.Equal
                : CandidateActionVerdict.NotAsConfirmed);
    }

    /// <summary>The columns <see cref="CompareRowAsync"/> needs.</summary>
    internal static readonly string[] ActionColumns = EngineRowSeal.With(
        [.. ProofColumns, EngineEventColumns.BaseDate, EngineEventRegardingLock.RightColumn, EvaluateActionJobHandler.TypeCodeColumn]);

    /// <summary>
    /// The same comparison for an Action nobody is evaluating now: <paramref name="action"/>, the row at an id derived from <paramref name="candidateId"/>, read with
    /// <see cref="ActionColumns"/>, on the type, the date and the right it has now. What the evaluation would refuse for another reason is not as confirmed either:
    /// a row that is not proven to be this candidate's, one that has engine stamps, no type or no date, or a type whose date belongs on the right. No right is
    /// another right.
    /// </summary>
    internal static async Task<CandidateActionAnswer> CompareRowAsync(CandidateReader read, Guid candidateId, Entity action, Guid app, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);
        var typeCode = action.GetAttributeValue<string>(EvaluateActionJobHandler.TypeCodeColumn);
        if (CandidateOf(action, ActionColumns, app) != candidateId || EvaluateActionJobHandler.ClaimsEngine(action) || string.IsNullOrWhiteSpace(typeCode)
            || action.GetAttributeValue<DateTime?>(EngineEventColumns.BaseDate) is not { } date || Evaluation.Ip.IpCreatingActionBaseDate.RightDateColumnOf(typeCode) is not null)
        {
            return new CandidateActionAnswer(CandidateActionVerdict.NotAsConfirmed);
        }

        var right = action.GetAttributeValue<EntityReference>(EngineEventRegardingLock.RightColumn)?.Id ?? Guid.Empty;
        return await CompareAsync(read, candidateId, action.Id, typeCode, new LocalDate(date.Year, date.Month, date.Day), right, app, ct).ConfigureAwait(false);
    }

    /// <summary>The reader of one candidate: the column metadata, then one query.</summary>
    internal static CandidateReader ReaderOver(IGenericEntityService dataverse, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        return (candidateId, app, ct) => ReadAsync(dataverse, logger, candidateId, app, ct);
    }

    /// <summary>The Actions asked for in one query of <see cref="ReadAllAsync"/>, and the candidates, whose rows carry a payload.</summary>
    private const int ActionsPerQuery = 500, CandidatesPerQuery = 100;

    /// <summary>
    /// The reader of a batch: the candidates of those of <paramref name="actionIds"/> that are a candidate's Action, read now. With none of them no candidate is
    /// read. A candidate the batch did not ask for, and every one after a fault, is unavailable: never "not there". A row without its payload is no confirmation when
    /// another row came with one; when none did, the column is not readable and all are unavailable. Only the caller's cancellation is thrown.
    /// </summary>
    internal static async Task<CandidateReader> ReadAllAsync(IGenericEntityService dataverse, ILogger logger, IReadOnlyCollection<Guid> actionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataverse);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(actionIds);
        var readings = new Dictionary<Guid, CandidateReading>();
        var missing = new CandidateReading(null, "NotInTheBatch");
        try
        {
            var reader = await dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            foreach (var some in actionIds.Distinct().Chunk(ActionsPerQuery))
            {
                var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(ProofColumns), TopCount = some.Length };
                query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.In, some.Select(id => (object)id).ToArray());
                query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.BeginsWith, CandidateActionRecorder.ClaimPrefix);
                foreach (var action in (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities)
                {
                    if (CandidateOf(action, ProofColumns, reader) is { } candidate)
                        readings[candidate] = new CandidateReading(null);
                }
            }

            if (readings.Count > 0 && await CandidateRow.UnsecuredColumnAsync(dataverse, ct).ConfigureAwait(false) is not null)
                return (_, _, _) => Task.FromResult(new CandidateReading(null, "ColumnNotSecured"));

            var emptied = new List<Guid>();
            var readable = false;
            foreach (var some in readings.Keys.ToArray().Chunk(CandidatesPerQuery))
            {
                var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(CandidateColumns), TopCount = some.Length };
                query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.In, some.Select(id => (object)id).ToArray());
                foreach (var row in (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities)
                {
                    readings[row.Id] = ReadingOf(row, reader, logger);
                    if (row.GetAttributeValue<object>(EngineEventColumns.CandidatePayload) is string { Length: > 0 })
                        readable = true;
                    else
                        emptied.Add(row.Id);
                }
            }

            if (readable)
                emptied.ForEach(id => readings[id] = new CandidateReading(null));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var fault = new CandidateReading(null, ex.GetType().Name);
            return (_, _, _) => Task.FromResult(fault);
        }

        return (candidateId, _, _) => Task.FromResult(readings.GetValueOrDefault(candidateId, missing));
    }

    private static async Task<CandidateReading> ReadAsync(IGenericEntityService dataverse, ILogger logger, Guid candidateId, Guid app, CancellationToken ct)
    {
        try
        {
            if (await CandidateRow.UnsecuredColumnAsync(dataverse, ct).ConfigureAwait(false) is not null)
                return new CandidateReading(null, "ColumnNotSecured");

            var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(CandidateColumns), TopCount = 1 };
            query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, candidateId);
            var rows = (await dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
            return rows.Count == 0 ? new CandidateReading(null) : ReadingOf(rows[0], app, logger);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new CandidateReading(null, ex.GetType().Name);
        }
    }

    /// <summary>
    /// What <paramref name="row"/>, a candidate's row read with <see cref="CandidateColumns"/>, says. The payload alone says it: a copy of the state that differs from
    /// it is logged and changes nothing.
    /// </summary>
    private static CandidateReading ReadingOf(Entity row, Guid app, ILogger logger)
    {
        var verdict = CandidateRow.Check(row, app);
        if (verdict.Row is { Candidate.State: var state } && row.GetAttributeValue<OptionSetValue>(EngineEventColumns.ConfirmationState)?.Value is var copy && copy != (int)state)
        {
            logger.LogWarning("[RULES-INTAKE] candidate {CandidateId}: its state column says {Copy} and its payload {State}; the payload counts.", row.Id, copy, (int)state);
        }

        return ReadingOf(verdict);
    }

    /// <summary>What the store's own check of a candidate's row says: the candidate when a person confirmed or corrected it.</summary>
    internal static CandidateReading ReadingOf(CandidateRowVerdict verdict)
    {
        if (verdict.Reason is CandidateRow.PayloadMissing or CandidateRow.VersionMissing)
            return new CandidateReading(null, "RowIncomplete"); // it was not read whole: nothing is known of it

        return verdict.Row?.Candidate is { State: CandidateState.Confirmed or CandidateState.Corrected, DispositionedBy: { } person } candidate && person != Guid.Empty
            ? new CandidateReading(candidate)
            : new CandidateReading(null);
    }
}
