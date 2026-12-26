using System.Net.Http.Headers;
using System.Text.Json;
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
/// Asks the BFF's owner-answers route who owns the rows of a batch, with the job identity's token. The owner rule is the BFF's; the
/// response is read by <see cref="OwnerAnswersContract"/> only, and there is never a default owner.
/// </summary>
/// <remarks>
/// A call that is throttled (429), fails on the server (5xx), times out or loses its connection is tried again, a few times, after the
/// wait the BFF names: the route only reads. After that, and on any other failure or an unreadable body, its questions are
/// <see cref="OwnerAnswer.Undecided"/>. Cancellation propagates. The settings are read when it is first used, so a stage that asks nothing needs none.
/// </remarks>
public sealed class OwnerAnswersClient(
    IHttpClientFactory http, TokenCredential credential, IOptions<OnboardingBffOptions> options, TimeProvider time,
    ILogger<OwnerAnswersClient> logger)
{
    internal const string HttpClientName = "onboarding-owner-answers";

    /// <summary>The most tries of one call.</summary>
    internal const int MaxAttempts = 4;

    /// <summary>A longer wait than this is not waited out: the questions stay undecided.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(5);

    /// <summary>The answer to each distinct question, for <paramref name="use"/>.</summary>
    /// <exception cref="InvalidOperationException">A setting is missing.</exception>
    /// <exception cref="ArgumentException">A question the route would refuse; nothing has been asked.</exception>
    public async Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>> AskAsync(
        Guid batchId, IReadOnlyCollection<OwnerQuestion> questions, OwnerAnswerUse use, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(questions);
        var (address, scope) = Settings(batchId);
        var distinct = questions.Distinct().ToList();
        distinct.ForEach(Check); // all of them, before the first call

        var answers = new Dictionary<OwnerQuestion, OwnerAnswer>();
        foreach (var chunk in distinct.Chunk(OwnerAnswersContract.MaxQuestions))
        {
            var asked = chunk.ToDictionary(_ => Guid.NewGuid());
            var response = await CallAsync(address, scope, Body(asked), ct).ConfigureAwait(false);
            foreach (var (id, answer) in OwnerAnswersContract.Read(response, asked.Keys, use))
            {
                answers[asked[id]] = answer;
            }
        }

        logger.LogInformation("Owner answers: {Asked} question(s), {Undecided} undecided.",
            answers.Count, answers.Values.Count(answer => answer.State == OwnerAnswerState.Undecided));
        return answers;
    }

    private (Uri Address, string Scope) Settings(Guid batchId)
    {
        var settings = options.Value;
        if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"{OnboardingBffOptions.SectionName}:BaseUrl is required and must be an absolute https URL.");
        }

        return string.IsNullOrWhiteSpace(settings.Scope)
            ? throw new InvalidOperationException($"{OnboardingBffOptions.SectionName}:Scope is required.")
            : (new Uri($"{url.AbsoluteUri.TrimEnd('/')}/api/onboarding/batches/{batchId:D}/owner-answers"), settings.Scope);
    }

    /// <summary>The route refuses a whole call for one question it does not know, so each is held to the lists its reader uses.</summary>
    private static void Check(OwnerQuestion question)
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

    private static byte[] Body(Dictionary<Guid, OwnerQuestion> asked) => JsonSerializer.SerializeToUtf8Bytes(new OwnerAnswersRequest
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
    });

    /// <summary>The response, or null when the call gave none that can be read.</summary>
    private async Task<OwnerAnswersResponse?> CallAsync(Uri address, string scope, byte[] body, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            string failure;
            TimeSpan? named = null;
            try
            {
                var token = await credential.GetTokenAsync(new TokenRequestContext([scope]), ct).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(body) };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
                using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    using var content = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    return await JsonSerializer.DeserializeAsync<OwnerAnswersResponse>(content, JsonSerializerOptions.Web, ct)
                        .ConfigureAwait(false);
                }

                var status = (int)response.StatusCode;
                if (status != 429 && status < 500)
                {
                    logger.LogWarning("Owner answers: the call failed ({Failure}).", status);
                    return null;
                }

                failure = $"{status}";
                named = response.Headers.RetryAfter is { } after ? after.Delta ?? after.Date - time.GetUtcNow() : null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failure = "timeout";
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null)
            {
                ct.ThrowIfCancellationRequested();
                failure = nameof(HttpRequestException); // the connection gave no response
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                logger.LogWarning("Owner answers: the call failed ({Failure}).", ex.GetType().Name);
                return null;
            }

            var wait = named is { } stated
                ? (stated > TimeSpan.Zero ? stated : TimeSpan.Zero)
                : TimeSpan.FromSeconds(1 << (attempt - 1));
            if (attempt >= MaxAttempts || wait > MaxWait)
            {
                logger.LogWarning("Owner answers: the call failed ({Failure}) after {Attempts} attempt(s).", failure, attempt);
                return null;
            }

            await Task.Delay(wait, time, ct).ConfigureAwait(false);
        }
    }
}
