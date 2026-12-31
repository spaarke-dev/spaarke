/**
 * Reads the update proposal and follows the file job to its end (spaarkeai-mcp-bff-api-r3 task 044, FR-03, FR-11 d; bounded like the playbook
 * run widget's `useRunController` and the create widget's `usePrefillProgress`, CAPABILITY-INDEX row 57).
 *
 *  - One read when the card opens (`spaarke_get_record_draft`). The typed changes show at once; a proposal with no file, or whose job is
 *    already at a terminal stage, is never polled again.
 *  - Otherwise it reads again with the shared bounded poll (`shared/mcp/boundedPoll.ts`: every 2 s, 55 s in all, up to 90 s while reads get
 *    no answer, #4961) and stops at a terminal stage (`done`, `nothing_found`, `not_configured`, `failed`). A proposal that is no longer
 *    found ends the card with that one line.
 *  - Every timer is cleared on unmount and on a new draft id; a late answer for an older draft is dropped.
 * A timeout is reported as `ended: 'timed_out'` and the proposal's stage is set to `failed`, so the card treats it as terminal (typed changes
 * stay saveable; file proposals that never arrived are simply not shown).
 */
import * as React from 'react';
import { MAX_POLL_ATTEMPTS, startBoundedPoll, type PollOptions } from '../../../shared/mcp/boundedPoll';
import type { WidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import { isReadingFile, type Proposal } from './proposal';
import { readProposal } from './proposalTools';

export type { PollOptions };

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
  const [view, setView] = React.useState<ProposalView>({ kind: 'loading' });
  const transportRef = React.useRef(transport);
  transportRef.current = transport;

  React.useEffect(() => {
    let stopped = false;
    let stopPoll: (() => void) | undefined;
    setView({ kind: 'loading' });

    const first = async () => {
      const opening = await readProposal(transportRef.current, draftId);
      if (stopped) return;
      if (opening.status !== 'ok') {
        setView({ kind: 'failed', message: opening.message });
        return;
      }
      let latest = opening.proposal;
      setView(ready(latest, false));
      if (!isReadingFile(latest)) return;
      stopPoll = startBoundedPoll(
        {
          read: async () => {
            const outcome = await readProposal(transportRef.current, draftId);
            return outcome.status === 'ok' || outcome.kind === 'not-found' ? outcome : null;
          },
          onAnswer: outcome => {
            if (outcome.status !== 'ok') {
              setView({ kind: 'failed', message: outcome.message });
              return true;
            }
            latest = outcome.proposal;
            setView(ready(latest, false));
            return !isReadingFile(latest);
          },
          onTimeout: () => setView(ready(latest, true)),
        },
        // The opening read counts as the first attempt.
        { ...options, maxAttempts: (options.maxAttempts ?? MAX_POLL_ATTEMPTS) - 1 }
      );
    };

    void first();
    return () => {
      stopped = true;
      stopPoll?.();
    };
    // The options are fixed for the life of a card; a new draft id restarts the read.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [draftId]);

  return view;
}
