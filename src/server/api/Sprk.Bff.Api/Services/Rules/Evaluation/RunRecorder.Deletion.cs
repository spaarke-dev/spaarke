using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using NodaTime;
using NodaTime.Text;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Rules.Execution;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>What the read of a mark "deleted by a person" says. <see cref="CannotTell"/> is the default on purpose: an answer nobody gave is never "not found".</summary>
internal enum ActionDeletedState
{
    /// <summary>The mark could not be read, or a row is there that is not this application's unchanged mark. Asked again, never taken for "not found".</summary>
    CannotTell = 0,

    /// <summary>Dataverse's own answer that there is no mark.</summary>
    NotFound = 1,

    /// <summary>The mark is there and is this application's own, unchanged.</summary>
    Found = 2,
}

/// <summary>The answer about one mark.</summary>
/// <param name="State">What was found.</param>
/// <param name="Mark">What the mark says; set only for <see cref="ActionDeletedState.Found"/>.</param>
/// <param name="Reason">For <see cref="ActionDeletedState.CannotTell"/>: a fixed word, or the type name of the fault; for the log.</param>
internal readonly record struct ActionDeletedAnswer(ActionDeletedState State, ActionDeletionMark? Mark = null, string? Reason = null);

/// <summary>
/// What a deleted Action that the engine recorded had recorded: the values of its own proven row that say whether the same outcome asks for it again (task 405an).
/// </summary>
/// <param name="IntentKey">Its key: one per outcome (<c>CompletionActionKey</c>, <c>CompletionActions</c>, <c>TaskMissedAction</c>).</param>
/// <param name="SourceActionId">The Action it was filed under. The same key under another source Action is another outcome.</param>
/// <param name="RunId">Its run, which its recorder's own call always has again (<c>CompletionActionKey.RunIdFor</c>); null for the mark that does not ask who recorded it.</param>
internal sealed record ActionDeletionOutcome(string IntentKey, Guid SourceActionId, Guid? RunId);

/// <summary>
/// What a mark "deleted by a person" holds (task 405an): ids, a key, a period and a moment; no name and no business text.
/// </summary>
/// <param name="ActionId">The deleted Action.</param>
/// <param name="RightId">The right it was about (null: a person's Action that named none).</param>
/// <param name="Period">For the mark of a renewal period: the period whose claim went with the Action. For the mark of an Action: the period whose end it recorded, if any.</param>
/// <param name="KeptActionIds">The later Actions that were kept. A record only: it proves nothing about them.</param>
/// <param name="DeletedBy">The person who deleted it (null: not recorded). Nothing is decided from it, so it can be left out.</param>
/// <param name="DeletedAt">When.</param>
internal sealed record ActionDeletionMark(
    Guid ActionId, Guid? RightId, int? Period, IReadOnlyList<Guid> KeptActionIds, Guid? DeletedBy, Instant DeletedAt)
{
    /// <summary>Set for the mark of a recorded outcome, whose key it is; null for the two other marks.</summary>
    internal ActionDeletionOutcome? Outcome { get; init; }
}

/// <summary>
/// spaarke-rules-engine-r1 task 405an: the mark "deleted by a person", one row of the rules run kind, written with a delete and read by key.
/// </summary>
/// <remarks>
/// <para><b>Derived ids, no search.</b> The mark of an Action is found by the id derived from the Action's id (<see cref="DeletedActionMarkIdOf"/>); the mark of a renewal
/// period, for a reader that knows only the right and the period, by the id derived from those two (<see cref="DeletedPeriodMarkIdOf"/>). Each has a prefix of its own,
/// so none is ever the id of a run, a confirmation or a closure.</para>
/// <para><b>A recorded outcome.</b> An Action the engine recorded has two more (<see cref="DeletedOutcomeMarkIdOf"/>), for a recorder that knows the key and the source Action and
/// not the deleted Action's id. Both ids hold the key and the source Action, so "found" already means the same source, and an outcome under a new source Action has marks
/// of its own, also when it is deleted in its turn. The one without a run is asked by every recorder; the one with the run says that the Action was that recorder's own,
/// and is what a true outcome asks, which passes the mark of the outcome it corrects, told by the time of the deletion.</para>
/// <para><b>Integrity.</b> Found only when: created and last modified by this application and on behalf of nobody (<see cref="IntegrityOf"/>); job type, status, name and
/// key are the mark's; the document is, character for character, the one its values give, with its hash over all of them; and it names what was asked. Everything else is
/// <see cref="ActionDeletedState.CannotTell"/>.</para>
/// <para><b>Written once.</b> <see cref="DeletionMarkRequest"/> gives a create, sent only in the delete's own transaction (<c>ActionDeletion.PrepareAsync</c> is its one caller:
/// ArchTest <c>ActionDeletionGuardTests</c>). There is no method that updates or deletes a mark; its document is no <see cref="RulesRunState"/>, so no write of a run takes it
/// (<see cref="WriteGuardedAsync"/>). A run row is never used again for another Action: the ids are derived.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: the closure record, a row of the same table with the same integrity. (2) Extension: this is one more
/// row kind of it, in the one type that knows the table; no table or column. (3) Cost of doing nothing: a repeated evaluation, raise or create cannot tell a deleted
/// Action from one that never was, and makes it again.</para>
/// </remarks>
public partial class RunRecorder
{
    /// <summary>The name prefix of the mark of an Action; the Action's id follows.</summary>
    internal const string DeletedActionNamePrefix = "Rules Action deleted ";

    /// <summary>The name prefix of the mark of a renewal period; the right's id and the period follow.</summary>
    internal const string DeletedPeriodNamePrefix = "Rules period deleted ";

    /// <summary>The name prefix of the marks of a recorded outcome; the mark's own id follows, which the key, the source Action and the run give.</summary>
    internal const string DeletedOutcomeNamePrefix = "Rules outcome deleted ";

    /// <summary>The reasons of <see cref="ActionDeletedState.CannotTell"/> that are no fault.</summary>
    internal static class DeletionMarkReasons
    {
        internal const string NoIdentity = "no_application_identity";
        internal const string NoRow = "no_row_in_the_answer";
        internal const string NotIntact = "not_this_applications";
        internal const string NotAMark = "not_the_mark";
        internal const string Changed = "document";
        internal const string AnotherSubject = "another_subject";
        internal const string NoSubject = "no_subject";
    }

    /// <summary>What the document says it is the mark of (<c>of</c>).</summary>
    private static class MarkOfWhat
    {
        internal const string Action = "action";
        internal const string Period = "period";
        internal const string Outcome = "outcome";
    }

    private const string DeletionContract = "rules-deleted/1";

    /// <summary>How many Actions one query of <see cref="IsEvaluationRunningAsync"/> asks about.</summary>
    private const int ActionsPerRunQuery = 50;

    private static readonly string[] MarkColumns = [.. ReadColumns, NameColumn, IdempotencyColumn];

    private static readonly JsonSerializerOptions MarkJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>The id of the mark of <paramref name="actionId"/>: from the Action's id alone.</summary>
    internal static Guid DeletedActionMarkIdOf(Guid actionId) => actionId == Guid.Empty
        ? throw new ArgumentException("The Action's id is required.", nameof(actionId))
        : NameBasedId($"rules-action-deleted|{actionId:N}");

    /// <summary>The id of the mark of a renewal period: from the right and the period alone.</summary>
    internal static Guid DeletedPeriodMarkIdOf(Guid rightId, int period) => rightId == Guid.Empty || period is < 1 or > IpRenewalRowId.MaxPeriod
        ? throw new ArgumentException("A right and a period IP can hold are required.", nameof(rightId))
        : NameBasedId(string.Create(CultureInfo.InvariantCulture, $"rules-period-deleted|{rightId:N}|{period}"));

    /// <summary>The id of a mark of a recorded outcome: from the key, the source Action and, when it is there, the run.</summary>
    internal static Guid DeletedOutcomeMarkIdOf(ActionDeletionOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (string.IsNullOrWhiteSpace(outcome.IntentKey) || outcome.SourceActionId == Guid.Empty || outcome.RunId == Guid.Empty)
            throw new ArgumentException("The key and the source Action are required, and a run that is given is not empty.", nameof(outcome));
        return NameBasedId(outcome.RunId is { } run
            ? $"rules-outcome-of-run-deleted|{outcome.IntentKey}|{outcome.SourceActionId:N}|{run:N}"
            : $"rules-outcome-deleted|{outcome.IntentKey}|{outcome.SourceActionId:N}");
    }

    /// <summary>
    /// THE one read of the marks of several Actions, in one call: an answer for every id asked. Never throws but for the caller's own cancellation: an empty id is
    /// <see cref="ActionDeletedState.CannotTell"/>. Each is read by its id, so "not found" is Dataverse's own answer for that row.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<Guid, ActionDeletedAnswer>> ReadDeletedActionsAsync(
        IGenericEntityService entities, IReadOnlyCollection<Guid> actionIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(actionIds);
        var answers = new Dictionary<Guid, ActionDeletedAnswer>();
        foreach (var actionId in actionIds.Distinct())
        {
            answers[actionId] = actionId == Guid.Empty
                ? new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.NoSubject)
                : await ReadMarkAsync(entities, DeletedActionMarkIdOf(actionId), $"{DeletedActionNamePrefix}{actionId:N}",
                    mark => mark.ActionId == actionId, MarkOfWhat.Action, ct).ConfigureAwait(false);
        }

        return answers;
    }

    /// <summary>The mark of one renewal period of a right. Asked only when no claim of the period is there: a period that was raised again has one.</summary>
    internal static Task<ActionDeletedAnswer> ReadDeletedPeriodAsync(IGenericEntityService entities, Guid rightId, int period, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return ReadMarkAsync(entities, DeletedPeriodMarkIdOf(rightId, period), PeriodMarkName(rightId, period),
            mark => mark.RightId == rightId && mark.Period == period, MarkOfWhat.Period, ct);
    }

    /// <summary>
    /// The mark of a recorded outcome, as <paramref name="outcome"/> names it. Asked only when no row holds the key: an outcome that was recorded again has one. Never throws but
    /// for the caller's own cancellation.
    /// </summary>
    internal static Task<ActionDeletedAnswer> ReadDeletedOutcomeAsync(IGenericEntityService entities, ActionDeletionOutcome outcome, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(outcome);
        if (string.IsNullOrWhiteSpace(outcome.IntentKey) || outcome.SourceActionId == Guid.Empty || outcome.RunId == Guid.Empty)
            return Task.FromResult(new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.NoSubject));
        var id = DeletedOutcomeMarkIdOf(outcome);
        return ReadMarkAsync(entities, id, $"{DeletedOutcomeNamePrefix}{id:N}", mark => mark.Outcome == outcome, MarkOfWhat.Outcome, ct);
    }

    /// <summary>
    /// Task 405as: <see cref="ReadDeletedOutcomeAsync"/> for several outcomes in one call, read together: an answer for every one of them, judged as there. A fault, and an answer that is not whole, are
    /// thrown, so "not found" is Dataverse's own answer here too.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<ActionDeletionOutcome, ActionDeletedAnswer>> ReadDeletedOutcomesAsync(
        IGenericEntityService entities, IReadOnlyCollection<ActionDeletionOutcome> outcomes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(outcomes);
        var answers = new Dictionary<ActionDeletionOutcome, ActionDeletedAnswer>();
        if (outcomes.Count == 0)
            return answers;

        var idOf = outcomes.Distinct().ToDictionary(outcome => outcome, DeletedOutcomeMarkIdOf);
        var rows = (await RowsByIdAsync(entities, MarkColumns, idOf.Values, ct).ConfigureAwait(false)).ToDictionary(row => row.Id);
        var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
        foreach (var (outcome, id) in idOf)
        {
            answers[outcome] = app == Guid.Empty ? new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.NoIdentity)
                : rows.TryGetValue(id, out var row) ? AnswerOf(row, id, app, $"{DeletedOutcomeNamePrefix}{id:N}", mark => mark.Outcome == outcome, MarkOfWhat.Outcome)
                : new ActionDeletedAnswer(ActionDeletedState.NotFound);
        }

        return answers;
    }

    /// <summary>
    /// The create of a mark, owned by <paramref name="ownerTeam"/>, the Secure Record owner team. Not sent here: it belongs in the transaction that deletes the Action.
    /// </summary>
    /// <param name="mark">What it says.</param>
    /// <param name="ofPeriod">True for the mark of the period whose claim goes (its right and period are the key); false for the mark of the Action, or of the outcome it
    /// recorded when <paramref name="mark"/> names one (<see cref="ActionDeletionMark.Outcome"/>).</param>
    /// <param name="ownerTeam">Its owner.</param>
    internal static CreateRequest DeletionMarkRequest(ActionDeletionMark mark, bool ofPeriod, Guid ownerTeam)
    {
        ArgumentNullException.ThrowIfNull(mark);
        if (ownerTeam == Guid.Empty)
            throw new ArgumentException("The owner team is required.", nameof(ownerTeam));
        if (ofPeriod && (mark.RightId is null || mark.Period is null))
            throw new ArgumentException("The mark of a period needs its right and period.", nameof(mark));
        if (ofPeriod && mark.Outcome is not null)
            throw new ArgumentException("A mark is of a period or of an outcome, not of both.", nameof(mark));

        var (id, name, of) = ofPeriod
            ? (DeletedPeriodMarkIdOf(mark.RightId!.Value, mark.Period!.Value), PeriodMarkName(mark.RightId!.Value, mark.Period!.Value), MarkOfWhat.Period)
            : mark.Outcome is { } outcome && DeletedOutcomeMarkIdOf(outcome) is var outcomeId
                ? (outcomeId, $"{DeletedOutcomeNamePrefix}{outcomeId:N}", MarkOfWhat.Outcome)
                : (DeletedActionMarkIdOf(mark.ActionId), $"{DeletedActionNamePrefix}{mark.ActionId:N}", MarkOfWhat.Action);
        var at = mark.DeletedAt.ToDateTimeUtc();
        return new CreateRequest
        {
            Target = new Entity(RunEntity, id)
            {
                [NameColumn] = name,
                [JobTypeColumn] = new OptionSetValue((int)ProcessingJobType.RulesEvaluation),
                [StatusColumn] = new OptionSetValue((int)ProcessingJobStatus.Completed),
                [StartedColumn] = at,
                [CompletedColumn] = at,
                [ProgressColumn] = 100,
                [IdempotencyColumn] = KeyFor(id),
                [ResultColumn] = MarkText(mark, of),
                ["ownerid"] = new EntityReference("team", ownerTeam),
            },
        };
    }

    /// <summary>
    /// Whether an evaluation of one of <paramref name="actionIds"/> is running: a run of it, found by its payload as <see cref="FindRunsOfActionAsync"/> finds it, that is not at an
    /// end and was written at or after <paramref name="since"/>. The record of a close and of a confirmation is such a run too (<see cref="OpenClosureAsync"/>,
    /// <see cref="BeginConfirmationAsync"/>): the same payload, open until it is completed. The row's own status and last write are asked of Dataverse. A faulted read is thrown.
    /// </summary>
    internal static async Task<bool> IsEvaluationRunningAsync(IGenericEntityService entities, IReadOnlyCollection<Guid> actionIds, DateTimeOffset since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(actionIds);
        foreach (var some in actionIds.Chunk(ActionsPerRunQuery))
        {
            var query = new QueryExpression(RunEntity) { ColumnSet = new ColumnSet(StatusColumn), TopCount = 1 };
            query.Criteria.AddCondition(JobTypeColumn, ConditionOperator.Equal, (int)ProcessingJobType.RulesEvaluation);
            query.Criteria.AddCondition(StatusColumn, ConditionOperator.Equal, (int)ProcessingJobStatus.InProgress);
            query.Criteria.AddCondition(ModifiedOnColumn, ConditionOperator.GreaterEqual, since.UtcDateTime);
            var ofAny = query.Criteria.AddFilter(LogicalOperator.Or);
            foreach (var actionId in some)
                ofAny.AddCondition(PayloadColumn, ConditionOperator.BeginsWith, PayloadPrefixOf(actionId));
            var runs = await entities.RetrieveMultipleAsync(query, ct).ConfigureAwait(false)
                       ?? throw new InvalidOperationException("The read of the running evaluations answered no result.");
            if (runs.Entities.Count > 0)
                return true;
        }

        return false;
    }

    private static string PeriodMarkName(Guid rightId, int period) => string.Create(CultureInfo.InvariantCulture, $"{DeletedPeriodNamePrefix}{rightId:N} {period}");

    private static async Task<ActionDeletedAnswer> ReadMarkAsync(
        IGenericEntityService entities, Guid markId, string name, Func<ActionDeletionMark, bool> isAsked, string of, CancellationToken ct)
    {
        try
        {
            var app = await entities.GetCurrentIdentityIdAsync(ct).ConfigureAwait(false);
            if (app == Guid.Empty)
                return new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.NoIdentity);

            Entity? row;
            try
            {
                row = await entities.RetrieveAsync(RunEntity, markId, MarkColumns, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (RecordContainerResolver.IsRecordNotFoundInChain(ex))
            {
                return new ActionDeletedAnswer(ActionDeletedState.NotFound);
            }

            return AnswerOf(row, markId, app, name, isAsked, of);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: ex.GetType().Name);
        }
    }

    /// <summary>What the row read by the id of a mark says: this application's own, unchanged mark of what was asked, or that it cannot be told.</summary>
    private static ActionDeletedAnswer AnswerOf(Entity? row, Guid markId, Guid app, string name, Func<ActionDeletionMark, bool> isAsked, string of)
    {
        var reason = row is null || row.Id != markId ? DeletionMarkReasons.NoRow
            : IntegrityOf(row, app) != RunIntegrity.Intact ? DeletionMarkReasons.NotIntact
            : row.GetAttributeValue<OptionSetValue>(JobTypeColumn)?.Value != (int)ProcessingJobType.RulesEvaluation
              || row.GetAttributeValue<OptionSetValue>(StatusColumn)?.Value != (int)ProcessingJobStatus.Completed
              || !string.Equals(row.GetAttributeValue<string>(NameColumn), name, StringComparison.Ordinal)
              || !string.Equals(row.GetAttributeValue<string>(IdempotencyColumn), KeyFor(markId), StringComparison.Ordinal) ? DeletionMarkReasons.NotAMark
            : null;
        if (reason is not null)
            return new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: reason);
        if (MarkOf(row!.GetAttributeValue<string>(ResultColumn), of) is not { } mark)
            return new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.Changed);
        return isAsked(mark)
            ? new ActionDeletedAnswer(ActionDeletedState.Found, mark)
            : new ActionDeletedAnswer(ActionDeletedState.CannotTell, Reason: DeletionMarkReasons.AnotherSubject);
    }

    /// <summary>
    /// The stored document. Its first member is not a run's payload or state, so no reader of runs takes it for one. The key, the source Action and the run are in the mark of an
    /// outcome only: a value that is not there has no member.
    /// </summary>
    private sealed record MarkDocument(
        [property: JsonPropertyName("contract")] string Contract,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("of")] string Of,
        [property: JsonPropertyName("action")] Guid Action,
        [property: JsonPropertyName("right")] Guid? Right,
        [property: JsonPropertyName("period")] int? Period,
        [property: JsonPropertyName("kept")] IReadOnlyList<Guid> Kept,
        [property: JsonPropertyName("deletedBy")] Guid? DeletedBy,
        [property: JsonPropertyName("deletedAt")] string DeletedAt,
        [property: JsonPropertyName("key")] string? Key,
        [property: JsonPropertyName("source")] Guid? Source,
        [property: JsonPropertyName("run")] Guid? Run,
        [property: JsonPropertyName("hash")] string? Hash);

    /// <summary>The one text of <paramref name="mark"/>: its values in a fixed order, then the hash over them.</summary>
    private static string MarkText(ActionDeletionMark mark, string of)
    {
        var document = new MarkDocument(DeletionContract, nameof(EngineRunKind.ActionDeleted), of, mark.ActionId, mark.RightId, mark.Period,
            mark.KeptActionIds, mark.DeletedBy, InstantPattern.ExtendedIso.Format(mark.DeletedAt), mark.Outcome?.IntentKey, mark.Outcome?.SourceActionId, mark.Outcome?.RunId,
            Hash: null);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document, MarkJson))));
        return JsonSerializer.Serialize(document with { Hash = $"sha256:{hash}" }, MarkJson);
    }

    /// <summary>What <paramref name="stored"/> says, or null when it is not exactly the text its own values give.</summary>
    private static ActionDeletionMark? MarkOf(string? stored, string of)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return null;

        try
        {
            if (JsonSerializer.Deserialize<MarkDocument>(stored, MarkJson) is not { Kept: { } kept, DeletedAt: { } at } document
                || document.Action == Guid.Empty || document.Right == Guid.Empty
                || !InstantPattern.ExtendedIso.Parse(at).TryGetValue(default, out var deletedAt))
                return null;
            var mark = new ActionDeletionMark(document.Action, document.Right, document.Period, kept, document.DeletedBy, deletedAt)
            {
                Outcome = document is { Key: { } key, Source: { } source } ? new ActionDeletionOutcome(key, source, document.Run) : null,
            };
            return string.Equals(MarkText(mark, of), stored, StringComparison.Ordinal) ? mark : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
