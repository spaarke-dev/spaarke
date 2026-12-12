// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/ExternalAccess/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (uac-r2 marker condition 2) — the retry marker the email-document mirror
//     sets on a communication is never projected to an external caller.

using FluentAssertions;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

public sealed class EmailDocumentFilingMarkerExternalPlaneTests
{
    private const string Marker = EmailDocumentFilingMirror.PendingMarkerColumn;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheExternalCommunicationProjection_NeverSelectsTheMarker(bool includeContent)
    {
        var select = CommunicationThreadReadService.ExternalSelect(RegardingFieldMap.AllRegardingFields, includeContent)
            .Split(',');

        // Must fire: the select read here is the real one (it carries the regarding lookups it was given).
        select.Should().Contain("sprk_regardingmatter");
        select.Should().NotContain(column => string.Equals(column, Marker, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void TheModuleDataStrip_RemovesTheMarker_FromARowWhoseAllowListDoesNotNameIt()
    {
        // The external module-data plane returns only allow-listed columns, whatever Dataverse hands back; no module lists the
        // communication table, and the marker is named by no allow-list.
        var row = new Dictionary<string, object?>
        {
            ["sprk_communicationid"] = Guid.Parse("15415415-0000-4000-8000-0000000000d1"),
            ["sprk_subject"] = "RE: Discovery schedule",
            [Marker] = "{\"since\":\"2026-12-05T00:00:00.0000000Z\",\"prior\":[],\"pending\":\"overflow\"}",
        };

        var kept = ExternalModuleDataEndpoints.StripToReadableColumns(
            row, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "sprk_communicationid", "sprk_subject" },
            keepLogicalName: false, out var removed);

        kept.Should().NotContainKey(Marker);
        kept.Should().ContainKey("sprk_subject");
        removed.Should().Contain(Marker);
    }
}
