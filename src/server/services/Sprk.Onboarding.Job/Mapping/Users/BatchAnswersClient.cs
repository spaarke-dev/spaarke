using System.Net.Http.Headers;
using System.Text.Json;
using Azure.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Onboarding.Job.Mapping.Users;

/// <summary>
/// Asks one of the BFF's answer routes of a batch, with the job identity's token: the address, the chunks, the tries and the reading.
/// A client adds its route, its questions and the shared contract that reads the response.
/// </summary>
/// <remarks>
/// A call that is throttled (429), fails on the server (5xx), times out or loses its connection is tried again, a few times, after the
/// wait the BFF names: the routes only read. After that, and on any other failure or an unreadable body, there is no response, and the
/// contract reads its questions as undecided. Cancellation propagates. The settings are read when it is first used, so a stage that asks
/// nothing needs none. Logs hold counts and failures only.
/// </remarks>
/// <typeparam name="TQuestion">One question, equal to another that asks the same.</typeparam>
/// <typeparam name="TResponse">The route's response.</typeparam>
/// <typeparam name="TAnswer">One answer as the contract reads it.</typeparam>
public abstract class BatchAnswersClient<TQuestion, TResponse, TAnswer>(
    IHttpClientFactory http, TokenCredential credential, IOptions<OnboardingBffOptions> options, TimeProvider time, ILogger logger)
    where TQuestion : notnull
    where TResponse : class
{
    internal const string HttpClientName = "onboarding-owner-answers";

    /// <summary>The most tries of one call.</summary>
    internal const int MaxAttempts = 4;

    /// <summary>A longer wait than this is not waited out: the questions stay undecided.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(5);

    /// <summary>What the route answers, for the log.</summary>
    protected abstract string Answers { get; }

    /// <summary>The last part of the route's path.</summary>
    protected abstract string Route { get; }

    /// <summary>The most questions of one call.</summary>
    protected abstract int MaxQuestions { get; }

    /// <summary>Throws <see cref="ArgumentException"/> for a question the route would refuse, and the whole call with it.</summary>
    protected abstract void Check(TQuestion question);

    /// <summary>The request that asks <paramref name="asked"/>.</summary>
    protected abstract object RequestOf(IReadOnlyDictionary<Guid, TQuestion> asked);

    /// <summary>The answer to every id of <paramref name="asked"/>, as the shared contract reads the response.</summary>
    protected abstract IReadOnlyDictionary<Guid, TAnswer> Read(
        TResponse? response, IReadOnlyDictionary<Guid, TQuestion> asked, OwnerAnswerUse use);

    /// <summary>Whether the answer decides nothing.</summary>
    protected abstract bool IsUndecided(TAnswer answer);

    /// <summary>The answer to each distinct question, for <paramref name="use"/>.</summary>
    /// <exception cref="InvalidOperationException">A setting is missing.</exception>
    /// <exception cref="ArgumentException">A question the route would refuse; nothing has been asked.</exception>
    public Task<IReadOnlyDictionary<TQuestion, TAnswer>> AskAsync(
        Guid batchId, IReadOnlyCollection<TQuestion> questions, OwnerAnswerUse use, CancellationToken ct) =>
        AskAsync(batchId, questions, use, each: null, ct);

    /// <summary>As the other one, and hands each call's response to <paramref name="each"/> with what it asked; null when a call gave none.</summary>
    protected async Task<IReadOnlyDictionary<TQuestion, TAnswer>> AskAsync(
        Guid batchId, IReadOnlyCollection<TQuestion> questions, OwnerAnswerUse use, Action<TResponse?, IReadOnlyCollection<TQuestion>>? each, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(questions);
        var (address, scope) = Settings(batchId);
        var distinct = questions.Distinct().ToList();
        distinct.ForEach(Check); // all of them, before the first call

        var answers = new Dictionary<TQuestion, TAnswer>();
        foreach (var chunk in distinct.Chunk(MaxQuestions))
        {
            var asked = chunk.ToDictionary(_ => Guid.NewGuid());
            var response = await CallAsync(address, scope, JsonSerializer.SerializeToUtf8Bytes(RequestOf(asked)), ct).ConfigureAwait(false);
            each?.Invoke(response, asked.Values);
            foreach (var (id, answer) in Read(response, asked, use))
            {
                answers[asked[id]] = answer;
            }
        }

        logger.LogInformation(
            "{Answers}: {Asked} question(s), {Undecided} undecided.", Answers, answers.Count, answers.Values.Count(IsUndecided));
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
            : (new Uri($"{url.AbsoluteUri.TrimEnd('/')}/api/onboarding/batches/{batchId:D}/{Route}"), settings.Scope);
    }

    /// <summary>The response, or null when the call gave none that can be read.</summary>
    private async Task<TResponse?> CallAsync(Uri address, string scope, byte[] body, CancellationToken ct)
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
                    return await JsonSerializer.DeserializeAsync<TResponse>(content, JsonSerializerOptions.Web, ct)
                        .ConfigureAwait(false);
                }

                var status = (int)response.StatusCode;
                if (status != 429 && status < 500)
                {
                    logger.LogWarning("{Answers}: the call failed ({Failure}).", Answers, status);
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
                logger.LogWarning("{Answers}: the call failed ({Failure}).", Answers, ex.GetType().Name);
                return null;
            }

            var wait = named is { } stated
                ? (stated > TimeSpan.Zero ? stated : TimeSpan.Zero)
                : TimeSpan.FromSeconds(1 << (attempt - 1));
            if (attempt >= MaxAttempts || wait > MaxWait)
            {
                logger.LogWarning("{Answers}: the call failed ({Failure}) after {Attempts} attempt(s).", Answers, failure, attempt);
                return null;
            }

            await Task.Delay(wait, time, ct).ConfigureAwait(false);
        }
    }
}
