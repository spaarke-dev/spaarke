// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 3b, owner ruling 1 (2026-12-06, "only Resolved is confirmed") — the
//     manual run skips every communication that is not Resolved and counts each status on its own (Suggested, Pending Review,
//     Unresolved, Ambiguous, no status); a Resolved communication is still backfilled in the same run.
//
// Shares EmailDocumentFilingAlignmentJobManualRunTests' harness (the PRODUCTION job over the REAL mirror and EmailFilingMirrorWorld).

using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Engine;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed partial class EmailDocumentFilingAlignmentJobManualRunTests
{
    private static readonly Guid PendingReviewC = Guid.Parse("15415415-0000-4000-8000-000000000111");
    private static readonly Guid UnresolvedC = Guid.Parse("15415415-0000-4000-8000-000000000112");
    private static readonly Guid AmbiguousC = Guid.Parse("15415415-0000-4000-8000-000000000113");
    private static readonly Guid NoStatusC = Guid.Parse("15415415-0000-4000-8000-000000000114");
    private static readonly Guid SuggestedC = Guid.Parse("15415415-0000-4000-8000-000000000115");

    [Fact]
    public async Task EveryStatusButResolved_IsSkippedAndCountedOnItsOwn_AndAResolvedCInTheSameRunIsStillFilled()
    {
        (string, object) Status(int value) => ("sprk_associationstatus", new OptionSetValue(value));
        AddCommunication(PendingReviewC, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), Status(AssociationStatusCodes.PendingReview));
        AddCommunication(UnresolvedC, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), Status(AssociationStatusCodes.Unresolved));
        AddCommunication(AmbiguousC, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), Status(AssociationStatusCodes.Ambiguous));
        AddCommunication(NoStatusC, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)));
        AddCommunication(SuggestedC, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), Status(AssociationStatusCodes.Suggested));
        CWithEmptyDocuments(); // CommunicationId: Resolved (the world's default), its .eml, attachment and child filed to nothing

        var (_, json) = await ManualAsync(NewJob(), mode: "apply");

        var skips = json.GetProperty("skips");
        skips.GetProperty("suggested").GetInt32().Should().Be(1);
        skips.GetProperty("pendingReview").GetInt32().Should().Be(1);
        skips.GetProperty("unresolved").GetInt32().Should().Be(1);
        skips.GetProperty("ambiguous").GetInt32().Should().Be(1);
        skips.GetProperty("noStatus").GetInt32().Should().Be(1);
        skips.GetProperty("otherStatus").GetInt32().Should().Be(0);
        json.GetProperty("backfill").GetProperty("filled").GetInt32().Should().Be(3, "the Resolved communication's documents are filled");
        json.GetProperty("failed").GetInt32().Should().Be(0);

        var listed = json.GetProperty("communications").EnumerateArray()
            .ToDictionary(c => c.GetProperty("id").GetGuid(), c => c.GetProperty("skipped").ValueKind == System.Text.Json.JsonValueKind.Null
                ? null
                : c.GetProperty("skipped").GetString());
        listed[PendingReviewC].Should().Be("pendingReview");
        listed[UnresolvedC].Should().Be("unresolved");
        listed[AmbiguousC].Should().Be("ambiguous");
        listed[NoStatusC].Should().Be("noStatus");
        listed[SuggestedC].Should().Be("suggested");
        listed[CommunicationId].Should().BeNull();
    }
}
