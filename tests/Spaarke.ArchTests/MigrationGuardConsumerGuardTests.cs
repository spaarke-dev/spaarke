using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 016 (FR-19, design §8.4): every reactive consumer that reads landing rows asks
/// <c>MigrationGuard</c> before acting, and every background job the BFF runs has a recorded verdict.
/// </summary>
/// <remarks>
/// <para><b>Rule 1 (the guarded consumers call the guard).</b> Each file in <see cref="Guarded"/> holds at least its count of guard
/// calls (<see cref="GuardCall"/>, or the consumer's own pattern). A source scan, not a dependency check: a consumer that keeps the
/// guard injected but drops a call still fails, naming the consumer.</para>
/// <para><b>Rule 2 (every job has a verdict).</b> Reflection over <c>Sprk.Bff.Api</c> finds every job handler (IJobHandler), every
/// <c>IScheduledJob</c> and every hosted service with a <c>ServiceBusProcessor</c> field. Each is in <see cref="Guarded"/> or in
/// <c>MigrationGuardConsumers.baseline.txt</c> (<c>type | verdict | reason</c>). A new job fails until it is classified. A baseline line
/// whose type no longer exists, or that is also guarded, fails (the list only shrinks). The verdict
/// <c>guarded-by-compiler-term (task 041)</c> is accepted only for a type in the Signals namespace: those readers are guarded by
/// task 041's compiler term, not here.</para>
/// <para><b>Enforced by:</b> this ArchTest (CI and the Stop hook). The consumer list and its verdicts are recorded in
/// <c>projects/spaarke-data-onboarding-r1/notes/migration-guard-consumers.md</c>; the two must match.</para>
/// <para><b>Controls:</b> pure functions below take synthetic inputs: a file with too few calls fires, a file with enough does not; an
/// unclassified job fires; a baselined or guarded job does not; a stale baseline line fires; a Signals verdict outside Signals fires.</para>
/// </remarks>
public sealed class MigrationGuardConsumerGuardTests
{
    private const string BaselineFile = "tests/Spaarke.ArchTests/MigrationGuardConsumers.baseline.txt";
    private const string Bff = "src/server/api/Sprk.Bff.Api/";

    /// <summary>A call of a guard method on the guard (or a field holding it).</summary>
    internal static readonly Regex GuardCall = new(
        @"\.(IsSuppressedAsync|GetSuppressionAsync|GetContentSuppressionAsync|GetRowSuppressionAsync)\s*\(",
        RegexOptions.CultureInvariant);

    internal const string SignalsVerdict = "guarded-by-compiler-term (task 041)";

    /// <summary>
    /// A consumer the owner decided to leave unguarded (E-2, 2026-12-14: the access and ownership reconcilers). Accepted only with the
    /// owner decision named in the verdict itself, so "not-guarded" can never be a bare opt-out.
    /// </summary>
    internal const string OwnerDecisionVerdict = "not-guarded (owner decision ";

    internal static readonly string[] Verdicts =
    [
        "not-a-consumer", SignalsVerdict, "pending-coordination", "escalated", OwnerDecisionVerdict,
    ];

    internal sealed record GuardedConsumer(string Path, Regex Call, int MinimumCalls, string What);

    /// <summary>The guarded consumers, by type name: where the guard is asked, and how many times at least.</summary>
    internal static readonly Dictionary<string, GuardedConsumer> Guarded = new(StringComparer.Ordinal)
    {
        // To Do and reminders: Rules 1 to 5 each ask through the service's own helper (Rule 4 since owner decision E-4: sprk_invoice
        // carries the batch lookup).
        ["TodoGenerationService"] = new(Bff + "Services/Workspace/TodoGenerationService.cs",
            new Regex(@"await IsSuppressedAsync\(\s*""Rule [1-5]""", RegexOptions.CultureInvariant), 5, "Rules 1, 2, 3, 4 and 5"),
        // Profile: the app-only profile asks before any side effect; its job handler completes a suppressed result without retry.
        ["AppOnlyAnalysisService"] = new(Bff + "Services/Ai/AppOnlyAnalysisService.cs", GuardCall, 1, "the document profile"),
        ["AppOnlyDocumentAnalysisJobHandler"] = new(Bff + "Services/Ai/Jobs/AppOnlyDocumentAnalysisJobHandler.cs",
            new Regex(@"result\.SuppressedReasonCode\s+is", RegexOptions.CultureInvariant), 1, "the suppressed profile result"),
        // Index.
        ["RagIndexingJobHandler"] = new(Bff + "Services/Jobs/Handlers/RagIndexingJobHandler.cs", GuardCall, 1, "the payload's document"),
        ["BulkRagIndexingJobHandler"] = new(Bff + "Services/Ai/Jobs/BulkRagIndexingJobHandler.cs", GuardCall, 1, "each swept document"),
        ["UnindexedDocumentCatchUpJob"] = new(Bff + "Services/Ai/Jobs/UnindexedDocumentCatchUpJob.cs", GuardCall, 1, "each scanned document"),
        // Reconcile.
        ["CoreAncestorStampReconciliationJob"] = new(Bff + "Services/Dataverse/CoreAncestorStampReconciliationJob.cs", GuardCall, 1,
            "each scanned row"),
        ["RecordRepairPassJob"] = new(Bff + "Services/RecordCreation/RecordRepairPassJob.cs",
            new Regex(@"await IsSuppressedAsync\(guard,", RegexOptions.CultureInvariant), 2, "the scheduled and on-demand scans"),
        // Communication.
        ["CommunicationThreadFilingSweepJob"] = new(Bff + "Services/Communication/CommunicationThreadFilingSweepJob.cs", GuardCall, 1,
            "each filed email"),
        ["EmailArchiveCommunicationLinkSweepJob"] = new(Bff + "Services/Communication/EmailArchiveCommunicationLinkSweepJob.cs", GuardCall, 1,
            "each unlinked archive"),
        // Invoices (owner decision E-4, 2026-12-14: sprk_invoice carries the batch lookup).
        ["EligibleApproverRefreshJob"] = new(Bff + "Services/Finance/EligibleApproverRefreshJob.cs", GuardCall, 1,
            "each pending approval's invoice"),
        // Records index (owner decision E-5, 2026-12-14; task 062 queues the release resync).
        ["RecordSyncJob"] = new(Bff + "Services/Jobs/RecordSyncJob.cs", GuardCall, 1, "each changed record"),
    };

    internal sealed record BaselineEntry(string Type, string Verdict, string Reason, int Line);

    internal sealed record JobType(string Name, string Namespace);

    // ── Pure logic (controls below) ────────────────────────────────────────────────────────────────────────────

    /// <summary>Rule 1 for one consumer: a problem when the code text (comments stripped) holds fewer calls than required.</summary>
    internal static string? CheckGuardCalls(string type, GuardedConsumer consumer, string codeText)
    {
        var calls = consumer.Call.Matches(codeText).Count;
        return calls >= consumer.MinimumCalls
            ? null
            : $"{type} ({consumer.Path}) must ask MigrationGuard for {consumer.What}: found {calls} guard call(s), expected at least " +
              $"{consumer.MinimumCalls}. A consumer that reads landing rows skips a suppressed row before any side effect (FR-19).";
    }

    /// <summary>Parses the baseline (<c>type | verdict | reason</c>; blank lines and <c>#</c> comments ignored).</summary>
    internal static IReadOnlyList<BaselineEntry> ParseBaseline(IReadOnlyList<string> lines)
    {
        var entries = new List<BaselineEntry>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            var parts = line.Split('|', 3, StringSplitOptions.TrimEntries);
            entries.Add(new BaselineEntry(parts[0], parts.Length > 1 ? parts[1] : string.Empty, parts.Length > 2 ? parts[2] : string.Empty, i + 1));
        }

        return entries;
    }

    /// <summary>Rule 2: every job type classified once, no stale or malformed baseline line, Signals verdicts only in Signals.</summary>
    internal static IReadOnlyList<string> CheckVerdicts(
        IReadOnlyCollection<JobType> jobs, IReadOnlyCollection<string> guarded, IReadOnlyList<BaselineEntry> baseline)
    {
        var problems = new List<string>();
        var byName = jobs.GroupBy(j => j.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var baselined = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in baseline)
        {
            var where = $"{BaselineFile}:{entry.Line}";
            if (!baselined.Add(entry.Type))
            {
                problems.Add($"{where}: {entry.Type} is listed twice.");
            }

            if (!Verdicts.Any(v => entry.Verdict.StartsWith(v, StringComparison.Ordinal)) || string.IsNullOrWhiteSpace(entry.Reason))
            {
                problems.Add($"{where}: {entry.Type} needs a verdict ({string.Join(", ", Verdicts)}) and a reason.");
            }

            if (guarded.Contains(entry.Type))
            {
                problems.Add($"{where}: {entry.Type} is guarded now; delete its baseline line.");
            }

            if (!byName.TryGetValue(entry.Type, out var job))
            {
                problems.Add($"{where}: {entry.Type} is no longer a job of the BFF; delete its baseline line (the list only shrinks).");
                continue;
            }

            if (entry.Verdict.StartsWith(SignalsVerdict, StringComparison.Ordinal)
                && !job.Namespace.Contains(".Services.Signals", StringComparison.Ordinal))
            {
                problems.Add($"{where}: {entry.Type} is not a Signals type; '{SignalsVerdict}' covers only the Signals readers.");
            }
        }

        foreach (var job in byName.Values.OrderBy(j => j.Name, StringComparer.Ordinal))
        {
            if (!guarded.Contains(job.Name) && !baselined.Contains(job.Name))
            {
                problems.Add($"{job.Namespace}.{job.Name} is a background job with no MigrationGuard verdict. If it reads landing rows " +
                             "(an imported matter, event, communication or document) and acts on them, ask MigrationGuard before any side " +
                             $"effect and add it to {nameof(Guarded)}; otherwise add '{job.Name} | not-a-consumer | <reason>' to {BaselineFile} " +
                             "and to notes/migration-guard-consumers.md.");
            }
        }

        return problems;
    }

    /// <summary>The BFF's background jobs: IJobHandler, IScheduledJob, and hosted services holding a Service Bus processor.</summary>
    internal static IReadOnlyList<JobType> DiscoverJobs(Assembly bff)
    {
        Type[] types;
        try
        {
            types = bff.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t is not null).ToArray()!;
        }

        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        return types
            .Where(t => t is { IsClass: true, IsAbstract: false })
            .Where(t => !t.Name.Contains('<', StringComparison.Ordinal))
            .Where(t => t.GetInterfaces().Any(i => i.Name is "IJobHandler" or "IScheduledJob")
                        || (t.GetInterfaces().Any(i => i.FullName == "Microsoft.Extensions.Hosting.IHostedService")
                            && t.GetFields(Fields).Any(f => f.FieldType.Name is "ServiceBusProcessor" or "ServiceBusSessionProcessor")))
            .Select(t => new JobType(t.Name, t.Namespace ?? string.Empty))
            .ToList();
    }

    // ── The guards ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Rule1_EveryGuardedConsumer_AsksTheGuard()
    {
        var problems = new List<string>();
        foreach (var (type, consumer) in Guarded)
        {
            var path = Path.Combine(SourceScan.RepoRoot, consumer.Path.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"{type}: {consumer.Path} does not exist; update {nameof(Guarded)}.");
            var code = SourceScan.CodeText(SourceScan.ReadLines(path));
            if (CheckGuardCalls(type, consumer, code) is { } problem)
            {
                problems.Add(problem);
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Rule2_EveryBackgroundJob_HasAVerdict()
    {
        var jobs = DiscoverJobs(typeof(Sprk.Bff.Api.Services.Jobs.IJobHandler).Assembly);
        Assert.NotEmpty(jobs);
        var baseline = ParseBaseline(File.ReadAllLines(Path.Combine(SourceScan.RepoRoot, BaselineFile.Replace('/', Path.DirectorySeparatorChar))));

        var problems = CheckVerdicts(jobs, Guarded.Keys.ToHashSet(StringComparer.Ordinal), baseline);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Rule2_DiscoversTheKnownJobShapes()
    {
        var names = DiscoverJobs(typeof(Sprk.Bff.Api.Services.Jobs.IJobHandler).Assembly).Select(j => j.Name).ToHashSet();

        Assert.Contains("RagIndexingJobHandler", names);        // IJobHandler
        Assert.Contains("TodoGenerationService", names);        // IScheduledJob
        Assert.Contains("ServiceBusJobProcessor", names);       // hosted service with a ServiceBusProcessor field
    }

    // ── Controls ───────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly GuardedConsumer Sample = new("src/server/api/Sprk.Bff.Api/Services/Sample.cs", GuardCall, 1, "each row");

    [Fact]
    public void Control_AConsumerWithoutAGuardCall_Fires_NamingIt()
    {
        var problem = CheckGuardCalls("SampleJob", Sample, "var row = await entities.RetrieveAsync(table, id, columns, ct);");

        Assert.NotNull(problem);
        Assert.Contains("SampleJob", problem);
    }

    [Fact]
    public void Control_AConsumerWithAGuardCall_DoesNotFire()
    {
        Assert.Null(CheckGuardCalls("SampleJob", Sample, "if ((await _guard.GetSuppressionAsync(row, ct: ct)).IsSuppressed) continue;"));
        Assert.Null(CheckGuardCalls("SampleJob", Sample, "var s = await guard.GetContentSuppressionAsync(row, ct);"));
    }

    [Fact]
    public void Control_ACountedConsumerWithACallRemoved_Fires()
    {
        var todo = Guarded["TodoGenerationService"];
        var four = """
            if (await IsSuppressedAsync("Rule 1", a, id, ct))
            if (await IsSuppressedAsync("Rule 2", b, id, ct))
            if (await IsSuppressedAsync("Rule 3", c, id, ct))
            if (await IsSuppressedAsync("Rule 5", e, id, ct))
            """;

        Assert.NotNull(CheckGuardCalls("TodoGenerationService", todo, four)); // Rule 4 (owner decision E-4) removed
        Assert.Null(CheckGuardCalls("TodoGenerationService", todo, four + "\nif (await IsSuppressedAsync(\"Rule 4\", d, id, ct))"));
    }

    private static readonly JobType[] SampleJobs =
    [
        new("GuardedJob", "Sprk.Bff.Api.Services.Sample"),
        new("ListedJob", "Sprk.Bff.Api.Services.Sample"),
        new("SignalJob", "Sprk.Bff.Api.Services.Signals"),
    ];

    private static IReadOnlyList<BaselineEntry> Baseline(params string[] lines) => ParseBaseline(lines);

    [Fact]
    public void Control_AnUnclassifiedJob_Fires()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"], Baseline($"SignalJob | {SignalsVerdict} | evaluator"));

        Assert.Contains(problems, p => p.Contains("ListedJob", StringComparison.Ordinal) && p.Contains("no MigrationGuard verdict", StringComparison.Ordinal));
    }

    [Fact]
    public void Control_GuardedAndBaselinedJobs_DoNotFire()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline("# comment", "", "ListedJob | not-a-consumer | reads no landing row", $"SignalJob | {SignalsVerdict} | evaluator"));

        Assert.Empty(problems);
    }

    [Fact]
    public void Control_AStaleBaselineLine_Fires()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline("ListedJob | not-a-consumer | r", $"SignalJob | {SignalsVerdict} | e", "GoneJob | not-a-consumer | r"));

        Assert.Contains(problems, p => p.Contains("GoneJob is no longer a job", StringComparison.Ordinal));
    }

    [Fact]
    public void Control_ASignalsVerdictOutsideSignals_Fires()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline($"ListedJob | {SignalsVerdict} | r", $"SignalJob | {SignalsVerdict} | e"));

        Assert.Contains(problems, p => p.Contains("ListedJob is not a Signals type", StringComparison.Ordinal));
    }

    [Fact]
    public void Control_ABaselinedJobThatIsAlsoGuarded_OrHasNoReason_Fires()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline("GuardedJob | not-a-consumer | r", "ListedJob | maybe |", $"SignalJob | {SignalsVerdict} | e"));

        Assert.Contains(problems, p => p.Contains("GuardedJob is guarded now", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("ListedJob needs a verdict", StringComparison.Ordinal));
    }

    [Fact]
    public void Control_ANotGuardedVerdictNamingTheOwnerDecision_DoesNotFire()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline("ListedJob | not-guarded (owner decision E-2: access must be correct from landing; sends nothing) | reconciles access",
                $"SignalJob | {SignalsVerdict} | e"));

        Assert.Empty(problems);
    }

    [Fact]
    public void Control_ABareNotGuardedVerdict_Fires()
    {
        var problems = CheckVerdicts(SampleJobs, ["GuardedJob"],
            Baseline("ListedJob | not-guarded | reconciles access", $"SignalJob | {SignalsVerdict} | e"));

        Assert.Contains(problems, p => p.Contains("ListedJob needs a verdict", StringComparison.Ordinal));
    }
}
