using FluentAssertions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Access;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021b: the until-return marker (<see cref="AccessInheritance.OwnUntilReturn"/>) an intake
/// harness puts on its outputs, held until the request's Return. The pure record rules: <see cref="AccessInheritance.Parse"/>
/// refuses a marker shape the BFF never writes, the one factory (<see cref="AccessInheritance.OwnNarrowingUntilReturn"/>), the
/// carry rule (<see cref="AccessInheritance.KeepingUntilReturnWith"/>) and the release input
/// (<see cref="AccessInheritance.WithoutOwnNarrowing"/>). Added for quality alert #1821 (mutation-nightly): each test pins a
/// line whose break the earlier tests let through. The release plan itself is tested in <c>ReturnReleaseTests</c>.
/// </summary>
public class UntilReturnOwnNarrowingTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Limited = InheritedAccessPermission.Limited;
    private const int Restricted = InheritedAccessPermission.Restricted;

    private static readonly IReadOnlyList<string> SomeParents = new[] { "sprk_servicerequest" };

    /// <summary>A stored record as the column holds it, with only the fields this test varies.</summary>
    private static string Stored(int? ownPermission, bool ownProvisional, bool ownUntilReturn)
    {
        var own = ownPermission is { } p ? p.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null";
        return "{\"v\":1,\"parents\":[],\"floorSecure\":false,\"floorPermission\":" + Standard
            + ",\"ownSecure\":false,\"ownPermission\":" + own
            + ",\"ownProvisional\":" + (ownProvisional ? "true" : "false")
            + ",\"ownUntilReturn\":" + (ownUntilReturn ? "true" : "false") + "}";
    }

    // ── Parse: the marker's only valid shape ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_ReadsTheMarkerOnAnOwnRestricted()
    {
        var (value, unreadable) = AccessInheritance.Parse(Stored(Restricted, ownProvisional: false, ownUntilReturn: true));

        unreadable.Should().BeFalse("this is exactly the shape the factory writes");
        value!.OwnUntilReturn.Should().BeTrue();
        value.OwnPermission.Should().Be(Restricted);
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Standard)]
    public void Parse_RefusesTheMarkerOnAnOwnValueThatIsNotRestricted(int ownPermission)
    {
        var (value, unreadable) = AccessInheritance.Parse(Stored(ownPermission, ownProvisional: false, ownUntilReturn: true));

        unreadable.Should().BeTrue("the BFF never writes the until-return marker on anything but an own Restricted");
        value.Should().BeNull();
    }

    [Fact]
    public void Parse_RefusesTheMarkerWithNoOwnValue()
    {
        var (value, unreadable) = AccessInheritance.Parse(Stored(ownPermission: null, ownProvisional: false, ownUntilReturn: true));

        unreadable.Should().BeTrue();
        value.Should().BeNull();
    }

    [Fact]
    public void Parse_RefusesTheMarkerTogetherWithTheProvisionalOne()
    {
        var (value, unreadable) = AccessInheritance.Parse(Stored(Restricted, ownProvisional: true, ownUntilReturn: true));

        unreadable.Should().BeTrue("the two markers are never written together");
        value.Should().BeNull();
    }

    [Fact]
    public void Parse_LeavesARecordWithoutTheMarkerAlone()
    {
        var (value, unreadable) = AccessInheritance.Parse(Stored(Limited, ownProvisional: false, ownUntilReturn: false));

        unreadable.Should().BeFalse();
        value!.OwnUntilReturn.Should().BeFalse();
        value.OwnPermission.Should().Be(Limited);
    }

    // ── The one factory ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheFactory_WritesAnOwnRestrictedHold_WithNothingSecureAndNoParents()
    {
        var hold = AccessInheritance.OwnNarrowingUntilReturn(Restricted);

        hold.Parents.Should().BeEmpty();
        hold.FloorSecure.Should().BeFalse();
        hold.FloorPermission.Should().Be(Standard);
        hold.OwnSecure.Should().BeFalse("the hold narrows access; it never marks the output secure");
        hold.OwnPermission.Should().Be(Restricted);
        hold.OwnUntilReturn.Should().BeTrue();
        hold.OwnProvisional.Should().BeFalse();
        hold.Serialize().Should().Be(
            "{\"v\":1,\"parents\":[],\"floorSecure\":false,\"floorPermission\":" + Standard
            + ",\"ownSecure\":false,\"ownPermission\":" + Restricted + ",\"ownUntilReturn\":true}");
        AccessInheritance.Parse(hold.Serialize()).Value!.OwnUntilReturn.Should().BeTrue();
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Standard)]
    public void TheFactory_RefusesAnythingButRestricted(int permission)
    {
        var act = () => AccessInheritance.OwnNarrowingUntilReturn(permission);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .Where(e => e.ParamName == "permission" && e.Message.Contains("The until-return hold is Restricted."));
    }

    // ── Carrying the marker onto new facts ───────────────────────────────────────────────────────────────────

    [Fact]
    public void Keeping_CarriesTheMarker_WhenTheFactsKeepTheSameOwnValue()
    {
        var facts = new AccessInheritance(SomeParents, false, Limited, false, Restricted);

        var kept = AccessInheritance.OwnNarrowingUntilReturn(Restricted).KeepingUntilReturnWith(facts);

        kept.OwnUntilReturn.Should().BeTrue();
        kept.Parents.Should().BeEquivalentTo(SomeParents);
        kept.FloorPermission.Should().Be(Limited);
        kept.OwnPermission.Should().Be(Restricted);
    }

    [Fact]
    public void Keeping_DropsTheMarker_WhenTheFactsCarryADifferentOwnValue()
    {
        var facts = new AccessInheritance(SomeParents, false, Standard, false, Limited);

        var kept = AccessInheritance.OwnNarrowingUntilReturn(Restricted).KeepingUntilReturnWith(facts);

        kept.OwnUntilReturn.Should().BeFalse("a changed own value is no longer the harness's hold");
    }

    [Fact]
    public void Keeping_NeverAddsTheMarker_WhenTheOriginalHadNone()
    {
        var facts = new AccessInheritance(SomeParents, false, Standard, false, Restricted);

        var kept = AccessInheritance.OwnNarrowing(Restricted).KeepingUntilReturnWith(facts);

        kept.OwnUntilReturn.Should().BeFalse("a narrowing a person set must never become releasable at Return");
    }

    [Fact]
    public void Keeping_RefusesNoFacts()
    {
        var act = () => AccessInheritance.OwnNarrowingUntilReturn(Restricted).KeepingUntilReturnWith(null!);

        act.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "facts");
    }

    // ── The release input ────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void WithoutOwnNarrowing_RemovesTheOwnValueAndTheMarker_AndKeepsParentsAndFloor()
    {
        var held = new AccessInheritance(SomeParents, true, Limited, true, Restricted)
            .KeepingUntilReturnWith(new AccessInheritance(SomeParents, true, Limited, true, Restricted));

        var released = held.WithoutOwnNarrowing();

        released.Parents.Should().BeEquivalentTo(SomeParents);
        released.FloorSecure.Should().BeTrue();
        released.FloorPermission.Should().Be(Limited);
        released.OwnSecure.Should().BeFalse("the record's own secure flag goes with its own narrowing");
        released.OwnPermission.Should().BeNull();
        released.OwnUntilReturn.Should().BeFalse();
    }
}
