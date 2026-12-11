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
