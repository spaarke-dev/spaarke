using System.Text.Json.Nodes;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Mapping.Users;

namespace Sprk.Onboarding.Job.Stages.Validate;

/// <summary>What the first call of the owner-answers route says of the batch.</summary>
/// <param name="FallbackTeam">The batch's team, or null when it has none.</param>
/// <param name="People">How many enabled people the route counts in that team; null when it does not state that team and a count.</param>
/// <param name="Content">The report section.</param>
/// <param name="ConferringColumns">Per table the columns that give somebody access, in any case; a table for which they are not known has no entry.</param>
/// <param name="Blocks">Whether the batch must not become Validated.</param>
/// <param name="Response">What that call said, to which the later ones of the run are held.</param>
internal sealed record OwnerOutcome(
    Guid? FallbackTeam, long? People, JsonObject Content, IReadOnlyDictionary<string, IReadOnlyCollection<string>> ConferringColumns, bool Blocks,
    OwnerAnswersResult Response);

/// <summary>
/// The first question to the owner-answers route: whether the batch's fallback team may own rows and how many people it has, and which columns
/// of the batch's tables give somebody access. It asks one question per table, about a row that names nothing; the answers count no row.
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerAnswersClient"/>. Extension: it asks and reads, and
/// decides nothing about a batch. Cost of doing nothing: the report states no team, and no approval can rest on it.</remarks>
public sealed class OwnerStep(OwnerAnswersClient owners)
{
    /// <summary>The name of the report section.</summary>
    internal const string SectionName = "ownerAnswers";

    /// <summary>What the report says when the team does not hold.</summary>
    internal const string TeamUnchecked = "The chosen team is not allowed, has nobody in it, or could not be checked.";

    /// <summary>What the report says when the batch has no team and the answer is undecided.</summary>
    internal const string NoTeamUnchecked = "Whether the batch has a fallback team could not be checked.";

    /// <param name="batchId">The batch.</param>
    /// <param name="chosen">Its fallback team as read; the empty id when the column names no team.</param>
    /// <param name="tables">The tables of its mapping.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <exception cref="StageRefusedException">Two responses contradict each other: the batch changed.</exception>
    internal async Task<OwnerOutcome> AskAsync(Guid batchId, Guid? chosen, IEnumerable<string> tables, CancellationToken ct)
    {
        List<string> asked = [.. tables.Where(OwnershipLookups.ByTable.ContainsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (asked.Count == 0)
        {
            asked.Add(OwnershipLookups.ByTable.Keys.Min(StringComparer.Ordinal)!); // the team is stated only when something is asked
        }

        var result = await owners.AskWithBatchAsync(
            batchId, [.. asked.Select(table => new OwnerQuestion(table, []))], OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
        var isStaged = result.BatchStatus == OwnerAnswersContract.StagedStatus;
        var team = isStaged ? result.FallbackTeam : null;
        long? people = chosen is not null && team?.Id == chosen ? team.EnabledPeople : null;
        var isDecided = isStaged && result.Answers.Values.All(answer => answer.State is not OwnerAnswerState.Undecided);
        var teamHolds = isDecided
            && team?.Id == chosen
            && (chosen is null || people >= 1);

        var columns = asked.ToDictionary(table => table, table => isStaged ? result.ConferringColumns.GetValueOrDefault(table) : null);
        var codes = new JsonArray();
        var content = new JsonObject
        {
            ["codes"] = codes,
            ["conferringColumns"] = new JsonObject(columns.Select(table => KeyValuePair.Create(table.Key, table.Value is { } named
                ? new JsonArray([.. named.Order(StringComparer.Ordinal).Select(column => (JsonNode)column)])
                : (JsonNode?)"not known"))),
        };
        if (!teamHolds)
        {
            codes.Add((JsonNode)StageCodes.FallbackTeamUnchecked);
            content["reason"] = chosen is null && !isDecided ? NoTeamUnchecked : TeamUnchecked;
        }

        if (columns.Values.Any(named => named is null))
        {
            codes.Add((JsonNode)StageCodes.ConferringColumnsUnknown);
        }

        return new OwnerOutcome(chosen == Guid.Empty ? null : chosen, people, content,
            columns.Where(table => table.Value is not null).ToDictionary(table => table.Key, table => (IReadOnlyCollection<string>)table.Value!), codes.Count > 0,
            result);
    }
}
