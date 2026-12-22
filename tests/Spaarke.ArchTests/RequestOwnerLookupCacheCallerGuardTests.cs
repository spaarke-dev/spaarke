using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ISS-010 part D1 (#3184), binding condition 6, widened by bff-performance-r1 task 010 (FR-06): the per-request
/// <c>RecordOwnerLookupCache</c> is built only by the three routes named here, and the per-run one only by the post-send job.
/// <c>RecordOwnerLookupCache.ForRequest(httpContext)</c> is called, and <c>OwnerConfigurationReads = …</c> assigned, exactly once in
/// <c>Api/ChildRecordEndpoints.cs</c> (its <c>CreateAsync</c>, handing a create one). In <c>Api/CommunicationEndpoints.cs</c> it is
/// built twice: by the email send (assigned once, <c>SendCommunicationRequest.OwnerConfigurationReads</c>) and by
/// <c>PATCH /api/communications/{id}/filing</c>, which passes it as an argument (spaarkeai-word-add-in-r1 task 166). Nowhere else.
/// <c>RecordOwnerLookupCache.ForJobRun()</c> is called exactly once, in <c>CommunicationPostSendJobHandler.cs</c>.
/// </summary>
/// <remarks>
/// <para><b>Why.</b> The request's instance keeps the business-unit and team configuration answers for every owner question of one
/// request, and a job run's for one run. It is safe because each is one request or one run, only a found answer is kept, and nothing
/// in the BFF that these reach writes a team or business unit (<see cref="DecisionCommitTeamWriteGuardTests"/>). A further builder (a
/// repair pass, a background service, another job) could keep those answers across work nobody audited for it; field-mapping-r1
/// condition 1. A new caller is a deliberate edit of this guard with a reason (task 010: the email send and its post-send job run,
/// reviewed by uac-r2 before merge; task 166: the filing change, whose every step was audited to write no team, business unit or
/// user's business unit, agreed and reviewed by uac-r2).</para>
/// <para><b>The parallel family walk</b> (task 166) is the same route's second opt-in and is pinned here too:
/// <c>parallelFamilyProbes: true</c> appears once, in <c>Api/CommunicationEndpoints.cs</c>; every other caller, the two-minute share
/// job included, keeps the serial walk.</para>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text (comments stripped, as
/// <see cref="RequestMetadataScopeCallerGuardTests"/> does) for <c>RecordOwnerLookupCache.ForRequest(</c>, for
/// <c>RecordOwnerLookupCache.ForJobRun(</c> and for an assignment to <c>OwnerConfigurationReads</c>. The definitions and the property
/// declarations are not those shapes. A call through reflection, a <c>using static</c> or a method group is not seen; none exists.
/// A reconciler pass's own cache (<c>new RecordOwnerLookupCache()</c>) is not a request's and is not this guard's. Enforced by:
/// this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class RequestOwnerLookupCacheCallerGuardTests
{
    /// <summary>The files whose routes build a request's instance, with how many build it and how many hand it on by assignment.</summary>
    private static readonly IReadOnlyDictionary<string, (int Builds, int HandOvers)> AllowedRequestBuilders =
        new Dictionary<string, (int Builds, int HandOvers)>(StringComparer.Ordinal)
        {
            ["src/server/api/Sprk.Bff.Api/Api/ChildRecordEndpoints.cs"] = (1, 1),
            // The email send (assigned to its request) and, task 166, the filing change (passed as an argument).
            ["src/server/api/Sprk.Bff.Api/Api/CommunicationEndpoints.cs"] = (2, 1),
        };

    /// <summary>The one file whose route asks the external-team family walk's queries of one level together (task 166).</summary>
    private const string AllowedParallelWalk = "src/server/api/Sprk.Bff.Api/Api/CommunicationEndpoints.cs";

    /// <summary>The one file that builds a job run's instance (once).</summary>
    private const string AllowedRunBuilder = "src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationPostSendJobHandler.cs";

    private static readonly Regex BuildCall = new(
        @"\bRecordOwnerLookupCache\s*\.\s*ForRequest\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RunBuildCall = new(
        @"\bRecordOwnerLookupCache\s*\.\s*ForJobRun\s*\(", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HandOver = new(@"\bOwnerConfigurationReads\s*=(?![=>])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Turning the parallel walk on: either parameter's name given <c>true</c>, as an argument or an assignment.</summary>
    private static readonly Regex ParallelOptIn = new(
        @"\b(?:parallelFamilyProbes|parallelProbes)\s*(?::|=(?![=>]))\s*true\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex BlockComment = new(@"/\*.*?\*/", RegexOptions.Compiled | RegexOptions.Singleline);

    private static string Code(string source) => SourceScan.CodeText(BlockComment.Replace(source, " ").Split('\n'));

    /// <summary>The number of <c>RecordOwnerLookupCache.ForRequest(</c> calls in <paramref name="source"/>'s code.</summary>
    internal static int BuildCalls(string source) => BuildCall.Matches(Code(source)).Count;

    /// <summary>The number of <c>RecordOwnerLookupCache.ForJobRun(</c> calls in <paramref name="source"/>'s code.</summary>
    internal static int RunBuildCalls(string source) => RunBuildCall.Matches(Code(source)).Count;

    /// <summary>The number of assignments to <c>OwnerConfigurationReads</c> in <paramref name="source"/>'s code.</summary>
    internal static int HandOvers(string source) => HandOver.Matches(Code(source)).Count;

    /// <summary>The number of places <paramref name="source"/>'s code turns the parallel family walk on.</summary>
    internal static int ParallelOptIns(string source) => ParallelOptIn.Matches(Code(source)).Count;

    [Fact(DisplayName = "ISS-010 D1 / tasks 010, 166: ForRequest and OwnerConfigurationReads only in the named routes, ForJobRun only in the post-send job")]
    public void OnlyTheNamedRoutesAndTheJob_BuildAnOwnerLookupCache()
    {
        var problems = new List<string>();
        var builds = AllowedRequestBuilders.Keys.ToDictionary(f => f, _ => (Builds: 0, HandOvers: 0), StringComparer.Ordinal);
        var runBuilds = 0;
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var source = SourceScan.ReadText(file);
            var b = BuildCalls(source);
            var r = RunBuildCalls(source);
            var h = HandOvers(source);
            if (b == 0 && r == 0 && h == 0)
                continue;

            if (builds.TryGetValue(relative, out var counted))
            {
                builds[relative] = (counted.Builds + b, counted.HandOvers + h);
                b = 0;
                h = 0;
            }

            if (relative == AllowedRunBuilder)
            {
                runBuilds += r;
                r = 0;
            }

            if (b > 0)
                problems.Add($"{relative}: {b} call(s) of RecordOwnerLookupCache.ForRequest outside the named routes");
            if (h > 0)
                problems.Add($"{relative}: {h} assignment(s) of OwnerConfigurationReads outside the named routes");
            if (r > 0)
                problems.Add($"{relative}: {r} call(s) of RecordOwnerLookupCache.ForJobRun outside the post-send job");
        }

        foreach (var (route, (b, h)) in builds)
        {
            var expected = AllowedRequestBuilders[route];
            if ((b, h) != expected)
            {
                problems.Add($"{route}: {b} ForRequest call(s) and {h} OwnerConfigurationReads assignment(s), expected "
                    + $"{expected.Builds} and {expected.HandOvers}: the scan lost its signal, a route no longer opts in, or another one does");
            }
        }

        if (runBuilds != 1)
        {
            problems.Add($"{AllowedRunBuilder}: {runBuilds} ForJobRun call(s), expected one: the scan lost its signal or the job no "
                + "longer opts in");
        }

        Assert.True(problems.Count == 0,
            "The owner lookup cache keeps business-unit and team answers for one request or one post-send job run, so only the named "
            + "routes build a request's (and hand it on) and only the post-send job builds a run's (ISS-010 D1, task 010):\n"
            + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 166: only the filing route asks the external-team family walk's queries of one level together")]
    public void OnlyTheFilingRoute_TurnsTheParallelFamilyWalkOn()
    {
        var optIns = SourceScan.ServerSourceFiles()
            .Select(file => (File: SourceScan.Relative(file).Replace('\\', '/'), Count: ParallelOptIns(SourceScan.ReadText(file))))
            .Where(f => f.Count > 0)
            .ToList();

        Assert.True(optIns.Count == 1 && optIns[0] == (AllowedParallelWalk, 1),
            "The parallel family walk is agreed for PATCH /api/communications/{id}/filing only (task 166); every other caller and the "
            + "two-minute share job walk serially. Expected one opt-in in " + AllowedParallelWalk + ", found: "
            + (optIns.Count == 0 ? "none" : string.Join(", ", optIns.Select(o => $"{o.File} ({o.Count})"))));
    }

    [Fact(DisplayName = "Task 166 guard controls: an opt-in is counted; a default, a pass-through, a test of the value and a comment are not")]
    public void Control_ParallelOptIns()
    {
        Assert.Equal(1, ParallelOptIns("await engine.SyncFamiliesAsync(anchors, t, ct, parallelProbes: true);"));
        Assert.Equal(1, ParallelOptIns("RefileCommunicationAsync(id, parallelFamilyProbes :\n    true);"));
        Assert.Equal(1, ParallelOptIns("new RecordReparent { ParallelFamilyProbes = true }"));

        Assert.Equal(0, ParallelOptIns("bool parallelFamilyProbes = false)"));
        Assert.Equal(0, ParallelOptIns("parallelFamilyProbes: parallelFamilyProbes);"));
        Assert.Equal(0, ParallelOptIns("ParallelFamilyProbes = request.ParallelFamilyProbes,"));
        Assert.Equal(0, ParallelOptIns("if (parallelProbes == true) { }"));
        Assert.Equal(0, ParallelOptIns("// parallelProbes: true"));
    }

    [Fact(DisplayName = "ISS-010 D1 guard control (must fire): a build or a hand-over in any other file is counted")]
    public void Control_ACallElsewhere_IsCounted()
    {
        Assert.Equal(1, BuildCalls("OwnerConfigurationReads = RecordOwnerLookupCache.ForRequest(httpContext),"));
        Assert.Equal(1, BuildCalls("var c = Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache\n    .ForRequest (ctx);"));
        Assert.Equal(1, HandOvers("new RecordCreationRequest(t, p) { OwnerConfigurationReads = cache }"));
        Assert.Equal(1, HandOvers("request = request with { OwnerConfigurationReads= new RecordOwnerLookupCache() };"));
        Assert.Equal(1, RunBuildCalls("var ownerLookups = Sprk.Bff.Api.Services.Dataverse.RecordOwnerLookupCache.ForJobRun();"));
        Assert.Equal(1, RunBuildCalls("var c = RecordOwnerLookupCache\n    .ForJobRun ( );"));

        var relative = "src/server/api/Sprk.Bff.Api/Services/RecordCreation/RecordRepairPassJob.cs";
        Assert.False(AllowedRequestBuilders.ContainsKey(relative));
        Assert.NotEqual(AllowedRunBuilder, relative);
        Assert.True(BuildCalls("class Job { void Run() { var c = RecordOwnerLookupCache.ForRequest(http); } }") > 0);
        Assert.True(RunBuildCalls("class Job { void Run() { var c = RecordOwnerLookupCache.ForJobRun(); } }") > 0);
    }

    [Fact(DisplayName = "ISS-010 D1 guard control (must not fire): the definition, the property, a read, a comment and another name")]
    public void Control_NonCalls_AreNotCounted()
    {
        Assert.Equal(0, BuildCalls("    internal static RecordOwnerLookupCache? ForRequest(HttpContext? request)"));
        Assert.Equal(0, RunBuildCalls("    internal static RecordOwnerLookupCache ForJobRun() => new(requestScoped: true);"));
        Assert.Equal(0, HandOvers("    public RecordOwnerLookupCache? OwnerConfigurationReads { get; init; }"));
        Assert.Equal(0, HandOvers("secureOwnerTeamAnswer ??= _shares.SecureOwnerTeamAsync(token, request.OwnerConfigurationReads);"));
        Assert.Equal(0, HandOvers("if (request.OwnerConfigurationReads == null) { }"));
        Assert.Equal(0, HandOvers("x => x.OwnerConfigurationReads => y"));
        Assert.Equal(0, HandOvers("LookupCache = ownerLookups,"));
        Assert.Equal(0, HandOvers("OwnerLookups = ownerLookups ?? request.OwnerConfigurationReads,"));
        Assert.Equal(0, BuildCalls("// OwnerConfigurationReads = RecordOwnerLookupCache.ForRequest(httpContext),"));
        Assert.Equal(0, BuildCalls("/// <see cref=\"RecordOwnerLookupCache.ForRequest(HttpContext)\"/> builds it"));
        Assert.Equal(0, RunBuildCalls("/// <see cref=\"RecordOwnerLookupCache.ForJobRun\"/> builds it"));
        Assert.Equal(0, BuildCalls("/* RecordOwnerLookupCache.ForRequest(ctx) */ var x = 1;"));
        Assert.Equal(0, BuildCalls("var a = RecordOwnerLookupCache.ForRequests(ctx); var b = OtherCache.ForRequest(ctx); var c = new RecordOwnerLookupCache();"));
        Assert.Equal(0, RunBuildCalls("var a = RecordOwnerLookupCache.ForJobRuns(); var b = OtherCache.ForJobRun(); var c = new RecordOwnerLookupCache();"));
    }
}
