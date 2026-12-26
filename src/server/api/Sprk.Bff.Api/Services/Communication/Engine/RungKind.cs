namespace Sprk.Bff.Api.Services.Communication.Engine;

/// <summary>
/// The kind of association rung, per the FR-10/FR-14/FR-15 rung taxonomy (ADR-045). The engine
/// evaluates rungs in ascending <see cref="IAssociationRung.Order"/> and takes the first rung that
/// yields any <see cref="RungMatch"/> (deterministic cascade). <see cref="IAssociationRung.Order"/>
/// — NOT this enum's numeric value — governs evaluation sequence, so the existing inbound cascade
/// (thread → participant → subject) is preserved regardless of taxonomy numbering.
/// </summary>
/// <remarks>
/// Rungs 0–3 are deterministic (auto-file eligible per task 015); rungs 4–5 are AI/semantic and
/// NEVER auto-file. Task 011 ships the abstraction plus adapters wrapping the current inline logic;
/// tasks 012 (rungs 0–1), 013 (rung 2), 014 (rung 3) and W3 (rungs 4–5) supply real rung content.
/// </remarks>
public enum RungKind
{
    /// <summary>Rung 0 — explicit reference (e.g. a matter reference number in the subject/body).</summary>
    ExplicitReference = 0,

    /// <summary>Rung 1 — thread continuity (In-Reply-To/References/conversationId → parent communication).</summary>
    ThreadContinuity = 1,

    /// <summary>Rung 2 — participant correlation (sender/recipient email + domain → contact/org/account).</summary>
    ParticipantCorrelation = 2,

    /// <summary>Rung 3 — structural detectors over message/attachment structure.</summary>
    StructuralDetector = 3,

    /// <summary>Rung 4 — semantic record match (RecordSearchService).</summary>
    SemanticMatch = 4,

    /// <summary>Rung 5 — AI extract + classify.</summary>
    AiClassification = 5,

    /// <summary>
    /// Rung 3.5 — deterministic record-NAME/number match. Retrieves candidates from the records index
    /// (keyword ranking) then deterministically VERIFIES that a candidate's name or reference number appears
    /// verbatim (normalized) in the email subject/body, and surfaces EVERY verified record type (matter AND
    /// project AND invoice) as a high-confidence review candidate. Runs in the deterministic pass (before the
    /// AI rungs) but — per owner spec (2026-07-17) — is <b>surface-for-review, never auto-file</b>: the user
    /// picks the primary among the surfaced matches. Deliberately NOT in the mapper's auto-file-eligible set,
    /// and NOT an AI rung.
    /// </summary>
    RecordNameMatch = 6,

    /// <summary>
    /// Rung 3.7 — attachment→document association (email-communication-intelligence-r1 061 UAT / F1). Matches an
    /// incoming email attachment to an EXISTING <c>sprk_document</c> (by file name today; by the AI-populated
    /// <c>sprk_globalsearchextender</c> keyword/summary field as that project lands) and surfaces that document's
    /// OWN matter/project/invoice links (<c>sprk_matter</c> / <c>sprk_relatedmatter</c> / …) as association
    /// candidates — closing the gap where "the attached file is already filed to matter X" contributed nothing.
    /// Indirect evidence (the DOCUMENT's matter, not the email's), so like <see cref="RecordNameMatch"/> it is
    /// <b>surface-for-review, never auto-file</b>: NOT in the mapper's auto-file-eligible or deterministic-write
    /// sets, and NOT an AI rung. Best-effort / non-fatal.
    /// </summary>
    DocumentAssociation = 8,

    /// <summary>
    /// Rung 3.6 — deterministic CONTACT-NAME match (email-r4 UAT R2 B1, owner spec 2026-07-20). Extracts
    /// candidate PERSON-NAME phrases (a run of 2+ Title-Case tokens) from the envelope (subject + body +
    /// attachment text) and resolves each by EXACT full-name lookup against existing <c>contact</c> records
    /// (contacts are NOT in the records index → a Dataverse query, not a RecordSearch). Closes the gap that
    /// let a contact NAMED in the body ("Working on this file will be Eyal Iffergan and Sara Chen") never
    /// surface — today contacts match only as sender/recipient (rung 2). Runs in the deterministic pass but
    /// is <b>SUGGEST-ONLY, never auto-file</b>: it emits <c>sprk_regardingperson</c> — a FALLBACK field the
    /// mapper structurally excludes from auto-file — at a Suggested-band confidence (below the 0.85 threshold),
    /// and is (like <see cref="RecordNameMatch"/>) NOT in the mapper's auto-file-eligible set and NOT an AI
    /// rung. Precision guard: a 2-token full name that EXACTLY matches an existing contact (a single common
    /// name, or a name resolving to no contact, matches nothing) — bias to precision over recall.
    /// </summary>
    ContactNameMatch = 7,

    /// <summary>
    /// Rung 0 (tier) — recipient-alias (FR-A2). A per-record intake address in any recipient field
    /// (To/Cc/<b>Bcc</b>) — e.g. <c>matter-12345@intake.example.com</c> — is a deliberate, unambiguous
    /// routing instruction, so it is treated as an <b>explicit reference</b>-tier deterministic signal:
    /// AUTO-FILE-ELIGIBLE (see <see cref="AssociationStatusMapper.IsAutoFileEligible"/>). A distinct
    /// <see cref="RungKind"/> (rather than reusing <see cref="ExplicitReference"/>) so the alias signal is
    /// isolated + independently testable and reinforces distinctly. Delivered via a targeted Exchange
    /// mail-flow rule (NOT tenant-wide plus-addressing); Bcc-only delivery is the common pattern, so it
    /// must associate deterministically. MVP scope = the <c>matter-{ref}@</c> scheme only (no per-tenant
    /// address catalog — see <c>RecipientAliasRung</c>).
    /// </summary>
    RecipientAlias = 9,

    /// <summary>
    /// Rung (tier 3) — affinity / deterministic learning loop (FR-A4). Reads a per-tenant
    /// <c>sprk_affinity</c> store of human-confirmation frequencies (sender/sender-domain/subject-keyword/
    /// participant-set to record) and surfaces the highest-frequency record for an untagged message's signal
    /// set as an explainable candidate citing the confirmation count. It is <b>SUGGEST-ONLY, never
    /// auto-file</b>: deliberately EXCLUDED from both
    /// <see cref="AssociationStatusMapper.IsAutoFileEligible"/> and
    /// <c>AssociationStatusMapper.IsDeterministicWriteEligible</c> (like <see cref="RecordNameMatch"/> /
    /// <see cref="ContactNameMatch"/>), so an affinity signal can never push a communication to Resolved —
    /// only surface it as at-most-Suggested for the reviewer to confirm. Deterministic frequency counting
    /// only (no ML/AI — ADR-013). The <c>sprk_affinity</c> store is an ADR-040 Path A exception: filing-history
    /// metadata, distinct from the ADR-040 session ledger and the ADR-048 participant index.
    /// </summary>
    Affinity = 10,

    /// <summary>
    /// Rung (tier 0/1) — inbound office mail (spaarke-ip-module-r1 task 033, FR-18). An office number in the text
    /// (<c>US 17/123,456</c>, <c>EP23123456.7</c>, <c>PCT/US2025/000100</c>, or a labelled number from the office's own sender domain)
    /// matched, by office and normalised number (<c>IpRightNumberMatcher</c> over <c>IpNumberNormalizer</c>), to an existing
    /// <c>sprk_ipright</c> and written to <c>sprk_regardingipright</c>. An exact identifier on an existing record, so it is an
    /// explicit-reference-tier deterministic signal: AUTO-FILE-ELIGIBLE and deterministic-write-eligible in the mapper. Two or more rights
    /// (one number on an EP application and its Unitary Patent, or several numbers) are proposed at 1.0 so the ladder reports Ambiguous
    /// and writes nothing.
    /// </summary>
    IpOfficeNumber = 11,
}
