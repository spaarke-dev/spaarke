using FluentAssertions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// spaarke-ip-module-r1 task 034 (FR-20, rules engine D-DK-23; agreed 2026-12-08) — the purpose key's selection rule and its
/// closed list, as pure functions: a create naming a purpose applies that purpose's profile only, falls back to the pair's blank
/// profile, and never applies another purpose's profile; a purpose not on the list is not a purpose.
/// </summary>
/// <remarks>KEEP path: tests/unit/domain/** (ADR-038 §2). The POML named tests/unit/Sprk.Bff.Api.Tests/…, which is not a KEEP
/// path; the service and route behaviour is in the seam partial <c>RecordCreationServiceMappingSeamTests.PurposeKey.cs</c>.</remarks>
public class FieldMappingPurposeKeyTests
{
    private const string Right = "sprk_ipright";

    [Fact]
    public void SelectProfile_TwoPurposeProfilesForTheRightPair_NamingDivisional_ChoosesOnlyTheDivisionalProfile()
    {
        var national = Profile("pct-national-entry");
        var divisional = Profile("divisional");
        var blank = Profile(null);

        CreateTimeFieldMapping.SelectProfile([national, divisional, blank], "divisional").Should().BeSameAs(divisional);
        CreateTimeFieldMapping.SelectProfile([blank, divisional, national], "divisional")
            .Should().BeSameAs(divisional, "the purpose's profile wins over the blank one whatever order Dataverse returns");
    }

    [Fact]
    public void SelectProfile_NoProfileForTheNamedPurpose_FallsBackToTheBlankProfile_NeverAnotherPurposes()
    {
        var national = Profile("pct-national-entry");
        var blank = Profile("  ");

        CreateTimeFieldMapping.SelectProfile([national, blank], "divisional").Should().BeSameAs(blank);
        CreateTimeFieldMapping.SelectProfile([national], "divisional")
            .Should().BeNull("another purpose's profile is never applied: with no blank profile nothing is mapped");
        CreateTimeFieldMapping.SelectProfile([], "divisional").Should().BeNull();
    }

    [Fact]
    public void SelectProfile_MatchesTheStoredKeyIgnoringCaseAndSurroundingSpace()
    {
        var divisional = Profile(" Divisional ");

        CreateTimeFieldMapping.SelectProfile([Profile(null), divisional], "divisional").Should().BeSameAs(divisional);
    }

    [Fact]
    public void KnownPurposes_AreExactlyTheAgreedR1Codes()
    {
        // The shared contract with the rules engine and the IP fact contract (owner + rules engine, 2026-12-08).
        CreateTimeFieldMapping.KnownPurposes.Should().BeEquivalentTo(
            "paris-filing", "pct-national-entry", "pct-regional-entry", "ep-validation", "unitary-effect",
            "madrid-designation", "hague-designation", "divisional", "continuation", "continuation-in-part");
    }

    [Theory]
    [InlineData("divisional", "divisional")]
    [InlineData(" PCT-National-Entry ", "pct-national-entry")]
    [InlineData("continuation-in-part", "continuation-in-part")]
    public void TryNormalizePurpose_AKnownCode_IsItsLowerCaseCode(string named, string code)
    {
        CreateTimeFieldMapping.TryNormalizePurpose(named, out var normalized).Should().BeTrue();
        normalized.Should().Be(code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("direct")] // a creating-Action value of the fact contract, not a mapping purpose
    [InlineData("divisional'")]
    [InlineData("continuation in part")]
    public void TryNormalizePurpose_AnythingElse_IsNotAPurpose(string? named)
    {
        CreateTimeFieldMapping.TryNormalizePurpose(named, out var normalized).Should().BeFalse();
        normalized.Should().BeNull();
    }

    private static FieldMappingProfileEntity Profile(string? purposeKey) => new()
    {
        Name = $"right to right ({purposeKey ?? "blank"})",
        SourceEntity = Right,
        TargetEntity = Right,
        IsActive = true,
        PurposeKey = purposeKey,
        Rules = [],
    };
}
