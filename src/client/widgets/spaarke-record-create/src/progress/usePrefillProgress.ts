/**
 * The widget's ONE poll of the draft's pre-fill (spaarkeai-mcp-bff-api-r3 task 029, FR-04 a–c; bounded like the playbook run
 * widget's `useRunController`, CAPABILITY-INDEX row 57).
 *
 *  - Starts from the draft the widget already read. A draft with no files, or whose pre-fill is already at a terminal stage, is
 *    never polled.
 *  - Otherwise reads `spaarke_get_record_draft { draftId }` with the shared bounded poll (`shared/mcp/boundedPoll.ts`: every 2 s, 55 s in all,
 *    up to 90 s while reads get no answer, #4961) and stops at a terminal stage (`done`, `nothing_found`, `not_configured`, `failed`). A draft
 *    can stay at `queued` if the job never writes, so the bound is the backstop. A draft that is no longer found ends the poll as failed.
 *  - The bound stays under the wizard's own pre-fill abort for files the host holds (95 s, `useAiPrefill`), so the pre-fill request it holds
 *    (`awaitAnswer`, served by `recordCreateFetch`) is always answered first.
 *  - `awaitAnswer` resolves with the values under the wizard's keys once the poll has ended (`{}` for every outcome but done). The
 *    first answer handed to the wizard turns "Filling the form" into "Done".
 */
import { useEffect, useMemo, useRef, useState } from 'react';
import { startBoundedPoll, type PollOptions } from '../../../shared/mcp/boundedPoll';
import type { WidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import { TERMINAL_STAGES, parseDraft, prefillAnswer, type PrefillStage, type RecordDraft } from '../draft/draft';
import type { PrefillSource } from '../adapters/recordCreateFetch';

export const DRAFT_TOOL = 'spaarke_get_record_draft';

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

/** One answered read: the pre-fill's state, or the draft is gone. */
type PrefillRead = NonNullable<RecordDraft['preFill']> | 'gone';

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
  options: PollOptions = {}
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

    return startBoundedPoll<PrefillRead>(
      {
        read: async () => {
          const result = await transport.callTool(DRAFT_TOOL, { draftId: draft.draftId });
          if (result.isError) return result.reasonCode === 'record.draft_not_found' ? 'gone' : null;
          return parseDraft(result.structuredContent)?.preFill ?? null;
        },
        onAnswer: read => {
          if (read === 'gone') finish({}, { kind: 'ended', end: 'failed' });
          else if (read.stage === 'done')
            finish(prefillAnswer(draft.recordType, read.fields), { kind: 'done', handed: false });
          else if (TERMINAL_STAGES.has(read.stage)) finish({}, { kind: 'ended', end: read.stage as PrefillEnd });
          else {
            setView({ kind: 'running', stage: read.stage });
            return false;
          }
          return true;
        },
        onTimeout: () => finish({}, { kind: 'ended', end: 'timed_out' }),
      },
      options
    );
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
