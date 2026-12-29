using System.Text.Json.Nodes;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages;
using Sprk.Onboarding.Job.Staging;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// The report section of the source users the run could not take, per code, each with its count. One of them keeps the batch from being
/// Validated. Where a code had more users than are kept (<see cref="ValueCounts"/>), <c>leftOut</c> states per code how many rows named one
/// of the others. The rows themselves are the map stage's findings. After a run that stopped because entries of the map were not told, it
/// holds those entries by cause, without a count: no row was mapped. <c>guests</c> lists the entries of the map that are a guest user and one
/// person, for the approver to look at; they block nothing.
/// </summary>
/// <remarks>Staging does not hold what an entry gave, so the entries whose user name is a guest's are asked about again. One that is then not
/// told stands among the others under its cause, and blocks as they do.</remarks>
internal sealed class UnresolvedUsersCheck(IStagingStore staging, PersonAnswersClient people) : IValidationCheck
{
    internal const string GuestsMember = "guests";

    /// <summary>What the user name of a guest holds.</summary>
    private const string GuestMark = "#EXT#";

    public string SectionName => "unresolvedUsers";

    /// <exception cref="StageRefusedException">The counts are not whole: a map stage that broke off must not read as "all resolved".</exception>
    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var staged = StagingPaths.MappedTable(context.MapRunId, UserMapCounts.StagedTable);
        var counts = new List<(string? User, string Code, bool Shortened, long? Count)>();
        long? stated = null;
        await foreach (var row in staging.ReadRowsAsync(context.BatchId, StagingArea.Mapped, staged, ct: ct).ConfigureAwait(false))
        {
            if (stated is not null)
            {
                throw new StageRefusedException(StageCodes.StagedRowsDiffer);
            }

            if (row.TryGetValue(UserMapCounts.RowsColumn, out var rows))
            {
                stated = (long)rows!;
                continue;
            }

            var code = (string)row[UserMapCounts.CodeColumn]!;
            counts.Add(row.TryGetValue(ValueCounts.LeftOutColumn, out var leftOut)
                ? (null, code, false, (long)leftOut!)
                : ((string)row[UserMapCounts.UserColumn]!, code, row.ContainsKey(ValueCounts.ShortenedColumn), row.GetValueOrDefault(UserMapCounts.CountColumn) as long?));
        }

        if (stated != counts.Count)
        {
            throw new StageRefusedException(StageCodes.StagedRowsDiffer);
        }

        List<string> guests = [];
        if (context.Mapping.IsFinished)
        {
            foreach (var (user, answer) in await GuestsAsync(context, ct).ConfigureAwait(false))
            {
                if (answer.State is PersonAnswerState.Resolved)
                {
                    guests.Add(user);
                }
                else if (answer.State is PersonAnswerState.Undecided)
                {
                    counts.Add((user, answer.Cause ?? UserCodes.CauseUnknown, false, null));
                }
            }
        }

        var content = new JsonObject();
        foreach (var code in counts.GroupBy(count => count.Code).OrderBy(code => code.Key, StringComparer.Ordinal))
        {
            content[code.Key] = new JsonArray([.. code.Where(count => count.User is not null)
                .OrderBy(count => count.User, StringComparer.Ordinal).ThenBy(count => count.Shortened)
                .Select(count => (JsonNode)User(count.User!, count.Shortened, count.Count))]);
        }

        if (counts.Where(count => count.User is null).ToList() is { Count: > 0 } others)
        {
            content[ValueCounts.LeftOutColumn] = new JsonObject(others.OrderBy(count => count.Code, StringComparer.Ordinal)
                .Select(count => KeyValuePair.Create(count.Code, (JsonNode?)count.Count)));
        }

        if (guests.Count > 0)
        {
            content[GuestsMember] = new JsonArray([.. guests.Order(StringComparer.Ordinal).Select(user => (JsonNode)user)]);
        }

        return new ValidationCheckResult(content, counts.Count > 0);

        static JsonObject User(string user, bool shortened, long? count)
        {
            var entry = new JsonObject { [UserMapCounts.UserColumn] = user };
            if (count is { } rows)
            {
                entry[UserMapCounts.CountColumn] = rows;
            }

            if (shortened)
            {
                entry[ValueCounts.ShortenedColumn] = true;
            }

            return entry;
        }
    }

    /// <summary>The entries of the map whose user name is a guest's, the placeholder of the departed included, each with its answer.</summary>
    private async Task<List<(string User, PersonAnswer Answer)>> GuestsAsync(ValidationContext context, CancellationToken ct)
    {
        if (context.Definition.Users is not { } users)
        {
            return [];
        }

        List<(string User, string Upn)> guests = [.. users.Map.Where(user => user.Value.Kind == MappedUserKind.SystemUser).Select(user => (user.Key, user.Value.Key!))];
        if (users.Departed.PlaceholderUpn is { } placeholder && users.Map.Values.Any(user => user.Kind == MappedUserKind.Departed))
        {
            guests.Add((UserCodes.PlaceholderEntry, placeholder));
        }

        guests.RemoveAll(user => !user.Upn.Contains(GuestMark, StringComparison.OrdinalIgnoreCase));
        if (guests.Count == 0)
        {
            return [];
        }

        var answers = await people.AskAsync(
            context.BatchId, [.. guests.Select(user => PersonQuestion.User(user.Upn.Trim()))], OwnerAnswerUse.Preview, ct).ConfigureAwait(false);
        return guests.ConvertAll(user => (user.User, answers[PersonQuestion.User(user.Upn.Trim())]));
    }
}
