using FluentAssertions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Intake.IntakeApprovalTestBed;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Intake;

/// <summary>
/// The internal run-status decision as the service layer exposes it (spaarke-intake-pipeline-r1 task 024; the MCP status tool, task 044,
/// calls it with its own caller's token): <see cref="IntakeRunStatusService.CanCallerReadAsync"/> admits Read on the request asked AS THE
/// CALLER, and nothing else. The REAL service over <see cref="IntakeApprovalTestBed"/>; the only double is the probe's answer.
/// </summary>
/// <remarks>Maintain-class (ADR-038, auth path).</remarks>
public sealed class IntakeRunStatusAuthorizationTests
{
    private static IntakeRunStatusService Service(IntakeApprovalTestBed bed) =>
        new(bed.Run.Store, bed.Probe.Object, bed.Run.Logs.CreateLogger<IntakeRunStatusService>());

    [Theory]
    [InlineData(AccessRights.Read, true)]
    [InlineData(AccessRights.Read | AccessRights.Write, true)]
    [InlineData(AccessRights.Write, false)]
    [InlineData(AccessRights.None, false)]
    public async Task CanCallerReadAsync_AdmitsReadOnTheRequest_Only(AccessRights rights, bool expected)
    {
        var bed = new IntakeApprovalTestBed();
        bed.Rights[Alice.Token] = rights;

        var allowed = await Service(bed).CanCallerReadAsync(Alice.Token, IntakeRunTestBed.RequestId, CancellationToken.None);

        allowed.Should().Be(expected);
        bed.Probe.Verify(p => p.GetCallerRightsAsync(Alice.Token, IntakeApprovalService.RequestEntitySet, IntakeRunTestBed.RequestId, It.IsAny<CancellationToken>()),
            Times.AtLeastOnce, "the question is asked of the request, as the caller");
    }

    [Fact]
    public async Task CanCallerReadAsync_AFault_NoToken_OrAnEmptyId_Denies()
    {
        var bed = new IntakeApprovalTestBed();
        bed.RightsFault.Add(Alice.Token);
        var service = Service(bed);

        (await service.CanCallerReadAsync(Alice.Token, IntakeRunTestBed.RequestId, CancellationToken.None)).Should().BeFalse();
        (await service.CanCallerReadAsync(null, IntakeRunTestBed.RequestId, CancellationToken.None)).Should().BeFalse();
        (await service.CanCallerReadAsync(Bob.Token, Guid.Empty, CancellationToken.None)).Should().BeFalse();
        bed.Probe.Verify(p => p.GetCallerRightsAsync(It.Is<string?>(t => t != Alice.Token), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never, "no token and an empty id are refused before anything is asked");
    }
}
