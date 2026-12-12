using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-intake-pipeline-r1 task 020 (FR-12; ADR-002 one owner): the requester's status email is triggered by a request-stage change, and
/// <c>IntakeRunStore</c> owns every request-stage write, so it is the ONE place that names <c>IntakeStatusNotifier</c>. A second caller would
/// send a second email for one transition (the marker would hide it only while both callers used the same cycle key) and would split the
/// owner of "when is the requester told". The notifier may be named by its own file, by the store, and by the DI module that registers it.
/// </summary>
/// <remarks>
/// <para><b>Signal and limits.</b> A source scan of <c>src/server/**</c> code text (line comments stripped) for the identifier
/// <c>IntakeStatusNotifier</c> (a constructor parameter, a field, a call, a registration). A call through reflection or a delegate built
/// elsewhere is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class IntakeStatusNotifierSingleOwnerGuardTests
{
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["src/server/api/Sprk.Bff.Api/Services/Intake/IntakeStatusNotifier.cs"] = "the notifier itself",
        ["src/server/api/Sprk.Bff.Api/Services/Intake/IntakeRunStore.cs"] = "the one owner of every request-stage write: the only caller",
        ["src/server/api/Sprk.Bff.Api/Infrastructure/DI/JobProcessingModule.cs"] = "the registration (the store takes it by constructor)",
    };

    private static readonly Regex Mention = new(@"\bIntakeStatusNotifier\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The number of <c>IntakeStatusNotifier</c> identifiers in <paramref name="source"/>'s code (comments excluded).</summary>
    internal static int Mentions(string source) => Mention.Matches(SourceScan.CodeText(source.Split('\n'))).Count;

    [Fact(DisplayName = "Task 020: only IntakeRunStore (the owner of the request stage) names IntakeStatusNotifier")]
    public void OnlyTheStageOwner_NamesTheStatusNotifier()
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            var count = Mentions(SourceScan.ReadText(file));
            if (count == 0)
                continue;

            seen.Add(relative);
            if (!Allowed.ContainsKey(relative))
                problems.Add($"{relative}: names IntakeStatusNotifier {count} time(s); only IntakeRunStore may call it");
        }

        foreach (var (allowed, why) in Allowed)
        {
            if (!seen.Contains(allowed))
                problems.Add($"{allowed}: listed ({why}) but does not name IntakeStatusNotifier: the scan lost its signal or the entry is stale");
        }

        Assert.True(problems.Count == 0,
            "One request-stage change tells the requester once, from one owner (task 020, ADR-002):\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 020 guard control (must fire): a parameter, a field and a call each name the notifier")]
    public void Control_AnyUse_IsCounted()
    {
        Assert.Equal(1, Mentions("public Foo(IntakeStatusNotifier notifier) { }"));
        Assert.Equal(1, Mentions("private readonly IntakeStatusNotifier _status;"));
        Assert.Equal(1, Mentions("var n = sp.GetRequiredService<IntakeStatusNotifier>();"));
    }

    [Fact(DisplayName = "Task 020 guard control (must not fire): a comment or another name is not a use")]
    public void Control_NonUses_AreNotCounted()
    {
        Assert.Equal(0, Mentions("// calls IntakeStatusNotifier.OnStageChangedAsync"));
        Assert.Equal(0, Mentions("var x = new IntakeStatusCycles();"));
        Assert.Equal(0, Mentions("public class IntakeStatusNotifierOptions { }"));
    }
}
