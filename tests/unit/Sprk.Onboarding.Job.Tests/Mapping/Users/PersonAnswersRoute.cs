using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping.Users;
using Sprk.Onboarding.Job.Tests.Sources;
using Sprk.Onboarding.Job.Tests.Staging;

namespace Sprk.Onboarding.Job.Tests.Mapping.Users;

/// <summary>
/// The person-answers route in memory. It answers what a test says of a name or key, and of any other what the BFF says of one it does
/// not find; the answers come in the reverse of the order asked.
/// </summary>
internal sealed class PersonAnswersRoute : HttpMessageHandler, IHttpClientFactory
{
    private readonly Dictionary<string, PersonAnswerItem> _known = new(StringComparer.OrdinalIgnoreCase);

    public List<(string Address, string? Authorization, PersonAnswersRequest Request)> Calls { get; } = [];

    public Queue<HttpStatusCode> Failures { get; } = [];

    public string BatchStatus { get; set; } = OwnerAnswersContract.LoadingStatus;

    public PersonAnswersClient Client(TestLogs logs) => new(
        this, new FakeCredential(), Options.Create(new OnboardingBffOptions { BaseUrl = "https://bff.example.test", Scope = "api://sample/.default" }),
        new InstantTime(), logs.For<PersonAnswersClient>());

    /// <summary>The name or key is one person; the user id is null for a key.</summary>
    public void Resolved(string named, Guid contact, Guid? user = null, bool? removed = null) =>
        _known[named] = new PersonAnswerItem(Guid.Empty, PersonAnswersContract.ResolvedState, contact, user, ExternalAccessRemoved: removed);

    public void Refused(string named, string code, Guid? user = null) =>
        _known[named] = new PersonAnswerItem(Guid.Empty, PersonAnswersContract.RefusedState, UserId: user, Code: code);

    public void Undecided(string named, string? cause = null) =>
        _known[named] = new PersonAnswerItem(Guid.Empty, PersonAnswersContract.UndecidedState, Cause: cause);

    /// <summary>Whether a person confirmed a pair; null is the answer "not decided".</summary>
    public Func<MatchQuestion, bool?> Confirmed { get; set; } = _ => false;

    /// <summary>The pairs that were asked about, in all calls.</summary>
    public IEnumerable<MatchQuestion> Pairs => Calls.SelectMany(call => call.Request.Entries).Select(entry => entry.Match).OfType<MatchQuestion>();

    private PersonAnswerItem AnswerTo(PersonAnswersEntry entry) => entry.Match is not { } pair
        ? _known.GetValueOrDefault(entry.Upn ?? entry.SourceKey!) ?? new PersonAnswerItem(
            Guid.Empty, PersonAnswersContract.RefusedState,
            Code: entry.Upn is null ? PersonAnswersContract.ContactNotFound : PersonAnswersContract.UserNotUsable)
        : Confirmed(pair) is { } confirmed ? new PersonAnswerItem(Guid.Empty, PersonAnswersContract.ResolvedState, MatchConfirmed: confirmed)
        : new PersonAnswerItem(Guid.Empty, PersonAnswersContract.UndecidedState);

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var request = JsonSerializer.Deserialize<PersonAnswersRequest>(await message.Content!.ReadAsByteArrayAsync(cancellationToken))!;
        Calls.Add((message.RequestUri!.AbsoluteUri, message.Headers.Authorization?.ToString(), request));
        if (Failures.TryDequeue(out var status))
        {
            return new HttpResponseMessage(status);
        }

        var response = new PersonAnswersResponse(BatchStatus, [.. request.Entries.Reverse().Select(entry => AnswerTo(entry) with { Id = entry.Id })]);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(response, JsonSerializerOptions.Web)),
        };
    }

    /// <summary>A clock whose waits end at once.</summary>
    private sealed class InstantTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
