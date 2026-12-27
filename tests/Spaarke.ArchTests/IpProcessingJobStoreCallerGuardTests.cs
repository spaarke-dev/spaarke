using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): a change request row of the IP store is created by the two typed changes of a right only, each by its
/// own method: the base-date change in its transaction, the key-field change before its write. No create of a right, job or other route makes one.
/// Enforced by: this guard, with a control that must fire.
/// </summary>
/// <remarks><b>Maintenance.</b> A new caller must make the change it is about only when the row is there; add it to <see cref="Callers"/> with that change.</remarks>
public class IpProcessingJobStoreCallerGuardTests
{
    private static readonly string[] Callers =
    [
        $"{nameof(IpBaseDateChange)} -> {nameof(IpProcessingJobStore.RowForTransaction)}",
        $"{nameof(IpKeyFieldChange)} -> {nameof(IpProcessingJobStore.KeepBeforeChangeAsync)}",
    ];

    private static List<string> CreatesIn(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(IpProcessingJobStore) && r.Target.Name is nameof(IpProcessingJobStore.RowForTransaction) or nameof(IpProcessingJobStore.KeepBeforeChangeAsync))
            .Select(r => $"{Outermost(r.Caller).Name} -> {r.Target.Name}").Distinct().Order(StringComparer.Ordinal)];

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    [Fact(DisplayName = "IP change requests: the base-date change and the key-field change create them, each in its own way, and nothing else does")]
    public void TheTwoTypedChangesCreateTheRows() => Assert.Equal(Callers, CreatesIn(typeof(Program).Assembly.GetTypes()));

    [Fact(DisplayName = "IP change requests control (must fire): another caller is seen, inside an async method too")]
    public void AnotherCallerFires() =>
        Assert.Equal([$"{nameof(IpProcessingJobStoreCallerControl)} -> {nameof(IpProcessingJobStore.KeepBeforeChangeAsync)}"],
            CreatesIn(IlCallScan.WithNested(typeof(IpProcessingJobStoreCallerControl))));
}

/// <summary>CONTROL for <see cref="IpProcessingJobStoreCallerGuardTests"/>, never called.</summary>
internal static class IpProcessingJobStoreCallerControl
{
    internal static async Task<IpJobRowOutcome> Elsewhere(Spaarke.Dataverse.IGenericEntityService entities, Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        (await IpProcessingJobStore.KeepBeforeChangeAsync(
            entities, configuration, Sprk.Bff.Api.Models.ProcessingJobType.IpFactsChanged, Guid.NewGuid(), "{}", CancellationToken.None)).Outcome;
}
