/**
 * WorklistClaim - the claim state of one worklist row, drawn from the route's `claim` member and shown under the row's line.
 *
 * Part of `WorklistWidget`, like `IssueLine` is part of `MatterCard`: not exported from the barrel. It sits beside the line, never
 * inside it (the line is itself one button, so a nested one would be invalid). It is driven by the item's data, not by a host seam:
 *   unclaimed and the server says the caller can claim it (`canClaim`) -> a "Claim" button; unclaimed otherwise -> "Not claimed" and no
 *   button; mine -> "Claimed by you"; other -> "Claimed by {name}" ("Claimed" when the name is masked).
 *
 * One call per click: a ref and the disabled state keep two clicks in one tick to one call. On success the row says "Claimed by you" at
 * once; after ANY answer `onDone` makes the widget read the lists again, so the server's answer replaces what the row assumed. On a
 * refusal the fixed sentence the service returns stays under the row (role="status") while the row takes the server's new state.
 *
 * Task: spaarke-intake-pipeline-r1, task 025. Fluent v9 tokens only (ADR-021). No React 18-only API (shared with PCF hosts).
 */

import * as React from 'react';
import { Button, Caption1, Spinner, makeStyles, tokens } from '@fluentui/react-components';
import type { SignalClaimResult } from '../../utils/claimSignal';
import type { WorklistItemClaim } from './types';

export interface WorklistClaimProps {
  signalId: string;
  claim: WorklistItemClaim;
  /** The service's claim, or undefined when the host has none (the Claim button is then not offered). */
  onClaim?: (signalId: string) => Promise<SignalClaimResult>;
  /** Called after the claim answered, whether it succeeded or was refused: the widget reads the lists again. */
  onDone: () => void;
}

const useStyles = makeStyles({
  row: {
    display: 'flex',
    alignItems: 'center',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalS,
    paddingLeft: tokens.spacingHorizontalS,
    paddingRight: tokens.spacingHorizontalS,
    paddingBottom: tokens.spacingVerticalXS,
  },
  state: { color: tokens.colorNeutralForeground3 },
  failed: { color: tokens.colorPaletteRedForeground1 },
});

const FAILED = 'The item could not be claimed right now. Try again.';

export const WorklistClaim: React.FC<WorklistClaimProps> = ({ signalId, claim, onClaim, onDone }) => {
  const styles = useStyles();
  const [running, setRunning] = React.useState(false);
  const [claimedNow, setClaimedNow] = React.useState(false);
  const [failure, setFailure] = React.useState<string | null>(null);
  // A ref as well as state: two clicks in one tick both see the state as not running.
  const inFlight = React.useRef(false);
  const mounted = React.useRef(true);
  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);
  // The server's answer replaces what this row assumed after a successful claim.
  React.useEffect(() => setClaimedNow(false), [claim.state]);

  const click = async () => {
    if (!onClaim || inFlight.current) return;
    inFlight.current = true;
    setRunning(true);
    setFailure(null);
    let answer: SignalClaimResult;
    try {
      answer = await onClaim(signalId);
    } catch {
      // The service never throws; a double that does is a plain failure (its text is never shown: it may name a record).
      answer = { ok: false, message: FAILED };
    }
    inFlight.current = false;
    if (!mounted.current) return;
    setRunning(false);
    if (answer.ok) {
      setClaimedNow(true);
    } else {
      setFailure(answer.message);
    }
    // After any answer the lists are read again, so the server's state replaces this row's: a refusal usually means the row was stale
    // (someone else holds it, the request moved on, or the caller's access changed). The failure sentence stays until the next try.
    onDone();
  };

  const name = claim.claimedByName?.trim();
  let body: React.ReactNode = null;
  if (claim.state === 'mine' || claimedNow) {
    body = (
      <Caption1 className={styles.state} data-testid="claim-state">
        Claimed by you
      </Caption1>
    );
  } else if (claim.state === 'other') {
    body = (
      <Caption1 className={styles.state} data-testid="claim-state">
        {name ? `Claimed by ${name}` : 'Claimed'}
      </Caption1>
    );
  } else if (claim.canClaim !== true || !onClaim) {
    // Unclaimed, but not by this caller: the server found they cannot claim it (not in the owning team, no write access, no single
    // contact), or the host has no claim. Say so; offer nothing that would only fail.
    body = (
      <Caption1 className={styles.state} data-testid="claim-state">
        Not claimed
      </Caption1>
    );
  } else {
    body = (
      <Button
        size="small"
        appearance="subtle"
        disabled={running}
        icon={running ? <Spinner size="extra-tiny" /> : undefined}
        onClick={() => void click()}
        data-testid="claim-button"
      >
        Claim
      </Button>
    );
  }

  if (!body && !failure) return null;
  return (
    <div className={styles.row} data-testid="worklist-claim">
      {body}
      {failure && (
        <Caption1 className={styles.failed} role="status" data-testid="claim-failure">
          {failure}
        </Caption1>
      )}
    </div>
  );
};

WorklistClaim.displayName = 'WorklistClaim';
