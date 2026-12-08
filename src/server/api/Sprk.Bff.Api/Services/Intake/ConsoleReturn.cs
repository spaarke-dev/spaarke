using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Services.Dataverse;

namespace Sprk.Bff.Api.Services.Intake;

/// <summary>
/// The Console door's Return (spaarke-intake-pipeline-r1 task 022, FR-14): on the Return stage of an approved Console run, the approved
/// ReturnRoles outputs are released on the request, exactly as the Front Door releases them (<see cref="IntakeDoorReturnBase"/>), and
/// nothing else happens.
/// </summary>
/// <remarks>
/// <para><b>No message.</b> The submitter is an internal user who watches the request in the Console (the run-status route and the Work
/// Item); the Front Door's bell message exists because an external requester has no other signal. Sending none keeps the Console return
/// free of a second Dataverse write and a second hold reason: a release that lands is a return that lands.</para>
/// <para>§11: <i>Existing</i> - <see cref="FrontDoorReturn"/>'s release, now <see cref="IntakeDoorReturnBase"/>. <i>Extension</i> - a
/// door registers one <see cref="IIntakeDoorReturn"/> per channel (task 013), so the Console needs its own slot. <i>Cost of doing nothing</i> -
/// every Console run is held at Return (<c>intake.return_unavailable</c>) and FR-14's "the outputs come back on the request" fails.</para>
/// </remarks>
public class ConsoleReturn : IntakeDoorReturnBase
{
    public ConsoleReturn(
        IntakeRunStore store,
        ISpeFileOperations files,
        CoreAncestorResolver release,
        RecordContainerResolver containers,
        IGenericEntityService entities,
        ILogger<ConsoleReturn> logger)
        : base("Console", store, files, release, containers, entities, logger)
    {
    }

    /// <inheritdoc />
    public override int Channel => IntakeChannels.Console;

    /// <inheritdoc />
    public override async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return await ReleaseOutputsAsync(context, cancellationToken).ConfigureAwait(false) ?? IntakeDoorReturnOutcome.Returned;
    }
}
