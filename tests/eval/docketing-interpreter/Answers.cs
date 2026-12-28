using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Docketing.InterpreterEval;

/// <summary>Answers made from the labels.</summary>
internal static class Answers
{
    /// <summary>Stands for any code that was not offered. The code itself is the model's own text, so it is never written to a row (ADR-015).</summary>
    public const string NotOffered = "NOT_OFFERED";

    /// <summary>The code of an answer the interpreter refused, or null when the answer has none.</summary>
    public static string? CodeOf(StructuredCompletion answer, IEnumerable<string> candidates)
    {
        try
        {
            using var json = JsonDocument.Parse(answer.Json);
            return json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty(DocketSignalInterpreter.CodeField, out var field) && field.ValueKind == JsonValueKind.String
                ? candidates.Append(DocketSignalInterpreter.NoneCode).FirstOrDefault(field.ValueEquals) ?? NotOffered
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The right answer with full probability; <paramref name="degraded"/> gives a confident wrong one, to prove the gate fails:
    /// another candidate, or a code that was <paramref name="notOffered"/>.</summary>
    public static StructuredCompletion Oracle(EvalItem item, bool degraded, bool notOffered)
    {
        var label = item.Label;
        var code = !degraded ? item.Expected : notOffered ? "XX.NOT.OFFERED" : item.Request.Candidates.First(c => c.Code != item.Expected).Code;
        var answer = new JsonObject { ["actionTypeCode"] = code, ["actionTypeQuote"] = "", ["confidence"] = 1.0 };
        if (label.TryGetProperty("recognition", out var recognition))
        {
            // A notice with neither code nor title has no labelled phrase: any passage of it will do, here the line that holds its date.
            var signals = recognition.GetProperty("signals");
            answer["actionTypeQuote"] = signals.GetArrayLength() > 0 ? Quote(signals[0]) : LineOf(item.Request.Parts, label.GetProperty("baseDate"));
        }

        Add("baseDate", "baseDateKind", "kind", "baseDateValue", "value", "baseDateQuote");
        Add("assetMatch", "assetNumberKind", "numberKind", "assetNumberNormalised", "normalised", "assetNumberQuote");
        answer["facts"] = new JsonArray();
        var json = answer.ToJsonString();
        return new StructuredCompletion(json, [new CompletionToken(Encoding.UTF8.GetBytes(json), 0)]);

        void Add(string property, string kindName, string kind, string valueName, string value, string quoteName)
        {
            var has = label.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.Object;
            answer[kindName] = has ? field.GetProperty(kind).GetString() : "NONE";
            answer[valueName] = has ? field.GetProperty(value).GetString() : "";
            answer[quoteName] = has ? Quote(field) : "";
        }

        static string LineOf(IReadOnlyList<DocketSourcePart> parts, JsonElement field)
        {
            var span = field.GetProperty("span");
            var text = parts.Single(p => p.Name == span.GetProperty("part").GetString()).Text;
            return text.Split('\n').First(line => line.Contains(Quote(field), StringComparison.Ordinal)).Trim();
        }

        static string Quote(JsonElement field) => field.GetProperty("span").GetProperty("text").GetString()!;
    }
}

/// <summary>The model answers of one live run, one line per item. An answer is reused only for exactly the request it was given for.</summary>
internal sealed class Recording : IDisposable
{
    private sealed record Line(string Id, string Request, string Model, string Json, int[] Bytes, double[] LogProbs, string? AnsweredBy = null, string? ActionVersion = null, string? LineEndings = null);

    private readonly Dictionary<string, Line> _lines = new(StringComparer.Ordinal);
    private readonly StreamWriter? _writer;
    private readonly Lock _gate = new();
    private readonly HashSet<string> _answeredBy = new(StringComparer.Ordinal);
    private readonly HashSet<string> _actionVersions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lineEndings = new(StringComparer.Ordinal);
    private readonly string? _actionVersion;
    private int _stale;
    private int _missing;

    private Recording(string path, bool append, string? actionVersion)
    {
        _actionVersion = actionVersion;
        if (File.Exists(path))
        {
            foreach (var line in File.ReadLines(path).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<Line>(l)!))
            {
                _lines[line.Id] = line;
            }
        }

        _writer = append ? new StreamWriter(path, append: true) { AutoFlush = true, NewLine = "\n" } : null;
    }

    /// <summary>Recorded answers whose request or model no longer matches.</summary>
    public int Stale => _stale;

    /// <summary>Items without a recorded answer, a failed live call included.</summary>
    public int Missing => _missing;

    /// <summary>The model that gave the recorded answers, or null when there are none.</summary>
    public string? Model => _lines.Values.Select(l => l.Model).Distinct().SingleOrDefault();

    /// <summary>The models that gave the answers used in this run, as the service named them; "" for an answer recorded without one.</summary>
    public IReadOnlyList<string> AnsweredBy => [.. _answeredBy.Order(StringComparer.Ordinal)];

    /// <summary>The Action versions the answers used in this run were given for; "" for an answer recorded without one.</summary>
    public IReadOnlyList<string> ActionVersions => [.. _actionVersions.Order(StringComparer.Ordinal)];

    /// <summary>The line endings of the requests the answers used in this run were given for: "linux", as a server sends them, or "windows".</summary>
    public IReadOnlyList<string> LineEndings => [.. _lineEndings.Order(StringComparer.Ordinal)];

    /// <param name="path">The recording.</param>
    /// <param name="append">Whether new answers may be added.</param>
    /// <param name="actionVersion">The version of the Action that runs now, stored with each new answer.</param>
    public static Recording Open(string path, bool append, string? actionVersion) =>
        append || File.Exists(path) ? new Recording(path, append, actionVersion) : throw new FileNotFoundException("no recording", path);

    public bool Has(string id) => _lines.ContainsKey(id);

    /// <summary>The recorded answer, else the live one (recorded at once, so a stopped run continues without paying twice), else no answer.</summary>
    public async Task<StructuredCompletion> AnswerAsync(string id, ModelRequest request, string model, Func<Task<StructuredCompletion>>? live)
    {
        if (_lines.TryGetValue(id, out var line))
        {
            // Only an answer that is marked is compared with the Windows form; it never supports a threshold (gate.py).
            var windows = line.LineEndings == "windows";
            if (line.Request != Corpus.Hash(windows ? request.WindowsText : request.Text) || line.Model != model)
            {
                Interlocked.Increment(ref _stale);
                throw new InvalidOperationException("stale recording");
            }

            var utf8 = Encoding.UTF8.GetBytes(line.Json);
            var tokens = new List<CompletionToken>(line.Bytes.Length);
            var position = 0;
            foreach (var (length, logProb) in line.Bytes.Zip(line.LogProbs))
            {
                tokens.Add(new CompletionToken(utf8.AsMemory(position, length), logProb));
                position += length;
            }

            Note(line.AnsweredBy, line.ActionVersion, windows ? "windows" : "linux");
            return new StructuredCompletion(line.Json, tokens, line.AnsweredBy);
        }

        StructuredCompletion answer;
        try
        {
            answer = live is null ? throw new InvalidOperationException("not recorded") : await live();
        }
        catch
        {
            Interlocked.Increment(ref _missing);
            throw;
        }

        var recorded = new Line(id, Corpus.Hash(request.Text), model, answer.Json, answer.Tokens.Select(t => t.Utf8.Length).ToArray(), answer.Tokens.Select(t => t.LogProbability).ToArray(), answer.Model, _actionVersion);
        lock (_gate)
        {
            _writer!.WriteLine(JsonSerializer.Serialize(recorded));
        }

        Note(answer.Model, _actionVersion, "linux");

        return answer;
    }

    private void Note(string? answeredBy, string? actionVersion, string lineEndings)
    {
        lock (_gate)
        {
            _answeredBy.Add(answeredBy ?? "");
            _actionVersions.Add(actionVersion ?? "");
            _lineEndings.Add(lineEndings);
        }
    }

    public void Dispose() => _writer?.Dispose();
}

/// <summary>
/// Everything one request holds except the model. The prompt has Linux line endings on every system: the scored run of the
/// Action runner sees to that, and the eval refuses any other.
/// </summary>
internal sealed record ModelRequest(string Prompt, string Rest)
{
    public string Text => $"{Prompt}\n{Rest}";

    /// <summary>The request as the first recording was made on Windows: CRLF everywhere but in the Input section, which is always LF.</summary>
    public string WindowsText
    {
        get
        {
            var start = Prompt.IndexOf("\n## Input\n\n{", StringComparison.Ordinal) + 1;
            var end = Prompt.IndexOf("\n}\n", start, StringComparison.Ordinal) + 3;
            return start == 0 || end < start ? Text : $"{Crlf(Prompt[..start])}{Prompt[start..end]}{Crlf(Prompt[end..])}\n{Rest}";

            static string Crlf(string text) => text.Replace("\n", "\r\n", StringComparison.Ordinal);
        }
    }
}

/// <summary>A model client that answers only the scored structured completion; anything else the interpreter might call is a failure.</summary>
internal class ModelStub : DispatchProxy
{
    private Func<ModelRequest, Func<IOpenAiClient, Task<StructuredCompletion>>, Task<StructuredCompletion>> _answer = null!;

    /// <param name="answer">Gets the request, and the same call to make on a real client.</param>
    public static IOpenAiClient Create(Func<ModelRequest, Func<IOpenAiClient, Task<StructuredCompletion>>, Task<StructuredCompletion>> answer)
    {
        var proxy = Create<IOpenAiClient, ModelStub>();
        ((ModelStub)(object)proxy)._answer = answer;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method?.Name != nameof(IOpenAiClient.GetStructuredCompletionWithProbabilitiesAsync))
        {
            throw new NotSupportedException(method?.Name);
        }

        // Not repaired here: the interpreter must send the same request from every system, or a threshold would hold for another one.
        var prompt = (string)args![0]!;
        if (prompt.Contains('\r'))
        {
            throw new InvalidOperationException("the prompt holds Windows line endings");
        }

        return _answer(new ModelRequest(prompt, $"{args[1]}\n{args[2]}\n{args[4]}\n{args[5]}"), client => (Task<StructuredCompletion>)method.Invoke(client, args)!);
    }
}

/// <summary>The real client, for the one backend that calls a model.</summary>
internal static class Live
{
    /// <summary>The deployment behind the Fast tier when the environment names it.</summary>
    public static string? NamedModel => Environment.GetEnvironmentVariable("INTERPRETER_EVAL_FAST_MODEL") is { Length: > 0 } model ? model : null;

    public static IOpenAiClient Client(DocumentIntelligenceOptions options)
    {
        options.OpenAiEndpoint = Environment.GetEnvironmentVariable("INTERPRETER_EVAL_OPENAI_ENDPOINT") is { Length: > 0 } endpoint
            ? endpoint : throw new InvalidOperationException("set INTERPRETER_EVAL_OPENAI_ENDPOINT");
        return new OpenAiClient(Options.Create(options), NullLogger<OpenAiClient>.Instance, managedIdentityCredential: new AzureCliCredential());
    }
}
