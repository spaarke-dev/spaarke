using Sprk.Bff.Api.Services.Rules.Execution;

// A compiled control fixture for Spaarke.ArchTests.EngineEventWriterCallerGuardTests (task 402, uac-r2 C1). Never run; only its IL is
// read. It sits in the engine's namespace to stand in for an engine run handler (the guard scans the BFF assembly only, so this namespace
// in the test assembly grants nothing).
namespace Sprk.Bff.Api.Services.Rules.Execution.ArchControls;

/// <summary>MUST NOT FIRE: a caller in the engine's namespace.</summary>
internal static class EngineWriterControlInsideTheEngine
{
    internal static Task<EngineEventCreateResult> Run(IEngineEventCreator creator, EngineRunRoute route, EngineEventCreate create) =>
        creator.CreateAsync(route, create, null, CancellationToken.None);
}

/// <summary>
/// MUST FIRE for EngineRightStampGuardTests (task 411c condition 4): a builder of an engine create in the engine's namespace that is not a
/// reviewed create site (the allowance names types, never a namespace).
/// </summary>
internal static class EngineRightControlInsideTheEngine
{
    internal static EngineEventCreate Build(EngineEventStamp stamp) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "k", stamp, EngineConfirmationState.AutoCreated, EngineConfidenceBand.Green);
}

/// <summary>
/// MUST FIRE for the close by Action's own guard (task 405b part 2): a caller in the engine's namespace, where the general C1 guard is silent; only
/// the renewal completion intake may close a period's Tasks by Action.
/// </summary>
internal static class EngineWriterControlActionCloseInsideTheEngine
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventActionClose close) =>
        writer.CloseByActionAsync(route, close, CancellationToken.None);
}

/// <summary>
/// MUST FIRE for the Miss route's own guard (task 411a): a caller in the engine's namespace, where the general C1 guard is silent; only the miss
/// sweep may call the Miss route.
/// </summary>
internal static class EngineWriterControlMissInsideTheEngine
{
    internal static Task<EngineEventWriteResult> Run(EngineEventWriter writer, EngineRunRoute route, EngineEventMiss miss) =>
        writer.MarkMissedAsync(route, miss, CancellationToken.None);
}
