using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles.AgentProfileTestData;

namespace Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;

/// <summary>
/// What a review run records about the profile it used (FR-15, owner decision 2026-12-08): the compiled profile's version hash, which
/// names every layer version, plus the most specific layer version as the lookup. The real resolver chain runs over the in-memory
/// Dataverse; data is synthetic.
/// </summary>
public class ReviewRunProfileTests
{
    [Fact]
    public async Task WithProfile_RecordsTheCompiledHashAndTheMostSpecificLayerVersion()
    {
        var rig = new AgentProfileTestRig();
        rig.AddFirm();
        var person = rig.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        var resolution = await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);

        var start = new ReviewRunStart { TriggeredBy = CallerAUser }.WithProfile(resolution);

        start.ProfileHash.Should().Be(resolution.Profile!.VersionHash).And.StartWith("sha256:").And.HaveLength(71);
        start.ProfileVersionId.Should().Be(person.VersionId, "the person layer is the most specific one compiled");
    }

    [Fact]
    public async Task WithProfile_ADifferentPersonVersion_ChangesTheHash()
    {
        var first = new AgentProfileTestRig();
        first.AddFirm();
        first.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position.", "person")));
        var second = new AgentProfileTestRig();
        second.AddFirm();
        second.AddPerson(CallerAUser, Layer(ProfileLayerKind.Person, Position("nda.residuals", "Alpha person position, revised.", "person")));

        var a = new ReviewRunStart { TriggeredBy = CallerAUser }
            .WithProfile(await first.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None));
        var b = new ReviewRunStart { TriggeredBy = CallerAUser }
            .WithProfile(await second.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None));

        a.ProfileHash.Should().NotBe(b.ProfileHash);
    }

    [Fact]
    public async Task WithProfile_ARefusedResolution_RecordsNothing()
    {
        var rig = new AgentProfileTestRig(); // no firm layer: NO_PROFILE
        var resolution = await rig.Resolver.ResolveAsync(Principal(CallerAOid), matterId: null, CancellationToken.None);
        var earlier = new ReviewRunStart { TriggeredBy = CallerAUser, ProfileVersionId = Guid.NewGuid(), ProfileHash = "sha256:stale" };

        var start = earlier.WithProfile(resolution);

        resolution.IsResolved.Should().BeFalse();
        start.ProfileHash.Should().BeNull();
        start.ProfileVersionId.Should().BeNull();
    }
}
