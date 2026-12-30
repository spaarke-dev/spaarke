using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure.Messaging.ServiceBus;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Auth;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Jobs;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>The external system a counted call reached.</summary>
internal enum CallBoundary
{
    /// <summary>Dataverse: the SDK interfaces, the caller's Web API client and the caller-access probe's wire.</summary>
    Dataverse,

    /// <summary>Microsoft Graph, at the HTTP handler a <c>GraphServiceClient</c> sends through (<see cref="RouteCallProfile.GraphWire"/>), or at a wrapped Graph-facing interface.</summary>
    Graph,

    /// <summary>Azure Service Bus: a job put on a queue, at <see cref="JobSubmissionService"/> (<see cref="RouteCallProfile.JobQueue"/>).</summary>
    ServiceBus,
}

/// <summary>
/// bff-performance-r1 task 002 (spec FR-08): every external call ONE request makes, counted at the module boundaries a test
/// fakes, by boundary (Dataverse, Graph, Service Bus) and operation, with the production method that made each call and
/// the table-metadata reads (<c>EntityDefinitions(…)</c>) that were made more than once. A profile instance is one request's
/// window: build one per request (or <see cref="Clear"/> it between requests), wrap the fakes the request reaches, run the
/// request, then read <see cref="Counts"/> and <see cref="DuplicateMetadataReads"/>. Generalised from the ISS-010 (#3184)
/// decision-commit profile, which is now a thin use of it (<see cref="DecisionCommitCallProfile"/>).
/// </summary>
/// <remarks>
/// <para>The live ServiceClient is a private field of <c>DataverseServiceClientImpl</c>, so an SDK call is named by the interface
/// method that issues it (one method is one SDK request: <c>RetrieveAsync</c> is <c>Retrieve</c>, <c>RetrieveMultipleAsync</c>
/// is <c>RetrieveMultiple</c>, and so on) and the table it names. A caller call is named by its Web API path. A Graph call is
/// named by its HTTP method and path. A queued job is named by the queue method and its job type.</para>
/// <para>An SDK <c>RetrieveEntity</c> request (the app-only metadata service) is counted as a Dataverse operation but is not an
/// <c>EntityDefinitions(…)</c> read, so it is not in <see cref="MetadataReads"/>.</para>
/// </remarks>
internal class RouteCallProfile
{
    private static readonly AsyncLocal<string?> CurrentStage = new();
    private static readonly AsyncLocal<string?> CurrentProbeSite = new();
    private static readonly HashSet<string> ProductionAssemblies = new(StringComparer.Ordinal) { "Sprk.Bff.Api", "Spaarke.Dataverse", "Spaarke.Core" };
    private static readonly MethodInfo DelayedOfT = typeof(RouteCallProfile).GetMethod(nameof(DelayedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;
    private static readonly MethodInfo StagedOfT = typeof(RouteCallProfile).GetMethod(nameof(StagedAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    internal static readonly Regex GuidPattern = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.Compiled);

    private readonly ConcurrentQueue<Call> _calls = new();
    private int _seq;

    /// <summary>The fixed latency every counted call waits before it is answered (zero: none).</summary>
    public TimeSpan Latency { get; set; }

    /// <summary>When false, calls are not recorded (a warm-up, or the part of a test that is not measured).</summary>
    public bool Recording { get; set; } = true;

    public IReadOnlyList<Call> Calls => _calls.OrderBy(c => c.Seq).ToList();

    public void Clear()
    {
        while (_calls.TryDequeue(out _))
        {
        }
    }

    /// <summary>One counted call.</summary>
    public sealed record Call(int Seq, string Stage, string Seam, string Operation, string Target, string Key, string Site, bool IsWrite, string? Payload,
        CallBoundary Boundary = CallBoundary.Dataverse);

    /// <summary>One table-metadata path read more than once in the request, with the calls that read it.</summary>
    public sealed record DuplicateRead(string Key, IReadOnlyList<Call> Calls)
    {
        public int Count => Calls.Count;

        public override string ToString() => $"{Key} x{Calls.Count} <- {string.Join(", ", Calls.Select(c => $"{c.Stage}: {c.Site}"))}";
    }

    /// <summary>One request's call counts.</summary>
    /// <param name="Dataverse">Calls that reached Dataverse.</param>
    /// <param name="Graph">Calls that reached Microsoft Graph.</param>
    /// <param name="ServiceBus">Jobs put on a Service Bus queue.</param>
    /// <param name="ByOperation">Count per <c>"{boundary}/{operation}"</c> (for example <c>Dataverse/RetrieveAsync</c>, <c>Graph/GET</c>, <c>ServiceBus/SubmitJobAsync</c>).</param>
    /// <param name="DuplicateMetadataReads">Each <c>EntityDefinitions(…)</c> path read more than once.</param>
    public sealed record RouteCallCounts(
        int Dataverse, int Graph, int ServiceBus, IReadOnlyDictionary<string, int> ByOperation, IReadOnlyList<DuplicateRead> DuplicateMetadataReads)
    {
        public int Total => Dataverse + Graph + ServiceBus;
    }

    /// <summary>A counting wrapper of <paramref name="inner"/>, named <paramref name="seam"/>, whose calls count against <paramref name="boundary"/>.</summary>
    public T Wrap<T>(T inner, string seam, CallBoundary boundary = CallBoundary.Dataverse) where T : class =>
        CountingProxy.Create(inner, this, seam, boundary, stageOf: null);

    /// <summary>A wrapper of <paramref name="inner"/> that is not itself counted but names the step (<paramref name="stageOf"/>) every call below it ran in.</summary>
    protected T WrapStaged<T>(T inner, string seam, Func<T, MethodInfo, string> stageOf) where T : class =>
        CountingProxy.Create(inner, this, seam, CallBoundary.Dataverse, (i, m) => stageOf((T)i, m));

    /// <summary>Records a call made by a seam the harness subclasses (the probe), then waits the latency.</summary>
    public async Task RecordAsync(string seam, string operation, string target, string key)
    {
        Add(seam, operation, target, key, CurrentProbeSite.Value ?? "CallerRecordAccessProbe", payload: null);
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency).ConfigureAwait(false);
    }

    /// <summary>Records a call at <paramref name="boundary"/> (the production method that made it is the first one on the stack), then answers after the latency.</summary>
    public Task RecordCallAsync(CallBoundary boundary, string seam, string operation, string target, string key, string? payload = null)
    {
        var site = SiteOf(new StackTrace(1, false), skipProbe: false); // before any await: the caller's frames are still on the stack
        Add(seam, operation, target, key, site, payload, boundary);
        return Latency > TimeSpan.Zero ? Task.Delay(Latency) : Task.CompletedTask;
    }

    /// <summary>Remembers, for the probe's wire calls below it, which production method asked the probe.</summary>
    public static void EnterProbe() => CurrentProbeSite.Value = SiteOf(new StackTrace(1, false), skipProbe: true);

    /// <summary>
    /// A job queue that counts what is put on it (<see cref="CallBoundary.ServiceBus"/>): the shipped <see cref="JobSubmissionService"/>
    /// with its four queue methods answered in memory. The operation is the method, the target and key are the job type.
    /// </summary>
    public Mock<JobSubmissionService> JobQueue(string seam = "job queue (JobSubmissionService)")
    {
        var queue = new Mock<JobSubmissionService>(
            MockBehavior.Loose, Options.Create(new ServiceBusOptions()), NullLogger<JobSubmissionService>.Instance, new Mock<ServiceBusClient>().Object);
        queue.Setup(q => q.SubmitJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) => RecordJob(seam, nameof(JobSubmissionService.SubmitJobAsync), job));
        queue.Setup(q => q.SubmitCommunicationJobAsync(It.IsAny<JobContract>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, CancellationToken _) => RecordJob(seam, nameof(JobSubmissionService.SubmitCommunicationJobAsync), job));
        queue.Setup(q => q.SubmitToNamedQueueAsync(It.IsAny<JobContract>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, string _, CancellationToken _) => RecordJob(seam, nameof(JobSubmissionService.SubmitToNamedQueueAsync), job));
        queue.Setup(q => q.ScheduleJobAsync(It.IsAny<JobContract>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((JobContract job, DateTimeOffset _, CancellationToken _) => RecordJob(seam, nameof(JobSubmissionService.ScheduleJobAsync), job));
        return queue;
    }

    private Task RecordJob(string seam, string operation, JobContract job) =>
        RecordCallAsync(CallBoundary.ServiceBus, seam, operation, job.JobType, job.JobType, payload: $"{operation} {job.JobType}");

    /// <summary>The writes, in order, with every id replaced by a token in order of first appearance.</summary>
    public string WriteTranscript() => Tokenize(string.Join("\n", Calls.Where(c => c.IsWrite).Select(c => $"{c.Seam} {c.Operation} {c.Target} {c.Payload}")));

    /// <summary>Text with every id replaced by a token in order of first appearance.</summary>
    public static string Tokenize(string text)
    {
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return GuidPattern.Replace(text, m =>
        {
            if (!tokens.TryGetValue(m.Value, out var token))
                tokens[m.Value] = token = $"<id{tokens.Count + 1}>";
            return token;
        });
    }

    /// <summary>The per-site profile: one line per (stage, seam, operation, target, site) with its count.</summary>
    public string Table()
    {
        var sb = new StringBuilder();
        foreach (var g in Calls.GroupBy(c => (c.Stage, c.Seam, c.Operation, c.Target, c.Site)).OrderBy(g => g.Min(c => c.Seq)))
            sb.AppendLine(CultureInfo.InvariantCulture, $"{g.Count(),4} | {g.Key.Stage} | {g.Key.Seam} | {g.Key.Operation} | {g.Key.Target} | {g.Key.Site}");
        return sb.ToString();
    }

    /// <summary>The number of calls at <paramref name="boundary"/>, optionally only those of one <paramref name="operation"/> and/or <paramref name="target"/>.</summary>
    public int Count(CallBoundary boundary, string? operation = null, string? target = null) =>
        Calls.Count(c => c.Boundary == boundary
            && (operation is null || string.Equals(c.Operation, operation, StringComparison.Ordinal))
            && (target is null || string.Equals(c.Target, target, StringComparison.Ordinal)));

    /// <summary>The table-metadata reads (<c>EntityDefinitions(…)</c>, sub-paths included) that reached Dataverse.</summary>
    public IReadOnlyList<Call> MetadataReads =>
        Calls.Where(c => c.Boundary == CallBoundary.Dataverse && c.Target.StartsWith("EntityDefinitions(", StringComparison.Ordinal)).ToList();

    /// <summary>Every metadata path (table and sub-path, ids normalised) read more than once in this request, with the steps and sites that read it.</summary>
    public IReadOnlyList<DuplicateRead> DuplicateMetadataReads =>
        MetadataReads.GroupBy(c => c.Key).Where(g => g.Count() > 1).Select(g => new DuplicateRead(g.Key, g.ToList())).ToList();

    /// <summary>This request's counts by boundary and operation, and its duplicate metadata reads.</summary>
    public RouteCallCounts Counts()
    {
        var calls = Calls;
        return new RouteCallCounts(
            calls.Count(c => c.Boundary == CallBoundary.Dataverse),
            calls.Count(c => c.Boundary == CallBoundary.Graph),
            calls.Count(c => c.Boundary == CallBoundary.ServiceBus),
            calls.GroupBy(c => $"{c.Boundary}/{c.Operation}").ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal),
            DuplicateMetadataReads);
    }

    internal object? Intercept(object inner, string seam, CallBoundary boundary, Func<object, MethodInfo, string>? stageOf, MethodInfo method, object?[]? args)
    {
        if (!typeof(Task).IsAssignableFrom(method.ReturnType))
            return Invoke(inner, method, args); // a property or a synchronous helper: no call to count

        if (stageOf is not null)
        {
            var stage = stageOf(inner, method);
            return StagedOfT.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
                .Invoke(null, [stage, (Func<object?>)(() => Invoke(inner, method, args))]);
        }

        var site = SiteOf(new StackTrace(2, false), skipProbe: false);
        var (target, key) = TargetOf(args);
        Add(seam, method.Name == "ExecuteAsync" && args?.FirstOrDefault() is OrganizationRequest r ? r.RequestName : method.Name, target, key, site,
            IsWrite(method.Name, args) ? Describe(args) : null, boundary);

        if (method.ReturnType == typeof(Task))
            return DelayedPlainAsync(() => (Task)Invoke(inner, method, args)!);
        return DelayedOfT.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
            .Invoke(this, [(Func<object?>)(() => Invoke(inner, method, args))]);
    }

    internal void Add(string seam, string operation, string target, string key, string site, string? payload, CallBoundary boundary = CallBoundary.Dataverse)
    {
        if (!Recording)
            return;
        var isWrite = payload is not null;
        _calls.Enqueue(new Call(Interlocked.Increment(ref _seq), CurrentStage.Value ?? "commit", seam, operation, target, key, site, isWrite, payload, boundary));
    }

    private async Task DelayedPlainAsync(Func<Task> call)
    {
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency).ConfigureAwait(false);
        await call().ConfigureAwait(false);
    }

    private async Task<T> DelayedAsync<T>(Func<object?> call)
    {
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency).ConfigureAwait(false);
        return await ((Task<T>)call()!).ConfigureAwait(false);
    }

    private static async Task<T> StagedAsync<T>(string stage, Func<object?> call)
    {
        CurrentStage.Value = stage; // flows to every call below this step; an async method's change never flows back
        return await ((Task<T>)call()!).ConfigureAwait(false);
    }

    private static object? Invoke(object inner, MethodInfo method, object?[]? args)
    {
        try
        {
            return method.Invoke(inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static readonly string[] WritePrefixes =
        ["Create", "Update", "Delete", "Upsert", "Associate", "Disassociate", "Grant", "Revoke", "Modify", "Assign", "Share", "Post", "Patch", "Set"];

    private static readonly HashSet<string> WriteRequests = new(StringComparer.Ordinal)
        { "Create", "Update", "Delete", "Upsert", "Assign", "GrantAccess", "ModifyAccess", "RevokeAccess", "Associate", "Disassociate" };

    private static bool IsWrite(string method, object?[]? args) =>
        method == "ExecuteAsync"
            ? args?.FirstOrDefault() is OrganizationRequest r && WriteRequests.Contains(r.RequestName)
            : WritePrefixes.Any(p => method.StartsWith(p, StringComparison.Ordinal));

    private static (string Target, string Key) TargetOf(object?[]? args)
    {
        foreach (var arg in args ?? [])
        {
            switch (arg)
            {
                case QueryExpression q:
                    return ($"{q.EntityName} (query)", $"query:{q.EntityName}");
                case FetchExpression f:
                    var table = Regex.Match(f.Query, "<entity name=['\"](\\w+)['\"]").Groups[1].Value;
                    return ($"{table} (fetch)", $"fetch:{table}");
                case Entity e:
                    return (e.LogicalName, e.LogicalName);
                case OrganizationRequest r:
                    var named = r.Parameters.TryGetValue("Target", out var t) ? t switch
                    {
                        Entity te => te.LogicalName,
                        EntityReference tr => tr.LogicalName,
                        _ => null,
                    } : null;
                    return (named ?? r.RequestName, r.RequestName);
                case JobContract job:
                    return (job.JobType, job.JobType);
                case string s when s.Length > 0:
                    var path = s.Replace("/api/data/v9.2/", string.Empty, StringComparison.Ordinal).TrimStart('/');
                    var keyText = GuidPattern.Replace(Uri.UnescapeDataString(path), "{id}");
                    var cut = keyText.IndexOf('?', StringComparison.Ordinal);
                    return (cut >= 0 ? keyText[..cut] : keyText, keyText);
            }
        }

        return (string.Empty, string.Empty);
    }

    /// <summary>The first production method on the stack: the call site (compiler-generated async and lambda frames unwrapped).</summary>
    internal static string SiteOf(StackTrace trace, bool skipProbe)
    {
        foreach (var frame in trace.GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            if (method is null || type is null || !ProductionAssemblies.Contains(type.Assembly.GetName().Name ?? string.Empty))
                continue;

            var name = method.Name;
            while (type.Name.StartsWith('<') && type.DeclaringType is { } outer)
            {
                var inner = Between(type.Name);
                if (inner.Length > 0)
                    name = inner;
                type = outer;
            }

            if (name.StartsWith('<') && Between(name) is { Length: > 0 } lambdaOwner)
                name = lambdaOwner;
            // The memo and the caller client are pass-through wrappers: the site is the method that asked them.
            if ((skipProbe && type.Name == nameof(CallerRecordAccessProbe)) || type.Name is "CallerMetadataReadMemo" or nameof(DataverseUserClient) or "DecisionAccessWindowCallerClient")
                continue;
            return $"{type.Name}.{name}";
        }

        return "(test)";
    }

    private static string Between(string text)
    {
        var close = text.IndexOf('>', StringComparison.Ordinal);
        return close > 1 ? text[1..close] : string.Empty;
    }

    private static string Describe(object?[]? args) =>
        string.Join(" ", (args ?? []).Where(a => a is not CancellationToken).Select(DescribeValue));

    private static string DescribeValue(object? value) => value switch
    {
        null => "null",
        string s => s,
        Entity e => $"{e.LogicalName}({e.Id}){{{string.Join(";", e.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={DescribeValue(a.Value)}"))}}}",
        EntityReference r => $"{r.LogicalName}:{r.Id}",
        OptionSetValue o => o.Value.ToString(CultureInfo.InvariantCulture),
        Money m => m.Value.ToString(CultureInfo.InvariantCulture),
        OrganizationRequest r => $"{r.RequestName}{{{string.Join(";", r.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={DescribeValue(p.Value)}"))}}}",
        JsonElement j => j.GetRawText(),
        JobContract job => $"{job.JobType}({job.JobId})",
        System.Collections.IDictionary d => $"{{{string.Join(";", d.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{k}={DescribeValue(d[k])}"))}}}",
        System.Collections.IEnumerable list => $"[{string.Join(",", list.Cast<object?>().Select(DescribeValue))}]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>The proxy itself: every interface call goes to <see cref="Intercept"/>.</summary>
    public class CountingProxy : DispatchProxy
    {
        private object _inner = null!;
        private RouteCallProfile _profile = null!;
        private string _seam = string.Empty;
        private CallBoundary _boundary;
        private Func<object, MethodInfo, string>? _stageOf;

        internal static T Create<T>(T inner, RouteCallProfile profile, string seam, CallBoundary boundary, Func<object, MethodInfo, string>? stageOf) where T : class
        {
            var proxy = Create<T, CountingProxy>();
            var self = (CountingProxy)(object)proxy;
            self._inner = inner;
            self._profile = profile;
            self._seam = seam;
            self._boundary = boundary;
            self._stageOf = stageOf;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            _profile.Intercept(_inner, _seam, _boundary, _stageOf, targetMethod!, args);
    }

    /// <summary>
    /// The caller's Dataverse WIRE, counted: the handler under the REAL <c>DataverseUserClient</c> (so the type production
    /// resolves is what the request measures). It records each request as the interface call that produced it (method name,
    /// Web API path, table) with the production method that asked, waits the latency, and has <paramref name="answers"/> (the
    /// scripted caller's Dataverse) answer it.
    /// </summary>
    public sealed class CallerWire : HttpMessageHandler
    {
        private const string ApiRoot = "/api/data/v9.2/";
        private readonly RouteCallProfile _profile;
        private readonly string _seam;
        private readonly IDataverseUserClient _answers;

        public CallerWire(RouteCallProfile profile, string seam, IDataverseUserClient answers)
        {
            _profile = profile;
            _seam = seam;
            _answers = answers;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var site = SiteOf(new StackTrace(1, false), skipProbe: false); // before the first await: the caller's frames are still on the stack
            var original = request.RequestUri!.OriginalString;
            var apiPath = original[original.IndexOf("/api/", StringComparison.Ordinal)..];
            var relative = apiPath.StartsWith(ApiRoot, StringComparison.Ordinal) ? apiPath[ApiRoot.Length..] : apiPath;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var isGet = request.Method == HttpMethod.Get;
            var operation = request.Method.Method switch { "GET" => "GetAsync", "POST" => "PostAsync", "PATCH" => "PatchAsync", "DELETE" => "DeleteAsync", var m => m };

            var (target, key) = TargetOf([apiPath]);
            _profile.Add(_seam, operation, target, key, site, isGet ? null : $"{(request.Method == HttpMethod.Post ? apiPath : relative)} {body}");
            if (_profile.Latency > TimeSpan.Zero)
                await Task.Delay(_profile.Latency, cancellationToken).ConfigureAwait(false);

            var response = request.Method.Method switch
            {
                "GET" => await _answers.GetAsync(relative, cancellationToken).ConfigureAwait(false),
                "POST" => await _answers.PostAsync(apiPath, body ?? string.Empty, request.Headers.Contains("Prefer"), cancellationToken).ConfigureAwait(false),
                "PATCH" when request.Headers.TryGetValues("If-Match", out var ifMatch) && ifMatch.FirstOrDefault() is { } etag && etag != "*" =>
                    await _answers.PatchAsync(relative, body ?? string.Empty, long.Parse(etag.Trim('W', '/', '"'), CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false),
                "PATCH" => await _answers.PatchAsync(relative, body ?? string.Empty, cancellationToken).ConfigureAwait(false),
                "DELETE" => await _answers.DeleteAsync(relative, cancellationToken).ConfigureAwait(false),
                _ => throw new NotSupportedException(request.Method.Method),
            };
            return ToHttp(response);
        }

        private static HttpResponseMessage ToHttp(DataverseUserResponse response)
        {
            var status = response.StatusCode >= 100 ? response.StatusCode : 500;
            if (!response.IsSuccess)
            {
                return new HttpResponseMessage((HttpStatusCode)status)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { error = new { code = "0x0", message = response.ErrorMessage } }), Encoding.UTF8, "application/json"),
                };
            }

            return response.Body is { } body
                ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json") }
                : new HttpResponseMessage((HttpStatusCode)status);
        }
    }

    /// <summary>
    /// A Microsoft Graph WIRE, counted: the handler a <c>GraphServiceClient</c> (or any <c>HttpClient</c>) sends through. It records each
    /// request (HTTP method, path without the host and version, ids normalised) at <see cref="CallBoundary.Graph"/> with the production
    /// method that asked, waits the latency, and passes the request to <paramref name="answers"/>, the handler that fakes Graph's reply.
    /// </summary>
    public sealed class GraphWire : HttpMessageHandler
    {
        private static readonly Regex VersionRoot = new("^/(v1\\.0|beta)/", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private readonly RouteCallProfile _profile;
        private readonly string _seam;
        private readonly HttpMessageInvoker _answers;

        public GraphWire(RouteCallProfile profile, string seam, HttpMessageHandler answers)
        {
            _profile = profile;
            _seam = seam;
            _answers = new HttpMessageInvoker(answers, disposeHandler: false);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var site = SiteOf(new StackTrace(1, false), skipProbe: false); // before the first await: the caller's frames are still on the stack
            var uri = request.RequestUri!;
            var path = VersionRoot.Replace(Uri.UnescapeDataString(uri.IsAbsoluteUri ? uri.PathAndQuery : uri.OriginalString), string.Empty);
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var isGet = request.Method == HttpMethod.Get;

            var (target, key) = TargetOf([path]);
            _profile.Add(_seam, request.Method.Method, target, key, site, isGet ? null : $"{request.Method.Method} {path} {body}", CallBoundary.Graph);
            if (_profile.Latency > TimeSpan.Zero)
                await Task.Delay(_profile.Latency, cancellationToken).ConfigureAwait(false);

            return await _answers.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
