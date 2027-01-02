using System.Text.RegularExpressions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;
using Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck.Findings;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405m: the renewal check writes one kind of event, the Task that lists a right's findings, and one class does it.
/// <list type="number">
/// <item><see cref="RenewalFindingTasks"/> is the only class of the area that names the event table and writes to Dataverse; the store, the other writer, names its own table;</item>
/// <item>it is the only caller of <see cref="EventStateColumns.AddOpenedAgain"/>, and only the page service has it work, only when the sweep gave it;</item>
/// <item>it reads an event with the check's own columns and asks who made it, and never reads a Task's text;</item>
/// <item>it names the event type in the one method that makes the Task, so no update sets it;</item>
/// <item>it names no matter and no project, and the matter is named by <see cref="RenewalFindingAssignee"/> alone, which writes nothing;</item>
/// <item><see cref="RightReaderCheck"/> has two users.</item>
/// </list>
/// </summary>
/// <remarks>Known limit: a table or column name put together at run time is not seen. Enforced by: this guard (ArchTests, Stop hook and CI); the behaviour is in
/// <c>RenewalFindingTasksTests</c>.</remarks>
public sealed class RenewalFindingTaskGuardTests
{
    private const string Area = "Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck";

    private static readonly string[] Writes =
    [
        nameof(IGenericEntityService.CreateAsync), nameof(IGenericEntityService.UpsertAsync), nameof(IGenericEntityService.UpdateAsync), nameof(IGenericEntityService.UpdateIfRowVersionMatchesAsync),
        nameof(IGenericEntityService.BulkUpdateAsync), nameof(IGenericEntityService.BulkUpdateIfRowVersionsMatchAsync), nameof(IGenericEntityService.ExecuteTransactionAsync),
        nameof(IGenericEntityService.CreateMultipleAsync), nameof(IGenericEntityService.UpsertMultipleAsync), nameof(IGenericEntityService.ExecuteMultipleContinueOnErrorAsync),
        nameof(IGenericEntityService.DeleteAsync), nameof(IGenericEntityService.AssociateAsync),
    ];

    /// <summary>What is pinned: the member, and the only outermost types that may reference it.</summary>
    private static readonly (Type Target, string Member, Type[] Allowed)[] Pinned =
    [
        (typeof(EventStateColumns), nameof(EventStateColumns.AddOpenedAgain), [typeof(RenewalFindingTasks)]),
        (typeof(RenewalFindingTasks), nameof(RenewalFindingTasks.KeepAsync), [typeof(RenewalCheckService)]),
        (typeof(RenewalCheckTick), "set_" + nameof(RenewalCheckTick.FindingTasks), [typeof(RenewalCheckSweep)]),
        (typeof(RenewalCheckStore), nameof(RenewalCheckStore.RecordFindingTaskAsync), [typeof(RenewalFindingTasks)]),
        (typeof(RenewalFindingAssignee), nameof(RenewalFindingAssignee.ParalegalAsync), [typeof(RenewalFindingTasks)]),
        (typeof(RightReaderCheck), ".ctor", [typeof(RightNotice), typeof(RenewalFindingAssignee)]),
    ];

    private static readonly Lazy<IReadOnlyList<Type>> BffTypes = new(() => typeof(Program).Assembly.GetTypes());

    private static IReadOnlyList<Type> AreaTypes => [.. BffTypes.Value.Where(t => t.Namespace == Area || t.Namespace?.StartsWith(Area + ".", StringComparison.Ordinal) == true)];

    [Fact(DisplayName = "405m: one class of the renewal check writes events, and no other writer there names the table")]
    public void OneClassWritesEvents()
    {
        Assert.Equal([typeof(RenewalFindingTasks)], EventWriters(AreaTypes));
        Assert.Equal([typeof(RenewalCheckStore), typeof(RenewalFindingTasks)], Writers(AreaTypes));
    }

    [Fact(DisplayName = "405m: opening an event again, keeping the Task and giving it to a tick each have their one caller")]
    public void EachStepHasItsCaller()
    {
        var found = Found(BffTypes.Value);

        Assert.Equal(Pinned.SelectMany(p => p.Allowed.Select(a => $"{a.Name} -> {p.Target.Name}.{p.Member}")).Order(StringComparer.Ordinal), found);
    }

    [Fact(DisplayName = "405m: the Task is read through the check's own columns, its text is not among them, and who made it is asked")]
    public void TheTaskIsReadThroughTheSeam()
    {
        var uses = EngineRowSealGuardTests.UsesIn(IlCallScan.WithNested(typeof(RenewalFindingTasks)));

        Assert.Contains(uses, u => u.Member == typeof(RenewalTaskSealCheck).FullName + "." + nameof(RenewalTaskSealCheck.Columns));
        Assert.Contains(uses, u => u.Member == typeof(RenewalTaskSealCheck).FullName + "." + nameof(RenewalTaskSealCheck.Ask));
        Assert.DoesNotContain(RenewalTaskSealCheck.Columns, c => c == RenewalFindingTasks.DescriptionColumn || c == RenewalFindingTasks.NameColumn);
    }

    [Fact(DisplayName = "405m: the event type is named by the one method that makes the Task")]
    public void TheTypeIsNamedByTheCreateOnly() =>
        Assert.Equal(["NoTaskAsync"], TypeNamers(IlCallScan.WithNested(typeof(RenewalFindingTasks))));

    [Fact(DisplayName = "405m: the class that writes the Task names no matter and no project; the one that reads the matter writes nothing")]
    public void TheMatterIsNamedInOnePlace()
    {
        Assert.Empty(Containers([.. IlCallScan.WithNested(typeof(RenewalFindingTasks)), .. IlCallScan.WithNested(typeof(RenewalFindingText)), .. IlCallScan.WithNested(typeof(RenewalFindingLines))]));
        Assert.Equal(["sprk_matter", "sprk_matterid"], Containers(IlCallScan.WithNested(typeof(RenewalFindingAssignee))));
        Assert.Empty(Writers(IlCallScan.WithNested(typeof(RenewalFindingAssignee))));
    }

    [Fact(DisplayName = "405m controls: a second writer, a second caller and a named matter fire; a class that only reads does not")]
    public void TheScans_Fire()
    {
        var outsider = IlCallScan.WithNested(typeof(RenewalFindingControlOutsider)).ToList();
        Assert.Equal([typeof(RenewalFindingControlOutsider)], EventWriters(outsider));
        Assert.Equal(Pinned.Select(p => $"{nameof(RenewalFindingControlOutsider)} -> {p.Target.Name}.{p.Member}").Order(StringComparer.Ordinal), Found(outsider));
        Assert.Equal(["sprk_regardingmatter"], Containers(outsider));
        Assert.Equal(["UpdateAsync"], TypeNamers(outsider));

        var reader = IlCallScan.WithNested(typeof(RenewalFindingControlReader)).ToList();
        Assert.Empty(EventWriters(reader));
        Assert.Empty(Writers(reader));
        Assert.Empty(Found(reader));
        Assert.Empty(Containers(reader));
        Assert.Empty(TypeNamers(reader));
    }

    /// <summary>The methods that name the column of the event type; an async one, also of a nested class, by the name it has in the source, and a lambda by its own.</summary>
    private static List<string> TypeNamers(IEnumerable<Type> types) =>
    [
        .. IlCallScan.StringLoads(types).Where(s => s.Value == RenewalFindingTasks.TypeColumn)
            .Select(s => Regex.Match(s.Caller.Name, @"^<(\w+)>d__") is { Success: true } machine ? machine.Groups[1].Value : s.CallerMethod.Name)
            .Distinct().Order(StringComparer.Ordinal),
    ];

    private static List<Type> Writers(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types).Where(r => typeof(IGenericEntityService).IsAssignableFrom(r.Target.DeclaringType) && Writes.Contains(r.Target.Name))
            .Select(r => IlCallScan.Outermost(r.Caller)).Distinct().OrderBy(t => t.Name, StringComparer.Ordinal)];

    private static List<Type> EventWriters(IReadOnlyList<Type> types)
    {
        var named = IlCallScan.StringLoads(types).Where(s => s.Value == EngineEventColumns.Table).Select(s => IlCallScan.Outermost(s.Caller)).ToHashSet();
        return [.. Writers(types).Where(named.Contains)];
    }

    private static List<string> Found(IEnumerable<Type> types) =>
        [.. IlCallScan.MethodReferences(types).Where(r => Pinned.Any(p => p.Target == r.Target.DeclaringType && p.Member == r.Target.Name) && IlCallScan.Outermost(r.Caller) != r.Target.DeclaringType)
            .Select(r => $"{IlCallScan.Outermost(r.Caller).Name} -> {r.Target.DeclaringType!.Name}.{r.Target.Name}").Distinct().Order(StringComparer.Ordinal)];

    private static List<string> Containers(IEnumerable<Type> types) =>
        [.. IlCallScan.StringLoads(types).Select(s => s.Value).Where(v => v.StartsWith("sprk_", StringComparison.Ordinal) && (v.Contains("matter", StringComparison.Ordinal) || v.Contains("project", StringComparison.Ordinal)))
            .Distinct().Order(StringComparer.Ordinal)];
}

/// <summary>MUST FIRE for every rule: a class that is not listed.</summary>
internal static class RenewalFindingControlOutsider
{
    internal static async Task<object?[]> Run(
        IGenericEntityService dataverse, RenewalFindingTasks tasks, RenewalFindingAssignee assignee, RenewalCheckStore store, RenewalCheckTick tick, RenewalFindingWork work,
        RenewalCheckRows rows, RenewalIdentityAnswer identity)
    {
        var row = new Microsoft.Xrm.Sdk.Entity("sprk_event") { ["sprk_regardingmatter"] = null };
        EventStateColumns.AddOpenedAgain(new Dictionary<string, object?>(), default, default);
        return
        [
            await dataverse.CreateAsync(row, CancellationToken.None),
            await tasks.KeepAsync(work, tick with { FindingTasks = null }, CancellationToken.None),
            await store.RecordFindingTaskAsync(Guid.NewGuid(), new RenewalFindingTaskRow(Guid.NewGuid(), 1, "made"), [], rows, identity, CancellationToken.None),
            await assignee.ParalegalAsync(Guid.NewGuid(), CancellationToken.None),
            new RightReaderCheck(null!, null!, null!, null!, "control"),
        ];
    }

    /// <summary>An update that names the event type.</summary>
    internal static async Task UpdateAsync(Microsoft.Xrm.Sdk.Entity target)
    {
        await Task.Yield();
        target[RenewalFindingTasks.TypeColumn] = null;
    }
}

/// <summary>MUST NOT FIRE: it names the table and reads.</summary>
internal static class RenewalFindingControlReader
{
    internal static Task<Microsoft.Xrm.Sdk.Entity> Run(IGenericEntityService dataverse, Guid id) => dataverse.RetrieveAsync("sprk_event", id, ["statuscode"], CancellationToken.None);
}
