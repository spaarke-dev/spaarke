/**
 * useFocusAfterBusy - keeps a keyboard user's place in a FormModal / ConfirmModal across a busy submit (ISS-058, ebilling-r1).
 *
 * `busy` disables the button the user just pressed. A real browser then moves focus to <body> (a disabled button cannot
 * hold focus), and nothing brings it back when the host clears `busy` and keeps the modal open (a refusal, a 503, a
 * "saved in part" error): a keyboard or screen-reader user is left outside the form. Found while checking ISS-036 in a
 * browser (2026-11-28); the same class as ISS-055 (SprkModal browse buttons).
 *
 * When `busy` goes from true to false while the modal is open, focus goes back to the primary button, or to the secondary
 * one when the primary is disabled (validation), through the shared `scheduleFocusReturn` (deferred, verified, bounded).
 * Only when focus was lost (body, nothing, or a removed node): anywhere else the user or the host put it is left alone.
 * A modal the host closes in the same update (`open` false) is skipped; SprkModal returns focus to its opener then.
 */
import * as React from 'react';
import { scheduleFocusReturn } from '../../../utils/focusReturn';

export function useFocusAfterBusy(
  open: boolean,
  busy: boolean | undefined,
  primaryRef: React.RefObject<HTMLButtonElement | null>,
  secondaryRef: React.RefObject<HTMLButtonElement | null>
): void {
  const wasBusyRef = React.useRef(false);

  React.useEffect(() => {
    const wasBusy = wasBusyRef.current;
    wasBusyRef.current = busy === true;
    if (!wasBusy || busy === true || !open) return undefined;
    const doc = primaryRef.current?.ownerDocument ?? secondaryRef.current?.ownerDocument;
    if (!doc) return undefined;
    return scheduleFocusReturn({
      doc,
      target: () => primaryRef.current,
      fallback: () => secondaryRef.current,
      // Review round 1: a document without focus (the user moved to another frame, e.g. the Console modal around an embedded
      // page, while the submit ran) is left alone: its body is "active" there, but taking focus back would steal it from the
      // user. Disabling a focused button does not take focus out of its document, so the case this hook exists for still runs.
      // A close or a new busy cancels the pending return through this effect's cleanup (`open` and `busy` are deps).
      isKept: active =>
        !doc.hasFocus() || (!!active && active !== doc.body && active !== doc.documentElement && active.isConnected),
    });
  }, [busy, open, primaryRef, secondaryRef]);
}
