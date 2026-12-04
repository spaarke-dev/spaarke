/**
 * Provenance parsing + humanization for the association review surface (W4 / FR-17).
 *
 * The Association Engine (task 015) writes a JSON trail to `sprk_associationprovenance`.
 * This module parses it and translates the machine trail into review-surface-ready
 * pieces: a confidence band, a plain-English rationale, and friendly entity labels —
 * so a reviewer can confirm/correct a filing without reading raw JSON.
 *
 * Ported verbatim from the converged prototype
 * `code-pages/CommunicationPage/src/components/provenance.ts` (W4 pivot — task 042; that page was
 * archived 2026-11-22 at `docs/archive/code-pages/CommunicationPage/`).
 */

export interface ProvenanceContributor {
  rung: string;
  confidence: number;
  provenance: string;
}

export interface ProvenanceCandidate {
  field: string;
  targetEntity: string;
  targetId: string;
  /** Display name — resolved by the engine/catalog in production; seeded in the prototype. */
  targetName?: string;
  reinforcedConfidence: number;
  deterministicConfidence: number;
  written: boolean;
  conflict: boolean;
  contributors: ProvenanceContributor[];
}

export interface ProvenanceDecision {
  status: string;
  autoFiled: boolean;
  killSwitchEnabled: boolean;
  autoFileThreshold: number;
  topDeterministicConfidence: number;
  topConfidence: number;
  aiInvolved: boolean;
  reason: string;
  /**
   * Feedback signal (task 042) — set when a reviewer overrides the engine's
   * suggestion. Persisted back to `sprk_associationprovenance`; NO learning loop
   * consumes it (out of R4 scope).
   */
  overrideReason?: string;
  overriddenField?: string;
  overriddenAt?: string;
}

export interface ProvenanceSignal {
  category: string;
  confidence: number;
  provenance: string;
  obligations: string[];
}

export interface ProvenanceDoc {
  version: number;
  direction: string;
  decision: ProvenanceDecision;
  rungsFired: string[];
  candidates: ProvenanceCandidate[];
  signals: ProvenanceSignal[];
}

export function parseProvenance(json: string | null | undefined): ProvenanceDoc | null {
  if (!json) return null;
  try {
    return JSON.parse(json) as ProvenanceDoc;
  } catch {
    return null;
  }
}

export type ConfidenceBand = 'high' | 'medium' | 'low';

export function confidenceBand(value: number): ConfidenceBand {
  if (value >= 0.85) return 'high';
  if (value >= 0.5) return 'medium';
  return 'low';
}

export const CONFIDENCE_BAND_LABEL: Record<ConfidenceBand, string> = {
  high: 'High confidence',
  medium: 'Medium confidence',
  low: 'Low confidence',
};

/** Rung → plain-English phrase for the "why" rationale. */
const RUNG_PHRASES: Record<string, string> = {
  ExplicitReference: 'the subject explicitly references this record',
  ThreadContinuity: 'it continues an email thread already filed here',
  ParticipantCorrelation: 'the sender and recipients are known participants',
  StructuralDetector: 'the message structure matched a known pattern',
  SemanticMatch: 'AI found a strong content match',
  AiClassification: 'AI classified the content',
  RecordNameMatch: 'its name or number appears in the email',
  // word-add-in-r1 task 149: every rung the engine emits has a phrase. Without one, `contributorPhrase` fell back to the raw
  // provenance string, which for the document-association rung carries a document's file name.
  ContactNameMatch: 'their name appears in the email',
  DocumentAssociation: 'an attachment matches a document already filed here',
  RecipientAlias: "the email was sent to this record's email alias",
  Affinity: 'these participants are often filed here',
};

/**
 * Structured detail parsed from a RecordNameMatch contributor's provenance string, e.g.
 * `record-name-match:sprk_matter:where=subject:matched=name:name="Smith v Smith":number="REAL-2026-123456.02":reason="name in subject"`.
 */
export interface NameMatchInfo {
  where?: 'subject' | 'body' | 'attachment' | string | undefined;
  matched?: 'name' | 'number' | string | undefined;
  number?: string | undefined;
  reason?: string | undefined;
}

/** Parse a RecordNameMatch contributor provenance string; null for any other rung. */
export function parseNameMatch(provenance: string | undefined): NameMatchInfo | null {
  if (!provenance || !provenance.startsWith('record-name-match:')) return null;
  const where = /where=([^:]+)/.exec(provenance)?.[1];
  const matched = /matched=([^:]+)/.exec(provenance)?.[1];
  const number = /number="([^"]*)"/.exec(provenance)?.[1];
  const reason = /reason="([^"]*)"/.exec(provenance)?.[1];
  return { where, matched, number: number || undefined, reason };
}

/** The RecordNameMatch contributor for a candidate, if any (carries the human match reason + record number). */
function nameMatchOf(candidate: ProvenanceCandidate): NameMatchInfo | null {
  for (const c of candidate.contributors ?? []) {
    if (c.rung === 'RecordNameMatch') {
      const info = parseNameMatch(c.provenance);
      if (info) return info;
    }
  }
  return null;
}

// Streamlined so every reason fits ONE line inside the ~200px candidate card, so
// all cards render at the same height (owner UAT 2026-07-31 — "streamline the
// matching wording"). Dropped the "the" articles + "number"/"because" filler.
const WHERE_LABEL: Record<string, string> = {
  subject: 'subject line',
  body: 'email body',
  attachment: 'an attachment',
};

/** Short one-line reason for non-name-match candidates, keyed on the leading contributor rung. */
const RUNG_REASON_SHORT: Record<string, string> = {
  ExplicitReference: 'Matched subject reference',
  ThreadContinuity: 'Matched from email thread',
  ParticipantCorrelation: 'Matched known participants',
  StructuralDetector: 'Matched message structure',
  SemanticMatch: 'Matched content',
  AiClassification: 'AI classified content',
  RecordNameMatch: 'Matched name or number',
  ContactNameMatch: 'Matched contact name',
  DocumentAssociation: 'Matched a filed document',
  RecipientAlias: 'Matched record email alias',
  Affinity: 'Matched past filings',
};

/** Human, one-line match reason for a candidate (e.g. "Matched reference in subject line"). */
export function candidateMatchReason(candidate: ProvenanceCandidate): string {
  const nm = nameMatchOf(candidate);
  if (nm) {
    const kind = nm.matched === 'number' ? 'reference' : 'name';
    const where = WHERE_LABEL[nm.where ?? ''] ?? 'the email';
    return `Matched ${kind} in ${where}`;
  }
  // Fall back to a short rung reason for non-name-match candidates: the first contributor whose rung has one.
  for (const c of candidate.contributors ?? []) {
    const reason = RUNG_REASON_SHORT[c.rung];
    if (reason) return reason;
  }
  return 'No match reason recorded';
}

/** The record's reference number when a RecordNameMatch contributor captured it. */
export function candidateRecordNumber(candidate: ProvenanceCandidate): string | undefined {
  return nameMatchOf(candidate)?.number;
}

/** Provenance prefixes whose `name="…"` token is the TARGET record's own name (RecordNameMatchRung, ContactNameMatchRung). */
const TARGET_NAMING_PROVENANCE_PREFIXES = ['record-name-match:', 'contact-name-match:'];

/**
 * Best-effort human display NAME for a candidate (owner UAT 2026-08-19, item 3). The flat
 * provenance candidate carries only `targetId` (a GUID) — the resolved record/contact name
 * lives inside a contributor's provenance string as a `name="…"` token (RecordNameMatch,
 * ContactNameMatch). Return the first such name so cards show "{number} : {name}" instead
 * of the raw GUID. Undefined when no contributor recorded a name.
 *
 * Only a contributor whose provenance names the TARGET record is read (word-add-in-r1 task 149, ISS-045): other rungs'
 * `name="…"` tokens are evidence, not the target — the attachment-document rung's is the matching DOCUMENT's file name, which
 * titled a matter's card "<file>.pdf". Without a target-naming token the card takes its GUID fallback (type + match reason).
 */
export function candidateDisplayName(candidate: ProvenanceCandidate): string | undefined {
  for (const c of candidate.contributors ?? []) {
    const provenance = c.provenance ?? '';
    if (!TARGET_NAMING_PROVENANCE_PREFIXES.some(prefix => provenance.startsWith(prefix))) continue;
    const m = /name="([^"]*)"/.exec(provenance);
    if (m && m[1]) return m[1];
  }
  return undefined;
}

export function contributorPhrase(c: ProvenanceContributor): string {
  return RUNG_PHRASES[c.rung] ?? c.provenance;
}

export function isAiRung(rung: string): boolean {
  return rung === 'SemanticMatch' || rung === 'AiClassification';
}

const ENTITY_LABELS: Record<string, string> = {
  sprk_matter: 'Matter',
  sprk_project: 'Project',
  contact: 'Contact',
  sprk_organization: 'Organization',
  account: 'Account',
  sprk_invoice: 'Invoice',
  sprk_event: 'Event',
  sprk_servicerequest: 'Service Request',
  sprk_workassignment: 'Work Assignment',
  sprk_budget: 'Budget',
  sprk_analysis: 'Analysis',
  sprk_reportcard: 'Report Card',
  sprk_document: 'Document',
  sprk_communication: 'Communication',
};

export function entityLabel(entity: string): string {
  return ENTITY_LABELS[entity] ?? entity;
}

/**
 * True when a string is a bare Dataverse GUID (8-4-4-4-12 hex, optional braces). Used to detect a
 * candidate whose display name fell back to the raw target id — the engine records only a GUID for
 * thread/attachment matches (no embedded `name="…"`), so the card shows the match reason + entity type
 * instead of an opaque GUID (email-communication-intelligence-r2 R3-CARD-1). Host `resolveDisplayName`
 * wiring for real names on those cards is deferred to r3.
 */
export function looksLikeGuid(value: string | null | undefined): boolean {
  return !!value && /^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$/.test(value);
}

/**
 * One-sentence rationale for a candidate, e.g.:
 * "Suggested because it continues an email thread already filed here and the
 *  sender and recipients are known participants."
 */
export function rationaleSentence(candidate: ProvenanceCandidate): string {
  const phrases = candidate.contributors.map(contributorPhrase);
  if (phrases.length === 0) return 'No supporting signals were recorded.';
  const joined =
    phrases.length === 1 ? phrases[0] : `${phrases.slice(0, -1).join(', ')} and ${phrases[phrases.length - 1]}`;
  return `Suggested because ${joined}.`;
}

/** Highest-confidence non-conflict candidate (the one to accept). */
export function topCandidate(doc: ProvenanceDoc): ProvenanceCandidate | null {
  const usable = doc.candidates.filter(c => !c.conflict);
  if (usable.length === 0) return null;
  return usable.reduce((a, b) => (b.reinforcedConfidence > a.reinforcedConfidence ? b : a));
}

/** The competing candidates for an Ambiguous decision. */
export function conflictCandidates(doc: ProvenanceDoc): ProvenanceCandidate[] {
  return doc.candidates.filter(c => c.conflict);
}

// ── Multi-association model (an email is regarding MANY records at once) ────────

/** One typed association slot on the communication (Matter, Organization, Contact, …). */
export interface Connection {
  field: string;
  entity: string;
  slotLabel: string;
  targetName: string;
  targetId: string;
  confidence: number;
  status: 'confirmed' | 'suggested' | 'ambiguous';
  /** Competing candidates when the slot is ambiguous (conflict). */
  alternatives?: ProvenanceCandidate[] | undefined;
  /**
   * Runner-up candidates for a NON-ambiguous slot (the engine had a clear top
   * pick but also recorded lower-confidence alternatives). Surfaced behind an
   * "other candidates" expander so a reviewer can file a different one. Empty/
   * undefined when the slot had a single candidate.
   */
  otherCandidates?: ProvenanceCandidate[] | undefined;
  /** Human match reason for the primary candidate, e.g. "Matched by name in the subject line". */
  matchReason?: string | undefined;
  /** Reference number of the primary record (matter/invoice number, etc.) when known. */
  recordNumber?: string | undefined;
  order: number;
}

/**
 * A group of alternative candidates that share the same display name (duplicate-named records — legitimate
 * in production, never auto-dedup'd). Collapses the review UI from N identical rows to one "Name · N records"
 * group the reviewer can expand to pick a specific record.
 */
export interface CandidateGroup {
  targetName: string;
  recordNumber?: string | undefined;
  matchReason?: string | undefined;
  confidence: number;
  candidates: ProvenanceCandidate[];
}

/** Group a slot's alternative candidates by display name so duplicates collapse into one expandable row. */
export function groupCandidatesByName(candidates: ProvenanceCandidate[]): CandidateGroup[] {
  const byName = new Map<string, ProvenanceCandidate[]>();
  for (const c of candidates) {
    const name = c.targetName ?? c.targetId;
    const list = byName.get(name) ?? [];
    list.push(c);
    byName.set(name, list);
  }
  const groups: CandidateGroup[] = [];
  byName.forEach((list, targetName) => {
    const top = list.reduce((a, b) => (b.reinforcedConfidence > a.reinforcedConfidence ? b : a));
    groups.push({
      targetName,
      recordNumber: candidateRecordNumber(top),
      matchReason: candidateMatchReason(top),
      confidence: top.reinforcedConfidence,
      candidates: list,
    });
  });
  return groups.sort((a, b) => b.confidence - a.confidence);
}

/** A "create a related record from this email" affordance (some engine-suggested). */
export interface CreateAction {
  kind: 'event' | 'todo' | 'invoice';
  label: string;
  reason?: string;
  suggested: boolean;
}

const SLOT_META: Record<string, { label: string; order: number }> = {
  sprk_regardingmatter: { label: 'Matter', order: 1 },
  sprk_regardingproject: { label: 'Project', order: 2 },
  sprk_regardingorganization: { label: 'Organization', order: 3 },
  sprk_regardingaccount: { label: 'Account', order: 4 },
  sprk_regardingperson: { label: 'Contact', order: 5 },
  sprk_regardinginvoice: { label: 'Invoice', order: 6 },
  sprk_regardingservicerequest: { label: 'Service Request', order: 7 },
  sprk_regardingevent: { label: 'Event', order: 8 },
  sprk_regardingworkassignment: { label: 'Work Assignment', order: 9 },
};

/** Group candidates by field into typed connection slots. */
export function deriveConnections(doc: ProvenanceDoc, isResolved: boolean): Connection[] {
  const byField = new Map<string, ProvenanceCandidate[]>();
  for (const c of doc.candidates) {
    const list = byField.get(c.field) ?? [];
    list.push(c);
    byField.set(c.field, list);
  }
  const out: Connection[] = [];
  byField.forEach((cands, field) => {
    const meta = SLOT_META[field] ?? { label: entityLabel(cands[0]?.targetEntity ?? field), order: 99 };
    const conflict = cands.length >= 2 && cands.some(c => c.conflict);
    const primary = cands.reduce((a, b) => (b.reinforcedConfidence > a.reinforcedConfidence ? b : a));
    // Non-conflict runners-up (everything but the primary), highest-confidence first.
    const others = conflict
      ? undefined
      : cands.filter(c => c !== primary).sort((a, b) => b.reinforcedConfidence - a.reinforcedConfidence);
    // Per-candidate `written` is authoritative for filed state — the engine may mark the
    // communication Resolved on a deterministic (contact) auto-file while an AI-suggested
    // matter/project on ANOTHER field is NOT written; that one must still read as "suggested"
    // (to review), not "confirmed". Fall back to the global isResolved only if `written` is absent.
    const isWritten = primary.written ?? isResolved;
    out.push({
      field,
      entity: primary.targetEntity,
      slotLabel: meta.label,
      targetName: primary.targetName ?? candidateDisplayName(primary) ?? primary.targetId,
      targetId: primary.targetId,
      confidence: primary.reinforcedConfidence,
      status: conflict ? 'ambiguous' : isWritten ? 'confirmed' : 'suggested',
      alternatives: conflict ? cands : undefined,
      otherCandidates: others && others.length > 0 ? others : undefined,
      matchReason: candidateMatchReason(primary),
      recordNumber: candidateRecordNumber(primary),
      order: meta.order,
    });
  });
  return out.sort((a, b) => a.order - b.order);
}

/** entityType → display slot (reverse of SLOT_META) so filed lookups map to a labelled slot. */
const ENTITY_TO_SLOT: Record<string, { field: string; label: string; order: number }> = {
  sprk_matter: { field: 'sprk_regardingmatter', label: 'Matter', order: 1 },
  sprk_project: { field: 'sprk_regardingproject', label: 'Project', order: 2 },
  sprk_organization: { field: 'sprk_regardingorganization', label: 'Organization', order: 3 },
  account: { field: 'sprk_regardingaccount', label: 'Account', order: 4 },
  contact: { field: 'sprk_regardingperson', label: 'Contact', order: 5 },
  sprk_invoice: { field: 'sprk_regardinginvoice', label: 'Invoice', order: 6 },
  sprk_servicerequest: { field: 'sprk_regardingservicerequest', label: 'Service Request', order: 7 },
  sprk_event: { field: 'sprk_regardingevent', label: 'Event', order: 8 },
  sprk_workassignment: { field: 'sprk_regardingworkassignment', label: 'Work Assignment', order: 9 },
};

/**
 * The actual `sprk_communication` regarding lookup fields (field → entity type). NOTE these
 * are the COMMUNICATION regarding columns (`sprk_regardingperson` for Contact, etc.) — NOT the
 * `sprk_todo` TODO_REGARDING_CATALOG names (`sprk_regardingcontact`), which do not exist on
 * `sprk_communication`. Reading with the wrong names makes the whole $select throw.
 */
export const COMMUNICATION_REGARDING_FIELDS: { field: string; entityType: string }[] = Object.entries(
  ENTITY_TO_SLOT
).map(([entityType, meta]) => ({ entityType, field: meta.field }));

/** A regarding lookup that is actually populated on the host record (a filed association). */
export interface FiledAssociation {
  entityType: string;
  recordId: string;
  recordName: string;
}

/**
 * Fold the record's actually-filed regarding lookups into the engine-derived slots
 * so the surface is authoritative — it shows EVERY association, not just what the
 * engine suggested. For a filed entity type that already has a slot, the filed
 * record is the truth (mark confirmed, adopt its identity, drop review affordances);
 * a filed type with no slot (e.g. a manual "Link another") becomes a new confirmed row.
 */
export function mergeFiledConnections(connections: Connection[], filed: FiledAssociation[]): Connection[] {
  if (!filed || filed.length === 0) return connections;
  const out = connections.map(c => ({ ...c }));
  for (const f of filed) {
    const existing = out.find(c => c.entity === f.entityType);
    if (existing) {
      existing.status = 'confirmed';
      existing.targetName = f.recordName;
      existing.targetId = f.recordId;
      existing.alternatives = undefined;
      existing.otherCandidates = undefined;
    } else {
      const slot = ENTITY_TO_SLOT[f.entityType] ?? {
        field: `sprk_regarding_${f.entityType}`,
        label: entityLabel(f.entityType),
        order: 99,
      };
      out.push({
        field: slot.field,
        entity: f.entityType,
        slotLabel: slot.label,
        targetName: f.recordName,
        targetId: f.recordId,
        confidence: 1,
        status: 'confirmed',
        order: slot.order,
      });
    }
  }
  return out.sort((a, b) => a.order - b.order);
}

/** A record type the AI classifier flagged (e.g. "looks like a new Matter") with no matching record yet. */
export interface AiSuggestedType {
  entityType: string;
  label: string;
  reason: string;
}

/**
 * Parse the AI-classification signals for suggested record TYPES that aren't already
 * represented by a candidate/filed slot — e.g. an email about a brand-new matter that
 * doesn't exist yet. The engine embeds these as `types=[sprk_matter]` in the signal's
 * provenance string (there is no dedicated structured field today). Surfaced in the grid
 * as a "Create <Type>" affordance so the reviewer can act on the AI's intent.
 */
export function deriveAiSuggestedTypes(
  doc: ProvenanceDoc,
  existingEntityTypes: ReadonlySet<string>
): AiSuggestedType[] {
  const out: AiSuggestedType[] = [];
  const seen = new Set<string>();
  for (const sig of doc.signals ?? []) {
    const match = /types=\[([^\]]*)\]/.exec(sig.provenance ?? '');
    if (!match) continue;
    const types = (match[1] ?? '')
      .split(',')
      .map(t => t.trim())
      .filter(Boolean);
    for (const et of types) {
      if (existingEntityTypes.has(et) || seen.has(et)) continue;
      seen.add(et);
      out.push({
        entityType: et,
        label: entityLabel(et),
        reason: `The AI classifier flagged this email as relating to a ${entityLabel(et)}.`,
      });
    }
  }
  return out;
}

/** Turn structural signals/obligations into "create from this email" suggestions. */
export function deriveCreateActions(doc: ProvenanceDoc): CreateAction[] {
  const suggested = new Map<string, CreateAction>();
  for (const sig of doc.signals) {
    if (sig.category === 'invoice') {
      suggested.set('invoice', {
        kind: 'invoice',
        label: 'Link or create Invoice',
        reason: 'invoice number detected',
        suggested: true,
      });
    }
    if (sig.category === 'event' || sig.obligations.includes('calendar-response')) {
      suggested.set('event', {
        kind: 'event',
        label: 'Create Event',
        reason: 'calendar invite detected',
        suggested: true,
      });
    }
    if (sig.obligations.includes('deadline-response') || sig.obligations.includes('payment-review')) {
      suggested.set('todo', {
        kind: 'todo',
        label: 'Create To Do',
        reason: 'response deadline detected',
        suggested: true,
      });
    }
  }
  // Always offer Event + To Do as manual options (not marked suggested unless the engine flagged them).
  const result: CreateAction[] = [];
  for (const key of ['event', 'todo', 'invoice'] as const) {
    result.push(
      suggested.get(key) ?? {
        kind: key,
        label: key === 'event' ? 'Create Event' : key === 'todo' ? 'Create To Do' : 'Link Invoice',
        suggested: false,
      }
    );
  }
  return result;
}

/** Map a connection slot to the target that would be written on confirm. */
export function connectionTarget(conn: Connection): { entityType: string; recordId: string; recordName: string } {
  return { entityType: conn.entity, recordId: conn.targetId, recordName: conn.targetName };
}

// ── Group-by-action model (task 105 / UAT R2 C1) ────────────────────────────────
//
// The review surface groups matches by the ACTION the reviewer must take, not by
// record type (owner-approved mockup 3c1eaf58). This pure function partitions the
// already-derived connection slots + AI type-suggestions into the three sections:
//   • needsDecision — ambiguous conflicts the reviewer must resolve (pick one).
//   • filed         — high-confidence auto-links already written (done; ★ primary).
//   • suggested     — soft matches to Confirm or Dismiss (contacts, name matches).
//   • aiSuggested   — AI "looks like a new X" create-suggestions to Create or Dismiss.
// Dismissal is a client-side, in-session hide (the match was never filed, so hiding
// it needs no write) — `dismissedKeys` carries slot fields and `ai:<entityType>` keys.

/** The action-grouped partition the rebuilt review UI renders. */
export interface GroupedConnections {
  /** Ambiguous conflicts — render as selectable options + "Set as primary". */
  needsDecision: Connection[];
  /** Confirmed / auto-filed associations — render as done rows with ★ primary + change/unlink. */
  filed: Connection[];
  /** Suggested slots (not yet filed, not dismissed) — render with Confirm / Dismiss. */
  suggested: Connection[];
  /** AI-suggested record types (not dismissed) — render with Create / Dismiss. */
  aiSuggested: AiSuggestedType[];
}

/** True when a slot is filed — engine-written OR confirmed this session by the App. */
export function isConnectionConfirmed(conn: Connection, confirmedFields: ReadonlySet<string>): boolean {
  return conn.status === 'confirmed' || confirmedFields.has(conn.field);
}

// ── Reading-pane resolver: single-source connection build + status summary ───────
//
// `sprk_associationstatus` = Resolved (task 002 verified integer). Kept local (a
// plain Dataverse OptionSet value, not write logic) so both the reading-pane
// resolver AND the collapsible-section status dot derive connections identically.
export const ASSOCIATION_STATUS_RESOLVED_VALUE = 100000000;

/** `sprk_associationstatus` = Ambiguous (the engine refused to pick among conflicting high-confidence matches). */
const ASSOCIATION_STATUS_AMBIGUOUS_VALUE = 100000004;

/** An empty provenance doc so `deriveConnections` still has a shape to walk when every association was filed manually (no engine trail). */
function emptyProvenanceDoc(): ProvenanceDoc {
  return {
    version: 1,
    direction: '',
    decision: {
      status: '',
      autoFiled: false,
      killSwitchEnabled: false,
      autoFileThreshold: 0.85,
      topDeterministicConfidence: 0,
      topConfidence: 0,
      aiInvolved: false,
      reason: '',
    },
    rungsFired: [],
    candidates: [],
    signals: [],
  };
}

/**
 * THE single connection-build path for the reading-pane surface: parse the raw
 * provenance JSON, derive engine slots, then fold in what's ACTUALLY filed on the
 * record (authoritative — includes manual "Link another" associations). Used by BOTH
 * `EmailConnectionsReview` (the resolver body) and `summarizeEmailConnections` (the
 * section status dot) so they never disagree.
 */
export function buildEmailConnections(
  provenanceJson: string | null | undefined,
  associationStatus: number | null | undefined,
  filed: FiledAssociation[] | undefined
): Connection[] {
  const doc = parseProvenance(provenanceJson) ?? emptyProvenanceDoc();
  const isResolved = associationStatus === ASSOCIATION_STATUS_RESOLVED_VALUE;
  return mergeFiledConnections(deriveConnections(doc, isResolved), filed ?? []);
}

/** Traffic-light tone for the Association section header (🔴 needs decision · 🟡 review · 🟢 all set). */
export type AssociationTone = 'red' | 'yellow' | 'green';

export interface AssociationSummary {
  tone: AssociationTone;
  /** One-line status shown next to the dot. */
  label: string;
  filedCount: number;
  suggestedCount: number;
  needsDecisionCount: number;
}

/**
 * Reduce grouped connections to the single traffic-light status the collapsed
 * Association section shows:
 *   🔴 red    — no confirmed primary yet (a decision is still needed / unmatched).
 *   🟡 yellow — filed, but suggestions/conflicts remain to review.
 *   🟢 green  — filed and nothing left to review.
 */
export function summarizeConnections(grouped: {
  needsDecision: Connection[];
  filed: Connection[];
  suggested: Connection[];
}): AssociationSummary {
  const filedCount = grouped.filed.length;
  const suggestedCount = grouped.suggested.length;
  const needsDecisionCount = grouped.needsDecision.length;
  let tone: AssociationTone;
  let label: string;
  if (filedCount === 0) {
    tone = 'red';
    label = needsDecisionCount > 0 ? 'Needs your decision' : 'Not filed yet';
  } else if (needsDecisionCount > 0 || suggestedCount > 0) {
    tone = 'yellow';
    label = 'Filed — suggestions to review';
  } else {
    tone = 'green';
    label = 'All set';
  }
  return { tone, label, filedCount, suggestedCount, needsDecisionCount };
}

/** Convenience: build → group → summarize in one call for the section status dot. */
export function summarizeEmailConnections(
  provenanceJson: string | null | undefined,
  associationStatus: number | null | undefined,
  filed: FiledAssociation[] | undefined
): AssociationSummary {
  const connections = buildEmailConnections(provenanceJson, associationStatus, filed);
  const grouped = groupConnectionsByAction(connections, [], new Set<string>(), new Set<string>());
  return summarizeConnections(grouped);
}

/**
 * Partition connections + AI suggestions into the three action groups the rebuilt
 * modal renders. Pure (no React, no webApi) so the grouping is unit-testable.
 */
export function groupConnectionsByAction(
  connections: Connection[],
  aiSuggestions: AiSuggestedType[],
  confirmedFields: ReadonlySet<string>,
  dismissedKeys: ReadonlySet<string>
): GroupedConnections {
  const needsDecision: Connection[] = [];
  const filed: Connection[] = [];
  const suggested: Connection[] = [];

  for (const c of connections) {
    if (isConnectionConfirmed(c, confirmedFields)) {
      filed.push(c);
    } else if (c.status === 'ambiguous') {
      needsDecision.push(c);
    } else if (!dismissedKeys.has(c.field)) {
      suggested.push(c);
    }
  }

  const aiSuggested = aiSuggestions.filter(a => !dismissedKeys.has(`ai:${a.entityType}`));

  return { needsDecision, filed, suggested, aiSuggested };
}

// ── Single-primary review model (reading-pane resolver redesign, 2026-07-29) ─────
//
// The reading-pane resolver makes exactly ONE primary association per email — the
// record that owns the denormalized `sprk_regardingrecord*` fields (owner decision
// "model A": the UI sets the single primary; the engine's multi-lookup auto-writes
// are unchanged). This collapses the multi-slot provenance into a single-select,
// three-state review keyed to the section status dot:
//   • 'requires-review'    (🔴) — no engine auto-match; the reviewer picks from the
//                                  top candidate cards (or links another record).
//   • 'needs-confirmation' (🟡) — the engine auto-matched (100% / autoFiled) and
//                                  wrote the denorm primary, but a human must confirm.
//   • 'confirmed'          (🟢) — a human confirmed the primary (status Resolved).

/** Confidence floor below which a candidate slot is left BLANK (owner rule: a <70% match could legitimately not exist). */
export const PRIMARY_MATCH_MIN_CONFIDENCE = 0.7;

/** Number of candidate slots the requires-review / needs-confirmation states render. */
export const PRIMARY_CANDIDATE_SLOTS = 3;

export type PrimaryReviewState = 'requires-review' | 'needs-confirmation' | 'confirmed';

/** One flat candidate record (across all typed slots) shown as a 2-line card. */
export interface PrimaryCandidate {
  entity: string;
  targetId: string;
  targetName: string;
  recordNumber?: string | undefined;
  confidence: number;
  matchReason?: string | undefined;
  /**
   * Human record-type label for the confirmed chip (e.g. "Matter"), used when the
   * primary was filed via the DENORM fields only (all typed lookups null) so there
   * is no `entity` logical name to resolve. Sourced from the host record's
   * `sprk_regardingrecordtype` lookup FormattedValue. Owner UAT 2026-07-31 item 1.
   */
  typeLabel?: string | undefined;
}

/** Denormalized primary fields read off the host record (for the confirmed chip + number resolution). */
export interface PrimaryDenorm {
  recordName?: string | null;
  recordNumber?: string | null;
  entityType?: string | null;
  /** `sprk_regardingrecordtype` FormattedValue (e.g. "Matter") — the human type label for the confirmed chip. */
  recordTypeLabel?: string | null;
  /**
   * `sprk_regardingrecordid` — the ADR-024 pair's record id (the row's PRIMARY regarding). When given, the primary is the
   * filed lookup holding this record, not the first filed lookup in slot order (task 140 review: a service-request primary
   * filed beside a matter must not show — and Confirm must not file — the matter). Optional: without it the first filed
   * lookup stays the primary, as before.
   */
  recordId?: string | null;
}

export interface PrimaryReviewModel {
  state: PrimaryReviewState;
  /** Up to `PRIMARY_CANDIDATE_SLOTS` candidates (≥ min confidence), highest first. */
  candidates: PrimaryCandidate[];
  /**
   * ALL above-floor candidates (≥ min confidence, highest first), BEFORE the top-3
   * (`PRIMARY_CANDIDATE_SLOTS`) cap the strip renders — `candidates` is its head slice.
   * Feeds the "See all" modal so a reviewer can file a genuine 4th+ candidate that the
   * top-3 truncation hid (email-communication-intelligence-r2 R3-CARD-2: the reconcile
   * strip showed only 3 while a real match, e.g. PAT-942404 at 96.5%, sat off-strip).
   */
  allCandidates: PrimaryCandidate[];
  /** The auto-matched (yellow) or confirmed (green) primary, when one exists. */
  primary?: PrimaryCandidate;
}

// NOTE (C-7, spaarke-ontology-platform-r1 reuse audit): left as a local duplicate
// rather than importing the canonical `cleanGuid` from `@spaarke/ui-components`.
// This module is documented (see the `logic/connections` barrel) as having ZERO
// imports — a stronger, more explicit guarantee than the sibling modules' general
// "no React import" (NFR-05), and importing even a pure string helper from the
// React/Fluent-heavy UI component package would break that documented invariant.
function primaryKey(entity: string, id: string): string {
  return `${entity}:${id.replace(/[{}]/g, '').toLowerCase()}`;
}

/** Flatten provenance candidates → ranked, de-duplicated `PrimaryCandidate` list (highest confidence first). */
export function flattenPrimaryCandidates(doc: ProvenanceDoc): PrimaryCandidate[] {
  const byKey = new Map<string, PrimaryCandidate>();
  for (const c of doc.candidates) {
    const key = primaryKey(c.targetEntity, c.targetId);
    const cand: PrimaryCandidate = {
      entity: c.targetEntity,
      // Item 3: prefer the flat targetName, else the name parsed from a contributor's
      // `name="…"` token, else the GUID as a last resort (previously the GUID showed
      // whenever the flat candidate carried no targetName — which is always, today).
      targetName: c.targetName ?? candidateDisplayName(c) ?? c.targetId,
      targetId: c.targetId,
      recordNumber: candidateRecordNumber(c),
      confidence: c.reinforcedConfidence,
      matchReason: candidateMatchReason(c),
    };
    const existing = byKey.get(key);
    if (!existing || cand.confidence > existing.confidence) byKey.set(key, cand);
  }
  return Array.from(byKey.values()).sort((a, b) => b.confidence - a.confidence);
}

/**
 * A ranked candidate whose record is a FILED lookup is titled with that lookup's record name (word-add-in-r1 task 149,
 * ISS-045): the card of an auto-filed matter shows the matter's name even when no contributor's provenance names it. The
 * filed lookup's name is read live, so it also wins over a name recorded in the provenance (a record renamed after filing
 * shows its current name, as the confirmed chip does). A filed name that is only the GUID fallback (a lookup read without its
 * formatted value) never replaces a real name.
 */
function withFiledNames(ranked: PrimaryCandidate[], filed: FiledAssociation[]): PrimaryCandidate[] {
  if (filed.length === 0) return ranked;
  return ranked.map(c => {
    const key = primaryKey(c.entity, c.targetId);
    const f = filed.find(
      a => !!a.recordName && !looksLikeGuid(a.recordName) && primaryKey(a.entityType, a.recordId) === key
    );
    return f ? { ...c, targetName: f.recordName } : c;
  });
}

/**
 * The confirmed primary: the filed lookup (authoritative), enriched with a matching candidate's number, else the denorm
 * fields. The filed lookup is the one the ADR-024 pair (`denorm.recordId`) names; with no pair, the first filed lookup. A
 * pair that names none of the filed lookups falls to the denorm fields (never another filed record).
 */
function resolveConfirmedPrimary(
  ranked: PrimaryCandidate[],
  filed: FiledAssociation[],
  denorm?: PrimaryDenorm
): PrimaryCandidate | undefined {
  const pairId = denorm?.recordId ? denorm.recordId.replace(/[{}]/g, '').toLowerCase() : '';
  const f = pairId ? filed.find(a => a.recordId.replace(/[{}]/g, '').toLowerCase() === pairId) : filed[0];
  if (f) {
    const match = ranked.find(c => primaryKey(c.entity, c.targetId) === primaryKey(f.entityType, f.recordId));
    return {
      entity: f.entityType,
      targetId: f.recordId,
      targetName: f.recordName,
      recordNumber: match?.recordNumber ?? denorm?.recordNumber ?? undefined,
      confidence: match?.confidence ?? 1,
      matchReason: match?.matchReason,
      typeLabel: denorm?.recordTypeLabel ?? undefined,
    };
  }
  if (denorm?.recordName) {
    return {
      entity: denorm.entityType ?? '',
      targetId: '',
      targetName: denorm.recordName,
      recordNumber: denorm.recordNumber ?? undefined,
      confidence: 1,
      // Denorm-only primary: no typed `entity` to resolve, so the chip type comes
      // from the `sprk_regardingrecordtype` label ("Matter") (owner UAT item 1).
      typeLabel: denorm.recordTypeLabel ?? undefined,
    };
  }
  return ranked[0];
}

/**
 * Reduce the raw provenance + filed lookups + denorm fields into the single-primary
 * three-state review model. Pure (no React, no webApi) so it is unit-testable and
 * shared by BOTH the resolver body and the section status dot.
 */
export function derivePrimaryReview(
  provenanceJson: string | null | undefined,
  associationStatus: number | null | undefined,
  filed: FiledAssociation[] | undefined,
  denorm?: PrimaryDenorm
): PrimaryReviewModel {
  const doc = parseProvenance(provenanceJson) ?? emptyProvenanceDoc();
  const filedList = filed ?? [];
  const ranked = withFiledNames(flattenPrimaryCandidates(doc), filedList);
  // The full above-floor list feeds the "See all" modal; `candidates` is its top-3 slice.
  const allCandidates = ranked.filter(c => c.confidence >= PRIMARY_MATCH_MIN_CONFIDENCE);
  const candidates = allCandidates.slice(0, PRIMARY_CANDIDATE_SLOTS);

  // 🟢 Confirmed — a human resolved it (status Resolved).
  if (associationStatus === ASSOCIATION_STATUS_RESOLVED_VALUE) {
    const primary = resolveConfirmedPrimary(ranked, filedList, denorm);
    if (primary) return { state: 'confirmed', candidates, allCandidates, primary };
  }

  const hasConflict = doc.candidates.some(c => c.conflict);
  const top = ranked[0];

  // 🟡 Needs confirmation — a regarding is WRITTEN (a filed typed lookup, or the denorm primary) but no human confirmed it
  // (word-add-in-r1 task 140, ISS-043): the engine filed a suggestion, or its provenance trail carries no candidates. The
  // written record is what the row is filed under, so it is the primary — never "No confident match". Only when the status
  // is KNOWN and is neither Resolved nor Ambiguous: a view that selects the typed lookups but not the status must not turn
  // an Ambiguous row yellow, so an unknown status keeps the 🔴 it had. An Ambiguous conflict stays 🔴 (the reviewer still
  // has to choose). And only for a record that can be confirmed (it has an id): a denorm-only primary keeps the 🔴 too.
  const statusKnown = associationStatus !== null && associationStatus !== undefined;
  const ambiguous = hasConflict || associationStatus === ASSOCIATION_STATUS_AMBIGUOUS_VALUE;
  const unconfirmed = statusKnown && !ambiguous && associationStatus !== ASSOCIATION_STATUS_RESOLVED_VALUE;
  const written =
    unconfirmed && (filedList.length > 0 || !!denorm?.recordName)
      ? resolveConfirmedPrimary(ranked, filedList, denorm)
      : undefined;
  const writtenReview = (primary: PrimaryCandidate): PrimaryReviewModel => {
    // The primary is shown as the card it is confirmed from: a written record that no candidate carries (an empty trail)
    // leads the candidate list.
    const inList = (list: PrimaryCandidate[]): boolean =>
      list.some(c => primaryKey(c.entity, c.targetId) === primaryKey(primary.entity, primary.targetId));
    return {
      state: 'needs-confirmation',
      candidates: inList(candidates) ? candidates : [primary, ...candidates].slice(0, PRIMARY_CANDIDATE_SLOTS),
      allCandidates: inList(allCandidates) ? allCandidates : [primary, ...allCandidates],
      primary,
    };
  };

  // 🟡 Needs confirmation — the engine auto-matched (autoFiled or a lone 100%), NOT
  // an ambiguous conflict (2+ competing high-confidence candidates stay 🔴).
  const autoMatched = !hasConflict && (doc.decision.autoFiled === true || (top !== undefined && top.confidence >= 1));
  if (autoMatched && top) {
    // Task 140 review pass 2: on an unconfirmed row the engine did NOT auto-file, a 100% candidate is only a suggestion.
    // The WRITTEN record (pair-preferred) is what the row is filed under, so it stays the primary; Confirm on the candidate
    // would file it beside the written one. Resolved and auto-filed rows keep the auto-matched primary.
    const writtenWins =
      !!written?.targetId &&
      doc.decision.autoFiled !== true &&
      primaryKey(written.entity, written.targetId) !== primaryKey(top.entity, top.targetId);
    if (written && writtenWins) return writtenReview(written);
    const primary: PrimaryCandidate = { ...top, recordNumber: top.recordNumber ?? denorm?.recordNumber ?? undefined };
    return { state: 'needs-confirmation', candidates, allCandidates, primary };
  }

  if (written?.targetId) return writtenReview(written);

  // 🔴 Requires review — the reviewer picks from candidates (or links another record).
  return { state: 'requires-review', candidates, allCandidates };
}

/** Section status dot (🔴/🟡/🟢) + one-line label for the single-primary model. */
export function summarizePrimaryReview(model: PrimaryReviewModel): { tone: AssociationTone; label: string } {
  switch (model.state) {
    case 'confirmed':
      return { tone: 'green', label: 'Confirmed' };
    case 'needs-confirmation':
      return { tone: 'yellow', label: 'Needs confirmation' };
    default:
      return { tone: 'red', label: 'Requires review' };
  }
}
