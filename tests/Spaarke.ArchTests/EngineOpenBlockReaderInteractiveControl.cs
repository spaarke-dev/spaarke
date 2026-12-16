using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Spaarke.ArchTests.Controls.Rules.Interactive;

/// <summary>
/// MUST FIRE for <c>EngineOpenBlockReaderGuardTests.TheInteractiveService_NeverUsesTheReader</c> (task 411c, uac-r2 ruling 1 (c)): a commit in an
/// interactive namespace that reads the engine's app-only open blocks. Its own file because the pin reads the namespace.
/// </summary>
internal sealed class OpenBlockReaderControlInteractive(EngineOpenBlockReader reader)
{
    internal async Task<int> CommitAsync() => (await reader.ReadAsync([Guid.NewGuid()], Guid.NewGuid(), null, CancellationToken.None)).Blocks.Count;
}
