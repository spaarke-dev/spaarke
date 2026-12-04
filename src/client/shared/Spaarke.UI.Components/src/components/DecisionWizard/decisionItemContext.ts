/**
 * decisionItemContext - what every step of ONE open item reads. The wizard's step configs are captured by the shell when a
 * dynamic step is added (a Next step, a step that comes back after an exclusion lifts), so a step's content must never close
 * over the draft: it reads the draft from this context, which always holds the latest. Step contents are components with static
 * props (a code), and `canAdvance` predicates read through refs for the same reason.
 *
 * Task: spaarke-ontology-platform-r1, task 058.
 */

import * as React from 'react';
import type { ILookupItem } from '../../types/LookupTypes';
import type { ItemDraft } from './decisionDraft';
import type {
  DecisionCommitFailure,
  DecisionCommitResult,
  DecisionLookupRequest,
  DecisionOpenLookupRequest,
  DecisionOpenRecord,
  DecisionPlan,
  DecisionResolution,
  DecisionWizardItem,
  SuppressionStatus,
} from './decisionWizardTypes';

export type DecisionLookup = ((request: Omit<DecisionLookupRequest, 'core'>) => Promise<ILookupItem[]>) & {
  /** The host's `minChars` (optional seam), carried through the item-scoped wrapper. */
  minChars?: number;
  /** The host's `failureText` (optional seam), carried through the item-scoped wrapper. */
  failureText?: string;
};

/** The side-pane lookup as a step sees it: the item's core record is already filled in. */
export type DecisionOpenLookupForItem = ((
  request: Omit<DecisionOpenLookupRequest, 'core'>
) => Promise<{ id: string; name: string; email?: string | null } | null>) & {
  /** The host's `supportedEntities` (K2), carried through the item-scoped wrapper. */
  supportedEntities?: readonly string[];
};

export interface DecisionItemContextValue {
  item: DecisionWizardItem;
  plan: DecisionPlan;
  /** Null while it loads or when it could not be read (`suppressionFailed`). Never read for a closed item. */
  suppression: SuppressionStatus | null;
  suppressionFailed: boolean;
  draft: ItemDraft;
  update: (change: (draft: ItemDraft) => ItemDraft) => void;
  /** Present when the item is closed (opened closed, or just recorded): every step then shows what was sent, read-only. */
  resolution: DecisionResolution | null;
  /** True for the item just recorded in this session (the status bar leads with "Recorded"). */
  justRecorded: boolean;
  /** The last failed attempt to record this item, if any. */
  failure: DecisionCommitFailure | null;
  /** A failed attempt pins the review: its fields and choices are read-only until the attempt is repeated. */
  locked: boolean;
  /** Task 191 fix round 1: the failure that pinned the review (what the locked note says depends on it); null when not locked. */
  lockedBy: DecisionCommitFailure | null;
  /** Items known to be closed (recorded here, resolved by Also resolve, or opened closed). */
  closedIds: ReadonlySet<string>;
  /** The route's 200 answer for the item just recorded (warnings, per-item states); null otherwise. */
  recordResult: DecisionCommitResult | null;
  /** Absent when the host cannot search; a Lookup / Person field then says so. */
  lookup: DecisionLookup | null;
  /** The host's side-pane lookup (D-182). Absent: Person / Lookup fields keep the inline type-ahead over `lookup`. */
  openLookup: DecisionOpenLookupForItem | null;
  /** The host's open-record-in-a-modal (D-182). Absent: the subject in What was found is plain text. */
  openRecord: DecisionOpenRecord | null;
  /** Other open items remaining after this one (for the status bar). */
  openItemsLeft: number | null;
  /** "Now" for ages and due states; injectable for tests. */
  today: Date;
  /** Optional seam (FR-15): Confirm shows an optional "because" box and the review carries it. Absent or false: no box, as before. */
  collectBecause?: boolean;
  /** Optional seam: an evidence line that names a record (`ref` = `{table}:{guid}`) gets "Open in Spaarke" through `openRecord`. Absent or false: none, as before. */
  evidenceLinks?: boolean;
  /**
   * The item's claim prerequisite, read from the plan (task 025). Absent or null when the plan has none, and for an item that is
   * already closed: no UI and no block, as before.
   */
  claim?: DecisionClaimState | null;
}

/**
 * The claim prerequisite of the open item (task 025), with what the wizard knows of it. It blocks the What was found step's Next until
 * `satisfied` (UX only: the commit route refuses an unclaimed item too).
 */
export interface DecisionClaimState {
  /** True when the caller holds the claim (read from the plan); the item's action steps can then be reached. */
  satisfied: boolean;
  /** Who else holds it (a display name), when the server names them. Null when nobody does or the name is masked. */
  claimedByName: string | null;
  /** True when someone else holds it, named or not (a masked holder shows "Claimed", never the Claim button). */
  claimedByOther: boolean;
  /** True when the host's service can claim AND the plan says this caller could claim it: the Claim button is offered (only while nobody holds it). */
  canClaim: boolean;
  /** True when the plan says this caller could claim the item, whether or not this host has a claim route (then the prompt points to Spaarke). */
  callerCanClaim: boolean;
  /** True while the claim call is in flight (the button is disabled). */
  running: boolean;
  /** The fixed sentence of the last refused claim; null otherwise. */
  failure: string | null;
  run: () => void;
}

export const DecisionItemContext = React.createContext<DecisionItemContextValue | null>(null);

export function useDecisionItem(): DecisionItemContextValue {
  const value = React.useContext(DecisionItemContext);
  if (!value) throw new Error('useDecisionItem must be used inside the decision wizard');
  return value;
}
