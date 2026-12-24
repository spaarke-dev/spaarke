/**
 * Reads the update proposal and follows the file job to its end (spaarkeai-mcp-bff-api-r3 task 044, FR-03, FR-11 d; bounded like the playbook
 * run widget's `useRunController` and the create widget's `usePrefillProgress`, CAPABILITY-INDEX row 57).
 *
 *  - One read when the card opens (`spaarke_get_record_draft`). The typed changes show at once; a proposal with no file, or whose job is
 *    already at a terminal stage, is never polled again.
 *  - Otherwise it reads again every `intervalMs` and stops at a terminal stage (`done`, `nothing_found`, `not_configured`, `failed`), after
 *    `maxAttempts` reads, or after `maxWaitMs` of wall-clock time, whichever comes first. A read that fails is one attempt; the poll goes on
 *    until the bound. A proposal that is no longer found ends the card with that one line.
 *  - The default interval is 2 s, not the POML's ~1 s: the MCP route allows 60 calls per caller per minute and the lookup searches count too
 *    (task 024 review, the same reason `usePrefillProgress` gives). 27 reads and 55 s in all, like the create widget.
 *  - Every timer is cleared on unmount and on a new draft id; a late answer for an older draft is dropped.
 * A timeout is reported as `ended: 'timed_out'` and the proposal's stage is set to `failed`, so the card treats it as terminal (typed changes
 * stay saveable; file proposals that never arrived are simply not shown).
 */
import * as React from 'react';
import type { WidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import { isReadingFile, type Proposal } from './proposal';
import { readProposal } from './proposalTools';

export const POLL_INTERVAL_MS = 2_000;
export const MAX_POLL_ATTEMPTS = 27;
export const MAX_POLL_WAIT_MS = 55_000;

export interface PollOptions {
  intervalMs?: number;
  maxAttempts?: number;
  maxWaitMs?: number;
}

/** How the file job ended without proposals, for the one line the card shows (`done` ends with proposals, so it has no line). */
export type PrefillEnd = 'nothing_found' | 'not_configured' | 'failed' | 'timed_out';

export type ProposalView =
  | { kind: 'loading' }
  | { kind: 'failed'; message: string }
  | { kind: 'ready'; proposal: Proposal; reading: boolean; ended: PrefillEnd | null };

function ready(proposal: Proposal, timedOut: boolean): ProposalView {
  if (timedOut) {
    return { kind: 'ready', proposal: { ...proposal, stage: 'failed' }, reading: false, ended: 'timed_out' };
  }
  const stage = proposal.stage;
  const ended: PrefillEnd | null =
    stage === 'nothing_found' || stage === 'not_configured' || stage === 'failed' ? stage : null;
  return { kind: 'ready', proposal, reading: isReadingFile(proposal), ended };
}

export function useProposal(draftId: string, transport: WidgetMcpTransport, options: PollOptions = {}): ProposalView {
  const { intervalMs = POLL_INTERVAL_MS, maxAttempts = MAX_POLL_ATTEMPTS, maxWaitMs = MAX_POLL_WAIT_MS } = options;
  const [view, setView] = React.useState<ProposalView>({ kind: 'loading' });
  const transportRef = React.useRef(transport);
  transportRef.current = transport;

  React.useEffect(() => {
    let stopped = false;
    let attempts = 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let deadline: ReturnType<typeof setTimeout> | undefined;
    let latest: Proposal | null = null;
    setView({ kind: 'loading' });

    const stop = () => {
      stopped = true;
      if (timer !== undefined) clearTimeout(timer);
      if (deadline !== undefined) clearTimeout(deadline);
    };

    const poll = async () => {
      attempts += 1;
      const outcome = await readProposal(transportRef.current, draftId);
      if (stopped) return;
      if (outcome.status === 'ok') {
        latest = outcome.proposal;
        setView(ready(outcome.proposal, false));
        if (!isReadingFile(outcome.proposal)) {
          stop();
          return;
        }
      } else if (outcome.kind === 'not-found') {
        stop();
        setView({ kind: 'failed', message: outcome.message });
        return;
      }
      if (attempts >= maxAttempts) {
        stop();
        if (latest) setView(ready(latest, true));
        return;
      }
      timer = setTimeout(() => void poll(), intervalMs);
    };

    const first = async () => {
      attempts = 1;
      const outcome = await readProposal(transportRef.current, draftId);
      if (stopped) return;
      if (outcome.status !== 'ok') {
        stop();
        setView({ kind: 'failed', message: outcome.message });
        return;
      }
      latest = outcome.proposal;
      setView(ready(outcome.proposal, false));
      if (!isReadingFile(outcome.proposal)) {
        stop();
        return;
      }
      // The wall-clock bound runs from the first read: a host that answers slowly must not hold the card in "reading" for long.
      deadline = setTimeout(() => {
        if (stopped) return;
        stop();
        if (latest) setView(ready(latest, true));
      }, maxWaitMs);
      timer = setTimeout(() => void poll(), intervalMs);
    };

    void first();
    return stop;
    // The options are fixed for the life of a card; a new draft id restarts the read.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [draftId]);

  return view;
}
