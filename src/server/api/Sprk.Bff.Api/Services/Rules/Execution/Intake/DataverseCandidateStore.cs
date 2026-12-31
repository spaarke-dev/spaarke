using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;

namespace Sprk.Bff.Api.Services.Rules.Execution.Intake;

/// <summary>
/// The Dataverse store of docket candidates (spaarke-rules-engine-r1 task 500b; <see cref="ICandidateStore"/> is the contract): one <c>sprk_event</c> row per
/// candidate (<see cref="CandidateEventCreator"/>), replaced by <see cref="CandidateRowReplacer"/>, and answered only after <see cref="CandidateRow.Check"/>.
/// </summary>
/// <remarks>
/// <para><b>Column security first.</b> No call answers or writes before the column metadata says that <c>sprk_candidatepayload</c> and
/// <c>sprk_candidatefinished</c> are field-secured. Not secured, or not readable: <see cref="CandidateUnavailableException"/>. The answer is kept for the life of
/// this instance (one request or one job delivery).</para>
/// <para><b>Which rows.</b> The rows this application created on nobody's behalf that carry a candidate's type, a candidate's claim key or a payload. One of the
/// three is enough, so a row that lost another is still met, and refused by the check.</para>
/// <para><b>Rows that are refused.</b> A row the check refuses is never answered, and is logged by its id and reason. In the queue it sets
/// <see cref="CandidatePage.LeftOut"/>, and it is a case for a docketing administrator (<see cref="CasesAsync"/>), who learns its right from the candidate's
/// register entry and never from the refused row. Where a right's keys are compared the call is unavailable, for that right only: a refused row may hold the key. A row
/// whose payload did not come with it is never read as an empty one: asked for by its id it makes the call unavailable, and so does a queue in which no row came
/// with its payload.</para>
/// <para><b>Keys.</b> The right is in every key and a correction does not change it, so <see cref="FindByKeyAsync"/> reads all of the right's candidates, finished
/// ones too, to the last page, and compares the current key and the one each was created with. The first key stays in <c>sprk_intentkey</c>; a corrected one is in the
/// payload. Create and a replace that changes the key read again, compare and write under <see cref="CandidateRightLease"/>.</para>
/// <para><b>The reviewer.</b> A new candidate that names none gets the one <see cref="CandidateDefaultReviewer"/> finds, whatever channel it came by. An event that
/// joins a candidate changes no reviewer.</para>
/// <para><b>The queue.</b> State, reviewer, band and dates come from the payload, so <see cref="QueryAsync"/> reads every candidate row (of the office asked for,
/// through the right; without the finished ones when the open ones are asked for) and keeps the first page after the position. It reads at most
/// <see cref="MaxScanned"/> rows: more open or finishing ones set <see cref="CandidatePage.LeftOut"/>, and more for another scope are unavailable. The scope
/// "finishing" also reads the rows marked finished that were changed in the last <see cref="MarkerCheckDays"/> days, so that the check compares their marker
/// with their payload.</para>
/// </remarks>
internal sealed class DataverseCandidateStore : ICandidateStore
{
    /// <summary>The rows of one Dataverse page.</summary>
    internal const int ScanPageSize = 250;

    /// <summary>The most candidate rows one queue page may read.</summary>
    internal const int MaxScanned = 5_000;

    /// <summary>How many days back a row marked finished is read for the scope "finishing".</summary>
    internal const int MarkerCheckDays = 7;

    private readonly IGenericEntityService _dataverse;
    private readonly CandidateEventCreator _creator;
    private readonly CandidateDefaultReviewer _reviewer;
    private readonly CandidateRowReplacer _replacer;
    private readonly RunRecorder _register;
    private readonly IScheduledJobLease _lease;
    private readonly ILogger<DataverseCandidateStore> _logger;

    private const string OfficeAlias = "office";
    private const string ModifiedOnColumn = "modifiedon";

    private bool _columnsAreSecured;

    public DataverseCandidateStore(
        IGenericEntityService dataverse, CandidateEventCreator creator, CandidateDefaultReviewer reviewer, CandidateRowReplacer replacer, RunRecorder register,
        IScheduledJobLease lease, ILogger<DataverseCandidateStore> logger)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
        _creator = creator ?? throw new ArgumentNullException(nameof(creator));
        _reviewer = reviewer ?? throw new ArgumentNullException(nameof(reviewer));
        _replacer = replacer ?? throw new ArgumentNullException(nameof(replacer));
        _register = register ?? throw new ArgumentNullException(nameof(register));
        _lease = lease ?? throw new ArgumentNullException(nameof(lease));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<DocketCandidate?> FindAsync(Guid id, CancellationToken ct)
    {
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        return (await ReadAsync(id, ct).ConfigureAwait(false))?.Candidate;
    }

    public async Task<DocketCandidate?> FindByKeyAsync(CandidateKey key, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(key);
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        return HolderOf(await ReadRightAsync(key.RightId, ct).ConfigureAwait(false), key)?.Candidate;
    }

    public async Task<CandidateStoreResult> CreateAsync(DocketCandidate candidate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        RequireFits(candidate);
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        await using var lease = await CandidateRightLease.TakeAsync(_lease, candidate.RightId, _logger, ct).ConfigureAwait(false);
        if (HolderOf(await ReadRightAsync(candidate.RightId, ct).ConfigureAwait(false), candidate.Key) is { } holder)
            return new CandidateStoreResult(CandidateStoreOutcome.KeyHeld, holder.Candidate);
        await RefuseForeignHolderAsync(candidate, ct).ConfigureAwait(false);

        // Asked before the lease is confirmed: nothing slow stands between that and the create.
        if (candidate.OwnerId is null)
            candidate = candidate with { OwnerId = await _reviewer.ForAsync(candidate.RightId, ct).ConfigureAwait(false) };

        await lease.ConfirmAsync(ct).ConfigureAwait(false);
        var created = await _creator.CreateAsync(candidate, ct).ConfigureAwait(false);
        switch (created.Outcome)
        {
            case CandidateCreateOutcome.Created:
                return new CandidateStoreResult(CandidateStoreOutcome.Created, created.Candidate);
            case CandidateCreateOutcome.ClaimHeld:
                // A row holds the key. It is the holder only when it is a candidate the check accepts.
                return HolderOf(await ReadRightAsync(candidate.RightId, ct).ConfigureAwait(false), candidate.Key) is { } winner
                    ? new CandidateStoreResult(CandidateStoreOutcome.KeyHeld, winner.Candidate)
                    : throw new CandidateUnavailableException("The candidate's key is held by a row that is not a candidate.");
            default:
                throw new CandidateUnavailableException($"The candidate's row was not created ({created.Code}).");
        }
    }

    public async Task<CandidateStoreResult> ReplaceAsync(DocketCandidate candidate, int expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        RequireFits(candidate);
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        if (await ReadAsync(candidate.Id, ct).ConfigureAwait(false) is not { } row)
            return new CandidateStoreResult(CandidateStoreOutcome.NotFound, null);
        if (row.Candidate.Version != expectedVersion)
            return new CandidateStoreResult(CandidateStoreOutcome.Conflict, row.Candidate);
        if (CandidateRow.SameKey(row.Candidate.Key.ToClaimKey(), candidate.Key.ToClaimKey()))
            return await WriteAsync(row, candidate, ct).ConfigureAwait(false);

        if (candidate.RightId != row.Candidate.RightId)
            throw new ArgumentException("A candidate keeps its right.", nameof(candidate));
        await using var lease = await CandidateRightLease.TakeAsync(_lease, candidate.RightId, _logger, ct).ConfigureAwait(false);
        var rows = await ReadRightAsync(candidate.RightId, ct).ConfigureAwait(false);
        if (rows.FirstOrDefault(r => r.EventId == candidate.Id) is not { } now)
            return new CandidateStoreResult(CandidateStoreOutcome.NotFound, null);
        if (now.Candidate.Version != expectedVersion || rows.Any(r => r.EventId != candidate.Id && r.Holds(candidate.Key)))
            return new CandidateStoreResult(CandidateStoreOutcome.Conflict, now.Candidate);

        await lease.ConfirmAsync(ct).ConfigureAwait(false);
        return await WriteAsync(now, candidate, ct).ConfigureAwait(false);
    }

    public async Task<CandidatePage> QueryAsync(CandidateQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.PageSize, 1, nameof(query));
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);

        // The first PageSize + 1 rows after the position, in the store's order; the last one only says that more follow.
        var first = new SortedDictionary<CandidatePosition, DocketCandidate>(PositionOrder);
        var leftOut = false;
        var more = await ScanAsync(query, (entity, verdict) =>
        {
            if (verdict.Row?.Candidate is not { } candidate)
            {
                leftOut = true;
                return;
            }

            if (!Matches(candidate, query) || !IsFiledAt(entity, query.OfficeCode))
                return;
            first[CandidatePosition.Of(candidate)] = candidate;
            if (first.Count > query.PageSize + 1)
                first.Remove(first.Keys.Last());
        }, ct).ConfigureAwait(false);
        return new CandidatePage([.. first.Values.Take(query.PageSize)], first.Count > query.PageSize, leftOut || more);
    }

    public async Task<CandidateCases> CasesAsync(CancellationToken ct)
    {
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        var cases = new List<CandidateCase>();
        var refused = new HashSet<Guid>();
        var open = new List<Guid>();
        var leftOut = await ScanAsync(new CandidateQuery(CandidateQueryScope.Finishing, 1), (entity, verdict) =>
        {
            if (verdict.Row is null)
                refused.Add(entity.Id);
            else if (!verdict.Row.Candidate.IsFinished)
                open.Add(entity.Id);
            if (verdict.Row?.Candidate is { IsStopped: true, StopReason: { } reason } stopped)
                cases.Add(new CandidateCase(stopped.Id, CandidateCaseKind.ConfirmationStopped, reason, stopped.RightId));
        }, ct).ConfigureAwait(false);

        var (entries, others) = await _register.CandidateCasesAsync(ct).ConfigureAwait(false);
        foreach (var entry in entries)
        {
            var (id, right) = (entry.Candidate.CandidateId, entry.RightId);
            if (entry.Candidate.Deleted)
                cases.Add(new CandidateCase(id, CandidateCaseKind.Deleted, null, right));
            if (entry.Candidate.RefusedReason is { } reason)
                cases.Add(new CandidateCase(id, CandidateCaseKind.RowRefused, reason, right));
            if (entry.Candidate.RefusedReviewer is not null)
                cases.Add(new CandidateCase(id, CandidateCaseKind.ReviewerCannotRead, null, right));
            if (entry.Candidate.EventNotTold)
                cases.Add(new CandidateCase(id, CandidateCaseKind.EventNotTold, null, right));
            if (entry.Candidate.ActionMismatch is { } difference)
                cases.Add(new CandidateCase(id, CandidateCaseKind.ActionNotAsConfirmed, difference, right));
            if (entry.Candidate.ChoiceNotUsed is { } why)
                cases.Add(new CandidateCase(id, CandidateCaseKind.ChoiceNotUsed, why, right));
        }

        // A refused row that its entry does not name yet, or that has none.
        refused.ExceptWith(cases.Where(c => c.Kind == CandidateCaseKind.RowRefused).Select(c => c.CandidateId).OfType<Guid>());
        return new CandidateCases(cases, leftOut || others || refused.Count > 0 || await CountWithoutEntryAsync(open, ct).ConfigureAwait(false) > 0);
    }

    /// <summary>
    /// How many of <paramref name="open"/>, candidates a scan just found not finished, have no register entry that can be used: none, one that is not trusted, or a
    /// closed one. If the row of such a candidate were deleted, nobody would notice.
    /// </summary>
    /// <remarks>
    /// Nothing that happens beside these reads counts. An entry is opened before its candidate's row is created, and the entries are read after the rows, so a
    /// candidate created meanwhile has one. A candidate finished meanwhile has a closed entry: the rows of those without an open one are read once more, and one that
    /// is finished or gone by then is not counted. A finished candidate never becomes an unfinished one.
    /// </remarks>
    internal async Task<int> CountWithoutEntryAsync(IReadOnlyCollection<Guid> open, CancellationToken ct)
    {
        var missing = open.ToHashSet();
        missing.ExceptWith((await _register.ReadCandidatesAsync(open, ct).ConfigureAwait(false)).Where(e => e.IsOpen).Select(e => e.Candidate.CandidateId));
        var count = 0;
        foreach (var some in missing.Chunk(ScanPageSize))
            count += (await LookAsync(some, ct).ConfigureAwait(false)).Values.Count(v => v.Row?.Candidate is { IsFinished: false });
        return count;
    }

    /// <summary>
    /// The stored rows of <paramref name="ids"/>, as the check sees them now, for <see cref="CandidateRegisterCheck"/>. An id that is not in the answer was not
    /// found by this read.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, CandidateRowVerdict>> LookAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        if (ids.Count == 0)
            return new Dictionary<Guid, CandidateRowVerdict>();
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(CandidateRow.ReadColumns), TopCount = ids.Count };
        query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.In, ids.Select(id => (object)id).ToArray());
        var app = await AppAsync(ct).ConfigureAwait(false);
        return (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities.ToDictionary(e => e.Id, e => CandidateRow.Check(e, app));
    }

    /// <summary>
    /// The rows the check refuses, by id, with its reason: of the ones that are not finished, and of the finished ones changed in the last days. And, from the same
    /// scan, the candidates that are not finished.
    /// </summary>
    internal async Task<(IReadOnlyDictionary<Guid, string> Refused, IReadOnlyCollection<Guid> Open)> SurveyAsync(CancellationToken ct)
    {
        await RequireSecuredColumnsAsync(ct).ConfigureAwait(false);
        var refused = new Dictionary<Guid, string>();
        var open = new List<Guid>();
        await ScanAsync(new CandidateQuery(CandidateQueryScope.Finishing, 1), (entity, verdict) =>
        {
            if (verdict.Reason is { } reason)
                refused[entity.Id] = reason;
            else if (verdict.Row?.Candidate is { IsFinished: false })
                open.Add(entity.Id);
        }, ct).ConfigureAwait(false);
        return (refused, open);
    }

    /// <summary>
    /// Gives every row of the scope to <paramref name="each"/> with what the check says of it; true when there are more rows than are read. A row that has the type
    /// of a candidate and nothing else of one (<see cref="CandidateRow.HasOnlyTheType"/>) is not given: it is somebody's ordinary event.
    /// </summary>
    private async Task<bool> ScanAsync(CandidateQuery query, Action<Entity, CandidateRowVerdict> each, CancellationToken ct)
    {
        var app = await AppAsync(ct).ConfigureAwait(false);
        var scan = ScanQuery(app, query);
        var (scanned, candidates) = (0, 0);
        var more = false;
        var withPayload = 0;
        while (true)
        {
            var page = await _dataverse.RetrieveMultipleAsync(scan, ct).ConfigureAwait(false);
            scanned += page.Entities.Count;
            foreach (var entity in page.Entities)
            {
                if (CandidateRow.HasOnlyTheType(entity))
                    continue;
                candidates++;
                withPayload += entity.Contains(EngineEventColumns.CandidatePayload) ? 1 : 0;
                each(entity, Checked(entity, app));
            }

            if (!page.MoreRecords)
                break;
            if (scanned >= MaxScanned)
            {
                if (query.Scope == CandidateQueryScope.Corrected)
                    throw new CandidateUnavailableException("There are more candidates than one page may read.");
                _logger.LogWarning("[RULES-INTAKE] more than {Limit} candidates that are not finished: the answer is made from the first ones read.", MaxScanned);
                more = true;
                break;
            }

            NextPage(scan, page);
        }

        // One row without its payload is left out. None with one: the column is not readable, and the queue is not known.
        if (candidates > 0 && withPayload == 0)
            throw new CandidateUnavailableException("The candidate rows were read without their payloads.");
        return more;
    }

    private async Task<CandidateStoreResult> WriteAsync(CandidateRow row, DocketCandidate candidate, CancellationToken ct)
    {
        var next = candidate with { Version = row.Candidate.Version + 1 };
        return await _replacer.ReplaceAsync(row, next, ct).ConfigureAwait(false) switch
        {
            CandidateReplaceOutcome.Replaced => new CandidateStoreResult(CandidateStoreOutcome.Replaced, next),
            CandidateReplaceOutcome.Changed => new CandidateStoreResult(CandidateStoreOutcome.Conflict, null),
            _ => new CandidateStoreResult(CandidateStoreOutcome.NotFound, null),
        };
    }

    /// <summary>Whether <paramref name="candidate"/> is one <paramref name="query"/> asks for. The office is the query's own; everything else is the payload's.</summary>
    private static bool Matches(DocketCandidate candidate, CandidateQuery query)
    {
        var position = CandidatePosition.Of(candidate);
        return query.Scope switch
        {
            CandidateQueryScope.Corrected => candidate.State == CandidateState.Corrected,
            CandidateQueryScope.Finishing => candidate.IsFinishing || candidate.IsStopped,
            _ => !candidate.IsFinished,
        }
               && (query.OwnerId is not { } owner || candidate.OwnerId == owner)
               && (query.Band is not { } band || candidate.ShownBand == band)
               && (query.ReceivedOnOrBefore is not { } day || position.ReceivedOn <= day)
               && (query.After is not { } after || PositionOrder.Compare(position, after) > 0);
    }

    private static readonly Comparer<CandidatePosition> PositionOrder = Comparer<CandidatePosition>.Create((one, other) =>
        one.ReceivedOn.CompareTo(other.ReceivedOn) is not 0 and var byDay ? byDay : one.Id.CompareTo(other.Id));

    /// <summary>
    /// The first page of the candidate rows this application created on nobody's behalf. The creator person column is not a condition: a row that has one is
    /// met, and the check refuses it.
    /// </summary>
    private static QueryExpression CandidateRows(Guid app)
    {
        var query = new QueryExpression(EngineEventColumns.Table)
        {
            ColumnSet = new ColumnSet(CandidateRow.ReadColumns),
            PageInfo = new PagingInfo { PageNumber = 1, Count = ScanPageSize },
        };
        query.Criteria.AddCondition(RunRecorder.CreatedByColumn, ConditionOperator.Equal, app);
        query.Criteria.AddCondition(RunRecorder.CreatedOnBehalfByColumn, ConditionOperator.Null);
        query.AddOrder(EngineEventColumns.Table + "id", OrderType.Ascending);
        return query;
    }

    private static void NextPage(QueryExpression query, EntityCollection page) =>
        query.PageInfo = new PagingInfo { PageNumber = query.PageInfo.PageNumber + 1, Count = ScanPageSize, PagingCookie = page.PagingCookie };

    private static QueryExpression ScanQuery(Guid app, CandidateQuery asked)
    {
        var query = CandidateRows(app);
        var any = query.Criteria.AddFilter(LogicalOperator.Or);
        any.AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.Equal, DocketCandidate.TypeCode);
        any.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.BeginsWith, CandidateKey.ClaimPrefix);
        any.AddCondition(EngineEventColumns.CandidatePayload, ConditionOperator.NotNull);
        if (asked.Scope != CandidateQueryScope.Corrected)
        {
            // An empty column says "not finished": the two are written out, because "not equal to Yes" leaves out the empty ones.
            var open = query.Criteria.AddFilter(LogicalOperator.Or);
            open.AddCondition(EngineEventColumns.CandidateFinished, ConditionOperator.Equal, false);
            open.AddCondition(EngineEventColumns.CandidateFinished, ConditionOperator.Null);
            if (asked.Scope == CandidateQueryScope.Finishing)
                open.AddCondition(ModifiedOnColumn, ConditionOperator.LastXDays, MarkerCheckDays);
        }

        if (asked.OfficeCode is { } code)
        {
            // Outer, and a row without an office stays in: it is one the check refuses, or one IsFiledAt leaves out.
            var office = query.AddLink(EngineEventColumns.EngineRightTable, EngineEventColumns.EngineRight, EngineEventColumns.EngineRightTable + "id", JoinOperator.LeftOuter)
                .AddLink(IpNumbering.OfficeTable, IpNumbering.OfficeColumn, IpNumbering.OfficeTable + "id", JoinOperator.LeftOuter);
            office.EntityAlias = OfficeAlias;
            office.Columns = new ColumnSet(IpNumbering.OfficeCodeColumn);
            var filed = query.Criteria.AddFilter(LogicalOperator.Or);
            filed.AddCondition(OfficeAlias, IpNumbering.OfficeCodeColumn, ConditionOperator.Equal, code);
            filed.AddCondition(OfficeAlias, IpNumbering.OfficeCodeColumn, ConditionOperator.Null);
        }

        return query;
    }

    /// <summary>Whether <paramref name="entity"/>, read by <see cref="ScanQuery"/>, is of a right filed at <paramref name="officeCode"/> (null: any).</summary>
    private static bool IsFiledAt(Entity entity, string? officeCode) =>
        officeCode is null || entity.GetAttributeValue<AliasedValue>($"{OfficeAlias}.{IpNumbering.OfficeCodeColumn}")?.Value is string;

    private async Task<CandidateRow?> ReadAsync(Guid id, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(CandidateRow.ReadColumns), TopCount = 1 };
        query.Criteria.AddCondition(EngineEventColumns.Table + "id", ConditionOperator.Equal, id);
        var rows = (await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities;
        if (rows.Count == 0)
            return null;
        var (row, reason) = Checked(rows[0], await AppAsync(ct).ConfigureAwait(false), selected: false);
        return reason is CandidateRow.PayloadMissing or CandidateRow.VersionMissing
            ? throw new CandidateUnavailableException("A candidate row was read without its payload or its row version.")
            : row;
    }

    /// <summary>
    /// Every candidate of <paramref name="rightId"/>, in any state: the rows stamped with the right or with a claim key of it. One the check refuses leaves the
    /// right's keys open, so there is no answer.
    /// </summary>
    private async Task<IReadOnlyList<CandidateRow>> ReadRightAsync(Guid rightId, CancellationToken ct)
    {
        var app = await AppAsync(ct).ConfigureAwait(false);
        var query = CandidateRows(app);
        var any = query.Criteria.AddFilter(LogicalOperator.Or);
        any.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.BeginsWith, CandidateKey.ClaimPrefixOf(rightId));
        var stamped = any.AddFilter(LogicalOperator.And);
        stamped.AddCondition(EngineEventColumns.EngineRight, ConditionOperator.Equal, rightId);
        var candidate = stamped.AddFilter(LogicalOperator.Or);
        candidate.AddCondition(EngineEventRegardingLock.TypeCodeColumn, ConditionOperator.Equal, DocketCandidate.TypeCode);
        candidate.AddCondition(EngineEventColumns.CandidatePayload, ConditionOperator.NotNull);

        var rows = new List<CandidateRow>();
        var refused = 0;
        while (true)
        {
            var page = await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
            foreach (var entity in page.Entities)
            {
                if (Checked(entity, app).Row is { } row)
                    rows.Add(row);
                else
                    refused++;
            }

            if (!page.MoreRecords)
                break;
            NextPage(query, page);
        }

        return refused == 0 ? rows : throw new CandidateUnavailableException("A candidate row of the right cannot be used, so its keys are not known.");
    }

    /// <summary>
    /// Refuses the create, before anything of it is written, when a row that is no candidate of the right holds the key. The table takes one row per key, so it
    /// stays refused until somebody has looked at that row: it is logged by its id.
    /// </summary>
    private async Task RefuseForeignHolderAsync(DocketCandidate candidate, CancellationToken ct)
    {
        var query = new QueryExpression(EngineEventColumns.Table) { ColumnSet = new ColumnSet(EngineEventColumns.IntentKey), TopCount = 1 };
        query.Criteria.AddCondition(EngineEventColumns.IntentKey, ConditionOperator.Equal, candidate.Key.ToClaimKey());
        if ((await _dataverse.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)).Entities is not [var other, ..])
            return;
        _logger.LogError("[RULES-INTAKE] event {EventId} holds the key of a candidate of right {RightId} and is none: nothing of that key is stored until somebody has looked at it.",
            other.Id, candidate.RightId);
        throw new CandidateUnavailableException("The candidate's key is held by a row that is not a candidate.");
    }

    private static CandidateRow? HolderOf(IReadOnlyList<CandidateRow> rows, CandidateKey key) => rows.FirstOrDefault(r => r.Holds(key));

    /// <summary>What the check says of the row. A refused one is logged by its id and reason.</summary>
    /// <param name="entity">The row.</param>
    /// <param name="app">This application's own user.</param>
    /// <param name="selected">Whether the row was selected as a candidate. One asked for by its id alone may be any event, and another type is then no finding.</param>
    private CandidateRowVerdict Checked(Entity entity, Guid app, bool selected = true)
    {
        var verdict = CandidateRow.Check(entity, app);
        if (verdict.Row is null && (selected || verdict.Reason != CandidateRow.NotCandidate))
            EngineRowSeal.LogRefused(_logger, entity.Id, verdict.Reason, "docket candidate");
        return verdict;
    }

    private async Task<Guid> AppAsync(CancellationToken ct) =>
        await _dataverse.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false) is { } app && app != Guid.Empty
            ? app
            : throw new CandidateUnavailableException("The application's own user could not be read.");

    private async Task RequireSecuredColumnsAsync(CancellationToken ct)
    {
        if (_columnsAreSecured)
            return;

        (string Column, bool Exists)? open;
        try
        {
            open = await CandidateRow.UnsecuredColumnAsync(_dataverse, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw NotSecured(string.Join(", ", CandidateRow.SecuredColumns), ex.GetType().Name);
        }

        if (open is { Exists: false } missing)
        {
            _logger.LogWarning("[RULES-INTAKE] {Column} does not exist in this environment; the candidate store is not available.", missing.Column);
            throw new CandidateUnavailableException("A candidate column does not exist.");
        }

        if (open is { } unsecured)
            throw NotSecured(unsecured.Column, "not_secured");
        _columnsAreSecured = true;
    }

    private CandidateUnavailableException NotSecured(string column, string why)
    {
        _logger.LogError("[RULES-INTAKE] {Column} is not known to be field-secured ({Reason}); the candidate store is not available.", column, why);
        return new CandidateUnavailableException("A candidate column is not known to be field-secured.");
    }

    private static void RequireFits(DocketCandidate candidate)
    {
        if (!CandidatePayload.Fits(candidate))
            throw new ArgumentException("The candidate's payload does not fit its column.", nameof(candidate));
    }
}
