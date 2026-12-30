using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Connectors;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 502 (FR-30): <see cref="WatchedRightReader"/> lists every active right of an office, for the USPTO pollers.
/// <see cref="ConnectorPollService"/> is its one caller, of whatever method; a consumer that needs ordinary rights only is to ask <see cref="OrdinaryRightCheck"/>.
/// </summary>
/// <remarks>
/// The scan reads the compiled code (<see cref="IlCallScan"/>); a call from a lambda, a local function or a state machine counts for the type it is
/// written in. The reader's constructor (the registration) and its calls to itself are not calls of it. A call by reflection is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook), with a must-fire and a must-not-fire control.
/// </remarks>
public class WatchedRightReaderCallerGuardTests
{
    /// <summary>The detector: each outermost type that uses a method or property of <paramref name="reader"/>, whatever its name.</summary>
    private static IReadOnlyList<string> Callers(IEnumerable<Type> types, Type reader) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => !r.Target.IsConstructor && r.Target.DeclaringType == reader && IlCallScan.Outermost(r.Caller) != reader)
            .Select(r => IlCallScan.Outermost(r.Caller).FullName!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];

    [Fact(DisplayName = "Task 502: only ConnectorPollService reads the watched rights (WatchedRightReader)")]
    public void OnlyThePollService_ReadsTheWatchedRights() =>
        // Exactly this one: the scan sees the call that is allowed, and no other.
        Assert.Equal([typeof(ConnectorPollService).FullName!], Callers(typeof(Program).Assembly.GetTypes(), typeof(WatchedRightReader)));

    [Fact(DisplayName = "Task 502 guard control (must fire): a direct call and a call in a lambda")]
    public void Control_AnotherCaller_IsFound()
    {
        Type[] fixtures = [typeof(WatchedRightControlDirectCall), typeof(WatchedRightControlInALambda)];

        Assert.Equal(fixtures.Select(t => t.FullName!).Order(StringComparer.Ordinal), Callers(fixtures.SelectMany(IlCallScan.WithNested), typeof(WatchedRightReader)));
    }

    [Fact(DisplayName = "Task 502 guard control (must fire): a second listing method of a reader, and a property, whatever they are called")]
    public void Control_AnotherMemberOfTheReader_IsFound()
    {
        Type[] fixtures = [typeof(WatchedRightControlSecondMethod), typeof(WatchedRightControlProperty)];

        Assert.Equal(
            fixtures.Select(t => t.FullName!).Order(StringComparer.Ordinal),
            Callers(fixtures.Append(typeof(WatchedRightControlReader)).SelectMany(IlCallScan.WithNested), typeof(WatchedRightControlReader)));
    }

    [Fact(DisplayName = "Task 502 guard control (must not fire): the method's name, a method of that name on another type, and the reader's constructor")]
    public void Control_OtherUses_AreNotFound() =>
        Assert.Empty(Callers(IlCallScan.WithNested(typeof(WatchedRightControlOtherUses)), typeof(WatchedRightReader)));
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

/// <summary>A reader with more than one way to list, and one that calls the other.</summary>
internal sealed class WatchedRightControlReader
{
    internal int Known { get; private set; }

    internal Task<IReadOnlyList<Guid>> ReadAsync() => Task.FromResult<IReadOnlyList<Guid>>([]);

    internal async Task<int> CountInAnOfficeAsync(string office) => Known = office.Length + (await ReadAsync()).Count;
}

internal static class WatchedRightControlSecondMethod
{
    internal static async Task<int> Run(WatchedRightControlReader reader) => await reader.CountInAnOfficeAsync("US");
}

internal static class WatchedRightControlProperty
{
    internal static int Run(WatchedRightControlReader reader) => reader.Known;
}

internal static class WatchedRightControlOtherUses
{
    internal static WatchedRightReader Make(Spaarke.Dataverse.IGenericEntityService entities) => new(entities);

    internal static async Task<string> Run(WatchedRightReader reader, ConnectorCursorStore cursors, WatchedAsset asset)
    {
        await cursors.ReadAsync("feed", asset, CancellationToken.None);
        return $"{reader.GetType().Name}.{nameof(WatchedRightReader.ReadAsync)}";
    }
}
