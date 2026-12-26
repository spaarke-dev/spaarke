// =====================================================================================
//  THROWAWAY SPIKE HARNESS (spaarke-data-onboarding-r1 task 003). NOT product code.
//  Shared plumbing: argument parsing, token source, connection, CSV output, row budget,
//  row generation, request builders (SDK and Web API) and the two bulk transports.
//  Not part of Spaarke.sln, src/ or tests/. Removed at project wrap-up (task 090).
//  Rows are generated synthetic values only (NFR-07). No secret, token or customer value
//  is ever written to a file: CSVs hold numbers, ids and fixed labels only.
// =====================================================================================

using System.Diagnostics;
using System.Globalization;
using System.Net;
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
using Microsoft.Xrm.Sdk.Messages;

namespace Spaarke.Onboarding.ThroughputSpike;

internal static class Names
{
    public const string Table = "sprk_onboardingspike";
    public const string EntitySet = "sprk_onboardingspikes";
    public const string KeyName = "sprk_onboardingspike_sourcekey";
    public const string IdAttribute = "sprk_onboardingspikeid";
    public const string SourceSystem = "sprk_sourcesystem";
    public const string SourceId = "sprk_sourceid";
    public const string Parent = "sprk_parentspike";
    public const string Spike = "SPIKE";
    public const string ProbeSystem = "PROBE";
    public const string ParentPrefix = "PARENT-";
    public const int ParentCount = 100;
}

internal enum Message { Create, Upsert }

internal enum KeyMode { Alternate, Guid }

internal enum TransportKind { Sdk, WebApi }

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
    public string Scenario { get; }
    private readonly Dictionary<string, string> _opts = new(StringComparer.OrdinalIgnoreCase);

    public Args(string[] argv)
    {
        Scenario = argv.Length > 0 && !argv[0].StartsWith("--", StringComparison.Ordinal) ? argv[0].ToLowerInvariant() : "";
        for (var i = Scenario.Length > 0 ? 1 : 0; i < argv.Length; i++)
        {
            if (!argv[i].StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{argv[i]}'.");
            var key = argv[i][2..];
            var value = i + 1 < argv.Length && !argv[i + 1].StartsWith("--", StringComparison.Ordinal) ? argv[++i] : "true";
            _opts[key] = value;
        }
    }

    public string? Get(string name) => _opts.TryGetValue(name, out var v) ? v : null;
    public string Get(string name, string fallback) => Get(name) ?? fallback;
    public int GetInt(string name, int fallback) => Get(name) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;
    public bool Has(string name) => _opts.ContainsKey(name);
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

internal sealed class SpikeContext : IDisposable
{
    public required string EnvUrl { get; init; }
    public required TokenSource Tokens { get; init; }
    public required ServiceClient Service { get; init; }
    public required CountingLogger SdkLog { get; init; }
    public required HttpClient Http { get; init; }
    public required bool AffinityCookie { get; init; }
    public required string ResultsDir { get; init; }
    /// <summary>Where "--dop hint" reads the hint from: the SDK property (default) or the x-ms-dop-hint response header of a Web API call.</summary>
    public bool HintFromHeader { get; init; }
    public required RowBudget Budget { get; init; }
    public string WebApiBase => EnvUrl.TrimEnd('/') + "/api/data/v9.2/";

    public static SpikeContext Connect(Args args)
    {
        var envUrl = args.Get("env") ?? Environment.GetEnvironmentVariable("DATAVERSE_URL")
            ?? throw new ArgumentException("Pass --env https://<org>.crm.dynamics.com (or set DATAVERSE_URL). There is deliberately no default environment.");
        if (!envUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("--env must be an https URL.");

        // Microsoft guidance for parallel requests (Learn send-parallel-requests): thread pool floor.
        ThreadPool.SetMinThreads(100, 100);

        var affinity = args.Get("affinity", "off").Equals("on", StringComparison.OrdinalIgnoreCase);
        var tokens = new TokenSource(envUrl);
        var log = new CountingLogger();

        var service = new ServiceClient(new Uri(envUrl), _ => tokens.GetAsync(), useUniqueInstance: true, logger: log);
        if (!service.IsReady) throw new InvalidOperationException($"ServiceClient not ready: {service.LastError}");
        service.EnableAffinityCookie = affinity;   // this client only; no shared or BFF configuration is touched
        service.MaxRetryCount = 0;                 // surface throttle faults so the harness waits Retry-After itself and counts it

        var handler = new SocketsHttpHandler { UseCookies = affinity, PooledConnectionLifetime = TimeSpan.FromMinutes(10) };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(4) };

        var resultsDir = args.Get("results") ?? FindResultsDir();
        Directory.CreateDirectory(resultsDir);
        return new SpikeContext
        {
            EnvUrl = envUrl,
            Tokens = tokens,
            Service = service,
            SdkLog = log,
            Http = http,
            AffinityCookie = affinity,
            ResultsDir = resultsDir,
            HintFromHeader = args.Get("hint-source", "sdk").Equals("header", StringComparison.OrdinalIgnoreCase),
            Budget = new RowBudget(Path.Combine(resultsDir, "row-budget.txt"), args.GetInt("row-cap", 50_000)),
        };
    }

    private static string FindResultsDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "ThroughputSpike.csproj"))) return Path.Combine(dir.FullName, "results");
        return Path.Combine(Directory.GetCurrentDirectory(), "results");
    }

    /// <summary>The x-ms-dop-hint header of a cheap Web API call (WhoAmI); null when absent.</summary>
    public async Task<int?> GetWebApiDopHintAsync()
    {
        using var response = await SendWebApiAsync(HttpMethod.Get, "WhoAmI");
        return WebApiTransport.Header(response, "x-ms-dop-hint") is { } h ? (int)h : null;
    }

    public async Task<int> CurrentHintAsync() =>
        HintFromHeader ? (await GetWebApiDopHintAsync() ?? Service.RecommendedDegreesOfParallelism) : Service.RecommendedDegreesOfParallelism;

    /// <summary>Authenticated Web API request. The caller disposes the response.</summary>
    public async Task<HttpResponseMessage> SendWebApiAsync(HttpMethod method, string relativeOrAbsolute, string? jsonBody = null, CancellationToken ct = default)
    {
        var uri = relativeOrAbsolute.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? new Uri(relativeOrAbsolute, UriKind.Absolute)
            : new Uri(WebApiBase + relativeOrAbsolute, UriKind.Absolute);
        using var req = new HttpRequestMessage(method, uri);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await Tokens.GetAsync(ct));
        req.Headers.Add("OData-MaxVersion", "4.0");
        req.Headers.Add("OData-Version", "4.0");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (jsonBody is not null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        return await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
    }

    public void Dispose()
    {
        Http.Dispose();
        Service.Dispose();
    }
}

/// <summary>Cumulative rows written to the spike table across processes. DEV is shared: cap is 50,000 by default.</summary>
internal sealed class RowBudget
{
    private readonly string _path;
    private readonly object _lock = new();
    public int Cap { get; }

    public RowBudget(string path, int cap) { _path = path; Cap = cap; }

    public int Used => File.Exists(_path) && int.TryParse(File.ReadAllText(_path).Trim(), out var n) ? n : 0;

    public void Reserve(int rows, string what)
    {
        lock (_lock)
        {
            var used = Used;
            if (used + rows > Cap)
                throw new InvalidOperationException($"Row budget exceeded: {what} needs {rows}, {used} of {Cap} already used. Raise --row-cap only with the owner's OK.");
            File.WriteAllText(_path, (used + rows).ToString(CultureInfo.InvariantCulture));
        }
    }
}

internal sealed class CsvOut : IDisposable
{
    private readonly StreamWriter _writer;
    public string Path { get; }

    public CsvOut(SpikeContext ctx, string scenario, params string[] header)
    {
        Path = System.IO.Path.Combine(ctx.ResultsDir, $"{scenario}-{DateTime.UtcNow:yyyyMMddTHHmmssZ}.csv");
        _writer = new StreamWriter(Path, append: false, new UTF8Encoding(false));
        _writer.WriteLine(string.Join(',', header));
        _writer.Flush();
    }

    public void Row(params object?[] values)
    {
        var line = string.Join(',', values.Select(Format));
        lock (_writer) { _writer.WriteLine(line); _writer.Flush(); }
    }

    private static string Format(object? v) => v switch
    {
        null => "",
        double d => double.IsNaN(d) ? "" : d.ToString("0.###", CultureInfo.InvariantCulture),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => Quote(v.ToString() ?? ""),
    };

    private static string Quote(string s) =>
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

internal static class GuidV5
{
    // Spike-specific namespace. Name-based (RFC 4122 version 5, SHA-1) so a row's id is derived from
    // source system + source id and a re-run addresses the same row.
    private static readonly Guid Namespace = new("5b1f1f0e-2f0a-4d5e-9a57-3a5a1c6f0003");

    public static Guid For(string sourceSystem, string sourceId) => Compute(Namespace, $"{sourceSystem}|{sourceId}");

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

internal sealed record SpikeRow(
    string SourceSystem, string SourceId, string Name, string? ParentSourceId, string ETag,
    DateTime AsOf, string Event, string Notes, DateTime EventOn, int Count, int Status)
{
    public Guid Id => GuidV5.For(SourceSystem, SourceId);
    public Guid? ParentId => ParentSourceId is null ? null : GuidV5.For(SourceSystem, ParentSourceId);
}

internal static class RowFactory
{
    private static readonly string[] Words =
    {
        "filing", "hearing", "deadline", "response", "notice", "motion", "review", "service", "docket", "term",
        "renewal", "fee", "claim", "order", "report", "agreement", "schedule", "payment", "assignment", "opposition",
    };

    private static uint Fnv(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) { h ^= c; h *= 16777619u; }
        return h;
    }

    public static string SourceId(string tag, int i) => $"{tag}-{i:D8}";

    public static string ParentSourceId(int j) => $"{Names.ParentPrefix}{j:D4}";

    /// <summary>Deterministic synthetic row. Roughly nine in ten rows carry a parent among the seeded PARENT-* rows.</summary>
    public static SpikeRow Make(string tag, int i, string? sourceSystem = null, string? sourceId = null, bool withParent = true)
    {
        var rnd = new Random(unchecked((int)(Fnv(tag) ^ (uint)i * 2654435761u)));
        var id = sourceId ?? SourceId(tag, i);
        var sb = new StringBuilder();
        for (var w = 0; w < 40; w++) sb.Append(Words[rnd.Next(Words.Length)]).Append(' ');
        var parent = withParent && i % 10 != 0 ? ParentSourceId(i % Names.ParentCount) : null;
        return new SpikeRow(
            SourceSystem: sourceSystem ?? Names.Spike,
            SourceId: id,
            Name: $"Spike {id}",
            ParentSourceId: parent,
            ETag: Fnv(id).ToString("x8", CultureInfo.InvariantCulture),
            AsOf: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i),
            Event: $"Synthetic event {i} {sb.ToString(0, Math.Min(sb.Length, 120))}".TrimEnd(),
            Notes: sb.ToString().TrimEnd(),
            EventOn: new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i % 5000),
            Count: rnd.Next(0, 10_000),
            Status: 1 + rnd.Next(4));
    }

    /// <summary>Drops a later row that repeats an earlier row's (source system, source id) within one payload.</summary>
    public static (List<SpikeRow> Rows, int Removed) Dedupe(IEnumerable<SpikeRow> rows)
    {
        var seen = new HashSet<(string, string)>();
        var kept = new List<SpikeRow>();
        var removed = 0;
        foreach (var r in rows)
        {
            if (seen.Add((r.SourceSystem, r.SourceId))) kept.Add(r); else removed++;
        }
        return (kept, removed);
    }
}

internal static class Builders
{
    public static KeyAttributeCollection KeyOf(string system, string id) => new()
    {
        { Names.SourceSystem, system },
        { Names.SourceId, id },
    };

    public static Entity ToEntity(SpikeRow r, Message message, KeyMode keys)
    {
        Entity e;
        var setKeyColumns = true;
        if (message == Message.Create)
        {
            e = keys == KeyMode.Guid ? new Entity(Names.Table, r.Id) : new Entity(Names.Table);
        }
        else if (keys == KeyMode.Alternate)
        {
            e = new Entity(Names.Table, KeyOf(r.SourceSystem, r.SourceId));
            setKeyColumns = false; // Learn: do not put key columns in the row data when upserting by key
        }
        else
        {
            e = new Entity(Names.Table, r.Id);
        }

        if (setKeyColumns)
        {
            e[Names.SourceSystem] = r.SourceSystem;
            e[Names.SourceId] = r.SourceId;
        }
        e["sprk_name"] = r.Name;
        e["sprk_sourceetag"] = r.ETag;
        e["sprk_sourceasof"] = r.AsOf;
        e["sprk_event"] = r.Event;
        e["sprk_notes"] = r.Notes;
        e["sprk_eventon"] = r.EventOn;
        e["sprk_count"] = r.Count;
        e["sprk_status"] = new OptionSetValue(r.Status);
        if (r.ParentSourceId is not null)
        {
            e[Names.Parent] = keys == KeyMode.Guid
                ? new EntityReference(Names.Table, r.ParentId!.Value)
                : new EntityReference(Names.Table, KeyOf(r.SourceSystem, r.ParentSourceId));
        }
        return e;
    }

    public static string KeyLiteral(string system, string id) =>
        $"{Names.EntitySet}({Names.SourceSystem}='{system.Replace("'", "''")}',{Names.SourceId}='{id.Replace("'", "''")}')";

    public static Dictionary<string, object?> ToJson(SpikeRow r, Message message, KeyMode keys)
    {
        var d = new Dictionary<string, object?> { ["@odata.type"] = "Microsoft.Dynamics.CRM." + Names.Table };
        if (message == Message.Upsert)
            d["@odata.id"] = keys == KeyMode.Alternate ? KeyLiteral(r.SourceSystem, r.SourceId) : $"{Names.EntitySet}({r.Id})";
        else if (keys == KeyMode.Guid)
            d[Names.IdAttribute] = r.Id;

        if (!(message == Message.Upsert && keys == KeyMode.Alternate))
        {
            d[Names.SourceSystem] = r.SourceSystem;
            d[Names.SourceId] = r.SourceId;
        }
        d["sprk_name"] = r.Name;
        d["sprk_sourceetag"] = r.ETag;
        d["sprk_sourceasof"] = r.AsOf.ToString("o", CultureInfo.InvariantCulture);
        d["sprk_event"] = r.Event;
        d["sprk_notes"] = r.Notes;
        d["sprk_eventon"] = r.EventOn.ToString("o", CultureInfo.InvariantCulture);
        d["sprk_count"] = r.Count;
        d["sprk_status"] = r.Status;
        if (r.ParentSourceId is not null)
            d[Names.Parent + "@odata.bind"] = keys == KeyMode.Guid
                ? $"/{Names.EntitySet}({r.ParentId})"
                : "/" + KeyLiteral(r.SourceSystem, r.ParentSourceId);
        return d;
    }
}

/// <summary>Result of one request attempt. A throttle is reported, never retried here.</summary>
internal sealed record RequestOutcome
{
    public bool Ok { get; init; }
    public int RowsOk { get; init; }
    public int Created { get; init; } = -1;   // -1: not reported by this message or transport
    public int Updated { get; init; } = -1;
    public double LatencyMs { get; init; }
    public Throttle? Throttled { get; init; }
    public string? ErrorCode { get; init; }
    public string? ErrorText { get; init; }
    public double? TimeRemainingHeader { get; init; }
    public double? BurstRemainingHeader { get; init; }
    public int? DopHintHeader { get; init; }
    public Guid[]? Ids { get; init; }
}

internal sealed record Throttle(int Code, TimeSpan RetryAfter, bool RetryAfterMissing);

internal interface ITransport
{
    string Name { get; }
    Task<RequestOutcome> SendAsync(Message message, IReadOnlyList<SpikeRow> rows, KeyMode keys, CancellationToken ct);
}

internal sealed class SdkTransport : ITransport
{
    private readonly SpikeContext _ctx;
    public SdkTransport(SpikeContext ctx) => _ctx = ctx;
    public string Name => "sdk";

    public async Task<RequestOutcome> SendAsync(Message message, IReadOnlyList<SpikeRow> rows, KeyMode keys, CancellationToken ct)
    {
        var targets = new EntityCollection(rows.Select(r => Builders.ToEntity(r, message, keys)).ToList()) { EntityName = Names.Table };
        OrganizationRequest request = message == Message.Create
            ? new CreateMultipleRequest { Targets = targets }
            : new UpsertMultipleRequest { Targets = targets };
        var sw = Stopwatch.StartNew();
        try
        {
            var response = await _ctx.Service.ExecuteAsync(request, ct);
            sw.Stop();
            var latency = sw.Elapsed.TotalMilliseconds;
            return response switch
            {
                CreateMultipleResponse c => new RequestOutcome { Ok = true, RowsOk = c.Ids.Length, Created = c.Ids.Length, LatencyMs = latency, Ids = c.Ids },
                UpsertMultipleResponse u => new RequestOutcome
                {
                    Ok = true,
                    RowsOk = u.Results.Length,
                    LatencyMs = latency,
                    Created = u.Results.Count(x => x.RecordCreated),
                    Updated = u.Results.Count(x => !x.RecordCreated),
                },
                _ => new RequestOutcome { Ok = true, RowsOk = rows.Count, LatencyMs = latency },
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return Classify(ex, sw.Elapsed.TotalMilliseconds);
        }
    }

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
        // Fallback: the SDK may wrap the fault (for example in DataverseOperationException) and drop the typed detail.
        // Recognise the three service protection codes in the text, and a Retry-After kept in Exception.Data.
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

internal sealed class WebApiTransport : ITransport
{
    private readonly SpikeContext _ctx;
    public WebApiTransport(SpikeContext ctx) => _ctx = ctx;
    public string Name => "webapi";

    public async Task<RequestOutcome> SendAsync(Message message, IReadOnlyList<SpikeRow> rows, KeyMode keys, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["Targets"] = rows.Select(r => Builders.ToJson(r, message, keys)).ToList(),
        });
        var action = message == Message.Create ? "CreateMultiple" : "UpsertMultiple";
        var sw = Stopwatch.StartNew();
        try
        {
            using var response = await _ctx.SendWebApiAsync(HttpMethod.Post, $"{Names.EntitySet}/Microsoft.Dynamics.CRM.{action}", body, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            sw.Stop();
            return Interpret(response, text, rows.Count, message, sw.Elapsed.TotalMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            sw.Stop();
            return new RequestOutcome { LatencyMs = sw.Elapsed.TotalMilliseconds, ErrorCode = "client", ErrorText = SdkTransport.Short(ex.Message) };
        }
    }

    internal static RequestOutcome Interpret(HttpResponseMessage response, string text, int rowCount, Message message, double latencyMs)
    {
        double? remaining = Header(response, "x-ms-ratelimit-time-remaining-xrm-requests");
        double? burst = Header(response, "x-ms-ratelimit-burst-remaining-xrm-requests");
        int? dop = Header(response, "x-ms-dop-hint") is { } h ? (int)h : null;

        if (response.IsSuccessStatusCode)
        {
            Guid[]? ids = null;
            if (message == Message.Create && text.Length > 0)
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("Ids", out var arr))
                    ids = arr.EnumerateArray().Select(x => x.GetGuid()).ToArray();
            }
            return new RequestOutcome
            {
                Ok = true,
                RowsOk = rowCount,
                LatencyMs = latencyMs,
                Ids = ids,
                Created = ids?.Length ?? -1,
                TimeRemainingHeader = remaining,
                BurstRemainingHeader = burst,
                DopHintHeader = dop,
            };
        }

        var code = ErrorCodeFromBody(text, out var messageText);
        if (response.StatusCode == HttpStatusCode.TooManyRequests || ThrottleCodes.IsThrottle(code))
        {
            var after = response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero;
            return new RequestOutcome
            {
                LatencyMs = latencyMs,
                ErrorCode = code.ToString(CultureInfo.InvariantCulture),
                TimeRemainingHeader = remaining,
                BurstRemainingHeader = burst,
                DopHintHeader = dop,
                Throttled = new Throttle(code, after, response.Headers.RetryAfter?.Delta is null),
            };
        }
        return new RequestOutcome
        {
            LatencyMs = latencyMs,
            ErrorCode = code != 0 ? code.ToString(CultureInfo.InvariantCulture) : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture),
            ErrorText = SdkTransport.Short(messageText),
            TimeRemainingHeader = remaining,
            BurstRemainingHeader = burst,
            DopHintHeader = dop,
        };
    }

    internal static double? Header(HttpResponseMessage r, string name) =>
        r.Headers.TryGetValues(name, out var v) && double.TryParse(v.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// <summary>Web API error body {"error":{"code":"0x80072321","message":"..."}} to a signed int code (0 when unknown).</summary>
    internal static int ErrorCodeFromBody(string text, out string message)
    {
        message = "";
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("error", out var err)) return 0;
            message = err.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            var raw = err.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(raw[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u))
                return unchecked((int)u);
            return 0;
        }
        catch (JsonException) { return 0; }
    }
}
