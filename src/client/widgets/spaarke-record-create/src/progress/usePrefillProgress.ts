/**
 * The widget's ONE poll of the draft's pre-fill (spaarkeai-mcp-bff-api-r3 task 029, FR-04 a–c; bounded like the playbook run
 * widget's `useRunController`, CAPABILITY-INDEX row 57).
 *
 *  - Starts from the draft the widget already read. A draft with no files, or whose pre-fill is already at a terminal stage, is
 *    never polled.
 *  - Otherwise reads `spaarke_get_record_draft { draftId }` every `intervalMs` (2 s: the MCP route allows 60 calls per caller per
 *    minute and the lookup searches count too; task 024 review) and stops at a terminal stage (`done`, `nothing_found`,
 *    `not_configured`, `failed`), after `maxAttempts` reads, or after `maxWaitMs` of wall-clock time, whichever comes first (a
 *    draft can stay at `queued` if the job never writes, so the bound is the backstop). A read that fails is one attempt; the poll goes on until the bound. A draft that is no
 *    longer found ends the poll as failed.
 *  - One read may take `readTimeoutMs` (8 s). After that it counts as failed and the poll goes on, so a read the host never answers
 *    (the likely cause of #4961: no further read after a 429) cannot use up the whole wait.
 *  - The bounds (27 reads 2 s apart; 55 s in all, also when one read is slow) stay under the wizard's own 60 s pre-fill abort, so
 *    the pre-fill request it holds (`awaitAnswer`, served by `recordCreateFetch`) is always answered first.
 *  - `awaitAnswer` resolves with the values under the wizard's keys once the poll has ended (`{}` for every outcome but done). The
 *    first answer handed to the wizard turns "Filling the form" into "Done".
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import type { WidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import { TERMINAL_STAGES, parseDraft, prefillAnswer, type PrefillStage, type RecordDraft } from '../draft/draft';
import type { PrefillSource } from '../adapters/recordCreateFetch';

export const DRAFT_TOOL = 'spaarke_get_record_draft';
export const POLL_INTERVAL_MS = 2_000;
export const MAX_POLL_ATTEMPTS = 27;
/** The wall-clock bound on the whole poll (under the wizard's 60 s pre-fill abort). */
export const MAX_POLL_WAIT_MS = 55_000;

/** How long one read may take before the poll goes on without it (#4961). */
export const READ_TIMEOUT_MS = 8_000;

/** How the pre-fill ended, when it did not fill the form. */
export type PrefillEnd = 'nothing_found' | 'not_configured' | 'failed' | 'timed_out';

export type PrefillView =
  /** No files: there is nothing to read and nothing is shown. */
  | { kind: 'none' }
  /** Reading the files (`queued`, `reading`) or finding details (`extracting`). */
  | { kind: 'running'; stage: PrefillStage }
  /** Values are ready; `handed` once the wizard has taken them. */
  | { kind: 'done'; handed: boolean }
  /** Ended without values: one line says which way. */
  | { kind: 'ended'; end: PrefillEnd };

export interface PrefillProgress extends PrefillSource {
  view: PrefillView;
}

export interface PrefillProgressOptions {
  intervalMs?: number;
  maxAttempts?: number;
  maxWaitMs?: number;
  readTimeoutMs?: number;
}

interface Waiter {
  resolve: (value: Record<string, string>) => void;
}

function initialView(draft: RecordDraft): PrefillView {
  if (draft.files.length === 0) return { kind: 'none' };
  const stage = draft.preFill?.stage ?? 'queued';
  if (stage === 'done') return { kind: 'done', handed: false };
  if (TERMINAL_STAGES.has(stage)) return { kind: 'ended', end: stage as PrefillEnd };
  return { kind: 'running', stage };
}

export function usePrefillProgress(
  draft: RecordDraft,
  transport: WidgetMcpTransport,
  {
    intervalMs = POLL_INTERVAL_MS,
    maxAttempts = MAX_POLL_ATTEMPTS,
    maxWaitMs = MAX_POLL_WAIT_MS,
    readTimeoutMs = READ_TIMEOUT_MS,
  }: PrefillProgressOptions = {}
): PrefillProgress {
  const [view, setView] = useState<PrefillView>(() => initialView(draft));

  // The answer once the poll has ended (null while it runs), and the pre-fill requests waiting for it.
  const answerRef = useRef<Record<string, string> | null>(null);
  const waitersRef = useRef<Waiter[]>([]);
  const doneRef = useRef(false);

  const finish = (answer: Record<string, string>, next: PrefillView) => {
    if (answerRef.current) return;
    answerRef.current = answer;
    doneRef.current = next.kind === 'done';
    setView(next);
    const waiting = waitersRef.current;
    waitersRef.current = [];
    if (waiting.length > 0) {
      if (doneRef.current) setView({ kind: 'done', handed: true });
      waiting.forEach(w => w.resolve(answer));
    }
  };

  useEffect(() => {
    const start = initialView(draft);
    if (start.kind === 'none' || start.kind === 'ended') {
      finish({}, start);
      return undefined;
    }
    if (start.kind === 'done') {
      finish(prefillAnswer(draft.recordType, draft.preFill?.fields ?? {}), start);
      return undefined;
    }

    let stopped = false;
    let attempts = 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    let readTimer: ReturnType<typeof setTimeout> | undefined;
    // The wall-clock bound: a host that answers slowly (one read may wait up to the transport's timeout) must not hold the wizard's
    // pre-fill request past its own 60 s abort, so the poll ends at `maxWaitMs` whatever the attempt count.
    const deadline = setTimeout(() => {
      stopped = true;
      if (timer !== undefined) clearTimeout(timer);
      clearTimeout(readTimer);
      finish({}, { kind: 'ended', end: 'timed_out' });
    }, maxWaitMs);

    const poll = async () => {
      attempts += 1;
      const result = await Promise.race([
        transport.callTool(DRAFT_TOOL, { draftId: draft.draftId }),
        new Promise<null>(resolve => {
          readTimer = setTimeout(() => resolve(null), readTimeoutMs);
        }),
      ]);
      clearTimeout(readTimer);
      if (stopped) return;
      if (result?.isError && result.reasonCode === 'record.draft_not_found') {
        finish({}, { kind: 'ended', end: 'failed' });
        return;
      }
      const read = !result || result.isError ? null : parseDraft(result.structuredContent);
      const preFill = read?.preFill;
      if (preFill && preFill.stage === 'done') {
        finish(prefillAnswer(draft.recordType, preFill.fields), { kind: 'done', handed: false });
        return;
      }
      if (preFill && TERMINAL_STAGES.has(preFill.stage)) {
        finish({}, { kind: 'ended', end: preFill.stage as PrefillEnd });
        return;
      }
      if (preFill) setView({ kind: 'running', stage: preFill.stage });
      if (attempts >= maxAttempts) {
        finish({}, { kind: 'ended', end: 'timed_out' });
        return;
      }
      timer = setTimeout(() => void poll(), intervalMs);
    };

    timer = setTimeout(() => void poll(), intervalMs);
    return () => {
      stopped = true;
      if (timer !== undefined) clearTimeout(timer);
      clearTimeout(readTimer);
      clearTimeout(deadline);
    };
    // The draft is fixed for the life of this hook (the widget remounts it for a new draft).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const source = useMemo<PrefillSource>(
    () => ({
      awaitAnswer: signal =>
        new Promise<Record<string, string>>(resolve => {
          if (answerRef.current) {
            if (doneRef.current) setView({ kind: 'done', handed: true });
            resolve(answerRef.current);
            return;
          }
          const waiter: Waiter = { resolve };
          waitersRef.current.push(waiter);
          // A request the wizard gave up on (Back, or its own timeout) is not "handed": drop it from the waiting list.
          signal?.addEventListener(
            'abort',
            () => {
              waitersRef.current = waitersRef.current.filter(w => w !== waiter);
            },
            { once: true }
          );
        }),
    }),
    []
  );

  return { view, awaitAnswer: source.awaitAnswer };
}
