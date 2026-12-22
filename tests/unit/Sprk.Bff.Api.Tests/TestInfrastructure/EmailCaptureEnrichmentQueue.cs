using Microsoft.Extensions.DependencyInjection;
using Moq;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Services.Communication;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// The two seams <see cref="Sprk.Bff.Api.Services.Communication.EmailUploadCaptureService"/> hands a new capture's enrichment to
/// (spaarkeai-word-add-in-r1 task 165), for the suites that build the real capture and do not look at its enrichment.
/// </summary>
internal static class EmailCaptureEnrichmentQueue
{
    /// <summary>A queue that accepts every job (into <paramref name="submitted"/> when given), so nothing runs in the save.</summary>
    public static JobSubmissionService Accepting(List<JobContract>? submitted = null) =>
        CommunicationPostSendTests.BuildJobQueue(submitted ?? [], postSendSubmit: null);

    /// <summary>The fallback's scope, never opened while the queue accepts.</summary>
    public static IServiceScopeFactory NoScope => Mock.Of<IServiceScopeFactory>(MockBehavior.Strict);
}
