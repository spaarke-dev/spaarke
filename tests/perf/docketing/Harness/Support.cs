// =====================================================================================
//  Docketing perf harness (spaarke-rules-engine-r1 task 016). Shared plumbing: arguments, token source, connection,
//  environment facts, results CSV, statistics, name-based ids and throttle classification.
//  Copied and adapted from the spaarke-data-onboarding-r1 task 003 throughput spike (SpikeSupport.cs).
//  Synthetic values only. No secret, token or customer value is ever written to a file.
// =====================================================================================

using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;

namespace Spaarke.Docketing.PerfHarness;

/// <summary>Service protection error codes (Learn api-limits). Web API hex form is 0x8007232x.</summary>
internal static class ThrottleCodes
{
    public const int Requests = -2147015902;      // 0x80072322, number of requests exceeded
    public const int ExecutionTime = -2147015903; // 0x80072321, combined execution time exceeded
    public const int Concurrency = -2147015898;   // 0x80072326, number of concurrent requests exceeded

    public static bool IsThrottle(int code) => code is Requests or ExecutionTime or Concurrency;
}

internal sealed class Args
{
    public string Command { get; }
    private readonly Dictionary<string, string> _opts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every option any command reads. An unknown one is refused: a mistyped --plan-only must never turn a preview into a live run.</summary>
    internal static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "all-path-sample", "asof", "base", "baseline-csv", "build", "bundle", "change", "chunk-dop",
        "chunk-size", "confirm-rows", "content-root", "count", "dop", "dops", "duration", "env",
        "env-label", "eval-path", "extrapolate", "groups", "kill-at", "label", "limit", "max-cell-rows",
        "max-failures", "max-inflight", "max-throttles", "mode", "no-count-table", "no-eval-plan", "outstanding-active", "outstanding-inforce",
        "page", "partials-dir", "partition", "path", "paths", "plan-only", "profile", "rate",
        "repeat", "results", "resume", "rows", "rows-per-cell", "run", "scenario", "sets",
        "size", "sizes", "small", "source", "synthetic", "tasks-per-right", "ttl-observe-minutes", "ttl-rows",
        "ttl-seconds", "us-share",
    };

    public Args(string[] argv)
    {
        Command = argv.Length > 0 && !argv[0].StartsWith("--", StringComparison.Ordinal) ? argv[0].ToLowerInvariant() : "";
        for (var i = Command.Length > 0 ? 1 : 0; i < argv.Length; i++)
        {
            if (!argv[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{argv[i]}'.");
            var key = argv[i][2..];
            if (!Known.Contains(key)) throw new ArgumentException($"Unknown option '--{key}'.");
            var value = i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal) ? argv[++i] : "true";
            _opts[key] = value;
        }
    }

    public string? Get(string name) => _opts.TryGetValue(name, out var v) ? v : null;
    public string Get(string name, string fallback) => Get(name) ?? fallback;
    public string Require(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");
    public int GetInt(string name, int fallback) => Get(name) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;
    public int? GetIntOrNull(string name) => Get(name) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : null;
    public bool Has(string name) => _opts.ContainsKey(name);
    public int[] GetIntList(string name, string fallback) =>
        Get(name, fallback).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
    public string[] GetList(string name, string fallback) =>
        Get(name, fallback).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>ADR-028: token from Azure.Identity (AzureCliCredential); no client secret anywhere.</summary>
internal sealed class TokenSource
{
    private readonly TokenCredential _credential = new AzureCliCredential();
    private readonly string[] _scopes;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AccessToken _token;

    public TokenSource(string envUrl) => _scopes = new[] { envUrl.TrimEnd('/') + "/.default" };

    public async Task<string> GetAsync(CancellationToken ct = default)
    {
        if (_token.Token is not null && _token.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5)) return _token.Token;
        await _gate.WaitAsync(ct);
        try
        {
            if (_token.Token is null || _token.ExpiresOn <= DateTimeOffset.UtcNow.AddMinutes(5))
                _token = await _credential.GetTokenAsync(new TokenRequestContext(_scopes), ct);
            return _token.Token;
        }
        finally { _gate.Release(); }
    }
}

/// <summary>Counts what the SDK logs about throttling, as a cross-check on retries the SDK may do itself.</summary>
internal sealed class CountingLogger : ILogger
{
    private int _hits;
    public int ThrottleLogHits => Volatile.Read(ref _hits);
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        var text = formatter(state, exception);
        if (text.Contains("IsThrottle=True", StringComparison.OrdinalIgnoreCase) || text.Contains("Retry-After", StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _hits);
    }
}

/// <summary>
/// Counts the requests the harness sends, by kind. Every write funnel of the harness (the bulk Writer, the bulk-delete job, any non-GET Web API
/// call) reports through <see cref="Write"/>; m7 sets <see cref="Forbid"/> so the first write attempt throws, and asserts the count is 0 at the end.
/// Reads are counted through <see cref="Read"/> (the paged reader).
/// </summary>
internal sealed class WriteAudit
{
    private int _writes;
    private int _reads;
    public bool Forbid { get; set; }
    public int WriteRequests => Volatile.Read(ref _writes);
    public int ReadRequests => Volatile.Read(ref _reads);

    public void Read() => Interlocked.Increment(ref _reads);

    /// <summary>Records one write request. Throws when writes are forbidden (the request is still counted, so the assertion sees it).</summary>
    public void Write(string what)
    {
        Interlocked.Increment(ref _writes);
        if (Forbid) throw new InvalidOperationException($"A write request ({what}) was attempted while writes are forbidden (read-only command).");
    }
}

/// <summary>An environment connection plus the facts every results row records (env, version, label).</summary>
internal sealed class HarnessContext : IDisposable
{
    public const string DevHost = "spaarkedev1.crm.dynamics.com";
    public const string DevLabel = "DEV, not representative / provisional";

    public required string EnvUrl { get; init; }
    public required string EnvLabel { get; init; }
    public required string Run { get; init; }
    public required TokenSource Tokens { get; init; }
    public required ServiceClient Service { get; init; }
    public required CountingLogger SdkLog { get; init; }
    public required HttpClient Http { get; init; }
    public required string ResultsDir { get; init; }
    public WriteAudit Audit { get; } = new();
    public string OrgId { get; private set; } = "";
    public string OrgVersion { get; private set; } = "";
    public string WebApiBase => EnvUrl.TrimEnd('/') + "/api/data/v9.2/";

    /// <summary>The label every results row carries: the DEV label for the DEV host, else --env-label is required.</summary>
    public static string ResolveLabel(string envUrl, string? explicitLabel)
    {
        if (!string.IsNullOrWhiteSpace(explicitLabel)) return explicitLabel;
        var host = new Uri(envUrl).Host;
        if (host.Equals(DevHost, StringComparison.OrdinalIgnoreCase)) return DevLabel;
        throw new ArgumentException($"--env-label is required for {host}: results must be labelled with what the environment is (the owner-designated perf environment, capacity).");
    }

    public static string RequireEnv(Args args)
    {
        var envUrl = args.Get("env") ?? throw new ArgumentException("Pass --env https://<org>.crm.dynamics.com. There is deliberately no default environment.");
        if (!envUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("--env must be an https URL.");
        return envUrl.TrimEnd('/');
    }

    public static HarnessContext Connect(Args args)
    {
        var envUrl = RequireEnv(args);
        var run = Tag.Validate(args.Get("run") ?? (args.Command == "probe" ? "probe" : throw new ArgumentException("--run <tag> is required (letters and digits, 2 to 16).")));
        var label = ResolveLabel(envUrl, args.Get("env-label"));

        // Microsoft guidance for parallel requests (Learn send-parallel-requests): thread pool floor.
        ThreadPool.SetMinThreads(100, 100);

        var tokens = new TokenSource(envUrl);
        var log = new CountingLogger();
        var service = new ServiceClient(new Uri(envUrl), _ => tokens.GetAsync(), useUniqueInstance: true, logger: log);
        if (!service.IsReady) throw new InvalidOperationException($"ServiceClient not ready: {service.LastError}");
        service.EnableAffinityCookie = false;
        service.MaxRetryCount = 0; // surface throttle faults so the harness waits Retry-After itself and counts it

        var http = new HttpClient(new SocketsHttpHandler { UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromMinutes(4) };
        var resultsDir = args.Get("results") ?? FindResultsDir();
        Directory.CreateDirectory(resultsDir);
        return new HarnessContext { EnvUrl = envUrl, EnvLabel = label, Run = run, Tokens = tokens, Service = service, SdkLog = log, Http = http, ResultsDir = resultsDir };
    }

    private static string FindResultsDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Docketing.PerfHarness.csproj"))) return Path.Combine(dir.FullName, "results");
        return Path.Combine(Directory.GetCurrentDirectory(), "results");
    }

    /// <summary>Reads the organization id (WhoAmI) and version (RetrieveVersion). Read-only.</summary>
    public async Task LoadFactsAsync()
    {
        using (var who = await SendWebApiAsync(HttpMethod.Get, "WhoAmI"))
        {
            who.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await who.Content.ReadAsStringAsync());
            OrgId = doc.RootElement.GetProperty("OrganizationId").GetString() ?? "";
        }
        using (var ver = await SendWebApiAsync(HttpMethod.Get, "RetrieveVersion"))
        {
            ver.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await ver.Content.ReadAsStringAsync());
            OrgVersion = doc.RootElement.GetProperty("Version").GetString() ?? "";
        }
    }

    public int SdkHint => Service.RecommendedDegreesOfParallelism;

    /// <summary>The x-ms-dop-hint header of a cheap Web API call (WhoAmI); null when absent.</summary>
    public async Task<int?> WebApiHintAsync()
    {
        using var response = await SendWebApiAsync(HttpMethod.Get, "WhoAmI");
        return Header(response, "x-ms-dop-hint") is { } h ? (int)h : null;
    }

    internal static double? Header(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) && double.TryParse(v.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Authenticated Web API request (read-only use in this harness except through the cleanup/metadata scripts). The caller disposes the response.</summary>
    public async Task<HttpResponseMessage> SendWebApiAsync(HttpMethod method, string relativeOrAbsolute, string? jsonBody = null, CancellationToken ct = default)
    {
        var uri = relativeOrAbsolute.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? new Uri(relativeOrAbsolute, UriKind.Absolute)
            : new Uri(WebApiBase + relativeOrAbsolute, UriKind.Absolute);
        if (method != HttpMethod.Get) Audit.Write($"Web API {method} {uri.AbsolutePath}");
        using var req = new HttpRequestMessage(method, uri);
        // Metadata reads: a plain read can return a stale 404 for minutes after a table is created, so "gone" would be a false claim.
        if (relativeOrAbsolute.StartsWith("EntityDefinitions", StringComparison.Ordinal)) req.Headers.TryAddWithoutValidation("Consistency", "Strong");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Tokens.GetAsync(ct));
        req.Headers.Add("OData-MaxVersion", "4.0");
        req.Headers.Add("OData-Version", "4.0");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (jsonBody is not null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
    }

    /// <summary>GET a Web API path; null on 404.</summary>
    public async Task<JsonDocument?> GetJsonAsync(string relative, CancellationToken ct = default)
    {
        using var resp = await SendWebApiAsync(HttpMethod.Get, relative, null, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"GET {relative} failed: HTTP {(int)resp.StatusCode} {SdkTransport.Short(await resp.Content.ReadAsStringAsync(ct))}");
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
    }

    public void Dispose()
    {
        Http.Dispose();
        Service.Dispose();
    }
}

/// <summary>Reads one line of a results CSV. Quoted cells may hold commas (the DEV label does), so a plain Split shifts every later column.</summary>
internal static class CsvLine
{
    public static List<string> Parse(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted && c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
            else if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { cells.Add(cell.ToString()); cell.Clear(); }
            else cell.Append(c);
        }
        cells.Add(cell.ToString());
        return cells;
    }
}

/// <summary>Results CSV. Every row starts with the environment facts: env URL, UTC time, run tag, version, label. No organization id: the files are committed to a public repository.</summary>
internal sealed class CsvOut : IDisposable
{
    internal static readonly string[] MetaHeader = { "env_url", "utc", "run", "org_version", "env_label", "harness" };
    private readonly StreamWriter _writer;
    private readonly HarnessContext _ctx;
    public string Path { get; }

    public CsvOut(HarnessContext ctx, string command, params string[] header)
    {
        _ctx = ctx;
        Path = System.IO.Path.Combine(ctx.ResultsDir, $"{command}-{ctx.Run}-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.csv");
        _writer = new StreamWriter(Path, append: false, new UTF8Encoding(false));
        _writer.WriteLine(string.Join(',', MetaHeader.Concat(header)));
        _writer.Flush();
    }

    public void Row(params object?[] values)
    {
        var meta = new object?[] { _ctx.EnvUrl, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), _ctx.Run, _ctx.OrgVersion, _ctx.EnvLabel, "perf-harness-1" };
        var line = FormatLine(meta.Concat(values));
        lock (_writer) { _writer.WriteLine(line); _writer.Flush(); }
    }

    internal static string FormatLine(IEnumerable<object?> values) => string.Join(',', values.Select(Format));

    private static string Format(object? v) => v switch
    {
        null => "",
        double d => double.IsNaN(d) || double.IsInfinity(d) ? "" : d.ToString("0.###", CultureInfo.InvariantCulture),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Quote(v.ToString() ?? ""),
    };

    internal static string Quote(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public void Dispose() => _writer.Dispose();
}

internal static class Stat
{
    /// <summary>Nearest-rank percentile of an unsorted list; NaN when empty.</summary>
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        if (values.Count == 0) return double.NaN;
        var sorted = values.OrderBy(x => x).ToArray();
        var rank = (int)Math.Ceiling(p / 100.0 * sorted.Length);
        return sorted[Math.Clamp(rank, 1, sorted.Length) - 1];
    }
}

/// <summary>Name-based (RFC 4122 version 5) GUIDs: a row's id is derived from run tag + key, so a re-run addresses the same row and every id is known up front.</summary>
internal static class GuidV5
{
    private static readonly Guid Namespace = new("6d0b7c42-5a3e-4c1f-9b27-d0c4e5a1f016");

    public static Guid For(string run, string key) => Compute(Namespace, $"{run}|{key}");

    public static Guid Compute(Guid namespaceId, string value)
    {
        Span<byte> ns = stackalloc byte[16];
        namespaceId.TryWriteBytes(ns, bigEndian: true, out _);
        var name = Encoding.UTF8.GetBytes(value);
        var buffer = new byte[16 + name.Length];
        ns.CopyTo(buffer);
        name.CopyTo(buffer, 16);
        var hash = SHA1.HashData(buffer);
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>Result of one request attempt. A throttle is reported, never retried inside the transport.</summary>
internal sealed record RequestOutcome
{
    public bool Ok { get; init; }
    public int RowsOk { get; init; }
    public int RowsFailed { get; init; }
    public double LatencyMs { get; init; }
    public Throttle? Throttled { get; init; }
    /// <summary>When a throttle hit only part of a request (ExecuteMultiple items), the rows still to send.</summary>
    public Entity[]? Remaining { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorText { get; init; }
}

internal sealed record Throttle(int Code, TimeSpan RetryAfter, bool RetryAfterMissing);

internal static class SdkTransport
{
    /// <summary>Classifies an exception: a service protection fault (with its Retry-After) or an ordinary failure.</summary>
    internal static RequestOutcome Classify(Exception ex, double latencyMs)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is FaultException<OrganizationServiceFault> fault)
            {
                var code = fault.Detail.ErrorCode;
                if (ThrottleCodes.IsThrottle(code))
                {
                    var missing = true;
                    var after = TimeSpan.Zero;
                    if (fault.Detail.ErrorDetails.TryGetValue("Retry-After", out var raw) && raw is TimeSpan ts) { after = ts; missing = false; }
                    return new RequestOutcome { LatencyMs = latencyMs, ErrorCode = code.ToString(CultureInfo.InvariantCulture), Throttled = new Throttle(code, after, missing) };
                }
                return new RequestOutcome { LatencyMs = latencyMs, ErrorCode = code.ToString(CultureInfo.InvariantCulture), ErrorText = Short(fault.Detail.Message) };
            }
        }
        // The SDK may wrap the fault and drop the typed detail: recognise the three codes in the text and a Retry-After kept in Exception.Data.
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            var known = new[] { (ThrottleCodes.ExecutionTime, "0x80072321"), (ThrottleCodes.Requests, "0x80072322"), (ThrottleCodes.Concurrency, "0x80072326") }
                .Where(c => e.Message.Contains(c.Item2, StringComparison.OrdinalIgnoreCase)).Select(c => (int?)c.Item1).FirstOrDefault();
            if (known is not { } code) continue;
            var after = TimeSpan.Zero;
            var missing = true;
            if (e.Data.Contains("Retry-After") && e.Data["Retry-After"] is { } raw
                && (raw is TimeSpan ts ? (after = ts) > TimeSpan.Zero : double.TryParse(raw.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) && (after = TimeSpan.FromSeconds(secs)) > TimeSpan.Zero))
                missing = false;
            return new RequestOutcome { LatencyMs = latencyMs, ErrorCode = code.ToString(CultureInfo.InvariantCulture), Throttled = new Throttle(code, after, missing) };
        }
        return new RequestOutcome { LatencyMs = latencyMs, ErrorCode = "client", ErrorText = Short(ex.Message) };
    }

    internal static string Short(string? s) => string.IsNullOrEmpty(s) ? "" : (s.Length > 200 ? s[..200] : s).Replace('\n', ' ').Replace('\r', ' ');
}

internal static class Backoff
{
    /// <summary>
    /// How long to wait after a throttle: the server's Retry-After when present; otherwise 5 s doubling per attempt to 60 s.
    /// Never zero: a retry without waiting is not allowed.
    /// </summary>
    public static TimeSpan Wait(Throttle t, int attempt)
    {
        if (!t.RetryAfterMissing && t.RetryAfter > TimeSpan.Zero) return t.RetryAfter;
        return TimeSpan.FromSeconds(Math.Min(60, 5 * Math.Pow(2, Math.Clamp(attempt, 0, 6))));
    }
}
