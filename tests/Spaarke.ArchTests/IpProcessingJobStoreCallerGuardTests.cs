using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-ip-module-r1 (PCT filing date, slice 3): a change request row of the IP store is created by the two typed changes of a right only, each by its
/// own method: the base-date change in its transaction (the application's write of a key-field change and a late move of a creating Action take the row from it,
/// <c>IpBaseDateChange.ChangeRowAsync</c>), the key-field change, for the second request of a parent change whose owner was not settled. No create of a right makes one. The follow-up makes one too, through
/// that late move: a creating Action that is moved with a date the follow-up copied is recorded like every other move (<see cref="RowMakers"/>).
/// Only the follow-up (<see cref="IpFactsChangedJob"/>) lists the open rows and updates one. Only the administrators' list (<c>IpUnfinishedList</c>) reads what is
/// not finished: it is behind the administrator role, writes nothing, and trims the rights to the caller.
/// Enforced by: this guard, with a control that must fire.
/// </summary>
/// <remarks><b>Maintenance.</b> A new caller must make the change it is about only when the row is there; add it to <see cref="Callers"/>, or to
/// <see cref="RowMakers"/> when it takes the row from the base-date change, with that change.</remarks>
public class IpProcessingJobStoreCallerGuardTests
{
    private static readonly string[] Callers =
    [
        $"{nameof(IpBaseDateChange)} -> {nameof(IpProcessingJobStore.RowForTransaction)}",
        $"{nameof(IpKeyFieldChange)} -> {nameof(IpProcessingJobStore.KeepBeforeChangeAsync)}",
    ];

    /// <summary>Who takes the row from the base-date change, for a transaction of its own.</summary>
    private static readonly string[] RowMakers =
    [
        $"{nameof(IpBaseDateChange)} -> {nameof(IpBaseDateChange.ChangeRowAsync)}",
        $"{nameof(IpKeyFieldChange)} -> {nameof(IpBaseDateChange.ChangeRowAsync)}",
        $"{nameof(IpLateActionMove)} -> {nameof(IpBaseDateChange.ChangeRowAsync)}",
    ];

    private static readonly string[] FollowUp =
    [
        $"{nameof(IpFactsChangedJob)} -> {nameof(IpProcessingJobStore.MoveOnAsync)}",
        $"{nameof(IpFactsChangedJob)} -> {nameof(IpProcessingJobStore.OpenRowsAsync)}",
    ];

    private static readonly string[] AdministratorsList = [$"{nameof(IpUnfinishedList)} -> {nameof(IpProcessingJobStore.UnfinishedRowsAsync)}"];

    private static List<string> CreatesIn(IEnumerable<Type> types) =>
        CallsIn(types, nameof(IpProcessingJobStore.RowForTransaction), nameof(IpProcessingJobStore.KeepBeforeChangeAsync));

    private static List<string> RowMakersIn(IEnumerable<Type> types) => CallsOf(typeof(IpBaseDateChange), types, nameof(IpBaseDateChange.ChangeRowAsync));

    private static List<string> CallsIn(IEnumerable<Type> types, params string[] methods) => CallsOf(typeof(IpProcessingJobStore), types, methods);

    private static List<string> CallsOf(Type declaring, IEnumerable<Type> types, params string[] methods) =>
        [.. IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == declaring && methods.Contains(r.Target.Name))
            .Select(r => $"{Outermost(r.Caller).Name} -> {r.Target.Name}").Distinct().Order(StringComparer.Ordinal)];

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    [Fact(DisplayName = "IP change requests: the base-date change and the key-field change create them, each in its own way, and nothing else does")]
    public void TheTwoTypedChangesCreateTheRows() => Assert.Equal(Callers, CreatesIn(typeof(Program).Assembly.GetTypes()));

    [Fact(DisplayName = "IP change requests: the row for a transaction is taken by the two typed changes and the late move of a creating Action only")]
    public void OnlyTheThreeTakeTheRowForATransaction() => Assert.Equal(RowMakers, RowMakersIn(typeof(Program).Assembly.GetTypes()));

    [Fact(DisplayName = "IP change requests control (must fire): another taker of the row for a transaction is seen")]
    public void AnotherTakerFires() =>
        Assert.Equal([$"{nameof(IpProcessingJobStoreCallerControl)} -> {nameof(IpBaseDateChange.ChangeRowAsync)}"],
            RowMakersIn(IlCallScan.WithNested(typeof(IpProcessingJobStoreCallerControl))));

    [Fact(DisplayName = "IP change requests: only the follow-up lists the open rows and updates one")]
    public void OnlyTheFollowUpListsAndUpdatesTheRows() =>
        Assert.Equal(FollowUp, CallsIn(typeof(Program).Assembly.GetTypes(), nameof(IpProcessingJobStore.OpenRowsAsync), nameof(IpProcessingJobStore.MoveOnAsync)));

    [Fact(DisplayName = "IP change requests: only the administrators' list reads what is not finished")]
    public void OnlyTheAdministratorsListReadsWhatIsNotFinished() =>
        Assert.Equal(AdministratorsList, CallsIn(typeof(Program).Assembly.GetTypes(), nameof(IpProcessingJobStore.UnfinishedRowsAsync)));

    [Fact(DisplayName = "IP change requests control (must fire): another reader of what is not finished is seen")]
    public void AnotherReaderOfWhatIsNotFinishedFires() =>
        Assert.Equal([$"{nameof(IpProcessingJobStoreCallerControl)} -> {nameof(IpProcessingJobStore.UnfinishedRowsAsync)}"],
            CallsIn(IlCallScan.WithNested(typeof(IpProcessingJobStoreCallerControl)), nameof(IpProcessingJobStore.UnfinishedRowsAsync)));

    [Fact(DisplayName = "IP change requests control (must fire): another caller is seen, inside an async method too")]
    public void AnotherCallerFires() =>
        Assert.Equal([$"{nameof(IpProcessingJobStoreCallerControl)} -> {nameof(IpProcessingJobStore.KeepBeforeChangeAsync)}"],
            CreatesIn(IlCallScan.WithNested(typeof(IpProcessingJobStoreCallerControl))));

    [Fact(DisplayName = "IP change requests control (must fire): another reader of the open rows is seen")]
    public void AnotherReaderFires() =>
        Assert.Equal([$"{nameof(IpProcessingJobStoreCallerControl)} -> {nameof(IpProcessingJobStore.OpenRowsAsync)}"],
            CallsIn(IlCallScan.WithNested(typeof(IpProcessingJobStoreCallerControl)), nameof(IpProcessingJobStore.OpenRowsAsync), nameof(IpProcessingJobStore.MoveOnAsync)));
}

/// <summary>CONTROL for <see cref="IpProcessingJobStoreCallerGuardTests"/>, never called.</summary>
internal static class IpProcessingJobStoreCallerControl
{
    internal static async Task<IpJobRowOutcome> Elsewhere(Spaarke.Dataverse.IGenericEntityService entities, Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        (await IpProcessingJobStore.KeepBeforeChangeAsync(
            entities, configuration, Sprk.Bff.Api.Models.ProcessingJobType.IpFactsChanged, Guid.NewGuid(), "{}", CancellationToken.None)).Outcome;

    internal static async Task<bool> Row(Spaarke.Dataverse.IGenericEntityService entities, Microsoft.Extensions.Configuration.IConfiguration configuration) =>
        (await IpBaseDateChange.ChangeRowAsync("control", Guid.NewGuid(), Guid.NewGuid(), [], null, Guid.NewGuid(), entities, configuration,
            Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, "control", CancellationToken.None)).Row is null;

    internal static async Task<int> List(Spaarke.Dataverse.IGenericEntityService entities) =>
        (await IpProcessingJobStore.OpenRowsAsync(entities, Sprk.Bff.Api.Models.ProcessingJobType.IpFactsChanged, CancellationToken.None)).Count;

    internal static async Task<int> Unfinished(Spaarke.Dataverse.IGenericEntityService entities) =>
        (await IpProcessingJobStore.UnfinishedRowsAsync(entities, Sprk.Bff.Api.Models.ProcessingJobType.IpFactsChanged, 1, CancellationToken.None)).Rows.Count;
}
