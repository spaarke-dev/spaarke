/**
 * decisionWizardTypes — the contract the decision wizard is built against.
 *
 * Three sources, each named so a reader knows which one wins when they disagree:
 *  1. The BFF routes that exist today (the code is the contract): the plan route `GET /api/v1/signals/{id}/decision-plan`
 *     (task 036, `DecisionPlanEndpoints.cs`), the suppression route `GET /api/v1/signals/{id}/suppression` (task 034) and
 *     the commit route `POST /api/v1/signals/{id}/decision` (task 043, `DecisionCommitEndpoints.cs`). Their types below
 *     (`DecisionPlan`, `SuppressionStatus`, `DecisionReview`, `DecisionCommitResult`, `DecisionCommitFailure`) mirror the C#
 *     records field for field.
 *  2. The item the wizard shows (`DecisionWizardItem`): the Signal's display columns, its evidence lines and, for a decided
 *     item, the Decision Record. No BFF route returns this yet (the Signal read route is task 038, the record read is task 045),
 *     so the HOST supplies it through `loadItem`; the wizard is built and tested against fixtures of exactly this shape.
 *  3. The lookup search the host provides for Lookup / Person parameters (`DecisionLookupSearch`).
 *
 * Context-agnostic (ADR-012): no Dataverse, PCF or Xrm dependency. Task: spaarke-ontology-platform-r1, task 058.
 */

import type { ILookupItem } from '../../types/LookupTypes';
import type { SignalClaimResult } from '../../utils/claimSignal';
import type { DecisionOutcome, EvidenceTier, RecordClass, ResolutionType } from '../ConsoleKit';
import type { WorklistCore, WorklistItem } from '../Worklist/types';

// ---------------------------------------------------------------------------
// The plan (task 036) - mirrors DecisionPlanResponse
// ---------------------------------------------------------------------------

export type DecisionLaneName = 'Decide' | 'Do';

/** The class a Decision Record takes (the catalog's, never the user's). A dismissal is not an action's class. */
export type CatalogRecordClass = 'Routine' | 'Judgement';

/** `DecisionParameterKind` of the catalog, serialised by name. */
export type DecisionParameterKind = 'Text' | 'TextArea' | 'Choice' | 'Money' | 'Date' | 'Person' | 'Lookup' | 'Boolean';

export interface DecisionOption {
  value: string;
  label: string;
}

export interface DecisionParameter {
  code: string;
  label: string;
  kind: DecisionParameterKind;
  required: boolean;
  hint?: string | null;
  lookupEntity?: string | null;
  options?: DecisionOption[] | null;
  optionsSource?: string | null;
  /** Task 167 (D-193): the server's starting value (a Choice's option value), shown as a prefilled default and never a choice. Task 168
   * (D-194): a Boolean's fixed default ("true": Assign Task's Send email notification starts ticked). Task 192 (D-224): a Text or
   * TextArea's starting value (the budget inquiry's standard Subject and Message); it takes the place of the client's generic template. */
  defaultValue?: string | null;
  /** Task 167 (D-193): the code of a Date parameter of the same step this one must not be earlier than (End date after Start date). */
  notBefore?: string | null;
  /** Task 167 (D-193, review F4-4): for a Text, the most characters the target column holds; the step flags a longer value before Record decision. */
  maxLength?: number | null;
}

/** One catalog action (or Next-step creator) as the plan route returns it. */
export interface DecisionAction {
  code: string;
  label: string;
  workType?: string | null;
  recordClass: CatalogRecordClass;
  /** True for the first plan action only. */
  isRecommended: boolean;
  parameters: DecisionParameter[];
  /** "What it does", one line each - taken from the catalog, never composed here. */
  effectLines: string[];
  /** Codes that cannot be combined with this action (mutual). */
  excludes: string[];
  /**
   * Task 160 (D-179): `'email'` renders the step's `to`, `subject` and `body` in the shared EmailComposer, compose-only (the commit
   * route sends at Record decision). Absent or null: one field per parameter.
   */
  composer?: 'email' | null;
  /** Task 160 (D-179): the recipients To starts with (the outside firm's contact, read as the caller). Absent or null: To starts empty. */
  prefillTo?: DecisionRecipient[] | null;
  /**
   * Issue #3549 (DI-194): the Addressee firm (`outsideFirm`) starts with this firm: the one whose contact supplied `prefillTo`. A starting
   * value, not a choice (the user can clear or change it, and it does not make the draft dirty). Absent or null: the field starts empty.
   */
  prefillFirm?: DecisionLookupPrefill | null;
}

/** A lookup value the plan pre-fills (issue #3549): the record's id and its display name. */
export interface DecisionLookupPrefill {
  id: string;
  name: string;
}

/** A recipient the plan pre-fills To with (task 160): a contact the caller can read, with an email address. */
export interface DecisionRecipient {
  contactId: string;
  name?: string | null;
  email: string;
}

export interface DismissalReason {
  code: string;
  label: string;
  countsTowardSuppression: boolean;
  requiresDetail: boolean;
}

export interface RuleClauseDescription {
  clauseId: string;
  kind: string;
  text: string;
  formal: string;
}

export interface DecisionPlan {
  signalId: string;
  lane: DecisionLaneName;
  policyVersionId: string;
  /** In plan order; the first is the recommendation. */
  actions: DecisionAction[];
  nextSteps: DecisionAction[];
  dismissalReasons: DismissalReason[];
  /** The rule body in words ("How this was determined"); null when the body could not be described. */
  ruleDescription?: { clauses: RuleClauseDescription[] } | null;
  /**
   * Task 191 fix round 1 (criterion 134): the caller's unfinished review of this item (an attempt that failed after writes
   * landed). The wizard resumes it: the review is posted again unchanged with `retry`, never as a new review id.
   */
  unfinished?: DecisionUnfinishedReview | null;
  /**
   * Task 025: what must be true before this item's actions can be taken, as the server describes it. A CLOSED set of kinds (only
   * `claim` today): the wizard reads `claim` and ignores any other kind as if it were absent. Absent: nothing is required, as before.
   */
  prerequisites?: DecisionPrerequisite[];
  /**
   * Intake pipeline task 015b (FR-09f): the edits the run left for the attorney to make by hand, shown on the first step before any
   * action. Read-only information the server attaches to an intake approval item; absent for every other plan and when nothing was left
   * by hand, in which case nothing shows. Codes and ids only: the wizard maps the code to its own short label.
   */
  refusedEdits?: DecisionRefusedEdits | null;
  /**
   * #4478: one fixed line from the server, shown where `refusedEdits` would be, when this caller is not given them. It says nothing about
   * whether there are any. Absent for a caller who is given them, and for an item that can have none.
   */
  refusedEditsNote?: string | null;
}

/**
 * The edits an intake run left for the attorney to make by hand (task 015b). `count` is exact; `shown` is how many `edits` lists (the run
 * caps its list), so `shown` can be smaller than `count`.
 */
export interface DecisionRefusedEdits {
  count: number;
  shown: number;
  edits: DecisionRefusedEdit[];
}

/**
 * One edit left by hand: its index in the plan, the closed reason code, and the topic id (absent when the edit named none). `subject` is
 * the 0-based subject document the edit is in, present only when the run reviewed several (task 021c-3); the wizard then names the
 * document ("Document 1", "Document 2", ...).
 */
export interface DecisionRefusedEdit {
  index: number;
  code: string;
  topicId?: string | null;
  subject?: number | null;
}

/**
 * One prerequisite of a decision plan (task 025). `claim`: the item must be claimed by the caller before it is decided; `satisfied` is
 * true when the caller holds the claim. `claimedByOther` is true when someone else holds it; `claimedByName` is then their display name
 * only (never an id or an address), absent or null when masked.
 */
export interface DecisionPrerequisite {
  kind: string;
  satisfied: boolean;
  claimedByName?: string | null;
  claimedByOther?: boolean;
  /**
   * True when the item is unclaimed and the server found that the caller could claim it now (the checks the claim itself runs). The
   * wizard offers Claim only then; absent or false (an older server, or a caller who cannot claim) offers none.
   */
  canClaim?: boolean;
}

/** Task 191 fix round 1: an unfinished review as the plan read returns it. */
export interface DecisionUnfinishedReview {
  reviewId: string;
  /** Task 191 fix round 2: the item the review was posted to; it is finished there, also when opened from an "also resolve" item. */
  signalId: string;
  /** The review exactly as it was posted (no `retry`, no `sendChoice`). */
  review: DecisionReview;
  /** Its stored failure (replayed): the steps, what landed, whether it can resume and whether a send choice is needed. */
  failure: DecisionCommitFailure;
}

/** Task 034: the (policy, core record) dismissal count the dismissal step shows. */
export interface SuppressionStatus {
  signalId: string;
  /** Dismissals that count toward the threshold, in the trailing window. */
  dismissalCount: number;
  dismissalsRecorded: number;
  threshold: number;
  windowDays: number;
  suppressedUntil?: string | null;
  /** False when the policy's dismissals never count. */
  countsTowardSuppression: boolean;
}

// ---------------------------------------------------------------------------
// The review and the commit result (task 043) - mirrors DecisionReview / DecisionCommitResult
// ---------------------------------------------------------------------------

/** A value the commit route accepts: a single scalar (strings, numbers, booleans). */
export type DecisionValue = string | number | boolean;

export interface DecisionReviewAction {
  code: string;
  taken: boolean;
  values?: Record<string, DecisionValue>;
}

export interface DecisionReviewNextStep {
  code: string;
  values?: Record<string, DecisionValue>;
}

export interface DecisionReviewDismissal {
  code: string;
  detail?: string;
}

/** The ONE body the wizard posts, with a client-generated review id. */
export interface DecisionReview {
  reviewId: string;
  /** True only when the Confirm step ran (D-52). */
  confirmed: boolean;
  alsoResolve?: string[];
  /** Every action the plan offered, each exactly once, taken or skipped. */
  actions: DecisionReviewAction[];
  nextSteps?: DecisionReviewNextStep[];
  dismissal?: DecisionReviewDismissal;
  because?: string;
  /** Resume a review whose first attempt failed before its record. */
  retry?: boolean;
  /**
   * Task 191 (D-223): the person's answer when the earlier attempt's inquiry email MAY have been sent (`sendChoiceRequired`):
   * send it again, or record the decision without sending. Sent only with `retry` on that review; not part of its content.
   */
  sendChoice?: DecisionSendChoice;
}

/** Task 191 (D-223): the two answers the item offers for an inquiry email that may have been sent. */
export type DecisionSendChoice = 'send-again' | 'record-without-sending';

/** A record a step wrote. Both members are absent (`{}`) when the server does not name the record to this caller (#4478). */
export interface DecisionCommitRef {
  entity?: string;
  id?: string;
}

export interface DecisionCommitStep {
  key: string;
  code: string;
  phase: number;
  /** `Done`, `Refused` or `Failed`; `NotSentByChoice` for an inquiry recorded without sending (task 191). */
  status: string;
  written: DecisionCommitRef[];
  possiblyWritten: DecisionCommitRef[];
  reasonCode?: string | null;
  detail?: string | null;
}

export interface DecisionCommitSignal {
  signalId: string;
  /** `Acted`, `Dismissed`, `InquirySent` (left open, Acknowledged, linked to the record) or `Unchanged`. */
  state: string;
  warning?: string | null;
}

/** The 200 body: the record was written and the Signals closed (or warnings say which could not be). */
export interface DecisionCommitResult {
  reviewId: string;
  decisionRecordId?: string | null;
  recordClass?: string | null;
  gateTier?: string | null;
  steps: DecisionCommitStep[];
  followOns: DecisionCommitRef[];
  signals: DecisionCommitSignal[];
  warnings: string[];
  replayed: boolean;
}

/**
 * What a non-200 answer carries (the ProblemDetails extensions of `DecisionCommitEndpoints.Problem`). A `Failed` outcome
 * (HTTP 500) is the D-17 case: no record was written and `landed` lists the writes that did.
 */
export interface DecisionCommitFailure {
  httpStatus: number;
  title: string;
  detail: string;
  reasonCode?: string | null;
  correlationId?: string | null;
  actionCode?: string | null;
  /** The D-17 step that failed (2, 3, 4 or 5); present only for a `Failed` outcome. */
  failedStep?: number | null;
  landed: DecisionCommitRef[];
  possiblyLanded: DecisionCommitRef[];
  steps: DecisionCommitStep[];
  /** A step-5 failure that did not get a clear answer: the record may exist. */
  recordMayExist: boolean;
  /** A message went out and the record was not written. */
  sentButNotRecorded: boolean;
  /** A failed first attempt that `retry: true` may resume. */
  resumable: boolean;
  /**
   * Task 191 (D-223): the inquiry email may have been sent, so the attempt resumes only with the person's `sendChoice`; a retry
   * without one is answered with this failure again and does nothing.
   */
  sendChoiceRequired?: boolean;
  replayed: boolean;
}

/** Thrown by `DecisionWizardService.commit` for every non-200 answer and for a request that could not be made. */
export class DecisionCommitError extends Error {
  readonly failure: DecisionCommitFailure;

  constructor(failure: DecisionCommitFailure) {
    super(failure.detail);
    this.name = 'DecisionCommitError';
    this.failure = failure;
  }
}

/** The three BFF calls the wizard makes. The wizard writes nothing itself: `commit` is the only write. */
export interface DecisionWizardService {
  getPlan(signalId: string): Promise<DecisionPlan>;
  getSuppression(signalId: string): Promise<SuppressionStatus>;
  /** Resolves with the 200 body; rejects with `DecisionCommitError` for anything else. */
  commit(signalId: string, review: DecisionReview): Promise<DecisionCommitResult>;
  /**
   * Claims the item for the caller (`POST /api/v1/signals/{signalId}/claim`, task 025). Never throws: `{ ok: false, message }` carries a
   * fixed sentence to show. Optional so a host without one shows the claim prompt with no Claim button (the item stays blocked).
   */
  claim?(signalId: string): Promise<SignalClaimResult>;
}

// ---------------------------------------------------------------------------
// The item (supplied by the host; the Signal read route is task 038, the record read task 045)
// ---------------------------------------------------------------------------

/** One `sprk_evidencerefs` entry as FR-48 writes it: the witness, the clause it tested (or none) and where it came from. */
export interface DecisionEvidenceRef {
  kind: string;
  ref: string;
  tier: EvidenceTier;
  /** Null when the fact is missing: it renders as Missing, never as zero (H-5). */
  text: string | null;
  /** What is missing, shown when `text` is null. */
  subject?: string;
  source?: string;
  asOf?: string;
  clause?: string;
  /**
   * True when the Signal read route withheld this line's text and source because its witness is on a record the reader may
   * not see (task 038, read-time witness rule). The line then reads "Details withheld (restricted record)", not "No value recorded".
   */
  withheld?: boolean;
}

/** One offered action as the Decision Record's `sprk_steps` holds it: taken or skipped, with the values actually sent. */
export interface DecidedStep {
  code: string;
  taken: boolean;
  values?: Record<string, unknown> | null;
  status?: string | null;
}

/** A row a Next step created, listed on the record (`sprk_followons`). */
export interface DecidedFollowOn {
  code: string;
  entity?: string | null;
  id?: string | null;
}

/** How a closed item ended, and (when a person decided it) the Decision Record's content. */
export interface DecisionResolution {
  resolutionType: ResolutionType;
  recordClass?: RecordClass | null;
  /** The record's autonumber, for example `DR-00042`. */
  recordNumber?: string | null;
  decidedByName?: string | null;
  decidedOn?: string | null;
  /** The dismissal reason as stored ("code - detail" rendered by the host). */
  reason?: string | null;
  /** The record that superseded this item. */
  supersededBy?: string | null;
  /** Stored outcome of the record; only Routine vs not matters to the display (R-4). */
  outcome?: DecisionOutcome | null;
  /** Every action the rule offered, in order, with taken / skipped and the values sent. */
  steps?: DecidedStep[];
  followOns?: DecidedFollowOn[];
  /**
   * True when a record was written but the item stays open (an inquiry was sent: Acknowledged and linked to the record). Set
   * only for an item recorded in this session; the status bar then says "Inquiry sent, still open".
   */
  leftOpen?: boolean;
  /**
   * What the status bar says after the state when `leftOpen` is set. Defaults to "Inquiry sent, still open"; the worklist's
   * Suppressed disclosure (task 059) sets "Not raised again until <date>".
   */
  note?: string | null;
  /** The evidence as it stood when the record was written. Shown INSTEAD of `evidence` for a decided item. */
  factSnapshot?: DecisionEvidenceRef[];
}

export interface DecisionWizardItem {
  /** The Signal's display columns (the same shape the worklist row renders). `row.signalId` is the item id. */
  row: WorklistItem;
  /** The CORE record (matter, project ...) the item groups under; null for a Not filed item (D-35). */
  core: WorklistCore | null;
  /** The rule's literal sentence (`sprk_sentence`). Witness values are NOT in it; they are evidence lines. */
  sentence: string | null;
  evidence: DecisionEvidenceRef[];
  /** Other OPEN items on the same core record in the SAME lane. Empty for a Not filed item. */
  otherOpenItems: WorklistItem[];
  /** Present when the item is already closed; absent while it is open. */
  resolution?: DecisionResolution | null;
  /**
   * Optional seam: the host's `evidence` holds only the first lines of what the item stores (the MCP plan tool bounds a row for its
   * result size). Present: What was found says "Showing N of M" under the lines instead of passing them off as all of them. Absent
   * (the Console, which holds every line): nothing is said, as before.
   */
  evidenceTruncation?: DecisionEvidenceTruncation;
}

/** How much of an item's evidence the host could bring. */
export interface DecisionEvidenceTruncation {
  /** How many lines the item stores. Absent or not above what is shown: the note says some are not shown, without a count. */
  total?: number;
  /** Where the rest can be read (the host opens the Console). Absent: the note has no link. */
  openAll?: () => void;
}

// ---------------------------------------------------------------------------
// Lookups (provided by the host)
// ---------------------------------------------------------------------------

export interface DecisionLookupRequest {
  /** `Person` is a contact pick; `Lookup` names a table in `entity`. */
  kind: 'Person' | 'Lookup';
  /** The catalog's `lookupEntity` for a Lookup parameter. */
  entity?: string | null;
  /** The parameter's code (for example `budget`), so a host may scope its search. */
  parameterCode: string;
  /** What the user typed. An empty query asks for the candidates themselves (the item's own budgets, firms). */
  query: string;
  /** The item's core record, for scoping (the matter's budgets). Null for a Not filed item. */
  core: { recordType: string; recordId: string } | null;
  /**
   * The Signal the wizard is deciding. Optional seam: a host whose search is scoped by the Work Item rather than by the core record
   * (the MCP widget's `spaarke_search_decision_lookup` takes a signal id) reads it; the Console's search ignores it.
   */
  signalId?: string;
}

export type DecisionLookupSearch = ((request: DecisionLookupRequest) => Promise<ILookupItem[]>) & {
  /**
   * Optional seam: the fewest characters worth searching. Below it the field asks nothing and says "Type at least N letters" instead of
   * "No results found". Absent: any text is searched, as before (the Console).
   */
  minChars?: number;
  /**
   * Optional seam: what the field says when this search REJECTS (throttled, offline), instead of "No results found". Absent: a failed
   * search reads as no results, as before (the Console).
   */
  failureText?: string;
};

/**
 * What the host needs to open the platform's side-pane lookup for one Person / Lookup field (D-182). The host builds the row
 * filter from this (a budget: active, on the item's own record), exactly as its inline search scopes today; the wizard never
 * names a filter.
 */
export interface DecisionOpenLookupRequest {
  kind: 'Person' | 'Lookup';
  /** The table to pick from: `contact` for a Person, the catalog's `lookupEntity` for a Lookup. */
  entity: string;
  /** The parameter's code (for example `budget`), so a host may scope the pane. */
  parameterCode: string;
  /** The item's core record, for scoping (the matter's budgets). Null for a Not filed item. */
  core: { recordType: string; recordId: string } | null;
}

/**
 * The host's side-pane lookup (`INavigationService.openLookup`, single select). Resolves to the picked record, or null when the
 * user cancelled or the host could not open the pane. The shared library has no Xrm (ADR-012), so only the host calls it.
 */
export type DecisionOpenLookup = ((
  request: DecisionOpenLookupRequest
) => Promise<{ id: string; name: string; email?: string | null } | null>) & {
  /**
   * The tables this host's pane can open (K2). The wizard uses the pane only for these and keeps the inline field for the rest,
   * so a table the host cannot open is never a dead field. Absent: the pane is used for every table (the host handles all).
   */
  supportedEntities?: readonly string[];
};

/** The host's "open this record in a modal above the wizard" (`INavigationService.openRecordModal`). */
export type DecisionOpenRecord = (entityName: string, entityId: string) => Promise<void> | void;

/** The host's loader for one item. Rejects when the item cannot be read. */
export type DecisionItemLoader = (signalId: string) => Promise<DecisionWizardItem>;
