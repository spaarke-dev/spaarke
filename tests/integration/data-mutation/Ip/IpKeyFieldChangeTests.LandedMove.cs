using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: the question a reparent asks about the person says "no" only when Dataverse did.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    /// <summary>Another parent, or another family.</summary>
    private static Dictionary<string, object?> AMove(bool family, Guid? to = null) => family ? ToFamily(to) : Body(Parent(to ?? PctTwo));

    // ── The person's rights on the secure record that is left ──────────────────────────────────────────────────────

    /// <summary>Only the rights on the secure family that is left are not answered: that is no "no".</summary>
    [Theory]
    [InlineData(true, 503)]
    [InlineData(true, 429)]
    [InlineData(true, 0)]
    [InlineData(true, 403)]
    [InlineData(false, 503)]
    [InlineData(false, 429)]
    [InlineData(false, 0)]
    [InlineData(false, 403)]
    public async Task LeavingASecureRecord_AQuestionWithoutAnAnswer_IsCheckFailed_AndADefiniteNoIsDenied(bool family, int status)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var move = RealMove(PctOne, secureParents: family ? [] : [PctOne], secureFamily: family);
        MayLeaveSecure(true);
        var (permitted, left, asked) = (_caller.OnGet, family ? Family : SecureFamily, 0);
        _caller.OnGet = path =>
        {
            if (!AsksRightsOn(path, left))
                return permitted!(path);
            asked++;
            return DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted.");
        };

        var result = await Move(AMove(family, family ? OrdinaryFamily : PctTwo), move);

        asked.Should().BePositive();
        if (status == StatusCodes.Status403Forbidden)
            Denied(result);
        else
            Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
                .ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        NothingMoved();
    }
}
