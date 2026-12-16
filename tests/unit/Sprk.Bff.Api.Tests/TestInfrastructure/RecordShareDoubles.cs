using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Access;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// <see cref="IDataverseRecordShareService"/> doubles for Message send rigs. #4211: an unfiled Message send into a thread not anchored
/// to a record asks <see cref="IDataverseRecordShareService.GetPrincipalRightsOrUnknownAsync"/> whether its sender can read the
/// message, and fails when not.
/// A rig that does not model that grant answers Read, as a grant that worked would. A test about the check sets its own answer
/// after construction (a later Moq setup wins).
/// </summary>
internal static class RecordShareDoubles
{
    /// <summary>A loose double whose effective-rights read answers <see cref="AccessRights.Read"/> for every principal and record.</summary>
    public static Mock<IDataverseRecordShareService> SenderCanRead()
    {
        var shares = new Mock<IDataverseRecordShareService>();
        shares
            .Setup(s => s.GetPrincipalRightsOrUnknownAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AccessRights?)AccessRights.Read);
        return shares;
    }
}
