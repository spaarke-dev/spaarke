using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// Where the BFF is, section <c>Onboarding:Bff</c> (environment <c>Onboarding__Bff__BaseUrl</c> and <c>Onboarding__Bff__Scope</c>).
/// Identifiers only; there is no secret (ADR-028).
/// </summary>
public sealed class OnboardingBffOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Onboarding:Bff";

    /// <summary>The BFF's https address.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>The scope of the BFF's API that the job's token is asked for.</summary>
    public string? Scope { get; set; }
}

/// <summary>What the owner-answers route says of a batch, beside the answers.</summary>
/// <param name="Answers">The answer to each distinct question.</param>
/// <param name="BatchStatus">The batch's status as the route read it; null when a call gave no response.</param>
/// <param name="FallbackTeam">The batch's fallback team, or null when none is stated.</param>
/// <param name="ConferringColumns">Per table asked about, the columns that give somebody access; null: not known.</param>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: <see cref="OwnerAnswer"/>, about one row. Extension: team and columns are
/// the batch's. Cost of doing nothing: the job cannot state the team an approval rests on.</remarks>
public sealed record OwnerAnswersResult(
    IReadOnlyDictionary<OwnerQuestion, OwnerAnswer> Answers,
    string? BatchStatus,
    OwnerAnswersFallbackTeam? FallbackTeam,
    IReadOnlyDictionary<string, IReadOnlySet<string>?> ConferringColumns);

/// <summary>
/// Asks the BFF's owner-answers route who owns the rows of a batch. The owner rule is the BFF's; the response is read by
/// <see cref="OwnerAnswersContract"/> only, and there is never a default owner: a question without an answer is
/// <see cref="OwnerAnswer.Undecided"/>.
/// </summary>
public sealed class OwnerAnswersClient(
    IHttpClientFactory http, TokenCredential credential, IOptions<OnboardingBffOptions> options, TimeProvider time,
    ILogger<OwnerAnswersClient> logger)
    : BatchAnswersClient<OwnerQuestion, OwnerAnswersResponse, OwnerAnswer>(http, credential, options, time, logger)
{
    /// <summary>The answer to each distinct question, and what the responses say of the batch itself.</summary>
    /// <exception cref="StageRefusedException">Two responses differ in the batch's status, its team, the number of people in it or a table's
    /// columns: <see cref="ImportBatchStore.ChangedCode"/>.</exception>
    /// <exception cref="InvalidOperationException">A setting is missing.</exception>
    /// <exception cref="ArgumentException">A question the route would refuse; nothing has been asked.</exception>
    public async Task<OwnerAnswersResult> AskWithBatchAsync(
        Guid batchId, IReadOnlyCollection<OwnerQuestion> questions, OwnerAnswerUse use, CancellationToken ct)
    {
        (string? Status, Guid? Team, int? People)? stated = null;
        OwnerAnswersFallbackTeam? team = null;
        var isWhole = true;
        var columns = new Dictionary<string, IReadOnlySet<string>?>(StringComparer.Ordinal);
        var answers = await AskAsync(batchId, questions, use, Take, ct).ConfigureAwait(false);
        return new OwnerAnswersResult(answers, isWhole ? stated?.Status : null, isWhole ? team : null, columns);

        void Take(OwnerAnswersResponse? response, IReadOnlyCollection<OwnerQuestion> asked)
        {
            if (response is null)
            {
                isWhole = false;
            }
            else
            {
                team = OwnerAnswersContract.ReadFallbackTeam(response, use);
                var now = (response.BatchStatus, team?.Id, team?.EnabledPeople);
                if (stated is { } before && before != now)
                {
                    throw new StageRefusedException(ImportBatchStore.ChangedCode);
                }

                stated = now;
            }

            foreach (var table in asked.Select(question => question.Table).Distinct(StringComparer.Ordinal))
            {
                var named = OwnerAnswersContract.ReadConferringColumns(response, table, use);
                if (!columns.TryGetValue(table, out var before))
                {
                    columns[table] = named;
                }
                else if (named is null || before is null)
                {
                    columns[table] = null; // one call that does not know is enough
                }
                else if (!named.SetEquals(before))
                {
                    throw new StageRefusedException(ImportBatchStore.ChangedCode);
                }
            }
        }
    }

    protected override string Answers => "Owner answers";

    protected override string Route => "owner-answers";

    protected override int MaxQuestions => OwnerAnswersContract.MaxQuestions;

    /// <summary>The route refuses a whole call for one question it does not know, so each is held to the lists its reader uses.</summary>
    protected override void Check(OwnerQuestion question)
    {
        if (!OwnershipLookups.ByTable.TryGetValue(question.Table, out var lookups))
        {
            throw Refused("is of a table no owner is asked for");
        }

        if (question.Parents.Any(parent => !lookups.Any(lookup => lookup.Column == parent.Column)))
        {
            throw Refused("names a lookup the table does not have as a parent");
        }

        if (question.Parents.DistinctBy(parent => parent.Column).Count() != question.Parents.Length)
        {
            throw Refused("names one lookup twice");
        }

        if (question.PairTypeId is not null && !RecordColumnSets.R1RegardingPairTables.Contains(question.Table))
        {
            throw Refused("holds a regarding pair, and the table has none");
        }

        ArgumentException Refused(string why) => new($"An owner question on the table '{question.Table}' {why}.");
    }

    protected override object RequestOf(IReadOnlyDictionary<Guid, OwnerQuestion> asked) => new OwnerAnswersRequest
    {
        Questions = [.. asked.Select(question => new OwnerAnswersQuestion
        {
            Id = question.Key,
            Table = question.Value.Table,
            Parents = [.. question.Value.Parents.Select(parent => new OwnerAnswersQuestionParent { Column = parent.Column, Id = parent.Id })],
            PairTypeId = question.Value.PairTypeId,
            PairRecordId = question.Value.PairRecordId,
            ActingUserId = question.Value.ActingUserId,
        })],
    };

    protected override IReadOnlyDictionary<Guid, OwnerAnswer> Read(
        OwnerAnswersResponse? response, IReadOnlyDictionary<Guid, OwnerQuestion> asked, OwnerAnswerUse use) =>
        OwnerAnswersContract.Read(response, asked.Keys, use);

    protected override bool IsUndecided(OwnerAnswer answer) => answer.State == OwnerAnswerState.Undecided;
}
