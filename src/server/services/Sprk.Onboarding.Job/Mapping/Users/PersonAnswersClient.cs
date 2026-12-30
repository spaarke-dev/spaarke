using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>A person the users map names: a user by user principal name, or a contact by its stored source key. Or a pair of the batch.</summary>
public readonly record struct PersonQuestion
{
    private PersonQuestion(string? upn, string? sourceKey, MatchQuestion? pair = null) => (Upn, SourceKey, Pair) = (upn, sourceKey, pair);

    /// <summary>The user principal name, or null.</summary>
    public string? Upn { get; }

    /// <summary>The contact's stored source key, or null.</summary>
    public string? SourceKey { get; }

    /// <summary>The pair, or null.</summary>
    public MatchQuestion? Pair { get; }

    /// <summary>Who the user of this user principal name is.</summary>
    public static PersonQuestion User(string upn) => new(upn, null);

    /// <summary>Who the contact of this source key is, in the batch's source system.</summary>
    public static PersonQuestion Contact(string sourceKey) => new(null, sourceKey);

    /// <summary>Whether a person confirmed the pair. Such questions are asked in a call of their own, as an older BFF refuses the whole call.</summary>
    public static PersonQuestion Match(MatchQuestion pair) => new(null, null, pair);

    /// <summary>The kind only: what the question names may be a person's name.</summary>
    public override string ToString() => Pair is not null ? "about a pair" : Upn is null ? "by source key" : "by user name";
}

/// <summary>
/// Asks the BFF's person-answers route who the people of a users map are. The rules are the BFF's; the response is read by
/// <see cref="PersonAnswersContract"/> only, and a question without an answer is <see cref="PersonAnswer.Undecided"/>.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): Existing: <see cref="OwnerAnswersClient"/>, whose HTTP part this shares. Extension: its
/// questions are about rows. Cost of doing nothing: the job has no way to tell a user, which it may not read.</remarks>
public sealed class PersonAnswersClient(
    IHttpClientFactory http, TokenCredential credential, IOptions<OnboardingBffOptions> options, TimeProvider time,
    ILogger<PersonAnswersClient> logger)
    : BatchAnswersClient<PersonQuestion, PersonAnswersResponse, PersonAnswer>(http, credential, options, time, logger)
{
    protected override string Answers => "Person answers";

    protected override string Route => "person-answers";

    protected override int MaxQuestions => PersonAnswersContract.MaxEntries;

    protected override void Check(PersonQuestion question)
    {
        if (PersonAnswersContract.InvalidMember(EntryOf(Guid.NewGuid(), question)) is { } member)
        {
            throw new ArgumentException($"A question about a person has a '{member}' that cannot be asked about.");
        }
    }

    protected override object RequestOf(IReadOnlyDictionary<Guid, PersonQuestion> asked) =>
        new PersonAnswersRequest { Entries = EntriesOf(asked) };

    protected override IReadOnlyDictionary<Guid, PersonAnswer> Read(
        PersonAnswersResponse? response, IReadOnlyDictionary<Guid, PersonQuestion> asked, OwnerAnswerUse use) =>
        PersonAnswersContract.Read(response, EntriesOf(asked), use);

    protected override bool IsUndecided(PersonAnswer answer) => answer.State == PersonAnswerState.Undecided;

    private static List<PersonAnswersEntry> EntriesOf(IReadOnlyDictionary<Guid, PersonQuestion> asked) =>
        [.. asked.Select(question => EntryOf(question.Key, question.Value))];

    private static PersonAnswersEntry EntryOf(Guid id, PersonQuestion question) =>
        new() { Id = id, Upn = question.Upn, SourceKey = question.SourceKey, Match = question.Pair };
}
