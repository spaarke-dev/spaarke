// =====================================================================================
//  Docketing perf harness, task 017 (M4, M5, M7) PROTOTYPE core. The docket build (task 415) and the impact preview (task 414) do not exist
//  yet; this file is what the m4, m7 and dry-eval commands share: the release (the real bundle, read with the BFF's own reader and index),
//  the mapping of a synthetic sprk_ipright row onto the IP fact contract shape, the per-right trigger choice, the Evaluator call, the
//  chunk plan and the deterministic row names. Everything here is OFFLINE (no Dataverse call): the commands feed it rights read from DEV, the
//  dry-eval command and the selftest feed it the same rows built in memory (Rows.Right).
//  Every result of the commands that use it is "prototype, DEV, provisional".
// =====================================================================================

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using NodaTime;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Model;
using Spaarke.Rules.Plans;
using Sprk.Bff.Api.Services.Rules.Store;

namespace Spaarke.Docketing.PerfHarness;

internal static class Hash
{
    /// <summary>FNV-1a, 32 bit: a stable, culture-free hash for deterministic synthetic choices.</summary>
    public static uint Fnv(string s)
    {
        var h = 2166136261u;
        foreach (var c in s) { h ^= c; h *= 16777619u; }
        return h;
    }
}

/// <summary>Where the real content lives and how the release is read. The same bundle task 017 M1 (tests/perf/docketing/Benchmarks) measures.</summary>
internal static class DocketContent
{
    public const string ReleaseFolder = "2027.Q1-full-draft2";
    public const string EvalPathIndex = "index";
    public const string EvalPathAll = "all";

    /// <summary>The repository root: the folder that holds content/docketing/releases/{release}/bundle.json, found above the executable, or --content-root.</summary>
    public static string Root(Args args)
    {
        if (args.Get("content-root") is { } given)
            return File.Exists(BundlePath(given)) ? given : throw new ArgumentException($"--content-root '{given}' has no content/docketing/releases/{ReleaseFolder}/bundle.json.");
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
                if (File.Exists(BundlePath(d.FullName))) return d.FullName;
        throw new InvalidOperationException($"The repository root (content/docketing/releases/{ReleaseFolder}/bundle.json) was not found above {AppContext.BaseDirectory}. Pass --content-root <repo root>.");
    }

    public static string BundlePath(string root) => Path.Combine(root, "content", "docketing", "releases", ReleaseFolder, "bundle.json");

    public static string FactsFolder(string root) => Path.Combine(root, "content", "docketing", "golden", "facts");

    public static string ResultsDir(Args args)
    {
        var dir = args.Get("results");
        if (dir is null)
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && dir is null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "Docketing.PerfHarness.csproj"))) dir = Path.Combine(d.FullName, "results");
        dir ??= Path.Combine(Directory.GetCurrentDirectory(), "results");
        Directory.CreateDirectory(dir);
        return dir;
    }
}

/// <summary>The rules a right of an (office, IP type) key can trigger: the cycle (renewal, annuity, maintenance) start triggers and the other (prosecution deadline) triggers.</summary>
internal sealed record KeyTriggers(string[] Cycle, string[] Outstanding);

/// <summary>A loaded release: the content, the BFF's own compiled index, and the trigger lists per key.</summary>
internal sealed class ReleaseSet
{
    public static readonly Instant KnownAt = Instant.FromUtc(2026, 12, 22, 0, 0);
    private readonly ConcurrentDictionary<(string Office, ContentIpType IpType), KeyTriggers> _keys = new();

    private ReleaseSet(string name, ReleaseBundleContent content, CompiledRuleIndex index)
    {
        Name = name;
        Content = content;
        Index = index;
    }

    public string Name { get; }
    public ReleaseBundleContent Content { get; }
    public CompiledRuleIndex Index { get; }

    public static ReleaseSet Load(string name, byte[] bundle)
    {
        var load = ReleaseBundleReader.Read(bundle);
        var content = load.Content ?? throw new InvalidOperationException("The bundle did not load: " + string.Join("; ", load.Problems));
        return new ReleaseSet(name, content, CompiledRuleIndex.Build(new CompiledIndexKey("perf", "docketing/full/" + name, "sha256:perf", "perf"), content));
    }

    public KeyTriggers TriggersFor(string office, ContentIpType ipType) => _keys.GetOrAdd((office, ipType), key =>
    {
        var cycle = new SortedSet<string>(StringComparer.Ordinal);
        var other = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in Content.Rules)
        {
            var d = rule.Document;
            if (d.Match.Trigger is not ActionTypeTrigger trigger || !d.Scope.IpTypes.Contains(key.IpType)) continue;
            if (!d.Scope.Offices.Contains(key.Office, StringComparer.Ordinal) && !d.Scope.Offices.Contains("ANY", StringComparer.Ordinal)) continue;
            if (d.RuleType == RuleType.CycleSchedule) cycle.Add(trigger.Code);
            else if (d.RuleType == RuleType.DeadlineFamily) other.Add(trigger.Code);
        }
        return new KeyTriggers(cycle.ToArray(), other.ToArray());
    });
}

internal enum ChangeMode { Shift, Disable }

/// <summary>
/// The NEW release of the m7 impact preview: the real bundle with every US patent rule changed. Two changes, both cheap:
/// <b>shift</b> adds one day to every <c>plus</c> period step of the rule's formulas and raises the rule version by one (a changed rule: due dates move);
/// <b>disable</b> drops the rule from the bundle (a closed rule: its Tasks disappear). A "US patent rule" is a rule whose scope lists office US and IP type PATENT.
/// </summary>
internal static class BundleChange
{
    private static readonly Regex Period = new(@"^P(?:(\d+)Y)?(?:(\d+)M)?(?:(\d+)W)?(?:(\d+)D)?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsUsPatent(JsonObject rule) =>
        rule["scope"] is JsonObject scope
        && scope["offices"] is JsonArray offices && offices.Any(o => (string?)o == "US")
        && scope["ipTypes"] is JsonArray ipTypes && ipTypes.Any(t => (string?)t == "PATENT");

    /// <summary>Returns the changed bundle bytes, the number of rules changed (or dropped) and the number of period steps shifted.</summary>
    public static (byte[] Bytes, int Rules, int Steps) Apply(byte[] bundle, ChangeMode mode)
    {
        var root = JsonNode.Parse(bundle)!.AsObject();
        var artifacts = root["artifacts"]!.AsArray();
        var rules = 0;
        var steps = 0;
        for (var i = artifacts.Count - 1; i >= 0; i--)
        {
            var artifact = artifacts[i]!.AsObject();
            if ((string?)artifact["kind"] != "rule" || artifact["content"] is not JsonObject rule || !IsUsPatent(rule)) continue;
            rules++;
            if (mode == ChangeMode.Disable) { artifacts.RemoveAt(i); continue; }
            steps += ShiftPlus(rule);
            rule["version"] = (int)rule["version"]! + 1;
        }
        return (Encoding.UTF8.GetBytes(root.ToJsonString()), rules, steps);
    }

    /// <summary>Adds one day to every {op: plus, period: P...} step below <paramref name="node"/>; returns how many were shifted. Periods with a time part or a parameter are left alone.</summary>
    public static int ShiftPlus(JsonNode? node)
    {
        var shifted = 0;
        switch (node)
        {
            case JsonObject o:
                if ((string?)o["op"] == "plus" && o["period"] is JsonValue pv && pv.TryGetValue<string>(out var text) && ShiftPeriod(text) is { } moved)
                {
                    o["period"] = moved;
                    shifted++;
                }
                foreach (var child in o.Select(kv => kv.Value).ToList()) shifted += ShiftPlus(child);
                break;
            case JsonArray a:
                foreach (var child in a) shifted += ShiftPlus(child);
                break;
        }
        return shifted;
    }

    /// <summary>"P3M" becomes "P3M1D", "P2W3D" becomes "P2W4D". Null for a text that is not a plain date period.</summary>
    public static string? ShiftPeriod(string period)
    {
        var m = Period.Match(period);
        if (!m.Success || period == "P") return null;
        var days = m.Groups[4].Success ? int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
        var sb = new StringBuilder("P");
        if (m.Groups[1].Success) sb.Append(m.Groups[1].Value).Append('Y');
        if (m.Groups[2].Success) sb.Append(m.Groups[2].Value).Append('M');
        if (m.Groups[3].Success) sb.Append(m.Groups[3].Value).Append('W');
        sb.Append((days + 1).ToString(CultureInfo.InvariantCulture)).Append('D');
        return sb.ToString();
    }
}

/// <summary>The columns of a synthetic sprk_ipright row that the fact mapping reads. Built from a DEV row or from the in-memory builder (Rows.Right).</summary>
internal sealed record RightRow(Guid Id, int Index, int IpTypeCode, string State, DateTime? Filing, DateTime? Expiry, DateTime? NextRenewal, Guid? FamilyId)
{
    public static readonly string[] Columns = { "sprk_name", "sprk_iptype", "sprk_familyid", "sprk_filingdate", "sprk_expirydate", "sprk_nextrenewaldate", "sprk_officestatuscode", Names.SourceId };

    public bool InForce => State == "INFORCE";

    public string IpTypeName => IpTypeCode switch { 659490000 => "PATENT", 659490003 => "TRADEMARK", 659490002 => "DESIGN", _ => throw new InvalidOperationException($"Unknown sprk_iptype {IpTypeCode}.") };

    public ContentIpType ContentType => IpTypeCode switch { 659490000 => ContentIpType.Patent, 659490003 => ContentIpType.Trademark, 659490002 => ContentIpType.Design, _ => throw new InvalidOperationException($"Unknown sprk_iptype {IpTypeCode}.") };

    public static RightRow From(Entity e)
    {
        var sourceId = e.GetAttributeValue<string>(Names.SourceId) ?? throw new InvalidOperationException("A right has no sprk_sourceid.");
        if (sourceId.Length < 2 || sourceId[0] != 'R' || !int.TryParse(sourceId.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            throw new InvalidOperationException($"sprk_sourceid '{sourceId}' is not a synthetic right id (R + digits).");
        return new RightRow(
            e.Id,
            index,
            e.GetAttributeValue<OptionSetValue>("sprk_iptype")?.Value ?? throw new InvalidOperationException($"Right {sourceId} has no sprk_iptype."),
            e.GetAttributeValue<string>("sprk_officestatuscode") ?? "",
            e.GetAttributeValue<DateTime?>("sprk_filingdate"),
            e.GetAttributeValue<DateTime?>("sprk_expirydate"),
            e.GetAttributeValue<DateTime?>("sprk_nextrenewaldate"),
            e.GetAttributeValue<EntityReference>("sprk_familyid")?.Id);
    }
}

/// <summary>One mapped right: the office, IP type, the facts the evaluator reads and the dates the Action base dates come from.</summary>
internal sealed record MappedRight(string Office, ContentIpType IpType, FactSnapshot Facts, LocalDate Filing, LocalDate? Grant);

/// <summary>
/// Maps a sprk_ipright row onto the IP fact contract (1.3.0) document shape the golden fixtures use, then reads it with the engine's one document
/// reader (IpFactDocument.Read). The template is the golden fixture of the right's IP type and state; the columns the row has overwrite the template.
/// <para><b>Gaps</b> (the synthetic row has no column for these, so each is derived or taken from the template, never read): the office (hash of the
/// source id: --us-share percent US, the rest spread over EP, GB, DE, JP, CN, CA, FR, AU); the filing type (US-PAT-UTIL, US-TM-APP, US-DES-APP for
/// US, XX-*-APP otherwise; route NATIONAL; kind ORIGINAL); the stage (FILED or EXAMINATION when active, GRANTED or REGISTERED in force); grant and
/// registration dates (a hash-chosen day between filing and as-of); the entity size of a patent (hash: SMALL, LARGE or MICRO); and everything the
/// IP module owns that a rule may read beyond that: parent and parent chain (always null and empty), links (empty), classes, design items and
/// designations (the template's), parties, renewal state (null) and the standing renewal instruction (default ASK). No priority date, so
/// priority-anchored rules report the missing fact.</para>
/// </summary>
internal sealed class RightMapper
{
    public static readonly string[] OtherOffices = { "EP", "GB", "DE", "JP", "CN", "CA", "FR", "AU" };
    private readonly Dictionary<string, JsonObject> _templates = new(StringComparer.Ordinal);

    public RightMapper(string factsFolder, int usSharePercent)
    {
        if (usSharePercent is < 0 or > 100) throw new ArgumentException("--us-share is a percentage, 0 to 100.");
        UsSharePercent = usSharePercent;
        foreach (var file in new[] { "patent-us-continuation", "trademark-us-application", "renewal-due-trademark-us", "design-eu-registered" })
        {
            var path = Path.Combine(factsFolder, file + ".json");
            _templates[file] = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        }
    }

    public int UsSharePercent { get; }

    public string OfficeFor(RightRow r)
    {
        var h = Hash.Fnv("O" + r.Index.ToString(CultureInfo.InvariantCulture));
        return h % 100 < UsSharePercent ? "US" : OtherOffices[(int)((h / 100) % (uint)OtherOffices.Length)];
    }

    private JsonObject Template(RightRow r) => r.IpTypeCode switch
    {
        659490000 => _templates["patent-us-continuation"],
        659490003 => r.InForce ? _templates["renewal-due-trademark-us"] : _templates["trademark-us-application"],
        659490002 => _templates["design-eu-registered"],
        _ => throw new InvalidOperationException($"Unknown sprk_iptype {r.IpTypeCode}."),
    };

    private static string Iso(LocalDate d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static LocalDate Local(DateTime d) => new(d.Year, d.Month, d.Day);

    /// <summary>The fact document (contract JSON) of a right as of <paramref name="asOf"/>. Public so the selftest can check the shape.</summary>
    public (JsonObject Document, string Office, LocalDate Filing, LocalDate? Grant) BuildDocument(RightRow r, LocalDate asOf)
    {
        var office = OfficeFor(r);
        var us = office == "US";
        var h = Hash.Fnv("F" + r.Index.ToString(CultureInfo.InvariantCulture));
        var o = (JsonObject)Template(r).DeepClone();
        o.Remove("_fixture");

        var filing = r.Filing is { } f ? Local(f) : asOf.PlusDays(-365);
        LocalDate? grant = null;
        if (r.InForce)
        {
            var span = Math.Max(1, Period.Between(filing, asOf, PeriodUnits.Days).Days - 1);
            grant = filing.PlusDays(1 + (int)(h % (uint)span));
        }

        var type = r.IpTypeName;
        o["rightId"] = r.Id.ToString("D", CultureInfo.InvariantCulture);
        o["asOf"] = Iso(asOf) + "T09:00:00Z";
        o["ipType"] = type;
        var filingType = o["filingType"]!.AsObject();
        filingType["code"] = type switch
        {
            "PATENT" => us ? "US-PAT-UTIL" : "XX-PAT-APP",
            "TRADEMARK" => us ? "US-TM-APP" : "XX-TM-APP",
            _ => us ? "US-DES-APP" : "XX-DES-APP",
        };
        filingType["routeCode"] = "NATIONAL";
        filingType["filingKindCode"] = "ORIGINAL";
        filingType["subtypeCode"] = type == "PATENT" ? "UTILITY" : null;
        o["office"]!.AsObject()["st3Code"] = office;

        var status = o["status"]!.AsObject();
        status["lifecycle"] = r.InForce ? "IN_FORCE" : "PENDING";
        status["stageCode"] = r.InForce ? (type == "PATENT" ? "GRANTED" : "REGISTERED") : (h % 2 == 0 ? "FILED" : "EXAMINATION");
        status["st27State"] = "ACTIVE";

        var dates = o["dates"]!.AsObject();
        dates["filing"] = Iso(filing);
        dates["earliestPriority"] = null;
        dates["publication"] = null;
        dates["grant"] = type == "PATENT" && grant is { } g ? Iso(g) : null;
        dates["registration"] = type != "PATENT" && grant is { } rg ? Iso(rg) : null;
        dates["designation"] = null;
        dates["expiry"] = r.Expiry is { } e ? Iso(Local(e)) : null;
        dates["nextRenewal"] = r.NextRenewal is { } n ? Iso(Local(n)) : null;

        o["entitySize"] = type == "PATENT" ? (h % 3) switch { 0 => "LARGE", 1 => "SMALL", _ => "MICRO" } : null;
        o["parent"] = null;
        o["parentChain"] = new JsonArray();
        o["links"] = new JsonArray();
        o["renewal"] = null;
        var family = o["family"]!.AsObject();
        family["id"] = r.FamilyId?.ToString("D", CultureInfo.InvariantCulture);
        family["firstFilingRightId"] = null;
        family["earliestPriorityDate"] = null;
        family["clientId"] = null;
        return (o, office, filing, grant);
    }

    public MappedRight Map(RightRow r, LocalDate asOf)
    {
        var (doc, office, filing, grant) = BuildDocument(r, asOf);
        using var json = JsonDocument.Parse(doc.ToJsonString());
        var facts = IpFactDocument.Read(json.RootElement).Facts;
        return new MappedRight(office, r.ContentType, facts, filing, grant);
    }
}

/// <summary>One open Task the evaluator planned for a right (a CreateTask intent of kind Task with a due date).</summary>
internal sealed record TaskItem(string Trigger, string RuleKey, int RuleVersion, string MemberKey, string TypeCode, LocalDate Due, LocalDate Base);

internal sealed record RightEval(string Office, ContentIpType IpType, List<TaskItem> Tasks);

/// <summary>Thread-safe counters of an evaluation run. Map and evaluate time are kept apart (Stopwatch ticks).</summary>
internal sealed class EvalCounters
{
    public long Rights, Evaluations, EmptyRuleSets, Intents, TaskIntents, PlansWithDiagnostics, Diagnostics, Errors, RulesPassed;
    public long MapTicks, EvaluateTicks;
    private readonly ConcurrentDictionary<string, long> _diag = new();
    private readonly ConcurrentDictionary<string, long> _byClass = new();
    private readonly ConcurrentQueue<string> _errorSamples = new();

    public double MapSeconds => (double)Interlocked.Read(ref MapTicks) / Stopwatch.Frequency;
    public double EvaluateSeconds => (double)Interlocked.Read(ref EvaluateTicks) / Stopwatch.Frequency;
    public IReadOnlyDictionary<string, long> DiagnosticKinds => _diag;
    public IReadOnlyDictionary<string, long> TasksByClass => _byClass;
    public IReadOnlyCollection<string> ErrorSamples => _errorSamples;

    public void AddDiag(string kind) => _diag.AddOrUpdate(kind, 1, (_, v) => v + 1);
    public void AddTasks(string cls, int n) => _byClass.AddOrUpdate(cls, n, (_, v) => v + n);

    public void AddError(string text)
    {
        Interlocked.Increment(ref Errors);
        if (_errorSamples.Count < 5) _errorSamples.Enqueue(text);
    }
}

/// <summary>
/// The per-right evaluation the prototype docket build and impact preview run: map the row to facts, choose the triggers, and call
/// <see cref="Evaluator.Evaluate"/> once per trigger with the rules the index returns for (trigger, office, IP type) (the INDEX path of issue #4435;
/// <c>--eval-path all</c> passes the whole release, the path the BFF takes today).
/// <para><b>Triggers.</b> The real Actions of a right are not loaded (the synthetic Actions carry a placeholder type code), so the triggers are
/// chosen from the release itself: an in-force right gets every cycle-start trigger of its key (the next cycle: renewal, annuity, maintenance) plus
/// <see cref="OutstandingInForce"/> prosecution trigger(s); an active (pending) right gets <see cref="OutstandingActive"/> prosecution triggers.
/// Prosecution triggers are picked from the key's distinct DeadlineFamily triggers, starting at a hash of the right and wrapping.
/// The cycle triggers take the right's grant or registration date as the Action base date; the others a hash-chosen day within 90 days before as-of.</para>
/// </summary>
internal sealed class DocketEvaluator
{
    public required ReleaseSet Release { get; init; }
    /// <summary>The release whose rules decide WHICH triggers a right gets. m7 sets it to the OLD release for the NEW one, so both evaluate the same Actions.</summary>
    public ReleaseSet? TriggerSource { get; init; }
    public required RightMapper Mapper { get; init; }
    public required LocalDate AsOf { get; init; }
    public string EvalPath { get; init; } = DocketContent.EvalPathIndex;
    public int OutstandingActive { get; init; } = 3;
    public int OutstandingInForce { get; init; } = 1;

    public RightEval Evaluate(RightRow r, EvalCounters c)
    {
        var t0 = Stopwatch.GetTimestamp();
        var mapped = Mapper.Map(r, AsOf);
        Interlocked.Add(ref c.MapTicks, Stopwatch.GetTimestamp() - t0);

        var keys = (TriggerSource ?? Release).TriggersFor(mapped.Office, mapped.IpType);
        var h = Hash.Fnv("T" + r.Index.ToString(CultureInfo.InvariantCulture));
        var triggers = new List<(string Code, bool Cycle)>();
        if (r.InForce) triggers.AddRange(keys.Cycle.Select(t => (t, true)));
        var take = Math.Min(r.InForce ? OutstandingInForce : OutstandingActive, keys.Outstanding.Length);
        for (var i = 0; i < take; i++) triggers.Add((keys.Outstanding[(int)((h + (uint)i) % (uint)keys.Outstanding.Length)], false));

        var tasks = new List<TaskItem>();
        Interlocked.Increment(ref c.Rights);
        foreach (var (code, cycle) in triggers)
        {
            IReadOnlyList<CompiledRule> rules = EvalPath == DocketContent.EvalPathAll ? Release.Content.Rules : Release.Index.RulesFor(code, mapped.Office, mapped.IpType);
            if (rules.Count == 0) { Interlocked.Increment(ref c.EmptyRuleSets); continue; }
            var baseDate = cycle ? mapped.Grant ?? mapped.Filing : AsOf.PlusDays(-(int)(Hash.Fnv(code + r.Index.ToString(CultureInfo.InvariantCulture)) % 90));
            var context = new EvaluationContext
            {
                Action = new EvaluationAction { ActionId = r.Id.ToString("N", CultureInfo.InvariantCulture) + ":" + code, TypeCode = code, BaseDate = baseDate },
                Facts = mapped.Facts,
                Rules = rules,
                Calendars = Release.Content.Calendars,
                Parameters = Release.Content.Parameters,
                Catalog = Release.Content.Catalog,
                Settings = new EvaluationSettings { EngineVersion = "1.0.0", Release = Release.Content.ReleaseId },
                AsOf = AsOf,
                CalendarKnownAt = ReleaseSet.KnownAt,
            };
            var t1 = Stopwatch.GetTimestamp();
            OutcomePlan plan;
            try
            {
                plan = Evaluator.Evaluate(context);
            }
            catch (Exception ex)
            {
                Interlocked.Add(ref c.EvaluateTicks, Stopwatch.GetTimestamp() - t1);
                c.AddError($"{code}: {SdkTransport.Short(ex.Message)}");
                continue;
            }
            Interlocked.Add(ref c.EvaluateTicks, Stopwatch.GetTimestamp() - t1);
            Interlocked.Increment(ref c.Evaluations);
            Interlocked.Add(ref c.RulesPassed, rules.Count);
            Interlocked.Add(ref c.Intents, plan.Intents.Count);
            if (plan.Diagnostics.Count > 0)
            {
                Interlocked.Increment(ref c.PlansWithDiagnostics);
                Interlocked.Add(ref c.Diagnostics, plan.Diagnostics.Count);
                foreach (var d in plan.Diagnostics) c.AddDiag(d.Kind.ToString());
            }
            foreach (var intent in plan.Intents)
            {
                if (intent is not CreateTaskIntent { EventKind: PlanEventKind.Task, DueDate: { } due } task) continue;
                tasks.Add(new TaskItem(code, task.Rule.RuleKey, task.Rule.Version, task.MemberKey, task.TypeCode, due, task.BaseDate ?? baseDate));
                Interlocked.Increment(ref c.TaskIntents);
            }
        }
        c.AddTasks((r.InForce ? "inforce-" : "active-") + r.IpTypeName.ToLowerInvariant(), tasks.Count);
        return new RightEval(mapped.Office, mapped.IpType, tasks);
    }
}

/// <summary>A chunk of the docket build: the eligible rights (Active and In-force) from <see cref="Lo"/> to <see cref="Hi"/> exclusive, as indexes of the synthetic portfolio.</summary>
internal sealed record ChunkPlan(int Id, int Lo, int Hi, int Rights);

/// <summary>One open Task row to write: which right, which intent of that right, and its dates. <see cref="Padded"/> rows are model-volume padding (no evaluated intent behind them).</summary>
internal sealed record TaskSpec(int RightIdx, int IntentIdx, LocalDate Due, LocalDate Base, bool Padded);

internal sealed record ChunkRows(ChunkPlan Chunk, List<TaskSpec> Tasks, int RightsSeen, int Evaluated, int Padded, int Truncated);

internal static class DocketRows
{
    public static string BuildPrefix(string run, string build) => $"{Tag.Prefix(run)}B{Tag.Validate(build)}-";

    /// <summary>The deterministic row name: PERF-DK-{run}-B{buildTag}-{rightIdx}-{intentIdx}. Fixed-width numbers, so a chunk is a name range.</summary>
    public static string NameOf(string run, string build, int rightIdx, int intentIdx) =>
        $"{BuildPrefix(run, build)}{rightIdx:D7}-{intentIdx:D3}";

    public static string NameOf(string run, string build, TaskSpec t) => NameOf(run, build, t.RightIdx, t.IntentIdx);

    /// <summary>The name range of a chunk: low inclusive, high exclusive (the names of rights Lo to Hi - 1).</summary>
    public static (string Low, string High) NameRange(string run, string build, ChunkPlan c) =>
        ($"{BuildPrefix(run, build)}{c.Lo:D7}-", $"{BuildPrefix(run, build)}{c.Hi:D7}-");

    public static DateTime Utc(LocalDate d) => DateTime.SpecifyKind(new DateTime(d.Year, d.Month, d.Day), DateTimeKind.Utc);

    /// <summary>An open Task row: Task-shaped like the synthetic T rows (open, base and due date, priority), tagged by name, no lookup, no sprk_source, no stamp. The id is name-based, so a re-run addresses the same row.</summary>
    public static Entity TaskRow(string run, string build, TaskSpec t)
    {
        var e = new Entity(Names.Event, GuidV5.For(run, $"B:{build}:{t.RightIdx}:{t.IntentIdx}"));
        e[Names.EventName] = NameOf(run, build, t);
        e["sprk_eventtypecode"] = Rows.TaskTypeCode;
        e["sprk_priority"] = new OptionSetValue(Rows.PriorityNormal);
        e["sprk_eventstatus"] = new OptionSetValue(Rows.StatusOpen);
        e["statuscode"] = new OptionSetValue(Rows.StatusCodeOf[Rows.StatusOpen]);
        e["sprk_basedate"] = Utc(t.Base);
        e["sprk_duedate"] = Utc(t.Due);
        e[Names.OverriddenCreatedOn] = Names.OverriddenCreatedOnValue;
        return e;
    }
}

/// <summary>The docket build plan: the eligible rights, the chunks over them, the volume-model Task count per right, and the chunk row builder shared by m4, m4-verify and the offline plan.</summary>
internal sealed class DocketPlan
{
    private DocketPlan(LoadPlan load, int chunkSize, Scenario? tasksPerRight, int[] eligible, int[] classOrdinal, List<ChunkPlan> chunks)
    {
        Load = load;
        ChunkSize = chunkSize;
        TasksPerRight = tasksPerRight;
        Eligible = eligible;
        ClassOrdinal = classOrdinal;
        Chunks = chunks;
    }

    public LoadPlan Load { get; }
    public int ChunkSize { get; }
    /// <summary>The volume-model scenario whose open-Task counts per right are written (Active 5 or 10; In-force 1.5 or 3.0); null: write the evaluated Tasks only.</summary>
    public Scenario? TasksPerRight { get; }
    public int[] Eligible { get; }
    public int[] ClassOrdinal { get; }
    public List<ChunkPlan> Chunks { get; }
    public LocalDate AsOf => new(Load.AsOf.Year, Load.AsOf.Month, Load.AsOf.Day);

    public static DocketPlan Create(LoadPlan load, int chunkSize, string? tasksPerRight)
    {
        if (chunkSize < 1) throw new ArgumentException("--chunk-size must be at least 1.");
        var n = load.RightsForNames;
        var eligible = new List<int>(n);
        var ordinal = new int[n];
        int active = 0, inForce = 0;
        for (var r = 0; r < n; r++)
        {
            var state = load.RightKind(r).State;
            if (state == "ACTIVE") { ordinal[r] = active++; eligible.Add(r); }
            else if (state == "INFORCE") { ordinal[r] = inForce++; eligible.Add(r); }
            else ordinal[r] = -1;
        }
        var arr = eligible.ToArray();
        var chunks = new List<ChunkPlan>();
        for (var start = 0; start < arr.Length; start += chunkSize)
        {
            var last = Math.Min(start + chunkSize, arr.Length) - 1;
            chunks.Add(new ChunkPlan(chunks.Count, arr[start], arr[last] + 1, last - start + 1));
        }
        var scenario = tasksPerRight is null ? null : Scenario.Get(tasksPerRight);
        return new DocketPlan(load, chunkSize, scenario, arr, ordinal, chunks);
    }

    public int EligibleCount => Eligible.Length;
    public int ActiveCount => Eligible.Count(r => Load.RightKind(r).State == "ACTIVE");
    public int InForceCount => Eligible.Length - ActiveCount;

    /// <summary>The model's open-Task count for right <paramref name="r"/>: Active a whole number per right; In-force the running rounding of rate x position, so a class adds up to rate x count (to within 1).</summary>
    public int ModelTaskCount(int r)
    {
        if (TasksPerRight is not { } s) throw new InvalidOperationException("--tasks-per-right is not set.");
        var k = ClassOrdinal[r];
        if (k < 0) return 0;
        if (Load.RightKind(r).State == "ACTIVE") return s.OpenPerActive;
        return Round((k + 1) * s.OpenPerInForce) - Round(k * s.OpenPerInForce);
    }

    private static int Round(double x) => (int)Math.Round(x, MidpointRounding.AwayFromZero);

    public int ModelTotal() => Eligible.Sum(ModelTaskCount);

    /// <summary>The FetchXML filter of a chunk: the tagged rights in its index range that are not closed.</summary>
    public string RightFilter(ChunkPlan c) =>
        M2.RangeFilter(Load, "rights", c.Lo, c.Hi) + Fx.Cond("sprk_officestatuscode", "ne", "CLOSED");

    /// <summary>The chunk's rights as the in-memory builder makes them: the rows load-assets writes. For the offline plan, verify, dry-eval and selftest.</summary>
    public List<RightRow> OfflineRights(ChunkPlan c) =>
        Eligible.Where(r => r >= c.Lo && r < c.Hi).Select(r => RightRow.From(Rows.Right(Load, r))).ToList();

    /// <summary>
    /// The Tasks one chunk writes. Evaluated mode: the evaluated open Tasks of its rights. With a model scenario: exactly the model's Task count
    /// per right, taking the evaluated Tasks first and padding the rest with synthetic Task dates (so the write volume matches the model).
    /// </summary>
    public ChunkRows BuildRows(ChunkPlan chunk, IEnumerable<RightRow> rights, DocketEvaluator evaluator, EvalCounters counters)
    {
        var specs = new List<TaskSpec>();
        int seen = 0, evaluated = 0, padded = 0, truncated = 0;
        foreach (var r in rights.OrderBy(x => x.Index))
        {
            if (r.Index < chunk.Lo || r.Index >= chunk.Hi) continue;
            seen++;
            var eval = evaluator.Evaluate(r, counters);
            evaluated += eval.Tasks.Count;
            var want = TasksPerRight is null ? eval.Tasks.Count : ModelTaskCount(r.Index);
            for (var i = 0; i < want; i++)
            {
                if (i < eval.Tasks.Count) specs.Add(new TaskSpec(r.Index, i, eval.Tasks[i].Due, eval.Tasks[i].Base, false));
                else
                {
                    var h = Hash.Fnv($"P{r.Index}:{i}");
                    specs.Add(new TaskSpec(r.Index, i, AsOf.PlusDays(-30 + (int)(h % 750)), AsOf.PlusDays(-(int)(h % 400)), true));
                    padded++;
                }
            }
            if (eval.Tasks.Count > want) truncated += eval.Tasks.Count - want;
        }
        return new ChunkRows(chunk, specs, seen, evaluated, padded, truncated);
    }
}
