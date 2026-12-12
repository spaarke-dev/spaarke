/**
 * candidateDisplayNotFromProvenance.test.ts — a Related-to card's name and number.
 *
 * Candidate names are resolved through the reader's own access; provenance tokens are not a source of display values.
 * No contributor token (`record-name-match … name="…":number="…"`, `contact-name-match … name="…"`,
 * `attachment-document … name="{file name}"`) and no `targetName` recorded on the candidate is ever read for display —
 * for new and older stored documents alike. A card starts `'pending'` on its id and gets its values from
 * `applyCandidateDisplayValues`; the written regarding (a filed lookup) still names its own card (task 149).
 *
 * Supersedes word-add-in-r1 task 149's "only target-naming tokens" rule. Names and ids here are synthetic.
 */
import {
  applyCandidateDisplay,
  applyCandidateDisplayValues,
  candidateDisplayKey,
  candidateMatchReason,
  contributorPhrase,
  rationaleSentence,
  deriveConnections,
  derivePrimaryReview,
  flattenPrimaryCandidates,
  groupCandidatesByName,
  looksLikeGuid,
  parseNameMatch,
  ASSOCIATION_STATUS_RESOLVED_VALUE,
  type CandidateDisplayValue,
  type FiledAssociation,
  type PrimaryCandidate,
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
const TOKEN_NAME = 'Token Matter Name';
const TOKEN_NUMBER = 'TOK-000777';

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

const recordNameMatch: ProvenanceContributor = {
  rung: 'RecordNameMatch',
  confidence: 0.65,
  provenance: `record-name-match:sprk_matter:where=subject:matched=name:name="${TOKEN_NAME}":number="${TOKEN_NUMBER}":reason="name in subject"`,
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

/** Every display value a provenance token or a recorded targetName carries in this fixture. */
const TOKEN_VALUES = [TOKEN_NAME, TOKEN_NUMBER, FILE_NAME, 'Pat Example', 'Engine Supplied Name'];

function expectNoTokenValue(value: unknown): void {
  const shown = JSON.stringify(value);
  for (const t of TOKEN_VALUES) expect(shown).not.toContain(t);
}

describe('provenance tokens are not a source of display values (must fire)', () => {
  it('record-name-match name= / number= tokens give no name and no number', () => {
    const [card] = flattenPrimaryCandidates(doc([matterCandidate([attachmentDocument, recordNameMatch])]));

    expect(card).toMatchObject({ targetName: MATTER_ID, access: 'pending' });
    expect(card.recordNumber).toBeUndefined();
    expectNoTokenValue(card);
    expect(parseNameMatch(recordNameMatch.provenance)).toEqual({ where: 'subject', matched: 'name' });
  });

  it('an attachment-document token gives no name (its name= is a file name)', () => {
    const [card] = flattenPrimaryCandidates(doc([matterCandidate([attachmentDocument])]));
    const [conn] = deriveConnections(doc([matterCandidate([attachmentDocument])]), false);

    expect(card.targetName).toBe(MATTER_ID);
    expect(conn.targetName).toBe(MATTER_ID);
    expectNoTokenValue([card, conn.targetName, conn.recordNumber]);
  });

  it('a contact-name-match token gives no name', () => {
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

    expect(flattenPrimaryCandidates(doc([contact]))[0].targetName).toBe(CONTACT_ID);
    expect(deriveConnections(doc([contact]), false)[0].targetName).toBe(CONTACT_ID);
  });

  it("a candidate's recorded targetName is never read either", () => {
    const candidate = matterCandidate([attachmentDocument], { targetName: 'Engine Supplied Name' });

    expect(flattenPrimaryCandidates(doc([candidate]))[0].targetName).toBe(MATTER_ID);
    expect(deriveConnections(doc([candidate]), false)[0].targetName).toBe(MATTER_ID);
  });

  it('a whole review model built from a token-bearing document carries no token value', () => {
    const json = JSON.stringify(
      doc([matterCandidate([attachmentDocument, recordNameMatch], { targetName: 'Engine Supplied Name' })], true)
    );
    for (const status of [null, SUGGESTED, ASSOCIATION_STATUS_RESOLVED_VALUE]) {
      expectNoTokenValue(derivePrimaryReview(json, status, []));
    }
  });

  it('groupCandidatesByName groups by the resolved name only — never a token or recorded name', () => {
    const other = matterCandidate([recordNameMatch], { targetId: 'bbbbbbbb-0000-4000-8000-000000000009' });
    const groups = groupCandidatesByName([matterCandidate([recordNameMatch]), other]);

    expect(groups).toHaveLength(2);
    expectNoTokenValue(groups.map(g => [g.targetName, g.recordNumber]));
  });
});

describe("applyCandidateDisplayValues — values resolved through the reader's own access", () => {
  const json = JSON.stringify(doc([matterCandidate([recordNameMatch])]));
  const key = candidateDisplayKey('sprk_matter', MATTER_ID);

  it('readable: the card takes the resolved name and number', () => {
    const values = new Map<string, CandidateDisplayValue | null>([[key, { name: MATTER_NAME, recordNumber: 'MAT-1' }]]);
    const model = applyCandidateDisplayValues(derivePrimaryReview(json, SUGGESTED, []), values);

    expect(model.candidates[0]).toMatchObject({ access: 'readable', targetName: MATTER_NAME, recordNumber: 'MAT-1' });
    expect(model.allCandidates[0].targetName).toBe(MATTER_NAME);
  });

  it('unreadable (null): no name, no number', () => {
    const values = new Map<string, CandidateDisplayValue | null>([[key, null]]);
    const [card] = applyCandidateDisplayValues(derivePrimaryReview(json, SUGGESTED, []), values).candidates;

    expect(card).toMatchObject({ access: 'unreadable', targetName: MATTER_ID });
    expect(card.recordNumber).toBeUndefined();
  });

  it('no entry yet: pending, no name, no number', () => {
    const [card] = applyCandidateDisplayValues(derivePrimaryReview(json, SUGGESTED, []), new Map()).candidates;

    expect(card).toMatchObject({ access: 'pending', targetName: MATTER_ID });
    expect(card.recordNumber).toBeUndefined();
  });

  it('a host-supplied candidate (no access) and a written one keep their names', () => {
    const picked: PrimaryCandidate = {
      entity: 'sprk_matter',
      targetId: MATTER_ID,
      targetName: 'Picked',
      confidence: 1,
    };
    const written: PrimaryCandidate = { ...picked, targetName: MATTER_NAME, access: 'written' };
    const values = new Map<string, CandidateDisplayValue | null>([[key, null]]);

    expect(applyCandidateDisplay(picked, values)).toBe(picked);
    expect(applyCandidateDisplay(written, values)).toBe(written);
    // A written card may gain a number the reader can read.
    const readable = new Map<string, CandidateDisplayValue | null>([[key, { name: 'Other', recordNumber: 'MAT-9' }]]);
    expect(applyCandidateDisplay(written, readable)).toMatchObject({ targetName: MATTER_NAME, recordNumber: 'MAT-9' });
  });
});

describe('derivePrimaryReview — the filed record names its card (written regarding; task 149)', () => {
  // Auto-filed to the matter; the top candidate IS the filed matter and its only name= token is the attachment's file name.
  const ownerCase = JSON.stringify(
    doc([matterCandidate([attachmentDocument, threadContinuity], { written: true })], true)
  );

  it('auto-filed, not yet confirmed: the primary and its card carry the filed record name, not the file name', () => {
    const model = derivePrimaryReview(ownerCase, SUGGESTED, FILED_MATTER, { recordId: MATTER_ID });

    expect(model.state).toBe('needs-confirmation');
    expect(model.primary).toMatchObject({ entity: 'sprk_matter', targetId: MATTER_ID, targetName: MATTER_NAME });
    expect(model.candidates[0]).toMatchObject({ targetId: MATTER_ID, targetName: MATTER_NAME, access: 'written' });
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

  it('with no filed lookup, the auto-matched primary keeps the id until the reader resolves it, never the file name', () => {
    const model = derivePrimaryReview(ownerCase, SUGGESTED, []);

    expect(model.primary?.targetName).toBe(MATTER_ID);
    expect(model.primary?.access).toBe('pending');
  });

  it('a filed name that is only the GUID fallback leaves the card to the reader-resolved path', () => {
    const json = JSON.stringify(doc([matterCandidate([recordNameMatch], { written: true })], true));
    const filedGuidOnly: FiledAssociation[] = [
      { entityType: 'sprk_matter', recordId: MATTER_ID, recordName: MATTER_ID },
    ];
    const model = derivePrimaryReview(json, SUGGESTED, filedGuidOnly);

    expect(model.candidates[0]).toMatchObject({ targetName: MATTER_ID, access: 'pending' });
    expectNoTokenValue(model.candidates);
  });

  it('a filed lookup for a DIFFERENT record leaves a candidate pending on its id', () => {
    const OTHER_ID = 'bbbbbbbb-0000-4000-8000-000000000009';
    const json = JSON.stringify(doc([matterCandidate([recordNameMatch], { targetId: OTHER_ID })]));
    const model = derivePrimaryReview(json, SUGGESTED, FILED_MATTER);

    const other = model.allCandidates.find(c => c.targetId === OTHER_ID);
    expect(other).toMatchObject({ targetName: OTHER_ID, access: 'pending' });
  });
});

describe('the match reason, confidence and rationale still come through (must not fire)', () => {
  it('an attachment-document-only candidate reads "Matched a filed document"', () => {
    const [card] = flattenPrimaryCandidates(doc([matterCandidate([attachmentDocument])]));

    expect(looksLikeGuid(card.targetName)).toBe(true);
    expect(card.matchReason).toBe('Matched a filed document');
    expect(card.confidence).toBe(0.9);
  });

  it('a record-name-match reason still reads where and what matched', () => {
    expect(candidateMatchReason(matterCandidate([recordNameMatch]))).toBe('Matched name in subject line');
  });

  it('the reason comes from the first contributor whose rung has one', () => {
    const unknown: ProvenanceContributor = { rung: 'SomeFutureRung', confidence: 0.5, provenance: 'future:x' };
    expect(candidateMatchReason(matterCandidate([unknown, threadContinuity]))).toBe('Matched from email thread');
  });

  it('every rung the engine emits has a reason and a rationale phrase; an unknown rung never shows its raw provenance', () => {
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
      'SomeFutureRung',
    ]) {
      const c: ProvenanceContributor = { rung, confidence: 0.9, provenance: `raw:name="${FILE_NAME}"` };
      if (rung !== 'SomeFutureRung')
        expect(candidateMatchReason(matterCandidate([c]))).not.toBe('No match reason recorded');
      expect(contributorPhrase(c)).not.toContain(FILE_NAME);
    }
  });

  it('the rationale sentence never shows a token value', () => {
    expect(rationaleSentence(matterCandidate([attachmentDocument, recordNameMatch]))).not.toMatch(
      new RegExp(`${FILE_NAME}|${TOKEN_NAME}|${TOKEN_NUMBER}`)
    );
  });
});
