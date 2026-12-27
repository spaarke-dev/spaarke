using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// Ladder tests for the confidence→status mapper (R4 FR-11) — the highest-consequence decision in the
/// Association Engine. Each test names a concrete ladder band, reinforcement rule, AI-never-auto-file
/// guarantee, conflict outcome, or provenance-shape contract that would break in production if deleted.
/// </summary>
public class AssociationStatusMapperTests
{
    private const string MatterField = "sprk_regardingmatter";
    private const string PersonField = "sprk_regardingperson";

    private static RungMatch Match(
        string field, Guid targetId, double confidence, RungKind rung,
        string entity = "sprk_matter", string provenance = "test")
        => new()
        {
            RegardingFieldName = field,
            Target = new EntityReference(entity, targetId),
            Confidence = confidence,
            Provenance = provenance,
            Rung = rung,
        };

    // ── Ladder bands ─────────────────────────────────────────────────────────────

    [Fact]
    public void Decide_DeterministicAtOrAboveThreshold_KillSwitchOn_ResolvesAndAutoFiles()
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ExplicitReference) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
    }

    [Fact]
    public void Decide_ContactMatchOnly_AtOrAboveThreshold_DoesNotAutoFile_AndIsCandidateNotWritten()
    {
        // 061 UAT round-3 (owner, 2026-07-31): a contact is NON-CORE — it must NEVER be auto-associated.
        // Even at high deterministic confidence it does not auto-file AND is not written; it is surfaced as a
        // Suggested review candidate the user confirms (r5's review surface writes it on confirm). This
        // TIGHTENS the prior rule ("a contact doesn't auto-file but is still written") to "a contact isn't
        // auto-associated at all."
        var contactId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(PersonField, contactId, 0.95, RungKind.ParticipantCorrelation, entity: "contact") },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().NotContainKey(PersonField); // non-core: never auto-written
        // Still surfaced for the reviewer to confirm.
        decision.Provenance.Candidates.Should().Contain(c => c.Field == PersonField && c.TargetId == contactId.ToString("D") && !c.Written);
    }

    [Fact]
    public void Decide_CoreMatterPlusNonCoreContact_AutoFilesTheMatter_ButLeavesContactAsCandidate()
    {
        // 061 UAT round-3: a core matter match ≥ threshold auto-files Resolved and IS written; the
        // co-occurring contact is NON-CORE, so it is surfaced as a Suggested candidate but NEVER written
        // automatically (owner: "never auto-associate contacts/orgs/invoices"). This is the exact fix for the
        // UAT screenshot where "Ralph Schroeder (Contact)" showed under "Filed automatically".
        var matterId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.ExplicitReference),
                Match(PersonField, contactId, 0.95, RungKind.ParticipantCorrelation, entity: "contact"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.RegardingWrites.Should().NotContainKey(PersonField); // contact is non-core: candidate only
        decision.Provenance.Candidates.Should().Contain(c => c.Field == PersonField && !c.Written);
    }

    [Fact]
    public void Decide_InvoiceViaExplicitReference_DoesNotAutoFile_AndIsCandidateNotWritten()
    {
        // 061 UAT round-3: an invoice is NON-CORE even when matched by a rung-0 ExplicitReference at high
        // confidence — the write/auto-file gate is by ENTITY TYPE, not by rung strength. The owner named
        // invoices explicitly as "never auto-associate." It surfaces as a Suggested candidate.
        var invoiceId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match("sprk_regardinginvoice", invoiceId, 0.90, RungKind.ExplicitReference, entity: "sprk_invoice") },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().NotContainKey("sprk_regardinginvoice");
        decision.Provenance.Candidates.Should().Contain(c => c.Field == "sprk_regardinginvoice" && !c.Written);
    }

    [Fact]
    public void Decide_ServiceRequestViaExplicitReference_IsCore_AutoFilesAndWritten()
    {
        // 061 UAT round-3: the owner included service request in the core-writable set — so a rung-0 match on
        // a service request DOES auto-file and IS written, exactly like a matter/project. Guards the boundary
        // of the core set (a type ON the list behaves as core; a type OFF it is candidate-only).
        var srId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match("sprk_regardingservicerequest", srId, 0.90, RungKind.ExplicitReference, entity: "sprk_servicerequest") },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites.Should().ContainKey("sprk_regardingservicerequest");
        decision.RegardingWrites["sprk_regardingservicerequest"].Id.Should().Be(srId);
    }

    [Fact]
    public void Decide_TwoConflictingMattersPlusContact_Ambiguous_WritesNothing_UatRound3Regression()
    {
        // Exact 061 UAT round-3 shape (comm cfd3f282): two matters conflict at ≥ threshold → Ambiguous (the
        // matters are NOT written, surfaced as "Needs your decision"); a contact is reinforced by
        // thread/participant/contact-name rungs. Before the fix the contact was WRITTEN → r5 rendered it under
        // "Filed automatically". After the fix NOTHING is auto-written: the matters are withheld (conflict) and
        // the contact is non-core (candidate only). The contact still surfaces as a Suggested candidate.
        var matterA = Guid.NewGuid();
        var matterB = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterA, 0.90, RungKind.ExplicitReference),
                Match(MatterField, matterB, 0.90, RungKind.ExplicitReference),
                Match(PersonField, contactId, 0.65, RungKind.ThreadContinuity, entity: "contact"),
                Match(PersonField, contactId, 0.70, RungKind.ParticipantCorrelation, entity: "contact"),
                Match(PersonField, contactId, 0.68, RungKind.ContactNameMatch, entity: "contact"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().BeEmpty("matters conflict (withheld) and the contact is non-core (candidate only)");
        decision.Provenance.Candidates.Should().Contain(c => c.Field == PersonField && !c.Written);
    }

    // ── RecordNameMatch (rung 3.5): deterministic-but-surface-only (email-r4 UAT 2026-07-17) ─────────────

    [Fact]
    public void Decide_RecordNameMatchOnly_SurfacesSuggested_NeverAutoFiles_AndWritesCandidate()
    {
        // A deterministic name match on a SUBSTANTIVE target (matter) at high confidence must NOT auto-file —
        // owner spec: surface for review, the user picks the primary. The candidate is still written so the
        // review UI can one-click confirm it.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.RecordNameMatch) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
        // It is a deterministic exact match, NOT an AI rung — must not be mislabeled as AI-involved.
        decision.Provenance.Decision.AiInvolved.Should().BeFalse();
    }

    [Fact]
    public void Decide_RecordNameMatch_MatterAndProject_BothWritten_ForReview()
    {
        // Both a matter and a project are named in the email → surface BOTH (different fields, no conflict),
        // Suggested, so the reviewer chooses the primary.
        var matterId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.RecordNameMatch),
                Match("sprk_regardingproject", projectId, 0.90, RungKind.RecordNameMatch, entity: "sprk_project"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.RegardingWrites.Should().ContainKey("sprk_regardingproject");
    }

    [Fact]
    public void Decide_SameDeterministicMatch_KillSwitchOff_DowngradesToSuggested()
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: false, threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ExplicitReference) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        // The proposed target is still written so the review UI can surface + one-click confirm it.
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.Provenance.Decision.Reason.Should().Contain("kill-switch");
    }

    [Fact]
    public void Decide_MidConfidence_LandsSuggested()
    {
        var contactId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper();

        var decision = mapper.Decide(
            new[] { Match(PersonField, contactId, 0.70, RungKind.ParticipantCorrelation, entity: "contact") },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        // A contact is non-core (061 UAT round-3): surfaced as a candidate, not auto-written.
        decision.RegardingWrites.Should().NotContainKey(PersonField);
        decision.Provenance.Candidates.Should().Contain(c => c.Field == PersonField && c.TargetId == contactId.ToString("D") && !c.Written);
    }

    [Fact]
    public void Decide_BelowSuggestFloor_LandsPendingReviewWithNoWrites()
    {
        var mapper = AssociationTestSupport.Mapper();

        var decision = mapper.Decide(
            new[] { Match(MatterField, Guid.NewGuid(), 0.40, RungKind.ParticipantCorrelation) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.PendingReview);
        decision.RegardingWrites.Should().BeEmpty();
    }

    [Fact]
    public void Decide_NoMatches_LandsPendingReview()
    {
        var mapper = AssociationTestSupport.Mapper();

        var decision = mapper.Decide(
            Array.Empty<RungMatch>(), CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.PendingReview);
        decision.RegardingWrites.Should().BeEmpty();
    }

    // ── AI never auto-files ──────────────────────────────────────────────────────

    [Fact]
    public void Decide_AiRungHighConfidenceAlone_NeverAutoFiles_LandsSuggested()
    {
        var mapper = AssociationTestSupport.Mapper();

        var decision = mapper.Decide(
            new[] { Match(MatterField, Guid.NewGuid(), 0.95, RungKind.AiClassification) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.Provenance.Decision.AiInvolved.Should().BeTrue();
    }

    [Fact]
    public void Decide_DeterministicPlusAiOnSameTarget_DeterministicBelowThreshold_DoesNotAutoFile()
    {
        // det 0.70 + AI 0.80 on the SAME matter → full reinforced ~0.94 (≥ threshold) but deterministic
        // alone is 0.70 (< threshold). AI must NOT be able to push the target to auto-file.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.70, RungKind.ParticipantCorrelation),
                Match(MatterField, matterId, 0.80, RungKind.SemanticMatch),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.Provenance.Decision.TopConfidence.Should().BeGreaterThanOrEqualTo(0.85);
        decision.Provenance.Decision.TopDeterministicConfidence.Should().BeLessThan(0.85);
    }

    [Fact]
    public void Decide_DeterministicAboveThreshold_WithAiAgreeing_StillAutoFiles()
    {
        // det 0.90 (≥ threshold) with an AI rung also agreeing must still auto-file — AI agreement never
        // BLOCKS a deterministic target that already clears the bar.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.ThreadContinuity),
                Match(MatterField, matterId, 0.80, RungKind.SemanticMatch),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
    }

    // ── Signal reinforcement (owner priority (b)) ────────────────────────────────

    [Fact]
    public void Decide_TwoIndependentDeterministicRungsAgree_ReinforceOverThreshold_AutoFiles()
    {
        // C-1 (only rung 0 + rung 1 are auto-file-eligible): a rung-0 bare-numeric-band match (0.65,
        // ExplicitReference) reinforcing with a rung-1 thread-inheritance match (0.70, ThreadContinuity) on
        // the SAME field noisy-ORs to 1-(0.30)(0.35) = 0.895 ⇒ auto-file. Both contributing rungs are
        // auto-file-eligible post-narrowing, so reinforcement across them still auto-files.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.70, RungKind.ThreadContinuity),
                Match(MatterField, matterId, 0.65, RungKind.ExplicitReference),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.Provenance.Decision.TopDeterministicConfidence.Should().BeApproximately(0.895, 0.01);
    }

    // ── C-1 auto-file narrowing (rung 0 + rung 1 only; rung 2/3 → Suggested) ─────

    [Fact]
    public void Decide_Rung1ThreadContinuitySubstantiveMatch_AtOrAboveThreshold_AutoFiles()
    {
        // Rung 1 (thread inheritance) is one of the two C-1 auto-file-eligible rungs.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.92, RungKind.ThreadContinuity) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
    }

    [Fact]
    public void Decide_ParticipantCorrelationSubstantiveMatch_AtOrAboveThreshold_LandsSuggested_NotResolved()
    {
        // C-1 narrowing: a sender/participant-only match (rung 2), even at high confidence on a SUBSTANTIVE
        // field (a membership-derived matter, not a fallback contact/org/account), is no longer
        // auto-file-eligible by default — it still MATCHES but resolves to Suggested for human confirmation.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ParticipantCorrelation) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().ContainKey(MatterField); // still written for review
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
    }

    [Fact]
    public void Decide_StructuralDetectorSubstantiveMatch_AtOrAboveThreshold_LandsSuggested_NotResolved()
    {
        // C-1 narrowing: a structural-detector match (rung 3), even at high confidence on a substantive
        // field, no longer auto-file-eligible by default — MATCHES but resolves to Suggested.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.StructuralDetector) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().ContainKey(MatterField); // still written for review
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
    }

    [Fact]
    public void Decide_BareNumericExplicitReferenceWithoutReinforcement_LandsSuggested()
    {
        // Task 020's IdentifierReverseLookupRung emits bare-numeric matches at 0.65 confidence (below the
        // 0.85 threshold) — a rung-0-class match with no same-field reinforcement is not strong enough alone
        // to auto-file; it lands Suggested via the ordinary threshold mechanism (no separate flag needed).
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.65, RungKind.ExplicitReference) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().ContainKey(MatterField);
    }

    [Fact]
    public void Decide_KillSwitchRung2And3AutoFileEnabledLegacyMode_ParticipantCorrelationAutoFiles()
    {
        // The C-1 narrowing is kill-switch-governed (ADR-018): toggling Rung2And3AutoFileEnabled = true
        // restores the legacy pre-C-1 behavior, proving the narrowing is revertible without a redeploy.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85, rung2And3AutoFileEnabled: true);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ParticipantCorrelation) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
    }

    [Fact]
    public void Decide_SameRungKindTwice_DoesNotReinforce_TakesMaxOnly()
    {
        // Two matches from the SAME rung kind on the same target must NOT noisy-OR (that would let a rung
        // inflate its own confidence). Max = 0.70 (< threshold) ⇒ Suggested, not Resolved. Uses rung 1
        // (ThreadContinuity, C-1 auto-file-eligible) so the deterministic confidence is non-zero and the
        // max-not-noisy-OR assertion remains meaningful post-C-1-narrowing.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.70, RungKind.ThreadContinuity),
                Match(MatterField, matterId, 0.70, RungKind.ThreadContinuity),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.Provenance.Decision.TopDeterministicConfidence.Should().BeApproximately(0.70, 0.001);
    }

    // ── AP-12 regression: the reported confidence must fall inside the reported band ────────────
    // (task 083). The bug: the "Reinforced confidence X in [0.50, 0.85)" message was emitted even
    // when X was actually ≥ the threshold (e.g. a C-1-narrowed rung 2/3 match reinforcing above
    // threshold on its own) — the band was tested against topDeterministicConfidence while the
    // message interpolated topConfidence. Per project CLAUDE.md §0.3/§3.1, a message may assert
    // only what was actually tested.

    [Theory]
    [InlineData(0.90, RungKind.ParticipantCorrelation)] // C-1 narrowing: rung 2 alone, above threshold
    [InlineData(0.97, RungKind.StructuralDetector)]      // rung 3 alone, above threshold — the exact reported shape
    [InlineData(0.86, RungKind.RecordNameMatch)]         // surface-deterministic, non-auto-file-eligible, above threshold
    public void Decide_NonAutoFileEligibleRungAloneAtOrAboveThreshold_ReasonDoesNotClaimFalseBandContainment(
        double confidence, RungKind rung)
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, confidence, rung) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        var reason = decision.Provenance.Decision.Reason;

        // The old bug text; must never appear when the reported confidence is at/above threshold.
        reason.Should().NotContain(
            "in [0.50, 0.85)",
            "the reported confidence is at/above the threshold and must not be described as inside the Suggested band");
        reason.Should().Contain("≥ threshold 0.85");
        reason.Should().Contain($"{confidence:F2}");
    }

    [Theory]
    [InlineData(0.50, RungKind.StructuralDetector)]   // lower edge of the band (SuggestFloor itself)
    [InlineData(0.60, RungKind.ThreadContinuity)]
    [InlineData(0.70, RungKind.ParticipantCorrelation)]
    [InlineData(0.84, RungKind.ExplicitReference)]     // just under threshold
    public void Decide_ConfidenceGenuinelyBelowThreshold_ReasonBandContainsTheReportedConfidence(
        double confidence, RungKind rung)
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, confidence, rung) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        var reason = decision.Provenance.Decision.Reason;

        var m = Regex.Match(reason, @"Reinforced confidence (?<val>[0-9.]+) in \[(?<lo>[0-9.]+), (?<hi>[0-9.]+)\)");
        m.Success.Should().BeTrue($"expected the band-form reason for a genuinely-below-threshold confidence, got: {reason}");

        var val = double.Parse(m.Groups["val"].Value);
        var lo = double.Parse(m.Groups["lo"].Value);
        var hi = double.Parse(m.Groups["hi"].Value);

        val.Should().BeGreaterThanOrEqualTo(lo, "the message claims the confidence is inside this band");
        val.Should().BeLessThan(hi, "the message claims the confidence is inside this band");
    }

    [Fact]
    public void Decide_AiRungAboveThreshold_ReasonConfidenceMatchesTheAiRungClaim()
    {
        // Companion to the two theories above: when an AI rung IS involved, the "only with an AI
        // rung" message must itself claim a confidence ≥ threshold (not an in-band claim) — guards
        // the branch adjacent to the one task 083 fixed from regressing the same way.
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.92, RungKind.AiClassification) },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        var reason = decision.Provenance.Decision.Reason;

        reason.Should().NotContain("in [0.50, 0.85)");
        reason.Should().Contain("≥ threshold 0.85");
        reason.Should().Contain("0.92");
    }

    // ── Conflict → Ambiguous (owner priority (c)) ────────────────────────────────

    /// <summary>intake-pipeline-r1 task 040: the trail lists only the conflicting targets, and says so when it leaves another one out.</summary>
    [Theory]
    [InlineData(0.55, true)]
    [InlineData(0.40, false)] // never worth a review
    public void Decide_AConflictThatLeavesOutAnotherCandidate_IsMarkedIncomplete(double third, bool incomplete)
    {
        var leftOut = Guid.NewGuid();
        var decision = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85).Decide(
            new[]
            {
                Match(MatterField, Guid.NewGuid(), 0.90, RungKind.ExplicitReference),
                Match(MatterField, Guid.NewGuid(), 0.90, RungKind.ThreadContinuity),
                Match(MatterField, leftOut, third, RungKind.RecordNameMatch),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.Provenance.Candidates.Should().NotContain(c => c.TargetId == leftOut.ToString("D"));
        decision.Provenance.Incomplete.Should().Be(incomplete);
    }


    [Fact]
    public void Decide_TwoHighConfidenceTargetsOnSameField_LandsAmbiguousWithNoWrites()
    {
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, Guid.NewGuid(), 0.90, RungKind.ThreadContinuity),
                Match(MatterField, Guid.NewGuid(), 0.90, RungKind.ExplicitReference),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.AutoFiled.Should().BeFalse();
        decision.RegardingWrites.Should().BeEmpty();
    }

    [Fact]
    public void Decide_CallerSuppliedMatter_WinsOverConflictingTrackingToken_WritesCallerChoice_Issue2412()
    {
        // #2412 (owner's Outlook check on dev, 2026-10-28): the user saved an email to matter A in the add-in; the
        // body carried a signed tracking token for matter B. Both are rung 0 at 1.0. The caller's choice is not a
        // guess, so A is written and Resolved; B stays a review candidate (not written, not a conflict).
        var chosen = Guid.NewGuid();
        var tokenMatter = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, tokenMatter, 1.0, RungKind.ExplicitReference, provenance: "tracking-token:signed:sprk_matter"),
                Match(MatterField, chosen, 1.0, RungKind.ExplicitReference, provenance: "explicit:caller-supplied:sprk_matter") with { CallerSupplied = true },
                Match(MatterField, tokenMatter, 0.9, RungKind.RecordNameMatch),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.AutoFiled.Should().BeTrue();
        decision.RegardingWrites[MatterField].Id.Should().Be(chosen);
        decision.Provenance.Candidates.Should().Contain(c => c.TargetId == chosen.ToString("D") && c.Written && !c.Conflict);
        decision.Provenance.Candidates.Should().Contain(c => c.TargetId == tokenMatter.ToString("D") && !c.Written);
        decision.Provenance.Decision.Reason.Should().Contain("caller's choice decided field(s) sprk_regardingmatter");
    }

    [Fact]
    public void Decide_CallerSuppliedMatter_KillSwitchOff_StillWritesCallerChoice_Issue2412()
    {
        // With auto-file off the status is Suggested, but the field is not a conflict, so the caller's matter is written.
        var chosen = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: false, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, Guid.NewGuid(), 1.0, RungKind.ExplicitReference),
                Match(MatterField, chosen, 1.0, RungKind.ExplicitReference) with { CallerSupplied = true },
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.RegardingWrites[MatterField].Id.Should().Be(chosen);
    }

    [Fact]
    public void Decide_CallerSuppliedNonCoreTarget_OverConflict_IsNotWritten_AndTheReasonDoesNotClaimIt_Issue2412()
    {
        // An invoice is non-core: the caller's invoice settles the conflict but is still a candidate only (unchanged
        // write gate), so the reason must not say the caller "decided" a field nothing was written to.
        var chosen = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match("sprk_regardinginvoice", chosen, 1.0, RungKind.ExplicitReference, entity: "sprk_invoice") with { CallerSupplied = true },
                Match("sprk_regardinginvoice", Guid.NewGuid(), 0.95, RungKind.ExplicitReference, entity: "sprk_invoice"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.RegardingWrites.Should().NotContainKey("sprk_regardinginvoice");
        decision.Provenance.Decision.Reason.Should().NotContain("caller's choice decided");
    }

    [Fact]
    public void Decide_TwoCallerSuppliedTargetsOnSameField_StaysAmbiguous_Issue2412()
    {
        // Must-not-fire: the caller exemption settles a field only when the caller named ONE target on it.
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, Guid.NewGuid(), 1.0, RungKind.ExplicitReference) with { CallerSupplied = true },
                Match(MatterField, Guid.NewGuid(), 1.0, RungKind.ExplicitReference) with { CallerSupplied = true },
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.RegardingWrites.Should().BeEmpty();
    }

    [Fact]
    public void Decide_CallerSuppliedOnOneField_DoesNotSettleAConflictOnAnotherField_Issue2412()
    {
        // Must-not-fire: the caller's matter does not settle two conflicting projects the caller did not choose.
        var chosen = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, chosen, 1.0, RungKind.ExplicitReference) with { CallerSupplied = true },
                Match("sprk_regardingproject", Guid.NewGuid(), 0.95, RungKind.ThreadContinuity, entity: "sprk_project"),
                Match("sprk_regardingproject", Guid.NewGuid(), 0.95, RungKind.ThreadContinuity, entity: "sprk_project"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.RegardingWrites[MatterField].Id.Should().Be(chosen);
        decision.RegardingWrites.Should().NotContainKey("sprk_regardingproject");
    }

    [Fact]
    public void Decide_ConflictOnOneField_StillWritesCleanSiblingField()
    {
        // Duplicate same-named projects (legitimate in production) conflict on the project field, but a single
        // exact-name matter on the matter field is unambiguous — it must still be written for review. A
        // conflict on one field must not suppress a clean association on another (email-r4 UAT 2026-07-17).
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.RecordNameMatch),
                Match("sprk_regardingproject", Guid.NewGuid(), 0.90, RungKind.RecordNameMatch, entity: "sprk_project"),
                Match("sprk_regardingproject", Guid.NewGuid(), 0.90, RungKind.RecordNameMatch, entity: "sprk_project"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Ambiguous);
        decision.RegardingWrites.Should().ContainKey(MatterField);          // clean field written
        decision.RegardingWrites[MatterField].Id.Should().Be(matterId);
        decision.RegardingWrites.Should().NotContainKey("sprk_regardingproject"); // conflicting field withheld
    }

    [Fact]
    public void Decide_TwoTargetsSameField_OnlyOneHighConfidence_ClearWinnerNoConflict()
    {
        // Winner 0.90, runner-up 0.60 (< threshold) ⇒ not a conflict; the clear winner auto-files.
        var winnerId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, winnerId, 0.90, RungKind.ThreadContinuity),
                Match(MatterField, Guid.NewGuid(), 0.60, RungKind.ParticipantCorrelation),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.RegardingWrites[MatterField].Id.Should().Be(winnerId);
    }

    // ── Complementary fields ─────────────────────────────────────────────────────

    [Fact]
    public void Decide_CoreFieldAutoFiles_NonCoreContactRemainsCandidate()
    {
        // A rung-1 matter auto-files (Resolved) and IS written; its co-occurring contact is NON-CORE, so it is
        // surfaced as a candidate but NOT written (061 UAT round-3 — supersedes the earlier "write the full
        // rung 0–3 set including contacts" behavior; the owner tightened non-core to candidate-only).
        var matterId = Guid.NewGuid();
        var personId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.ThreadContinuity),
                Match(PersonField, personId, 0.70, RungKind.ParticipantCorrelation, entity: "contact"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.RegardingWrites.Should().ContainKey(MatterField);
        decision.RegardingWrites.Should().NotContainKey(PersonField); // non-core: candidate only
        decision.Provenance.Candidates.Should().Contain(c => c.Field == PersonField && !c.Written);
    }

    // ── Per-tenant kill-switch ───────────────────────────────────────────────────

    [Fact]
    public void Decide_PerTenantKillSwitchOff_DowngradesToSuggested()
    {
        var matterId = Guid.NewGuid();
        var mapper = new AssociationStatusMapper(
            AssociationTestSupport.Gate(
                enabled: true, threshold: 0.85,
                tenants: new Dictionary<string, Configuration.AutoFileTenantOverride>(StringComparer.OrdinalIgnoreCase)
                {
                    ["tenant-b"] = new Configuration.AutoFileTenantOverride { Enabled = false },
                }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AssociationStatusMapper>.Instance);

        var global = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ExplicitReference) },
            CommunicationDirection.Incoming, tenantKey: null);
        var tenantB = mapper.Decide(
            new[] { Match(MatterField, matterId, 0.90, RungKind.ExplicitReference) },
            CommunicationDirection.Incoming, tenantKey: "tenant-b");

        global.Status.Should().Be(AssociationStatusCodes.Resolved);
        tenantB.Status.Should().Be(AssociationStatusCodes.Suggested);
    }

    // ── Direction symmetry ───────────────────────────────────────────────────────

    [Fact]
    public void Decide_InboundAndOutbound_ProduceIdenticalStatusAndWrites()
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper();
        var matches = new[] { Match(MatterField, matterId, 0.90, RungKind.ExplicitReference) };

        var inbound = mapper.Decide(matches, CommunicationDirection.Incoming, tenantKey: null);
        var outbound = mapper.Decide(matches, CommunicationDirection.Outgoing, tenantKey: null);

        inbound.Status.Should().Be(outbound.Status);
        inbound.AutoFiled.Should().Be(outbound.AutoFiled);
        inbound.RegardingWrites.Keys.Should().BeEquivalentTo(outbound.RegardingWrites.Keys);
        inbound.Provenance.Direction.Should().Be("Incoming");
        outbound.Provenance.Direction.Should().Be("Outgoing");
    }

    // ── Provenance shape ─────────────────────────────────────────────────────────

    [Fact]
    public void Decide_WritesProvenance_WithRungsFiredContributorsAndDecision()
    {
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.70, RungKind.ParticipantCorrelation, provenance: "sender:membership"),
                Match(MatterField, matterId, 0.65, RungKind.ExplicitReference, provenance: "subject:token"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        var json = JsonSerializer.Serialize(decision.Provenance,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        json.Should().Contain("\"rungsFired\"");
        json.Should().Contain("\"candidates\"");
        json.Should().Contain("\"contributors\"");
        json.Should().Contain("\"autoFiled\"");

        decision.Provenance.RungsFired.Should().Contain("ParticipantCorrelation");
        decision.Provenance.RungsFired.Should().Contain("ExplicitReference");
        decision.Provenance.Candidates.Should().ContainSingle();
        decision.Provenance.Candidates[0].Contributors.Should().HaveCount(2);
        decision.Provenance.Candidates[0].Written.Should().BeTrue();
    }

    [Fact]
    public void Decide_TwoContactsNamedOnRegardingPerson_SurfacesBothAsSuggestedCandidates()
    {
        // R4 UAT-R2-B1: an email whose body names two existing contacts (e.g. "Eyal Iffergan and Sara
        // Chen") emits two Suggested-band sprk_regardingperson matches. Both must surface in the review
        // trace so the reviewer sees + picks among them (owner: "surface all matches, user picks primary;
        // never auto-dedup") — NOT collapsed to the single highest-confidence winner. Only the winner is
        // written (single-value lookup); neither auto-files (contact is a fallback field).
        var eyalId = Guid.NewGuid();
        var saraId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper(enabled: true, threshold: 0.85);

        var decision = mapper.Decide(
            new[]
            {
                Match(PersonField, eyalId, 0.72, RungKind.ContactNameMatch, entity: "contact", provenance: "body:fullname"),
                Match(PersonField, saraId, 0.68, RungKind.ContactNameMatch, entity: "contact", provenance: "body:fullname"),
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Suggested);
        decision.AutoFiled.Should().BeFalse();

        var personCandidates = decision.Provenance.Candidates.Where(c => c.Field == PersonField).ToList();
        personCandidates.Should().HaveCount(2, "both named contacts must surface for review");
        personCandidates.Select(c => c.TargetId).Should()
            .BeEquivalentTo(new[] { eyalId.ToString("D"), saraId.ToString("D") });
        personCandidates.Count(c => c.Written).Should().Be(0, "contacts are non-core (061 UAT round-3): surfaced for review, never auto-written");
    }

    [Fact]
    public void Decide_RecordsMetadataOnlySignals_RegardlessOfAssociationOutcome()
    {
        // A structural detector metadata-only match (no target) is recorded as a signal even when a
        // separate rung resolves the association (carry-forward #3: always-run detector pass).
        var matterId = Guid.NewGuid();
        var mapper = AssociationTestSupport.Mapper();

        var decision = mapper.Decide(
            new[]
            {
                Match(MatterField, matterId, 0.90, RungKind.ThreadContinuity),
                new RungMatch
                {
                    RegardingFieldName = null,
                    Target = null,
                    Confidence = 0.80,
                    Provenance = "structural:invoice-number",
                    Rung = RungKind.StructuralDetector,
                    Category = "invoice",
                    Obligations = new[] { "payment-review" },
                },
            },
            CommunicationDirection.Incoming, tenantKey: null);

        decision.Status.Should().Be(AssociationStatusCodes.Resolved);
        decision.Provenance.Signals.Should().ContainSingle(s => s.Category == "invoice");
        decision.Provenance.Signals[0].Obligations.Should().Contain("payment-review");
    }

    // ── NoisyOr unit ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(new[] { 0.70, 0.65 }, 0.895)]
    [InlineData(new[] { 1.0, 0.80 }, 1.0)]
    [InlineData(new[] { 0.50 }, 0.50)]
    [InlineData(new double[] { }, 0.0)]
    public void NoisyOr_CombinesIndependentConfidences_Bounded(double[] inputs, double expected)
        => AssociationStatusMapper.NoisyOr(inputs).Should().BeApproximately(expected, 0.001);
}
