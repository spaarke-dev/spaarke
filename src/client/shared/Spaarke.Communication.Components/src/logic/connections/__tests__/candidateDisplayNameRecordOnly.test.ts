/**
 * candidateDisplayNameRecordOnly.test.ts — spaarkeai-word-add-in-r1 task 149 (ISS-045, #3554).
 *
 * A Related-to card is titled with the RECORD's name, never with an evidence token from a contributor's provenance. The
 * attachment-document rung writes `attachment-document:document={id}:name="{file name}":…` — its `name=` is the DOCUMENT's
 * file name, not the target record's — so the review panel titled a mailbox-captured email auto-filed to a matter
 * "<file>.pdf · Matter · 90% match". Only `record-name-match:` and `contact-name-match:` tokens name the target.
 *
 * Names and ids here are synthetic.
 */
import {
  candidateDisplayName,
  candidateMatchReason,
  contributorPhrase,
  rationaleSentence,
  deriveConnections,
  derivePrimaryReview,
  flattenPrimaryCandidates,
  looksLikeGuid,
  ASSOCIATION_STATUS_RESOLVED_VALUE,
  type FiledAssociation,
  type ProvenanceCandidate,
  type ProvenanceContributor,
  type ProvenanceDoc,
} from '../provenance';

const SUGGESTED = 100000003;
const MATTER_ID = 'bbbbbbbb-0000-4000-8000-000000000001';
const CONTACT_ID = 'bbbbbbbb-0000-4000-8000-000000000002';
const DOCUMENT_ID = 'bbbbbbbb-0000-4000-8000-0000000000d1';
const FILE_NAME = 'Synthetic Exhibit A.pdf';
const MATTER_NAME = 'Northwind v Contoso';

const attachmentDocument: ProvenanceContributor = {
  rung: 'DocumentAssociation',
  confidence: 0.9,
  provenance: `attachment-document:document=${DOCUMENT_ID}:name="${FILE_NAME}":link=sprk_matter:target=sprk_matter`,
};

const threadContinuity: ProvenanceContributor = {
  rung: 'ThreadContinuity',
  confidence: 0.9,
  provenance: `thread-continuity:conversation=synthetic-thread:target=${MATTER_ID}`,
};

function matterCandidate(
  contributors: ProvenanceContributor[],
  extra: Partial<ProvenanceCandidate> = {}
): ProvenanceCandidate {
  return {
    field: 'sprk_regardingmatter',
    targetEntity: 'sprk_matter',
    targetId: MATTER_ID,
    reinforcedConfidence: 0.9,
    deterministicConfidence: 0.9,
    written: false,
    conflict: false,
    contributors,
    ...extra,
  };
}

function doc(candidates: ProvenanceCandidate[], autoFiled = false): ProvenanceDoc {
  return {
    version: 1,
    direction: 'Incoming',
    decision: {
      status: autoFiled ? 'Resolved' : 'Suggested',
      autoFiled,
      killSwitchEnabled: true,
      autoFileThreshold: 0.85,
      topDeterministicConfidence: 0.9,
      topConfidence: 0.9,
      aiInvolved: false,
      reason: 'synthetic',
    },
    rungsFired: candidates.flatMap(c => c.contributors.map(k => k.rung)),
    candidates,
    signals: [],
  };
}

const FILED_MATTER: FiledAssociation[] = [{ entityType: 'sprk_matter', recordId: MATTER_ID, recordName: MATTER_NAME }];

describe('candidate display name — only a contributor that names the TARGET supplies it (task 149)', () => {
  it('an attachment-document contributor gives no display name (its name= is the file name)', () => {
    expect(candidateDisplayName(matterCandidate([attachmentDocument]))).toBeUndefined();
  });

  it('flattenPrimaryCandidates: an attachment-document-only candidate falls back to its id, never the file name', () => {
    const [card] = flattenPrimaryCandidates(doc([matterCandidate([attachmentDocument])]));

    expect(card.targetName).not.toBe(FILE_NAME);
    expect(card.targetName).toBe(MATTER_ID);
    // The card's GUID path: the panel shows the entity type + match reason instead.
    expect(looksLikeGuid(card.targetName)).toBe(true);
  });

  it('deriveConnections: an attachment-document-only candidate falls back to its id, never the file name', () => {
    const [conn] = deriveConnections(doc([matterCandidate([attachmentDocument])]), false);

    expect(conn.targetName).not.toBe(FILE_NAME);
    expect(conn.targetName).toBe(MATTER_ID);
  });

  it('a record-name-match token after an attachment-document token still names the candidate', () => {
    const recordNameMatch: ProvenanceContributor = {
      rung: 'RecordNameMatch',
      confidence: 0.65,
      provenance: `record-name-match:sprk_matter:where=subject:matched=name:name="${MATTER_NAME}":number="MAT-000777":reason="name in subject"`,
    };
    const candidate = matterCandidate([attachmentDocument, recordNameMatch]);

    expect(candidateDisplayName(candidate)).toBe(MATTER_NAME);
    expect(flattenPrimaryCandidates(doc([candidate]))[0].targetName).toBe(MATTER_NAME);
    expect(deriveConnections(doc([candidate]), false)[0].targetName).toBe(MATTER_NAME);
  });

  it('a contact-name-match token still names the candidate', () => {
    const contact: ProvenanceCandidate = {
      field: 'sprk_regardingperson',
      targetEntity: 'contact',
      targetId: CONTACT_ID,
      reinforcedConfidence: 0.8,
      deterministicConfidence: 0.6,
      written: false,
      conflict: false,
      contributors: [
        {
          rung: 'ContactNameMatch',
          confidence: 0.8,
          provenance: 'contact-name-match:where=body:matched=fullname:name="Pat Example":reason="name in body"',
        },
      ],
    };

    expect(candidateDisplayName(contact)).toBe('Pat Example');
    expect(flattenPrimaryCandidates(doc([contact]))[0].targetName).toBe('Pat Example');
    expect(deriveConnections(doc([contact]), false)[0].targetName).toBe('Pat Example');
  });

  it("a candidate's own targetName wins over every provenance token", () => {
    const candidate = matterCandidate([attachmentDocument], { targetName: 'Engine Supplied Name' });

    expect(flattenPrimaryCandidates(doc([candidate]))[0].targetName).toBe('Engine Supplied Name');
    expect(deriveConnections(doc([candidate]), false)[0].targetName).toBe('Engine Supplied Name');
  });
});

describe('derivePrimaryReview — the filed record names its card (task 149, the owner case)', () => {
  // Auto-filed to the matter; the top candidate IS the filed matter and its only name= token is the attachment's file name.
  const ownerCase = JSON.stringify(
    doc([matterCandidate([attachmentDocument, threadContinuity], { written: true })], true)
  );

  it('auto-filed, not yet confirmed: the primary and its card carry the filed record name, not the file name', () => {
    const model = derivePrimaryReview(ownerCase, SUGGESTED, FILED_MATTER, { recordId: MATTER_ID });

    expect(model.state).toBe('needs-confirmation');
    expect(model.primary).toMatchObject({ entity: 'sprk_matter', targetId: MATTER_ID, targetName: MATTER_NAME });
    expect(model.candidates[0]).toMatchObject({ targetId: MATTER_ID, targetName: MATTER_NAME });
    expect(model.allCandidates[0].targetName).toBe(MATTER_NAME);
  });

  it('auto-filed with no status read: the auto-matched primary still takes the filed record name', () => {
    const model = derivePrimaryReview(ownerCase, null, FILED_MATTER);

    expect(model.state).toBe('needs-confirmation');
    expect(model.primary?.targetName).toBe(MATTER_NAME);
  });

  it('Resolved: the confirmed primary and the (reconcile-variant) card both show the filed record name', () => {
    const model = derivePrimaryReview(ownerCase, ASSOCIATION_STATUS_RESOLVED_VALUE, FILED_MATTER);

    expect(model.state).toBe('confirmed');
    expect(model.primary?.targetName).toBe(MATTER_NAME);
    expect(model.candidates[0].targetName).toBe(MATTER_NAME);
  });

  it('with no filed lookup and no name, the auto-matched primary keeps the id fallback, never the file name', () => {
    const model = derivePrimaryReview(ownerCase, SUGGESTED, []);

    expect(model.primary?.targetName).toBe(MATTER_ID);
    expect(model.primary?.targetName).not.toBe(FILE_NAME);
  });

  it("the filed lookup's live name wins over a name recorded in the provenance (a record renamed after filing)", () => {
    const json = JSON.stringify(
      doc([matterCandidate([attachmentDocument], { written: true, targetName: 'Old Recorded Name' })], true)
    );
    const model = derivePrimaryReview(json, SUGGESTED, FILED_MATTER);

    expect(model.primary?.targetName).toBe(MATTER_NAME);
    expect(model.candidates[0].targetName).toBe(MATTER_NAME);
  });

  it('a filed name that is only the GUID fallback never replaces a real name', () => {
    const recordNameMatch: ProvenanceContributor = {
      rung: 'RecordNameMatch',
      confidence: 0.65,
      provenance: `record-name-match:sprk_matter:where=subject:matched=name:name="${MATTER_NAME}":reason="name in subject"`,
    };
    const json = JSON.stringify(doc([matterCandidate([recordNameMatch], { written: true })], true));
    const filedGuidOnly: FiledAssociation[] = [
      { entityType: 'sprk_matter', recordId: MATTER_ID, recordName: MATTER_ID },
    ];
    const model = derivePrimaryReview(json, SUGGESTED, filedGuidOnly);

    expect(model.candidates[0].targetName).toBe(MATTER_NAME);
    expect(model.primary?.targetName).toBe(MATTER_NAME);
  });

  it("a filed lookup for a DIFFERENT record leaves a candidate's name alone", () => {
    const OTHER_ID = 'bbbbbbbb-0000-4000-8000-000000000009';
    const recordNameMatch: ProvenanceContributor = {
      rung: 'RecordNameMatch',
      confidence: 0.65,
      provenance: `record-name-match:sprk_matter:where=subject:matched=name:name="Other Synthetic Matter":reason="name in subject"`,
    };
    const json = JSON.stringify(doc([matterCandidate([recordNameMatch], { targetId: OTHER_ID })]));
    const model = derivePrimaryReview(json, SUGGESTED, FILED_MATTER);

    const other = model.allCandidates.find(c => c.targetId === OTHER_ID);
    expect(other?.targetName).toBe('Other Synthetic Matter');
  });
});

describe('a card with no record name shows a match reason, never raw provenance (task 149)', () => {
  it('an attachment-document-only candidate reads "Matched a filed document" (the card title on its GUID path)', () => {
    const [card] = flattenPrimaryCandidates(doc([matterCandidate([attachmentDocument])]));

    expect(looksLikeGuid(card.targetName)).toBe(true);
    expect(card.matchReason).toBe('Matched a filed document');
  });

  it('the reason comes from the first contributor whose rung has one', () => {
    const unknown: ProvenanceContributor = { rung: 'SomeFutureRung', confidence: 0.5, provenance: 'future:x' };
    expect(candidateMatchReason(matterCandidate([unknown, threadContinuity]))).toBe('Matched from email thread');
  });

  it('every rung the engine emits has a reason and a rationale phrase', () => {
    for (const rung of [
      'ExplicitReference',
      'ThreadContinuity',
      'ParticipantCorrelation',
      'StructuralDetector',
      'SemanticMatch',
      'AiClassification',
      'RecordNameMatch',
      'ContactNameMatch',
      'DocumentAssociation',
      'RecipientAlias',
      'Affinity',
    ]) {
      const c: ProvenanceContributor = { rung, confidence: 0.9, provenance: `raw:name="${FILE_NAME}"` };
      expect(candidateMatchReason(matterCandidate([c]))).not.toBe('No match reason recorded');
      expect(contributorPhrase(c)).not.toContain(FILE_NAME);
    }
  });

  it('the rationale sentence for an attachment-document match never shows the file name', () => {
    expect(rationaleSentence(matterCandidate([attachmentDocument]))).not.toContain(FILE_NAME);
  });
});
