using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30): <see cref="WatchedRightReader.ReadAsync"/> lists every active right of an office, for the USPTO pollers.
/// <see cref="ConnectorPollService"/> is its one caller; a consumer that needs ordinary rights only asks <see cref="OrdinaryRightCheck"/>.
/// </summary>
/// <remarks>
/// The scan reads the compiled code (<see cref="IlCallScan"/>); a call from a lambda, a local function or a state machine counts for the type it is
/// written in. A call by reflection is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook), with a must-fire and a must-not-fire control.
/// </remarks>
public class WatchedRightReaderCallerGuardTests
{
    /// <summary>The detector: each outermost type that calls the reader.</summary>
    private static IReadOnlyList<string> Callers(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.Name == nameof(WatchedRightReader.ReadAsync) && r.Target.DeclaringType == typeof(WatchedRightReader))
            .Select(r => IlCallScan.Outermost(r.Caller).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "Task 502: only ConnectorPollService reads the watched rights (WatchedRightReader.ReadAsync)")]
    public void OnlyThePollService_ReadsTheWatchedRights() =>
        // Exactly this one: the scan sees the call that is allowed, and no other.
        Assert.Equal([typeof(ConnectorPollService).FullName!], Callers(typeof(Program).Assembly.GetTypes()));

    [Fact(DisplayName = "Task 502 guard control (must fire): a direct call and a call in a lambda")]
    public void Control_AnotherCaller_IsFound()
    {
        Type[] fixtures = [typeof(WatchedRightControlDirectCall), typeof(WatchedRightControlInALambda)];

        Assert.Equal(fixtures.Select(t => t.FullName!).Order(StringComparer.Ordinal), Callers(fixtures.SelectMany(IlCallScan.WithNested)));
    }

    [Fact(DisplayName = "Task 502 guard control (must not fire): the method's name, and a method of that name on another type")]
    public void Control_OtherUses_AreNotFound() =>
        Assert.Empty(Callers(IlCallScan.WithNested(typeof(WatchedRightControlOtherUses))));
}

// Compiled control fixtures. Top-level types (the scan attributes nested types to their outermost one). Never run; only their IL is read.

internal static class WatchedRightControlDirectCall
{
    internal static async Task<int> Run(WatchedRightReader reader) =>
        (await reader.ReadAsync("US", new Dictionary<int, ContentIpType>(), CancellationToken.None)).Count;
}

internal static class WatchedRightControlInALambda
{
    internal static Func<string, Task> Run(WatchedRightReader reader) =>
        office => reader.ReadAsync(office, new Dictionary<int, ContentIpType>(), CancellationToken.None);
}

internal static class WatchedRightControlOtherUses
{
    internal static async Task<string> Run(WatchedRightReader reader, ConnectorCursorStore cursors, WatchedAsset asset)
    {
        await cursors.ReadAsync("feed", asset, CancellationToken.None);
        return $"{reader.GetType().Name}.{nameof(WatchedRightReader.ReadAsync)}";
    }
}
