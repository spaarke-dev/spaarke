using System;
using FluentAssertions;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// Domain tests for the operator's trigger policy REQUEST (spaarke-data-onboarding-r1 task 048; owner D-ON-21/23): the one definition the
/// BFF route stores and the onboarding job's validate stage (task 034) reads back from <c>sprk_triggerpolicyrequest</c>.
///
/// <para>In scope: a stored canonical request parses back to the same preset, cutoff, document and canonical text (the round trip the
/// job depends on); text that is not one JSON object is invalid; the date floor Dataverse date columns impose. No live Dataverse
/// (ADR-038).</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class TriggerPolicyRequestTests
{
    private const string Policy =
        """{"columns":{"sprk_matter":{"sprk_matterstatus":"status"}},"default":"baseline","schemaVersion":1,"tables":{"sprk_matter":{"liveWhen":[{"name":"open","when":[{"statusIn":["1"]}]}]}}}""";

    [Theory(DisplayName = "048: a stored canonical request parses back to itself, so the job reads exactly what the route stored")]
    [InlineData("""{"preset":"delta"}""")]
    [InlineData("""{"preset":"initial-import","recordCutoff":"2026-12-01"}""")]
    public void ACanonicalPreset_RoundTrips(string stored)
    {
        var parsed = TriggerPolicyRequest.Parse(stored);

        parsed.IsValid.Should().BeTrue();
        parsed.Request!.Canonical.Should().Be(stored);
        parsed.Request.Document.Should().BeNull();
    }

    [Fact(DisplayName = "048: a stored custom request round-trips and carries its parsed policy and no cutoff")]
    public void ACustomRequest_RoundTrips()
    {
        var canonical = TriggerPolicyRequest.Parse($$"""{"preset":"custom","document":{{Policy}}}""").Request!.Canonical;

        var parsed = TriggerPolicyRequest.Parse(canonical);

        parsed.Request!.Preset.Should().Be(TriggerPolicyRequest.PresetCustom);
        parsed.Request.Canonical.Should().Be(canonical);
        parsed.Request.RecordCutoff.Should().BeNull();
        parsed.Request.Document!.ToCanonicalJson().Should().Be(ImportTriggerPolicy.Parse(Policy).ToCanonicalJson());
    }

    [Fact(DisplayName = "048: an initial-import request carries its cutoff as a date")]
    public void TheCutoff_IsADate()
    {
        TriggerPolicyRequest.Parse("""{"preset":"initial-import","recordCutoff":"2026-12-01"}""").Request!.RecordCutoff
            .Should().Be(new DateOnly(2026, 12, 1));
    }

    [Theory(DisplayName = "048 must-fire: stored text that is not one request object is invalid, never a default preset")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("delta")]
    [InlineData("{\"preset\":\"delta\"")]
    [InlineData("""[{"preset":"delta"}]""")]
    public void NotARequest_IsInvalid(string? stored)
    {
        var parsed = TriggerPolicyRequest.Parse(stored);

        parsed.IsValid.Should().BeFalse();
        parsed.InvalidField.Should().Be("request");
    }

    [Theory(DisplayName = "048 must-fire: a date outside Dataverse's range 1753-01-01 to 9999-12-30 is refused; both ends are accepted")]
    [InlineData("1753-01-01", true)]
    [InlineData("1752-12-31", false)]
    [InlineData("0001-01-01", false)]
    [InlineData("9999-12-30", true)]
    [InlineData("9999-12-31", false)]
    public void TheDateRange(string text, bool accepted)
    {
        TriggerPolicyRequest.TryParseDate(text, out _).Should().Be(accepted);
    }
}
