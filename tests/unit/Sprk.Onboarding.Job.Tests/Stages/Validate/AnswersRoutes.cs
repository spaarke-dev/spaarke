using System.Net;
using System.Text.Json;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Tests.Mapping.Users;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Both answer routes of the BFF in memory, as one address space: a call goes to the route it names.</summary>
internal sealed class AnswersRoutes : HttpMessageHandler, IHttpClientFactory
{
    public static readonly Guid OwnTeam = Guid.Parse("03400000-0000-4000-8000-0000000000a2");

    private readonly HttpMessageInvoker _people;

    public AnswersRoutes()
    {
        People = new PersonAnswersRoute { BatchStatus = OwnerAnswersContract.StagedStatus };
        _people = new HttpMessageInvoker(People);
    }

    public PersonAnswersRoute People { get; }

    public List<OwnerAnswersRequest> OwnerCalls { get; } = [];

    public OwnerAnswersFallbackTeam? Team { get; set; }

    /// <summary>What the owner route says instead of its own answer; null is no response.</summary>
    public Func<OwnerAnswersResponse, OwnerAnswersResponse?> Owners { get; set; } = response => response;

    /// <summary>What the owner route says of one question, instead of its own answer; null leaves the question without an answer.</summary>
    public Func<OwnerAnswersQuestion, OwnerAnswerItem?>? Answer { get; set; }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        if (!message.RequestUri!.AbsolutePath.EndsWith("/owner-answers", StringComparison.Ordinal))
        {
            return await _people.SendAsync(message, cancellationToken);
        }

        var request = JsonSerializer.Deserialize<OwnerAnswersRequest>(await message.Content!.ReadAsByteArrayAsync(cancellationToken))!;
        OwnerCalls.Add(request);
        var response = Owners(new OwnerAnswersResponse(
            OwnerAnswersContract.StagedStatus,
            Answer is not null ? [.. request.Questions.Select(Answer).OfType<OwnerAnswerItem>()] : [.. request.Questions.Select(question => Team is not null
                ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedByFallbackState, Team.Id, null, [], OwnerAnswersContract.NoOwnerSourceReason)
                : question.Table == ValidateSample.People // a person's row belongs to the customer's own team
                    ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedState, OwnTeam, null, [])
                    : new OwnerAnswerItem(question.Id, OwnerAnswersContract.RefusedState, null, "sample.no_owner", []))],
            request.Questions.Select(question => question.Table).Distinct().ToDictionary(
                table => table, table => (IReadOnlyList<string>)["sprk_sampleperson", "sprk_assignedattorney1"]),
            Team));
        return response is null
            ? new HttpResponseMessage(HttpStatusCode.Forbidden)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(response, JsonSerializerOptions.Web)),
            };
    }
}
