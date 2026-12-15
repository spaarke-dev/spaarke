using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 411c S2 (uac-r2 pass 1 F2 of ruling A, 2026-12-15): <c>EvaluateActionJobHandler</c> reads the Action's
/// <c>sprk_regardingipright</c> app-only, so a job it runs is exactly as trusted as whoever enqueued it. The one producer is
/// <c>CompletionActionEnqueuer</c> (a completed engine Task's own, trusted-run right); its settings gate (<c>RightSource</c>, default
/// <c>NoActionRightSource</c>) is what keeps a person's Action from reaching it today. This pin makes that "the only producer" a fact the build
/// checks: <c>EvaluateActionJobHandler.CreateJob</c> and <c>new EvaluateActionPayload(...)</c> are named in no other file under the server source.
/// <para>A FUTURE producer for a person's Action (an endpoint, an intake, a tool) MUST check the person's right as the user
/// (<c>CallerRecordAccessProbe</c>) before it enqueues, and is added to <see cref="Producers"/> in the same change, with that check tested
/// (known limit K, notes/task-411-miss-sweep.md "411c R3 S2 pass-1 fixes").</para>
/// Enforced by: this source scan (CI and the Stop hook), with must-fire and must-not-fire controls.
/// </summary>
public sealed class EvaluateActionProducerGuardTests
{
    /// <summary>The handler itself, and the one producer.</summary>
    private static readonly string[] Producers =
    [
        "Services/Rules/Evaluation/EvaluateActionJobHandler.cs",
        "Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs",
    ];

    private static readonly Regex Produces = new(
        @"\bEvaluateActionJobHandler\s*\.\s*CreateJob\b|\bnew\s+EvaluateActionPayload\s*\(", RegexOptions.CultureInvariant);

    /// <summary>The code of <paramref name="text"/>, without whole-line comments (a doc cref is not a call).</summary>
    private static string CodeOf(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));

    private static string[] ProducersOutside(IEnumerable<(string Path, string Text)> files) =>
        files.Select(f => (Path: f.Path.Replace('\\', '/'), f.Text))
            .Where(f => Produces.IsMatch(CodeOf(f.Text)))
            .Where(f => !Producers.Any(allowed => f.Path.EndsWith("/Sprk.Bff.Api/" + allowed, StringComparison.Ordinal)))
            .Select(f => f.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact(DisplayName = "411c S2 ruling A: only CompletionActionEnqueuer produces an evaluate-action job (a person's Action is never enqueued without a user right check)")]
    public void OnlyTheCompletionActionEnqueuer_ProducesEvaluateActionJobs()
    {
        var files = SourceScan.ServerSourceFiles().Select(f => (SourceScan.Relative(f), SourceScan.ReadText(f))).ToArray();

        var outside = ProducersOutside(files);
        Assert.True(outside.Length == 0,
            "EvaluateActionJobHandler reads sprk_regardingipright app-only: a new producer must first check the right as the user " +
            "(CallerRecordAccessProbe), then be added to Producers here with that check tested. Produced by:\n" + string.Join("\n", outside));

        // Armed, and not stale: the one producer is found producing.
        Assert.Contains(files, f => f.Item1.Replace('\\', '/').EndsWith("/Sprk.Bff.Api/" + Producers[1], StringComparison.Ordinal) && Produces.IsMatch(CodeOf(f.Item2)));
    }

    [Fact(DisplayName = "411c S2 ruling A controls: another file creating the job or its payload fires (any spacing); the enqueuer, the handler and a doc cref do not")]
    public void TheProducerScan_MustFireAndMustNotFire()
    {
        (string, string)[] fire =
        [
            ("src/server/api/Sprk.Bff.Api/Api/Admin/DocketingAdminEndpoints.cs", "await jobs.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(p, c), ct);"),
            ("src/server/api/Sprk.Bff.Api/Services/Intake/X.cs", "var j = EvaluateActionJobHandler . CreateJob(p, c);"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Closures/ClosureService.cs", "var p = new EvaluateActionPayload(id, right);"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Y.cs", "var f = EvaluateActionJobHandler.CreateJob;"),
        ];
        foreach (var file in fire)
            Assert.True(ProducersOutside([file]).Length == 1, file.Item1 + " must fire");

        (string, string)[] quiet =
        [
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Execution/Outcomes/Events/CompletionActionEnqueuer.cs", "SubmitJobAsync(EvaluateActionJobHandler.CreateJob(new EvaluateActionPayload(a, r), c))"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Evaluation/EvaluateActionJobHandler.cs", "public sealed record EvaluateActionPayload(Guid A); var p = new EvaluateActionPayload(a, r);"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Z.cs", "/// <see cref=\"EvaluateActionJobHandler.CreateJob\"/> is the one producer's"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Z.cs", "    // new EvaluateActionPayload(a, r) is not called here"),
            ("src/server/api/Sprk.Bff.Api/Services/Rules/Recalculation/RecalculationJobHandler.cs", "var j = RecalculationJobHandler.CreateJob(p, c);"),
        ];
        Assert.Empty(ProducersOutside(quiet));
    }
}
