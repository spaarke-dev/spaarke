using System.Net;
using System.Text.Json;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Tests.Mapping.Users;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Both answer routes of the BFF in memory, as one address space: a call goes to the route it names.</summary>
internal sealed class AnswersRoutes : HttpMessageHandler, IHttpClientFactory
{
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
            [.. request.Questions.Select(question => Team is null
                ? new OwnerAnswerItem(question.Id, OwnerAnswersContract.RefusedState, null, "sample.no_owner", [])
                : new OwnerAnswerItem(question.Id, OwnerAnswersContract.OwnedByFallbackState, Team.Id, null, [], OwnerAnswersContract.NoOwnerSourceReason))],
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
