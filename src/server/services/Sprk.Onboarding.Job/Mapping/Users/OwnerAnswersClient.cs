using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;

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
