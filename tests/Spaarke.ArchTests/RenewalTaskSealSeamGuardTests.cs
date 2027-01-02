using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Xunit;
using Use = Spaarke.ArchTests.EngineRowSealGuardTests.Use;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405l: the daily renewal check asks about the seal of an engine row in one place, <see cref="RenewalTaskSealCheck"/>. In its folder:
/// <list type="number">
/// <item>every method that names the event table selects <see cref="RenewalTaskSealCheck.Columns"/>, and its class asks <see cref="RenewalTaskSealCheck.Ask"/>;</item>
/// <item>no other type asks the seal, the start of sealing, or one of the older questions about who made a row.</item>
/// </list>
/// </summary>
/// <remarks>Known limit: a table name put together at run time is not seen, and neither is an answer that is asked for and ignored (review covers the use).
/// Enforced by: this guard (ArchTests, Stop hook and CI).</remarks>
public sealed class RenewalTaskSealSeamGuardTests
{
    private const string Rules = "Sprk.Bff.Api.Services.Rules.";
    private const string Seam = Rules + "Sweeps.RenewalCheck." + nameof(RenewalTaskSealCheck);

    /// <summary>What only the seam uses: each class whole, or one method.</summary>
    private static readonly string[] SealQuestions =
    [
        Rules + "Execution." + nameof(EngineRowSeal) + ".",
        Rules + "Execution." + nameof(EngineSealStart) + ".ReadAsync",
        Rules + "Execution." + nameof(EngineTaskRow) + "." + nameof(EngineTaskRow.IsAppCreated),
        Rules + "Execution." + nameof(EngineEventColumns) + "." + nameof(EngineEventColumns.IsEngineStamped),
    ];

    private static List<string> Problems(IEnumerable<Type> types)
    {
        var uses = EngineRowSealGuardTests.UsesIn(types).Where(u => ClassOf(u) != Seam).ToList();
        var problems = uses.Where(u => u.Member is { } m && SealQuestions.Any(q => q.EndsWith('.') ? m.StartsWith(q, StringComparison.Ordinal) : m == q))
            .Select(u => $"{u.Method} asks {u.Member}").ToList();
        foreach (var reader in uses.Where(u => u.Text == EngineEventColumns.Table).Select(u => u).Distinct())
        {
            if (!uses.Any(u => u.Method == reader.Method && u.Member == Seam + "." + nameof(RenewalTaskSealCheck.Columns)))
                problems.Add($"{reader.Method} reads events without the check's columns");
            if (!uses.Any(u => ClassOf(u) == ClassOf(reader) && u.Member == Seam + "." + nameof(RenewalTaskSealCheck.Ask)))
                problems.Add($"{ClassOf(reader)} reads events and never asks the check");
        }

        return problems.Distinct().Order(StringComparer.Ordinal).ToList();
    }

    private static string ClassOf(Use use) => use.Method.EndsWith("..cctor", StringComparison.Ordinal) || use.Method.EndsWith("..ctor", StringComparison.Ordinal)
        ? use.Method[..use.Method.LastIndexOf("..", StringComparison.Ordinal)] : use.Method[..use.Method.LastIndexOf('.')];

    [Fact(DisplayName = "405l: every event read of the renewal check selects the seal check's columns and asks it, and nothing else there asks the seal")]
    public void EveryEventReadOfTheCheck_PassesTheSeam()
    {
        var types = typeof(RenewalTaskSealCheck).Assembly.GetTypes().Where(t => t.Namespace == typeof(RenewalTaskSealCheck).Namespace).ToList();

        Assert.Empty(Problems(types));

        // Armed: the reader does name the table, and the seam does ask the seal and its start.
        var uses = EngineRowSealGuardTests.UsesIn(types);
        Assert.Contains(uses, u => ClassOf(u) == Rules + "Sweeps.RenewalCheck." + nameof(RenewalCheckReader) && u.Text == EngineEventColumns.Table);
        foreach (var asked in new[] { "EngineRowSeal.Verify", "EngineRowSeal.MissingSealKind", "EngineSealStart.ReadAsync", "EngineTaskRow.IsAppCreated" })
            Assert.Contains(uses, u => ClassOf(u) == Seam && u.Member == Rules + "Execution." + asked);
    }

    [Fact(DisplayName = "405l controls: a read with columns of its own, a read that never asks, and a question past the seam fire; a read through the seam does not")]
    public void TheScan_Fires()
    {
        Assert.Contains(Problems([typeof(ProbeOwnColumns)]), p => p.EndsWith("reads events without the check's columns", StringComparison.Ordinal));
        Assert.Equal([$"{typeof(ProbeNeverAsks).FullName} reads events and never asks the check"], Problems([typeof(ProbeNeverAsks)]));
        Assert.Equal(3, Problems([typeof(ProbePastTheSeam)]).Count);
        Assert.Empty(Problems([typeof(ProbeThroughTheSeam)]));
    }
}

/// <summary>Reads events with a list of its own.</summary>
internal static class ProbeOwnColumns
{
    internal static QueryExpression Query() => new(EngineEventColumns.Table) { ColumnSet = new ColumnSet("sprk_eventname") };

    internal static bool Asks(RenewalTaskSealCheck seal, Entity row) => seal.Ask(row).AppCreated;
}

/// <summary>Reads the right columns and asks nothing.</summary>
internal static class ProbeNeverAsks
{
    internal static QueryExpression Query() => new(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. RenewalTaskSealCheck.Columns]) };
}

/// <summary>Asks the seal and its start itself.</summary>
internal static class ProbePastTheSeam
{
    internal static bool Verified(Entity row, Guid app) => EngineRowSeal.Verify(row, app).Verified is not null;

    internal static bool Sealed(Entity row) => EngineRowSeal.HasSeal(row);

    internal static bool Ours(Entity row, Guid app) => EngineTaskRow.IsAppCreated(row, app);
}

/// <summary>Reads and asks as the check does.</summary>
internal static class ProbeThroughTheSeam
{
    internal static QueryExpression Query() => new(EngineEventColumns.Table) { ColumnSet = new ColumnSet([.. RenewalTaskSealCheck.Columns]) };

    internal static bool Asks(RenewalTaskSealCheck seal, Entity row) => seal.Ask(row).State == RenewalSealState.Verified;
}
