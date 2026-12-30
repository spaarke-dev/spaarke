using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Copilot door's Return (spaarke-intake-pipeline-r1 task 044, FR-21): the Console's (<see cref="ConsoleReturn"/>) on its own channel, so
/// the approved outputs are released on the request and the submitter gets one bell. No email is sent.
/// </summary>
/// <remarks>§11: <i>Existing</i> - <see cref="ConsoleReturn"/>. <i>Extension</i> - it is extended; a door's Return is found by its one channel, so
/// the channel needs its own class. <i>Cost of doing nothing</i> - every Copilot run is held at Return.</remarks>
public class CopilotReturn(
    IntakeRunStore store,
    ISpeFileOperations files,
    CoreAncestorResolver release,
    RecordContainerResolver containers,
    IGenericEntityService entities,
    NotificationService notifications,
    ILogger<ConsoleReturn> logger)
    : ConsoleReturn(store, files, release, containers, entities, notifications, logger)
{
    /// <inheritdoc />
    public override int Channel => IntakeChannels.Copilot;
}
