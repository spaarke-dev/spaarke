using FluentAssertions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Access;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021b: the until-return marker on an own narrowing
/// (<see cref="AccessInheritance.OwnUntilReturn"/>), the system hold an intake harness puts on each output until the request's
/// Return release. The pure record only: its factory, its stored shape, the shapes <see cref="AccessInheritance.Parse"/>
/// refuses, how a later record keeps the marker, and the record the release decides on. The release itself is tested in
/// <c>ReturnReleaseTests</c>. Added for the 2026-12-04 mutation night (#1821), which found these lines untested.
/// </summary>
public class UntilReturnOwnNarrowingTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Limited = InheritedAccessPermission.Limited;
    private const int Restricted = InheritedAccessPermission.Restricted;

    private static readonly string[] Parents = ["sprk_matter:21b021b0-021b-421b-821b-00000000021b"];

    // ── The factory ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheHold_IsAnOwnRestricted_WithNothingElseSecure_AndItsTextCarriesTheMarker()
    {
        var hold = AccessInheritance.OwnNarrowingUntilReturn(Restricted);

        hold.OwnUntilReturn.Should().BeTrue();
        hold.OwnProvisional.Should().BeFalse();
        hold.Parents.Should().BeEmpty();
        hold.FloorSecure.Should().BeFalse();
        hold.FloorPermission.Should().Be(Standard);
        hold.OwnSecure.Should().BeFalse();
        hold.OwnPermission.Should().Be(Restricted);
        hold.Serialize().Should().Be(
            """{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":100000002,"ownUntilReturn":true}""");
    }

    [Fact]
    public void TheHold_RoundTrips_WithItsMarker()
    {
        var hold = AccessInheritance.OwnNarrowingUntilReturn(Restricted);

        var (record, unreadable) = AccessInheritance.Parse(hold.Serialize());

        unreadable.Should().BeFalse();
        record!.OwnUntilReturn.Should().BeTrue();
        record.OwnPermission.Should().Be(Restricted);
        record.SameAs(hold).Should().BeTrue();
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(Standard)]
    public void TheFactory_OnlyMakesARestrictedHold(int permission)
    {
        var act = () => AccessInheritance.OwnNarrowingUntilReturn(permission);

        act.Should().Throw<ArgumentOutOfRangeException>()
            .WithMessage("The until-return hold is Restricted.*")
            .Where(e => e.ParamName == "permission" && Equals(e.ActualValue, permission));
    }

    [Fact]
    public void SameAs_SeesTheMarker()
    {
        AccessInheritance.OwnNarrowingUntilReturn(Restricted).SameAs(AccessInheritance.OwnNarrowing(Restricted)).Should().BeFalse(
            "dropping the marker is a change the reconciler writes");
    }

    [Fact]
    public void AWithOnAHold_DropsTheMarker()
    {
        var copied = AccessInheritance.OwnNarrowingUntilReturn(Restricted) with { FloorPermission = Limited };

        copied.OwnUntilReturn.Should().BeFalse("a with drops the marker");
        copied.OwnPermission.Should().Be(Restricted);
    }

    // ── Parse: only the shape the factory writes is readable ────────────────────────────────────────────────

    [Theory]
    // The marker with the provisional one, on an own Restricted.
    [InlineData("100000002", "true")]
    // The marker on an own value that is not Restricted, or on none.
    [InlineData("100000001", "false")]
    [InlineData("100000000", "false")]
    [InlineData("null", "false")]
    public void AMarkerOnAnyOtherShape_IsUnreadable_SoTheRowIsOnlyEverRaised(string ownPermission, string provisional)
    {
        var text = $$"""{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":{{ownPermission}},"ownProvisional":{{provisional}},"ownUntilReturn":true}""";

        var (record, unreadable) = AccessInheritance.Parse(text);

        unreadable.Should().BeTrue("the BFF writes the marker only on an own Restricted that is not provisional");
        record.Should().BeNull();
    }

    [Fact]
    public void TheMarkerOnANonProvisionalRestricted_IsReadable()
    {
        const string text = """{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":100000002,"ownProvisional":false,"ownUntilReturn":true}""";

        var (record, unreadable) = AccessInheritance.Parse(text);

        unreadable.Should().BeFalse();
        record!.OwnUntilReturn.Should().BeTrue();
    }

    [Theory]
    [InlineData("100000001", "false")]
    [InlineData("100000002", "true")]
    public void WithoutTheMarker_TheSameShapesStayReadable(string ownPermission, string provisional)
    {
        var text = $$"""{"v":1,"parents":[],"floorSecure":false,"floorPermission":100000000,"ownSecure":false,"ownPermission":{{ownPermission}},"ownProvisional":{{provisional}},"ownUntilReturn":false}""";

        var (record, unreadable) = AccessInheritance.Parse(text);

        unreadable.Should().BeFalse("the check applies only to a record that carries the marker");
        record!.OwnUntilReturn.Should().BeFalse();
    }

    // ── KeepingUntilReturnWith ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void KeepingUntilReturnWith_TheSameOwnValue_KeepsTheMarker_AndTakesEveryOtherFact()
    {
        var hold = AccessInheritance.OwnNarrowingUntilReturn(Restricted);
        var facts = new AccessInheritance(Parents, true, Limited, false, Restricted);

        var kept = hold.KeepingUntilReturnWith(facts);

        kept.OwnUntilReturn.Should().BeTrue();
        kept.Parents.Should().BeSameAs(facts.Parents);
        kept.FloorSecure.Should().BeTrue();
        kept.FloorPermission.Should().Be(Limited);
        kept.OwnPermission.Should().Be(Restricted);
    }

    [Theory]
    [InlineData(Limited)]
    [InlineData(null)]
    public void KeepingUntilReturnWith_ADifferentOwnValue_DropsTheMarker(int? ownValue)
    {
        var hold = AccessInheritance.OwnNarrowingUntilReturn(Restricted);
        var facts = new AccessInheritance(Parents, false, Standard, false, ownValue);

        var kept = hold.KeepingUntilReturnWith(facts);

        kept.OwnUntilReturn.Should().BeFalse("its own value is not the hold");
        kept.OwnPermission.Should().Be(ownValue);
    }

    [Fact]
    public void KeepingUntilReturnWith_OnARecordWithoutTheMarker_NeverSetsOne()
    {
        var personsNarrowing = AccessInheritance.OwnNarrowing(Restricted);
        var facts = new AccessInheritance(Parents, false, Standard, false, Restricted);

        personsNarrowing.KeepingUntilReturnWith(facts).OwnUntilReturn.Should().BeFalse(
            "it keeps THIS record's marker; a person's narrowing has none to keep");
    }

    [Fact]
    public void KeepingUntilReturnWith_NoFacts_Throws()
    {
        var act = () => AccessInheritance.OwnNarrowingUntilReturn(Restricted).KeepingUntilReturnWith(null!);

        act.Should().Throw<ArgumentNullException>().Where(e => e.ParamName == "facts");
    }

    // ── WithoutOwnNarrowing ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void WithoutOwnNarrowing_RemovesTheOwnValueAndTheMarker_AndKeepsTheParentsAndFloor()
    {
        var record = new AccessInheritance(Parents, true, Limited, true, Restricted);

        var released = record.WithoutOwnNarrowing();

        released.OwnSecure.Should().BeFalse();
        released.OwnPermission.Should().BeNull();
        released.OwnUntilReturn.Should().BeFalse();
        released.Parents.Should().BeSameAs(record.Parents);
        released.FloorSecure.Should().BeTrue();
        released.FloorPermission.Should().Be(Limited);
    }

    [Fact]
    public void WithoutOwnNarrowing_OnTheHold_LeavesNoMarker()
    {
        AccessInheritance.OwnNarrowingUntilReturn(Restricted).WithoutOwnNarrowing().OwnUntilReturn.Should().BeFalse();
    }
}
