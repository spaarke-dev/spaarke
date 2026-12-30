using System.Text.Json;
using System.Text.Json.Nodes;
using Docketing.InterpreterEval;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

// Runs the corpus through the interpreter and writes one row per item: ids, codes and scores, never text (ADR-015).
//   --backend oracle|degraded|replay|live   --out <rows.jsonl>   [--recording <file>]   [--max-calls <n>]
// Only "live" calls a model. It needs the owner's go, and refuses to start when it could make more calls than --max-calls.
var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 0; i + 1 < args.Length; i += 2)
{
    arguments[args[i]] = args[i + 1];
}

var backend = arguments.GetValueOrDefault("--backend");
if (args.Length % 2 != 0 || backend is not ("oracle" or "degraded" or "replay" or "live") || !arguments.TryGetValue("--out", out var output))
{
    Console.Error.WriteLine("usage: --backend oracle|degraded|replay|live --out <file> [--recording <file>] [--max-calls <n>]");
    return 2;
}

var repo = Corpus.RepoRoot();
var corpus = Corpus.Load(repo);
var action = Corpus.Action(repo);
var actionVersion = DocketActionVersion.Of(action);
var usesRecording = backend is "replay" or "live";
if (usesRecording && !arguments.ContainsKey("--recording"))
{
    Console.Error.WriteLine($"{backend} needs --recording <file>");
    return 2;
}

using var recording = usesRecording ? Recording.Open(arguments["--recording"], append: backend == "live", actionVersion) : null;

// The model: the one named, else the one recorded, else the product's default. A recording holds for one model only.
var models = new DocumentIntelligenceOptions();
models.FastModel = Live.NamedModel ?? recording?.Model ?? models.FastModel;
IOpenAiClient? live = null;
if (backend == "live")
{
    var missing = corpus.Items.Count(i => !recording!.Has(i.Id));
    if (!int.TryParse(arguments.GetValueOrDefault("--max-calls"), out var max) || missing > max)
    {
        Console.Error.WriteLine($"a live run would make up to {missing} model calls: pass --max-calls {missing} once the owner has approved it");
        return 2;
    }

    live = Live.Client(models);
}

// Every candidate gets the fixed high threshold (U-11), so the band shows what would be pre-selected if its type were calibrated
// with the model that answered and this Action. Which model and Action version gave the answers is in the rows' meta, and gate.py decides on them.
const string calibratedModel = "eval";
var options = new DocketInterpreterOptions { Enabled = true, CalibratedModel = calibratedModel, CalibratedActionVersion = actionVersion };
foreach (var code in corpus.Items.SelectMany(i => i.Request.Candidates).Select(c => c.Code).Distinct())
{
    options.HighThresholds[code] = 0.999;
}

// A live run shares its deployment's rate limit with the product: one call at a time, with a pause before each.
var parallel = live is null ? 4 : 1;
var rows = new JsonObject[corpus.Items.Count];
await Parallel.ForEachAsync(Enumerable.Range(0, rows.Length), new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (index, ct) =>
{
    var item = corpus.Items[index];
    Func<Task<StructuredCompletion>> answer = () => Task.FromResult(Answers.Oracle(item, degraded: backend == "degraded" && index % 5 == 0, notOffered: index % 10 == 0));
    StructuredCompletion? raw = null;
    var client = ModelStub.Create(async (request, call) =>
    {
        var given = recording is null
            ? await answer()
            : await recording.AnswerAsync(item.Id, request, models.FastModel, live is null ? null : async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return await call(live);
            });
        return raw = given with { Model = calibratedModel };
    });
    var runner = new ActionRunner(client, new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<ActionRunner>.Instance, Options.Create(models));
    var interpreter = new DocketSignalInterpreter(new FixedAction(action), runner, Options.Create(options), NullLogger<DocketSignalInterpreter>.Instance);

    var result = await interpreter.InterpretAsync(item.Request, ct);

    // A refused answer has neither code nor score in the result, but a confident one is still an error the gate must count.
    var predicted = result.ActionTypeCode ?? (result.Outcome == DocketInterpretationOutcome.Abstained ? DocketSignalInterpreter.NoneCode : null);
    var score = result.Score;
    if (predicted is null && raw is not null)
    {
        predicted = Answers.CodeOf(raw, item.Request.Candidates.Select(c => c.Code));
        score = predicted is null ? null : FieldProbability.Of(raw, DocketSignalInterpreter.CodeField);
    }

    rows[index] = new JsonObject
    {
        ["id"] = item.Id,
        ["notice"] = item.IsNotice,
        ["group"] = item.Group,
        ["expected"] = item.Expected,
        ["predicted"] = predicted,
        ["score"] = score,
        ["band"] = result.Band.ToString(),
        ["failedChecks"] = new JsonArray(result.FailedChecks.Select(c => (JsonNode)c).ToArray()),
        ["failure"] = result.FailureCode,
    };
});

// Without every item the gate would pass on what is not there, such as a non-notice that was never asked.
if (recording is { Stale: > 0 } or { Missing: > 0 })
{
    Console.Error.WriteLine($"{recording.Stale} recorded answers are for another request or model (the Action, its schema, the candidates or an item changed), "
        + $"{recording.Missing} items have no answer: complete the recording first");
    return 1;
}

var meta = new JsonObject
{
    ["backend"] = backend,
    ["actionVersion"] = actionVersion,
    ["model"] = usesRecording ? models.FastModel : null,
    ["answeredBy"] = recording is null ? null : new JsonArray(recording.AnsweredBy.Select(m => (JsonNode)m).ToArray()),
    ["answeredFor"] = recording is null ? null : new JsonArray(recording.ActionVersions.Select(v => (JsonNode)v).ToArray()),
    ["lineEndings"] = recording is null ? null : new JsonArray(recording.LineEndings.Select(e => (JsonNode)e).ToArray()),
    ["modelTier"] = options.PinnedModelTier.ToString(),
    ["candidates"] = new JsonArray(options.HighThresholds.Keys.Order(StringComparer.Ordinal).Select(c => (JsonNode)c).ToArray()),
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
await File.WriteAllLinesAsync(output, rows.Prepend(new JsonObject { ["meta"] = meta }).Select(r => r.ToJsonString()));
Console.WriteLine($"{backend}: {rows.Length} items, {rows.Count(r => r["failure"] is not null)} without an answer");
return 0;
