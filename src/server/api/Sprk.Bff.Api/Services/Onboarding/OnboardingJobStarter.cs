using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Azure.Core;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse.Onboarding;

namespace Sprk.Bff.Api.Services.Onboarding;

/// <summary>How a start of the onboarding job ended (<see cref="OnboardingJobStarter.StartAsync"/>).</summary>
public enum OnboardingJobStartOutcome
{
    /// <summary>Azure started it, and its execution was named or found.</summary>
    Started,

    /// <summary>Azure accepted the start, but the execution was not found yet. Nothing is started again.</summary>
    Unconfirmed,

    /// <summary>No start was sent, Azure did not accept it, or its answer does not say. After a time-out or a server error an execution can
    /// still exist: the caller closes the run, and the job adopts no closed run.</summary>
    Failed,
}

/// <summary>The end of one start.</summary>
/// <param name="Outcome">How it ended.</param>
/// <param name="ExecutionName">The execution's name, when Azure gave one in the expected form.</param>
/// <param name="Reason">For the log only: a fixed word that says why it failed. Never Azure's text.</param>
public sealed record OnboardingJobStart(OnboardingJobStartOutcome Outcome, string? ExecutionName = null, string? Reason = null);

/// <summary>What Azure says about the execution of one run (<see cref="OnboardingJobStarter.ReadExecutionAsync"/>).</summary>
public enum OnboardingJobExecutionState
{
    /// <summary>Azure could not be read to the end, or an answer was not clear. It counts as still running.</summary>
    Unknown,

    /// <summary>Its execution is there and has not ended.</summary>
    Running,

    /// <summary>Its execution is there and has ended.</summary>
    Ended,

    /// <summary>The list was read to its end, every entry was clear, and none is this run's.</summary>
    NotFound,
}

/// <summary>The execution of one run.</summary>
/// <param name="State">What is known about it.</param>
/// <param name="ExecutionName">Its name, when it was found and has the expected form.</param>
/// <param name="ReplicaTimeout">The job's current time-out for one execution; set for <see cref="OnboardingJobExecutionState.NotFound"/> only,
/// where the caller needs it to judge how old the run must be.</param>
public sealed record OnboardingJobExecution(
    OnboardingJobExecutionState State, string? ExecutionName = null, TimeSpan? ReplicaTimeout = null);

/// <summary>
/// Starts the onboarding Container Apps job for one recorded run, and finds the execution of a run (spaarke-data-onboarding-r1 task 042,
/// <c>notes/042-stage-start.md</c> section 4). App-only, with the BFF's managed identity (ADR-028). It decides nothing about the batch or the
/// run: its caller has authorized the person and committed both before it asks.
/// </summary>
/// <remarks>
/// <para><b>One job, three calls</b>: read the job, start it, list its executions, the three actions of task 047's role. The target is
/// <see cref="OnboardingAdminOptions.JobResourceId"/> and nothing else. A next page is followed only on the same host and for the same job,
/// and the client follows no redirect.</para>
/// <para><b>What is started.</b> The job's own container, read directly before each start, with only its arguments replaced: the stage, the
/// batch id and the run id. Nothing starts when the job holds something that a start body cannot carry.</para>
/// <para><b>One start.</b> There is no second start call. Once it is sent, the caller's cancellation no longer ends the wait, so every start
/// that was sent has an outcome.</para>
/// <para><b>Silence.</b> The template, the start body and Azure's texts are neither logged nor returned.</para>
/// <para>Component justification (CLAUDE.md §11): Existing: <c>AzureAlertReader</c> reads alerts of a resource group over the same host.
/// Extension: it reads another service with another answer; the shape is copied, not the code. Cost of doing nothing: nobody can start a
/// stage in a way that records who started it.</para>
/// </remarks>
public sealed partial class OnboardingJobStarter
{
    /// <summary>The named <see cref="HttpClient"/>.</summary>
    public const string HttpClientName = "OnboardingJob";

    /// <summary>The version the job itself is deployed with (<c>onboarding-job.bicep</c>). The start body below is this version's.</summary>
    internal const string ApiVersion = "2025-01-01";

    /// <summary>The most pages of one read of the executions.</summary>
    internal const int MaxPages = 20;

    /// <summary>How often the execution of an accepted start is looked for.</summary>
    internal const int LookUps = 4;

    /// <summary>The time the start call has.</summary>
    internal static readonly TimeSpan StartTimeLimit = TimeSpan.FromSeconds(60);

    /// <summary>The time one read has, with its token and all its pages.</summary>
    internal static readonly TimeSpan ReadTimeLimit = TimeSpan.FromSeconds(30);

    /// <summary>The wait before each look for the execution of an accepted start.</summary>
    internal static readonly TimeSpan LookUpInterval = TimeSpan.FromSeconds(3);

    private const string Host = "management.azure.com";
    private const string TokenScope = "https://management.azure.com/.default";
    private const string StageOption = "--stage";
    private const string BatchOption = "--batch";
    private const string RunOption = "--correlation-id";

    /// <summary>The members of a container that a start body has, without the arguments (Microsoft Learn, Jobs - Start, JobExecutionContainer).</summary>
    private static readonly HashSet<string> CarriedMembers = new(StringComparer.Ordinal) { "name", "image", "command", "env", "resources" };

    private static readonly HashSet<string> EndedStates = new(StringComparer.OrdinalIgnoreCase) { "Succeeded", "Failed", "Stopped" };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TokenCredential _credential;
    private readonly TimeProvider _time;
    private readonly ILogger<OnboardingJobStarter> _logger;
    private readonly string? _job;

    public OnboardingJobStarter(
        IHttpClientFactory httpClientFactory,
        TokenCredential credential,
        IOptions<OnboardingAdminOptions> options,
        TimeProvider time,
        ILogger<OnboardingJobStarter> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _httpClientFactory = httpClientFactory;
        _credential = credential;
        _time = time;
        _logger = logger;
        _job = options.Value.IsJobConfigured ? options.Value.JobResourceId!.Trim() : null;
    }

    /// <summary>False: this environment has no onboarding job, and neither method may be called.</summary>
    public bool IsConfigured => _job is not null;

    /// <summary>Starts one execution for one recorded run. It throws only before anything was sent: for arguments that no start may have,
    /// without a configured job, and when <paramref name="ct"/> is cancelled.</summary>
    /// <param name="stage">One of <see cref="ImportBatchStageStarts.Stages"/>.</param>
    /// <param name="batchId">The batch.</param>
    /// <param name="runId">The Queued run the job will adopt.</param>
    /// <param name="ct">Ends the reads before the start. It does not end the start.</param>
    public async Task<OnboardingJobStart> StartAsync(string stage, Guid batchId, Guid runId, CancellationToken ct)
    {
        if (!ImportBatchStageStarts.Stages.Contains(stage, StringComparer.Ordinal))
        {
            throw new ArgumentException("The stage is not one that a person starts.", nameof(stage));
        }

        ArgumentOutOfRangeException.ThrowIfEqual(batchId, Guid.Empty);
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        var job = JobPath();

        string? body;
        string? obstacle;
        string token;
        try
        {
            using var limit = new CancellationTokenSource(ReadTimeLimit, _time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
            token = await TokenAsync(stop.Token).ConfigureAwait(false);
            using var answer = await GetAsync(Address(job), token, stop.Token).ConfigureAwait(false);
            body = StartBody(answer.RootElement, stage, batchId, runId, out obstacle);
        }
        catch (Exception ex)
        {
            // A cancelled caller gets the cancellation, never the fault's own text.
            ct.ThrowIfCancellationRequested();
            return Failed("job-not-read", ex);
        }

        if (body is null)
        {
            return Failed(obstacle!, null);
        }

        ct.ThrowIfCancellationRequested();
        string? execution;
        try
        {
            using var limit = new CancellationTokenSource(StartTimeLimit, _time);
            using var request = new HttpRequestMessage(HttpMethod.Post, Address(job + "/start"))
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Failed("start-refused", null, response.StatusCode);
            }

            execution = response.StatusCode == HttpStatusCode.OK
                ? await NameInAsync(response.Content, limit.Token).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex)
        {
            return Failed("start-not-answered", ex);
        }

        return execution is null
            ? await LookUpAsync(job, stage, batchId, runId).ConfigureAwait(false)
            : new OnboardingJobStart(OnboardingJobStartOutcome.Started, execution);

        OnboardingJobStart Failed(string reason, Exception? ex, HttpStatusCode? status = null)
        {
            // The exception's type only: its text can hold what Azure wrote.
            _logger.LogWarning(
                "The onboarding job was not started: {Reason}, status {Status}, {Fault}. Batch {BatchId}, run {RunId}, stage {Stage}",
                reason, (int?)status, ex?.GetType().Name, batchId, runId, stage);
            return new OnboardingJobStart(OnboardingJobStartOutcome.Failed, Reason: reason);
        }
    }

    /// <summary>Accepted without a name: looks for the execution by its run id, never by "the newest". All looks together have the time of one read.</summary>
    private async Task<OnboardingJobStart> LookUpAsync(string job, string stage, Guid batchId, Guid runId)
    {
        using var limit = new CancellationTokenSource(ReadTimeLimit, _time);
        try
        {
            for (var look = 0; look < LookUps; look++)
            {
                await Task.Delay(LookUpInterval, _time, limit.Token).ConfigureAwait(false);
                var found = await FindAsync(job, runId, limit.Token).ConfigureAwait(false);
                if (found.State is OnboardingJobExecutionState.Running or OnboardingJobExecutionState.Ended)
                {
                    return new OnboardingJobStart(OnboardingJobStartOutcome.Started, found.ExecutionName);
                }
            }
        }
        catch (Exception)
        {
            // The time is over. Whatever happens here, the start was accepted: it stays not confirmed.
        }

        _logger.LogWarning(
            "Azure accepted a start of the onboarding job, but its execution was not found. Batch {BatchId}, run {RunId}, stage {Stage}",
            batchId, runId, stage);
        return new OnboardingJobStart(OnboardingJobStartOutcome.Unconfirmed);
    }

    /// <summary>What Azure says about the execution of one run. A fault is <see cref="OnboardingJobExecutionState.Unknown"/>, never "not found".</summary>
    /// <param name="runId">The run.</param>
    /// <param name="ct">Cancels the read; only then it throws.</param>
    public async Task<OnboardingJobExecution> ReadExecutionAsync(Guid runId, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(runId, Guid.Empty);
        var job = JobPath();
        var found = await FindAsync(job, runId, ct).ConfigureAwait(false);
        if (found.State != OnboardingJobExecutionState.NotFound)
        {
            return found;
        }

        try
        {
            using var limit = new CancellationTokenSource(ReadTimeLimit, _time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
            var token = await TokenAsync(stop.Token).ConfigureAwait(false);
            using var answer = await GetAsync(Address(job), token, stop.Token).ConfigureAwait(false);
            var seconds = answer.RootElement.GetProperty("properties").GetProperty("configuration").GetProperty("replicaTimeout").GetInt32();
            return seconds > 0
                ? found with { ReplicaTimeout = TimeSpan.FromSeconds(seconds) }
                : new OnboardingJobExecution(OnboardingJobExecutionState.Unknown);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            return NotRead(runId, ex);
        }
    }

    /// <summary>Reads the whole list and looks for the run. Every entry has to be clear: one that is not could be this run's.</summary>
    private async Task<OnboardingJobExecution> FindAsync(string job, Guid runId, CancellationToken ct)
    {
        try
        {
            using var limit = new CancellationTokenSource(ReadTimeLimit, _time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
            var token = await TokenAsync(stop.Token).ConfigureAwait(false);

            var mine = new List<(bool Ended, string? Name)>();
            Uri? next = Address(job + "/executions");
            for (var page = 1; next is not null; page++)
            {
                if (page > MaxPages)
                {
                    throw new InvalidOperationException("The list of executions has too many pages: the read is not complete.");
                }

                using var answer = await GetAsync(next, token, stop.Token).ConfigureAwait(false);

                // A missing or differently typed member throws, so an answer in another form is never read as "no execution".
                foreach (var execution in answer.RootElement.GetProperty("value").EnumerateArray())
                {
                    var properties = execution.GetProperty("properties");
                    if (IsOf(properties, runId))
                    {
                        mine.Add((EndedStates.Contains(properties.GetProperty("status").GetString() ?? string.Empty), Name(execution)));
                    }
                }

                next = NextPage(answer.RootElement, job);
            }

            return mine.Count == 0
                ? new OnboardingJobExecution(OnboardingJobExecutionState.NotFound)
                : new OnboardingJobExecution(
                    mine.TrueForAll(m => m.Ended) ? OnboardingJobExecutionState.Ended : OnboardingJobExecutionState.Running,
                    mine.Find(m => m.Name is not null).Name);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            return NotRead(runId, ex);
        }
    }

    private OnboardingJobExecution NotRead(Guid runId, Exception ex)
    {
        _logger.LogWarning("The executions of the onboarding job could not be read for run {RunId}: {Fault}", runId, ex.GetType().Name);
        return new OnboardingJobExecution(OnboardingJobExecutionState.Unknown);
    }

    /// <summary>
    /// The one place that builds a start body: the job's container as it is, with other arguments. Null when the job holds something the body
    /// cannot carry, because leaving that out would start something else than the job; <paramref name="obstacle"/> then says where, in a fixed
    /// word for the log.
    /// </summary>
    internal static string? StartBody(JsonElement job, string stage, Guid batchId, Guid runId, out string? obstacle)
    {
        obstacle = "job-not-startable-template";
        var template = job.GetProperty("properties").GetProperty("template");
        if (template.EnumerateObject().Any(member => member.Name != "containers" && !IsEmpty(member.Value)))
        {
            return null; // an init container, a volume, or a part this version does not know
        }

        obstacle = "job-not-startable-containers";
        var containers = template.GetProperty("containers");
        if (containers.GetArrayLength() != 1)
        {
            return null;
        }

        var container = new JsonObject();
        foreach (var member in containers[0].EnumerateObject())
        {
            if (member.Name == "args" || IsEmpty(member.Value))
            {
                continue;
            }

            if (!CarriedMembers.Contains(member.Name))
            {
                return null;
            }

            container[member.Name] = JsonNode.Parse(member.Value.GetRawText());
        }

        if (!container.ContainsKey("name") || !container.ContainsKey("image"))
        {
            return null;
        }

        obstacle = null;
        container["args"] = new JsonArray(
            StageOption, stage, BatchOption, batchId.ToString("D"), RunOption, runId.ToString("D"));
        return new JsonObject { ["containers"] = new JsonArray(container) }.ToJsonString();
    }

    /// <summary>Whether the execution is this run's: one of its containers has the run id as the value of <c>--correlation-id</c>. An
    /// execution without arguments is nobody's; one that holds the run id in another way is not clear and throws.</summary>
    private static bool IsOf(JsonElement properties, Guid runId)
    {
        foreach (var container in properties.GetProperty("template").GetProperty("containers").EnumerateArray())
        {
            if (!container.TryGetProperty("args", out var member) || member.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            var args = member.EnumerateArray().Select(arg => arg.GetString() ?? throw new InvalidOperationException("An argument is null.")).ToList();
            var at = args.IndexOf(RunOption);
            if (at >= 0 && at + 1 < args.Count && Guid.TryParse(args[at + 1], out var named) && named == runId)
            {
                return true;
            }

            if (args.Exists(arg => arg.Replace("-", "", StringComparison.Ordinal).Contains(runId.ToString("N"), StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("An execution names the run in another way than a start does.");
            }
        }

        return false;
    }

    private static bool IsEmpty(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => true,
        JsonValueKind.String => value.GetString()!.Length == 0,
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };

    /// <summary>The execution's name from the answer to a start, or null when it cannot be read: the start was accepted all the same.</summary>
    private static async Task<string?> NameInAsync(HttpContent answer, CancellationToken ct)
    {
        try
        {
            await using var body = await answer.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var parsed = await JsonDocument.ParseAsync(body, cancellationToken: ct).ConfigureAwait(false);
            return Name(parsed.RootElement);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The name, only in the form Azure gives an execution: it goes into the log and to the caller.</summary>
    private static string? Name(JsonElement execution) =>
        execution.ValueKind == JsonValueKind.Object
        && execution.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
        && ExecutionName().IsMatch(name.GetString()!)
            ? name.GetString()
            : null;

    /// <summary>The next page, or null after the last one. A link that leads to anything but this job's executions throws.</summary>
    private static Uri? NextPage(JsonElement answer, string job)
    {
        if (!answer.TryGetProperty("nextLink", out var link) || link.GetString() is not { Length: > 0 } text)
        {
            return null;
        }

        var own = Address(job + "/executions");
        return Uri.TryCreate(text, UriKind.Absolute, out var next)
            && next.Scheme == Uri.UriSchemeHttps
            && string.Equals(next.Host, Host, StringComparison.OrdinalIgnoreCase)
            && next.IsDefaultPort
            && next.UserInfo.Length == 0
            && string.Equals(next.AbsolutePath, own.AbsolutePath, StringComparison.OrdinalIgnoreCase)
                ? next
                : throw new InvalidOperationException("Azure gave a next page that is not this job's; it was not followed.");
    }

    private async Task<JsonDocument> GetAsync(Uri address, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException($"Azure answered {(int)response.StatusCode}.", null, response.StatusCode);
        }

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(body, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task<string> TokenAsync(CancellationToken ct) =>
        (await _credential.GetTokenAsync(new TokenRequestContext([TokenScope]), ct).ConfigureAwait(false)).Token;

    private string JobPath() =>
        _job ?? throw new InvalidOperationException($"{OnboardingAdminOptions.SectionName}:{nameof(OnboardingAdminOptions.JobResourceId)} is not set.");

    private static Uri Address(string path) => new($"https://{Host}{path}?api-version={ApiVersion}");

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExecutionName();
}
