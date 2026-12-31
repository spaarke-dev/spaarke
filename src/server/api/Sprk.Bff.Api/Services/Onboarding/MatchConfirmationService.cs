using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Services.Signals;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>How a call about a batch's pairs ended.</summary>
public enum MatchCallOutcome
{
    /// <summary>Something that the call needs could not be read; the default.</summary>
    Unavailable,

    /// <summary>Answered.</summary>
    Ok,

    /// <summary>No such batch, or the caller may not see it.</summary>
    NotFound,

    /// <summary>The request is not whole. Said only to a caller who may see the batch.</summary>
    Invalid,

    /// <summary>The batch is not Staged.</summary>
    WrongState,

    /// <summary>The batch's last validation left no pairs for its last map run, or not those that the request names.</summary>
    Changed,

    /// <summary>The batch's last extract or map run is Failed.</summary>
    LastRunFailed,

    /// <summary>A run of the batch is waiting or running.</summary>
    RunOpen,

    /// <summary>The batch's runs cannot be told.</summary>
    RunsUnclear,

    /// <summary>Who created or staged the batch is not known.</summary>
    StagerUnknown,

    /// <summary>The caller created or staged the batch.</summary>
    FourEyesRequired,
}

/// <summary>A pair and the hash of what the person was shown.</summary>
/// <param name="PairId">The pair.</param>
/// <param name="ShownHash">The hash.</param>
public sealed record MatchToConfirm(Guid PairId, string ShownHash);

/// <summary>What became of one pair of a request.</summary>
/// <param name="PairId">The pair.</param>
/// <param name="Confirmed">Whether the person's confirmation of it stands.</param>
/// <param name="Code">Why not.</param>
public sealed record MatchConfirmed(Guid PairId, bool Confirmed, string? Code = null);

/// <summary>One side of a column as it is shown.</summary>
/// <param name="Column">The column.</param>
/// <param name="Row">The row's value; null: blank, or <paramref name="StandingIsReadable"/> is false.</param>
/// <param name="Standing">What stands for it holds; null: blank, or <paramref name="StandingIsReadable"/> is false.</param>
/// <param name="StandingIsReadable">False: the person may not read it; it is not blank.</param>
public sealed record MatchShownColumn(string Column, string? Row, string? Standing, bool StandingIsReadable);

/// <summary>A pair as it is shown to a person.</summary>
/// <param name="PairId">The pair.</param>
/// <param name="Kinds">Why it has to be confirmed.</param>
/// <param name="Table">The table.</param>
/// <param name="Rule">The dedupe rule.</param>
/// <param name="RowSourceId">The row left out, or the one that takes the record.</param>
/// <param name="RowName">Its display name; null too when the person cannot read all of the record.</param>
/// <param name="StandingSourceId">The row that stands for it.</param>
/// <param name="StandingName">Its display name.</param>
/// <param name="RecordId">The record that stands for it; null too when it is not available to the person.</param>
/// <param name="Columns">Both sides, column by column; empty when the pair's values are not shown.</param>
/// <param name="ShownHash">What a confirmation names; null when the person cannot confirm the pair.</param>
/// <param name="Code">Why the person cannot confirm it.</param>
public sealed record MatchShownPair(
    Guid PairId, IReadOnlyList<string> Kinds, string Table, string Rule, string RowSourceId, string? RowName, string? StandingSourceId, string? StandingName,
    Guid? RecordId, IReadOnlyList<MatchShownColumn> Columns, string? ShownHash, string? Code);

/// <summary>A page of a batch's pairs.</summary>
/// <param name="File">The hash of the file they are from; a confirmation names it.</param>
/// <param name="Total">How many pairs the file holds.</param>
/// <param name="Pairs">The page.</param>
public sealed record MatchPairsPage(string File, int Total, IReadOnlyList<MatchShownPair> Pairs);

/// <summary>
/// A person confirms that two sides of an import are the same (spaarke-data-onboarding-r1 task 034, slice 10): shows the pairs of the batch's last
/// validation, records a confirmation, and tells the import job which confirmations stand.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> The routes' filter admitted a member of the approver team that owns the batch. Here: no caller flagged external, the
/// caller's own Read on the batch, and to confirm neither the batch's creator nor anybody who staged it, whatever the four-eyes switch says.</para>
/// <para><b>What.</b> The file is the one that the batch's last validation noted on its own run, never one a request names; it must be about this
/// batch and its last map run. The batch itself has no mapping version before it is Validated; the job's question states its own, which must
/// equal the confirmed one. A record is read as the person. What they cannot read is said to be so and never shown as blank, the row's value
/// beside it is not shown either, and they cannot confirm that pair. <see cref="MatchPairs.BarOf"/> says which pairs nobody can: the record's
/// level is a fact about the record, so the application reads it.</para>
/// <para><b>The answer to the job</b> is true only for a record that the application wrote and that is active, whose facts equal the question,
/// about the batch's last map run, by a person who created and staged nothing of it up to now. A read that fails is no answer.</para>
/// <para>No value of a pair is logged, put in an error or written to the Decision Record.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="OnboardingApprovalService"/>. Extension: it approves a Validated batch
/// as a whole and reads no customer row. Cost of doing nothing: a batch with a match that a person must judge can never be validated.</para>
/// </remarks>
public class MatchConfirmationService(
    ImportBatchStore batches, ImportBatchStageRuns runs, IGenericEntityService entities, OnboardingStagedReportReader reports,
    DecisionRecordWriter decisions, CallerRecordAccessProbe probe, IImpersonatedCommunicationQuery asPerson, ICallerSystemUserResolver callers,
    ISystemUserIdentityResolver identities, ILogger<MatchConfirmationService> logger)
{
    /// <summary>The most pairs of one page, and of one confirmation.</summary>
    public const int MaxPairsPerCall = 50;

    /// <summary>The pair is not in the file.</summary>
    public const string UnknownCode = "pair-unknown";

    /// <summary>Nobody can confirm it: a source row of it is or may be Secure or under a Secure one, or the one left out is or may be the more
    /// restricted one.</summary>
    public const string NotConfirmableCode = "not-confirmable";

    /// <summary>The record is missing or inactive, or the person cannot read all of it. One code for all.</summary>
    public const string NotAvailableCode = "record-not-available";

    /// <summary>What the pair holds is not what the person was shown.</summary>
    public const string ChangedCode = "changed";

    /// <summary>The person's own confirmation of it was withdrawn.</summary>
    public const string WithdrawnCode = "withdrawn";

    /// <summary>It could not be recorded. Trying again may help.</summary>
    public const string NotRecordedCode = "not-recorded";

    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        MaxDepth = 16,
    };

    private sealed record Opened(MatchCallOutcome Outcome, ImportBatchSnapshot? Batch = null, string? Sha256 = null, MatchPairsFile? File = null);

    /// <summary>What the person's read of a record gave: its values in every compared column, or why there are none.</summary>
    private sealed record RecordSide(
        IReadOnlyDictionary<string, string?> Values, IReadOnlySet<string> NotReadable, MatchRecordAccess Access, bool IsAvailable)
    {
        public static RecordSide NotAvailable { get; } = new(new Dictionary<string, string?>(), new HashSet<string>(), default, false);

        public bool IsWhole => IsAvailable && NotReadable.Count == 0;
    }

    /// <summary>Shows a page of the batch's pairs, from <paramref name="skip"/>; null: the request states no number. An unexpected fault is
    /// <see cref="MatchCallOutcome.Unavailable"/>.</summary>
    public virtual async Task<(MatchCallOutcome Outcome, MatchPairsPage? Page)> ListAsync(
        Guid batchId, int? skip, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        try
        {
            var opened = await OpenAsync(batchId, skip is not null, person, principal, bearerToken, ct).ConfigureAwait(false);
            if (opened.File is not { } file)
            {
                return (opened.Outcome, null);
            }

            var page = file.Pairs.Skip(skip!.Value).Take(MaxPairsPerCall).ToList();
            var records = await RecordsAsync(page, person, ct).ConfigureAwait(false);
            return (MatchCallOutcome.Ok, new MatchPairsPage(opened.Sha256!, file.Pairs.Count, [.. page.Select(pair => Shown(file, pair, records))]));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: its pairs could not be shown ({Fault})", batchId, ex.GetType().Name);
            return (MatchCallOutcome.Unavailable, null);
        }
    }

    /// <summary>Confirms the named pairs, each on its own; <paramref name="asked"/> is null for a request that is not whole. An unexpected fault before the first one is <see cref="MatchCallOutcome.Unavailable"/>.</summary>
    public virtual async Task<(MatchCallOutcome Outcome, IReadOnlyList<MatchConfirmed>? Pairs)> ConfirmAsync(
        Guid batchId, string? file, IReadOnlyList<MatchToConfirm>? asked, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        try
        {
            var opened = await OpenAsync(batchId, asked is not null, person, principal, bearerToken, ct).ConfigureAwait(false);
            if (opened.File is not { } pairs)
            {
                return (opened.Outcome, null);
            }

            if (!string.Equals(opened.Sha256, file, StringComparison.Ordinal))
            {
                return (MatchCallOutcome.Changed, null);
            }

            if (await ImportBatchPeople.StagedByAsync(entities, opened.Batch!, ct).ConfigureAwait(false) is not { } stagedBy)
            {
                return (MatchCallOutcome.StagerUnknown, null);
            }

            if (stagedBy.Includes(person))
            {
                return (MatchCallOutcome.FourEyesRequired, null);
            }

            var byId = pairs.Pairs.ToDictionary(pair => MatchPairs.IdOf(batchId, pairs.MapRunId, pair));
            var records = await RecordsAsync([.. asked!.Select(one => byId.GetValueOrDefault(one.PairId)).OfType<MatchPair>()], person, ct).ConfigureAwait(false);
            var answers = new List<MatchConfirmed>();
            var standing = new Standing();
            foreach (var one in asked!)
            {
                var code = byId.TryGetValue(one.PairId, out var pair)
                    ? await ConfirmAsync(pairs, pair, one.ShownHash, records, person, stagedBy, standing, ct).ConfigureAwait(false) : UnknownCode;
                answers.Add(new MatchConfirmed(one.PairId, code is null, code));
            }

            logger.LogInformation("Import batch {BatchId}: {Confirmed} of {Asked} matches confirmed by {PersonId}",
                batchId, answers.Count(answer => answer.Confirmed), asked!.Count, person);
            return (MatchCallOutcome.Ok, answers);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: its matches could not be confirmed ({Fault})", batchId, ex.GetType().Name);
            return (MatchCallOutcome.Unavailable, null);
        }
    }

    /// <summary>Tells the import job which pairs a person's confirmation stands for. A failed read leaves every entry undecided.</summary>
    /// <param name="batch">The batch, read with <see cref="ImportBatchStore.CreatedByPersonColumn"/> by the gate of the route.</param>
    /// <param name="asked">The entries about a pair.</param>
    /// <param name="ct">Cancellation.</param>
    internal virtual async Task<IReadOnlyList<PersonAnswerItem>> AnswerAsync(
        ImportBatchSnapshot batch, IReadOnlyList<PersonAnswersEntry> asked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(asked);
        if (asked.Count == 0)
        {
            return [];
        }

        try
        {
            var last = await runs.ReadLatestAsync(batch.Id, ImportBatchStageRuns.MapStage, ct).ConfigureAwait(false);
            var stagedBy = await ImportBatchPeople.StagedByAsync(entities, batch, ct).ConfigureAwait(false);
            IReadOnlyList<(Guid ConfirmedBy, MatchQuestion Match)> stands = [];
            if (stagedBy is not null && last is { Code: null, Run: { Status: ImportBatchStageRuns.StatusCompleted } run }
                && asked.Any(entry => entry.Match!.MapRunId == run.RunId))
            {
                stands = [.. (await decisions.ReadMatchConfirmationsAsync(batch.Id, run.RunId, ct).ConfigureAwait(false))
                    .Where(record => !stagedBy.Includes(record.ConfirmedBy))];
            }

            return [.. asked.Select(entry => new PersonAnswerItem(
                entry.Id, PersonAnswersContract.ResolvedState, MatchConfirmed: stands.Any(record => record.Match.IsSameAs(entry.Match))))];
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: its match confirmations could not be read ({Fault})", batch.Id, ex.GetType().Name);
            return [.. asked.Select(entry => new PersonAnswerItem(
                entry.Id, PersonAnswersContract.UndecidedState, Cause: PersonAnswersContract.CauseReadFailed))];
        }
    }

    private async Task<Opened> OpenAsync(
        Guid batchId, bool isWhole, Guid person, ClaimsPrincipal? principal, string? bearerToken, CancellationToken ct)
    {
        var caller = await CallerExternality.ClassifyCallerAsync(principal, callers, identities, ct).ConfigureAwait(false);
        if (caller.IsExternal || caller.SystemUserId != person
            || !await ImportBatchPeople.CallerMayReadAsync(probe, bearerToken, batchId, ct).ConfigureAwait(false)
            || await batches.ReadAsync(batchId, [ImportBatchStore.CreatedByPersonColumn], ct).ConfigureAwait(false) is not { } batch)
        {
            logger.LogInformation("Import batch {BatchId}: its pairs are refused to {PersonId}, who is external or may not read it", batchId, person);
            return new Opened(MatchCallOutcome.NotFound);
        }

        if (!isWhole)
        {
            return new Opened(MatchCallOutcome.Invalid);
        }

        if (batch.Status != ImportBatchStatus.Staged)
        {
            return new Opened(MatchCallOutcome.WrongState);
        }

        // Task 042: a stage that failed, or whose start did, replaces what the pairs were made of; it is not passed over.
        var stageRuns = await runs.ReadBatchRunsAsync(batchId, ct).ConfigureAwait(false);
        if (stageRuns.Code is not null)
        {
            return new Opened(MatchCallOutcome.RunsUnclear);
        }

        if (stageRuns.Open.Count > 0)
        {
            return new Opened(MatchCallOutcome.RunOpen);
        }

        if (stageRuns.EndsInAFailedExtractOrMap)
        {
            return new Opened(MatchCallOutcome.LastRunFailed);
        }

        if (await runs.ReadPairsFileAsync(batchId, ct).ConfigureAwait(false) is not { } noted)
        {
            return new Opened(MatchCallOutcome.Changed);
        }

        var staged = await reports.ReadPairsAsync(batchId, noted.Sha256, ct).ConfigureAwait(false);
        if (staged.Status is not OnboardingStagedReportStatus.Verified)
        {
            return new Opened(staged.Status is OnboardingStagedReportStatus.NotConfigured or OnboardingStagedReportStatus.TooLarge
                ? MatchCallOutcome.Unavailable : MatchCallOutcome.Changed);
        }

        var file = FileOf(staged.Content!);
        if (file is null || file.BatchId != batchId || file.MapRunId != noted.MapRunId)
        {
            logger.LogWarning("Import batch {BatchId}: the staged pairs are not whole, or not about its last map run", batchId);
            return new Opened(MatchCallOutcome.Changed);
        }

        return new Opened(MatchCallOutcome.Ok, batch, noted.Sha256, file);
    }

    /// <summary>The file, or null when anything in it is not as the job writes it.</summary>
    private static MatchPairsFile? FileOf(byte[] content)
    {
        try
        {
            var file = JsonSerializer.Deserialize<MatchPairsFile>(content, Json);
            return file is { Pairs.Count: <= MatchPairs.MaxPairs } && MatchPairs.IsHash(file.MappingHash)
                && file.Pairs.All(pair => MatchPairs.InvalidMember(pair) is null)
                && file.Pairs.Select(pair => MatchPairs.IdOf(file.BatchId, file.MapRunId, pair)).Distinct().Count() == file.Pairs.Count
                ? file : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Why the person cannot confirm the pair, or null.</summary>
    private static string? BarOf(MatchPair pair, RecordSide? record)
    {
        if (pair.Row.IsWithheld || pair.StandingRow?.IsWithheld == true)
        {
            return NotConfirmableCode;
        }

        return record is { IsWhole: false } ? NotAvailableCode
            : MatchPairs.BarOf(pair, record?.Access) is MatchPairBar.None ? null : NotConfirmableCode;
    }

    private static MatchShownPair Shown(MatchPairsFile file, MatchPair pair, IReadOnlyDictionary<(string, Guid), RecordSide> records)
    {
        var record = pair.RecordId is { } id ? records[(pair.Table, id)] : null;
        var code = BarOf(pair, record);
        var isWithheld = pair.Row.IsWithheld || pair.StandingRow?.IsWithheld == true;
        bool IsReadable(MatchColumn column) => record is null || (record.IsAvailable && !record.NotReadable.Contains(column.Column));

        // The rule ties equal values, so the row's value may be the record's: what the person cannot read there is not shown here.
        return new MatchShownPair(
            MatchPairs.IdOf(file.BatchId, file.MapRunId, pair), pair.Kinds, pair.Table, pair.Rule, pair.Row.SourceId,
            isWithheld || record is { IsWhole: false } ? null : pair.Row.Name,
            pair.StandingRow?.SourceId, isWithheld ? null : pair.StandingRow?.Name, isWithheld || record is { IsAvailable: false } ? null : pair.RecordId,
            isWithheld ? [] : [.. pair.Columns.Select(column => new MatchShownColumn(
                column.Column, IsReadable(column) ? column.Row : null,
                record is null ? column.Standing : record.Values.GetValueOrDefault(column.Column), IsReadable(column)))],
            code is null ? MatchPairs.HashOf(file, pair, record?.Values) : null, code);
    }

    /// <summary>The confirmations that stand, read once for a call.</summary>
    private sealed class Standing
    {
        public IReadOnlyList<(Guid ConfirmedBy, MatchQuestion Match)>? Read { get; set; }
    }

    private async Task<string?> ConfirmAsync(
        MatchPairsFile file, MatchPair pair, string shownHash, IReadOnlyDictionary<(string, Guid), RecordSide> records, Guid person, StagedBy stagedBy,
        Standing standing, CancellationToken ct)
    {
        var record = pair.RecordId is { } id ? records[(pair.Table, id)] : null;
        if (BarOf(pair, record) is { } bar)
        {
            return bar;
        }

        var question = MatchQuestion.Of(file, pair, record?.Values);
        if (!string.Equals(question.Hash, shownHash, StringComparison.Ordinal))
        {
            return ChangedCode;
        }

        try
        {
            var written = await decisions.WriteMatchConfirmationAsync(
                new MatchConfirmationRecordRequest(file.BatchId, person, question, stagedBy.Creator, stagedBy.Stager, stagedBy.StageRunPersons), ct)
                .ConfigureAwait(false);
            if (!written.AlreadyRecorded)
            {
                return null;
            }

            // The record is there from before: it stands only while it still counts.
            if (standing.Read?.Any(IsThis) == true)
            {
                return null;
            }

            // Not in what was read: it may be younger (the same person, twice at once).
            standing.Read = await decisions.ReadMatchConfirmationsAsync(file.BatchId, file.MapRunId, ct).ConfigureAwait(false);
            return standing.Read.Any(IsThis) ? null : WithdrawnCode;

            bool IsThis((Guid ConfirmedBy, MatchQuestion Match) one) => one.ConfirmedBy == person && one.Match.IsSameAs(question);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError("Import batch {BatchId}: a match confirmation could not be recorded ({Fault})", file.BatchId, ex.GetType().Name);
            return NotRecordedCode;
        }
    }

    /// <summary>
    /// The records of the pairs, read as the person. A record that the person's read does not return is not available, and neither is one of a
    /// table that the person may not read at all; the other tables are not affected.
    /// </summary>
    private async Task<IReadOnlyDictionary<(string, Guid), RecordSide>> RecordsAsync(IReadOnlyList<MatchPair> pairs, Guid person, CancellationToken ct)
    {
        var sides = new Dictionary<(string, Guid), RecordSide>();
        foreach (var table in pairs.Where(pair => pair.RecordId is not null && !pair.Row.IsWithheld).GroupBy(pair => pair.Table, StringComparer.Ordinal))
        {
            var metadata = await entities.GetColumnMetadataAsync(table.Key, ct).ConfigureAwait(false);
            var entitySet = await entities.GetEntitySetNameAsync(table.Key, ct).ConfigureAwait(false);
            List<MatchColumn> columns = [.. table.SelectMany(pair => pair.Columns).DistinctBy(column => column.Column, StringComparer.Ordinal)
                .Where(column => IsAsCompared(column.Column, column.Type, column.DateTimeBehavior, metadata))];
            var key = $"{table.Key}id";
            var select = columns.Select(PropertyOf).Append(key).Append("statecode");
            var ids = table.Select(pair => pair.RecordId!.Value).Distinct().ToList();
            IReadOnlyList<Dictionary<string, JsonElement>> rows;
            try
            {
                rows = await asPerson.QueryAsync(
                    entitySet,
                    $"$select={string.Join(',', select.Distinct(StringComparer.Ordinal))}&$filter={string.Join(" or ", ids.Select(id => $"{key} eq {id:D}"))}",
                    person, ct).ConfigureAwait(false);
            }
            catch (DataverseForbiddenException ex) when (ex.IsMissingReadPrivilegeOn(table.Key, person))
            {
                logger.LogInformation("{PersonId} has no Read on {Table}, so its records are not available to them", person, table.Key);
                continue;
            }

            var byId = rows.Where(row => row.TryGetValue(key, out var id) && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out _))
                .ToLookup(row => row[key].GetGuid());
            var ranks = await RanksAsync(table.Key, [.. byId.Select(one => one.Key).Intersect(ids)], metadata, ct).ConfigureAwait(false);
            foreach (var pair in table)
            {
                sides[(table.Key, pair.RecordId!.Value)] = byId[pair.RecordId.Value].ToList() is [var row] && Is(row, "statecode", 0)
                    ? SideOf(row, table.Where(other => other.RecordId == pair.RecordId).SelectMany(other => other.Columns), metadata,
                        ranks.GetValueOrDefault(pair.RecordId.Value))
                    : RecordSide.NotAvailable;
            }
        }

        foreach (var pair in pairs.Where(pair => pair.RecordId is not null))
        {
            sides.TryAdd((pair.Table, pair.RecordId!.Value), RecordSide.NotAvailable);
        }

        return sides;
    }

    private static RecordSide SideOf(
        Dictionary<string, JsonElement> row, IEnumerable<MatchColumn> columns, IReadOnlyDictionary<string, ColumnMetadata> metadata, int? rank)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notReadable = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns.DistinctBy(column => column.Column, StringComparer.Ordinal))
        {
            if (Read(row, column.Column, PropertyOf(column), column.Type, column.DateTimeBehavior, metadata) is (true, var value))
            {
                values[column.Column] = value;
            }
            else
            {
                notReadable.Add(column.Column);
            }
        }

        return new RecordSide(values, notReadable, new MatchRecordAccess(rank), true);
    }

    /// <summary>
    /// The rank of each record's level, as the application reads it; null: not known. A table without the column has no levels, which is the
    /// lowest rank. An empty level is the lowest rank too, once the application's read of the column is proven.
    /// </summary>
    private async Task<IReadOnlyDictionary<Guid, int?>> RanksAsync(
        string table, IReadOnlyList<Guid> ids, IReadOnlyDictionary<string, ColumnMetadata> metadata, CancellationToken ct)
    {
        const string Level = RecordColumnSets.AccessPermissionColumn;
        if (ids.Count == 0 || !metadata.TryGetValue(Level, out var known))
        {
            return ids.ToDictionary(id => id, _ => (int?)0);
        }

        var query = new QueryExpression(table) { ColumnSet = new ColumnSet(Level) };
        query.Criteria.AddCondition($"{table}id", ConditionOperator.In, [.. ids.Cast<object>()]);
        var rows = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false);
        var levels = rows.Entities.ToDictionary(row => row.Id, row => row.GetAttributeValue<object?>(Level));
        var isBlankKnown = known.IsSecured is false || !levels.ContainsValue(null)
            || await new SecuredColumnReadProof(entities, table, Level, logger).IsProvenAsync(ct).ConfigureAwait(false);
        return levels.ToDictionary(one => one.Key, one => one.Value switch
        {
            null => isBlankKnown ? AccessPermissionLevels.RankOf(null) : (int?)null,
            OptionSetValue level => AccessPermissionLevels.RankOf(level.Value),
            _ => null,
        });
    }

    /// <summary>Whether the column is still of the type and date behaviour that were compared.</summary>
    private static bool IsAsCompared(string column, string type, string? behavior, IReadOnlyDictionary<string, ColumnMetadata> metadata) =>
        metadata.TryGetValue(column, out var known) && known.AttributeType == type && (type != "DateTime" || known.DateTimeBehavior == behavior);

    /// <summary>
    /// The value, when it is known. It is not when the column has another type now, when the row does not state it, and when a column that may
    /// be field-secured comes back blank: Dataverse gives that for a value that the person may not see.
    /// </summary>
    private static (bool IsKnown, string? Value) Read(
        Dictionary<string, JsonElement> row, string column, string property, string type, string? behavior,
        IReadOnlyDictionary<string, ColumnMetadata> metadata)
    {
        if (!IsAsCompared(column, type, behavior, metadata) || !row.TryGetValue(property, out var stated))
        {
            return (false, null);
        }

        try
        {
            var value = MatchValue.Of(stated, type, behavior);
            return value is null && metadata[column].IsSecured is not false ? (false, null) : (true, value);
        }
        catch (FormatException)
        {
            return (false, null);
        }
    }

    private static string PropertyOf(MatchColumn column) =>
        column.Type is "Lookup" or "Customer" or "Owner" ? $"_{column.Column}_value" : column.Column;

    private static bool Is(Dictionary<string, JsonElement> row, string column, int value) =>
        row.TryGetValue(column, out var stated) && stated.ValueKind == JsonValueKind.Number && stated.TryGetInt32(out var number) && number == value;
}
