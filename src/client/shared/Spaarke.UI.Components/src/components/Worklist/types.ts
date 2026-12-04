/**
 * Worklist row contract types — the data a MatterCard renders.
 *
 * Shaped like the BUILT schema (task 007), never v4's mock types: one `WorklistItem` is one `sprk_signal` row as the
 * BFF Signal read route returns it (display columns only); one `WorklistCore` is the catalog-driven identity of the
 * item's CORE record (`sprk_corerecordtype` / `sprk_corerecordid`, D-34/D-36). The component computes neither membership
 * nor rank: it renders the order it is given (row-contract requirement 2).
 *
 * Task: spaarke-ontology-platform-r1, task 051.
 */

/** `sprk_signal.sprk_lane`: Decide (100000000) always above Do (100000001); the route maps the option value. */
export type WorklistLane = 'Decide' | 'Do';

/** Wording for a Do item past its due date. v4: tasks read "5d overdue", work assignments "3d late". */
export type PastDueWording = 'overdue' | 'late';

/**
 * `sprk_policy.sprk_worktype` (task 007): what has to be done. Decide: askOutsideCounsel, approveOrRebudget, chaseReply, and
 * reviewIntake (task 019: an intake request waiting for approval or triage, option value 100000006).
 * Do: finishOrReschedule, comingDue, chaseResponse. The route maps the option value; each item has exactly one.
 */
export type WorkType =
  | 'askOutsideCounsel'
  | 'approveOrRebudget'
  | 'chaseReply'
  | 'reviewIntake'
  | 'finishOrReschedule'
  | 'comingDue'
  | 'chaseResponse';

/** One Work Item: the display columns of one `sprk_signal` row. */
export interface WorklistItem {
  /** `sprk_signalid` — the object this line resolves to (row-contract requirement 1). */
  signalId: string;
  /** `sprk_lane`. Decide lines show age; Do lines show the due state. */
  lane: WorklistLane;
  /** `sprk_regardingrecordname` — the subject's name (the denormalized trio written by the resolver). */
  subjectName?: string | null;
  /** `sprk_name` — the Signal's stored short headline; shown only when the subject name is missing. */
  title?: string | null;
  /** The policy's `sprk_shortname` (the rule's display name). */
  ruleShortName?: string | null;
  /** `sprk_firstdetected` (ISO 8601) — the age of a Decide item. */
  raisedOn?: string | null;
  /** `sprk_duedate` (Date Only, `YYYY-MM-DD`) — the due state of a Do item. */
  dueDate?: string | null;
  /** Supplied by the route from the policy's work type; defaults to `overdue`. */
  pastDueWording?: PastDueWording | null;
  /**
   * The policy's work type (`sprk_policy.sprk_worktype`). Read only by the lane count filters (task 052), which split
   * a lane by it so the counts add up; the row itself does not render it.
   */
  workType?: WorkType | null;
  /**
   * Replaces the age / due state with this text. Set by the host (task 059) for the items of the Closed today, Suppressed
   * and Closed earlier sets, whose age or due state would be misleading ("5d overdue" on a finished item).
   */
  timingText?: string | null;
  /**
   * Set by the route (task 174) on a billing item: a Signal about an invoice or an invoice line. Such an item is decided only
   * in the Invoice Review page (D-207): activating it opens that page on `invoiceId` (focused on `lineId` when there is one)
   * and never the Decision wizard. Every other item omits it.
   */
  invoiceReview?: InvoiceReviewTarget | null;
  /**
   * Set by the route (task 025) on a Decide-lane open row whose item needs a claim before it is decided (the intake request). The row
   * shows Claim, "Claimed by you" or "Claimed by {name}" from it. Every other row omits it and renders exactly as before.
   */
  claim?: WorklistItemClaim | null;
}

/** The invoice (and optionally the line) a billing item is decided on in the Invoice Review page (D-207). */
export interface InvoiceReviewTarget {
  /** `sprk_invoice` id. */
  invoiceId: string;
  /** `sprk_billingevent` id of the line the Signal is about; absent or null for an invoice-level item. */
  lineId?: string | null;
}

/** Who holds a Decide-lane item's claim, from the caller's point of view (decided by the route against the caller, never by the client). */
export type WorklistClaimState = 'unclaimed' | 'mine' | 'other';

/**
 * Set by the route (spaarke-intake-pipeline-r1 task 025) on a Decide-lane open row whose item needs a claim; absent on every other
 * row. `claimedByName` is a display name only, and may be absent or null (masked) even when `state` is `other`.
 */
export interface WorklistItemClaim {
  state: WorklistClaimState;
  claimedByName?: string | null;
  /**
   * Meaningful only for `unclaimed`: true when the server found that the caller could claim the item now (the checks the claim itself
   * runs). The Claim button is offered only then; absent or false shows "Not claimed" with no button. The claim stays the authority.
   */
  canClaim?: boolean;
}

/** True for a billing item (D-207): it carries an invoice to open in Invoice Review. */
export function hasInvoiceReview(item: Pick<WorklistItem, 'invoiceReview'>): boolean {
  return Boolean(item.invoiceReview?.invoiceId);
}

/**
 * The core record a card groups under — matter, project, work assignment, service request or a future type.
 * Label, name and number come from the route (catalog-driven, D-36); the component has no per-type branch.
 */
export interface WorklistCore {
  /** `sprk_corerecordtype` — the catalog row's logical name (for example `sprk_matter`). */
  recordType: string;
  /** `sprk_corerecordid`. */
  recordId: string;
  /** The catalog's display name for the type (for example "Matter"). */
  typeLabel?: string | null;
  /** The record's name (the catalog's display-name field). */
  name?: string | null;
  /** The record's number (the catalog's number field). */
  number?: string | null;
}

/** Raised when a line is activated. Consumed by the decision wizard host (tasks 058 / 059). */
export interface OpenItemEvent {
  /** The Signal id of the activated line. */
  itemId: string;
  /** The card's core record; `null` for a "Not filed" card (D-35). */
  core: { recordType: string; recordId: string } | null;
  /** The ids of every item visible in the list, in the order shown — the wizard's browse set. */
  visibleList: readonly string[];
}
