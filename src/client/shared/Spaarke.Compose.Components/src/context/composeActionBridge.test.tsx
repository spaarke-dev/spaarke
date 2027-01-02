/**
 * composeActionBridge.test.tsx — FR-13 (task 046) cross-pane dispatch bridge.
 *
 * Covers the AC1 hand-off contract at the bridge layer: the Assistant registers
 * its serial dispatcher; the workspace section forwards `enqueue`; a DIRECT call
 * (not a PaneEventBus event) reaches the registered dispatcher. Negative cases:
 * null outside a provider, reject-before-register, and clear-on-unregister.
 */

import * as React from 'react';
import { renderHook, act, waitFor } from '@testing-library/react';
import type { ComposeActionEnqueue } from '../widgets/ComposeAiToolbar';
import {
  ComposeActionBridgeProvider,
  useComposeActionBridge,
  useRegisterComposeActionDispatcher,
  useRegisterComposeSaveHandler,
  useComposeSave,
  useRegisterComposeSaveCompletedHandler,
  useComposeSaveCompleted,
  useRegisterComposeActiveDocumentHandler,
  useWithdrawComposeActiveDocument,
} from './composeActionBridge';

const wrapper = ({ children }: { children?: React.ReactNode }): React.JSX.Element => (
  <ComposeActionBridgeProvider>{children}</ComposeActionBridgeProvider>
);

describe('composeActionBridge', () => {
  it('returns null when rendered outside a provider (standalone fallback)', () => {
    const { result } = renderHook(() => useComposeActionBridge());
    expect(result.current).toBeNull();
  });

  it('starts with no dispatcher; enqueue rejects until one registers', async () => {
    const { result } = renderHook(() => useComposeActionBridge(), { wrapper });
    expect(result.current).not.toBeNull();
    expect(result.current!.hasDispatcher).toBe(false);
    await expect(result.current!.enqueue({ id: 'x', bindingId: 'b' })).rejects.toThrow(/no host dispatcher/i);
  });

  it('registering a dispatcher flips hasDispatcher and delegates enqueue DIRECTLY', async () => {
    const dispatcher: ComposeActionEnqueue = jest.fn().mockResolvedValue({ streamId: 's1', status: 'complete' });

    const { result } = renderHook(
      () => {
        const bridge = useComposeActionBridge();
        useRegisterComposeActionDispatcher(dispatcher);
        return bridge;
      },
      { wrapper }
    );

    await waitFor(() => expect(result.current!.hasDispatcher).toBe(true));

    const request = {
      id: 'compose-draft-alternative#1',
      bindingId: 'binding-1',
      args: { slots: { selectionText: 'x' } },
    };
    const res = await result.current!.enqueue(request);

    expect(dispatcher).toHaveBeenCalledTimes(1);
    expect(dispatcher).toHaveBeenCalledWith(request);
    expect(res).toEqual({ streamId: 's1', status: 'complete' });
  });

  it('the enqueue reference is STABLE across dispatcher re-registration (no toolbar churn)', async () => {
    let currentDispatcher: ComposeActionEnqueue = jest.fn().mockResolvedValue({ streamId: 'a', status: 'complete' });

    const { result, rerender } = renderHook(
      ({ d }: { d: ComposeActionEnqueue }) => {
        const bridge = useComposeActionBridge();
        useRegisterComposeActionDispatcher(d);
        return bridge;
      },
      { wrapper, initialProps: { d: currentDispatcher } }
    );

    await waitFor(() => expect(result.current!.hasDispatcher).toBe(true));
    const enqueueRef1 = result.current!.enqueue;

    // Swap the host dispatcher (e.g. after a session change re-binds it).
    const nextDispatcher: ComposeActionEnqueue = jest.fn().mockResolvedValue({ streamId: 'b', status: 'complete' });
    currentDispatcher = nextDispatcher;
    act(() => rerender({ d: nextDispatcher }));

    await waitFor(() => expect(result.current!.hasDispatcher).toBe(true));
    const enqueueRef2 = result.current!.enqueue;

    // Stable identity — ComposeWorkspace's useMemo-bound toolbar wiring does not churn.
    expect(enqueueRef2).toBe(enqueueRef1);

    // Latest dispatcher is used.
    await result.current!.enqueue({ id: 'y', bindingId: 'binding-2' });
    expect(nextDispatcher).toHaveBeenCalledTimes(1);
  });

  it('clears the dispatcher when cleared (mirrors registrant unmount cleanup)', async () => {
    const dispatcher: ComposeActionEnqueue = jest.fn().mockResolvedValue({ streamId: 's', status: 'complete' });
    const { result } = renderHook(() => useComposeActionBridge(), { wrapper });

    // Register (what useRegisterComposeActionDispatcher's effect does on mount).
    act(() => result.current!.setDispatcher(dispatcher));
    await waitFor(() => expect(result.current!.hasDispatcher).toBe(true));

    // Clear (what the effect cleanup does on unmount).
    act(() => result.current!.setDispatcher(null));
    await waitFor(() => expect(result.current!.hasDispatcher).toBe(false));
    await expect(result.current!.enqueue({ id: 'z', bindingId: 'b' })).rejects.toThrow(/no host dispatcher/i);
  });

  // ── FIX #1b — Compose Save trigger conduit (Assistant "Add to DMS" → editor Save) ────────────────
  describe('save-trigger conduit (FIX #1b)', () => {
    it('useComposeSave is null until an editor Save handler registers, then delegates', async () => {
      const saveHandler = jest.fn();
      const { result } = renderHook(
        () => {
          const save = useComposeSave();
          useRegisterComposeSaveHandler(saveHandler);
          return save;
        },
        { wrapper }
      );

      // On the FIRST render, useComposeSave read the bridge BEFORE the register effect ran → null.
      // After the effect flips hasComposeSaveHandler, it returns the delegate.
      await waitFor(() => expect(result.current).not.toBeNull());
      act(() => {
        result.current!();
      });
      expect(saveHandler).toHaveBeenCalledTimes(1);
    });

    it('useComposeSave is null with NO registered handler (no Compose tab open)', () => {
      const { result } = renderHook(() => useComposeSave(), { wrapper });
      expect(result.current).toBeNull();
    });
  });

  // ── FIX #7a — Save-completed conduit (editor Save success → Assistant posts confirmation) ─────────
  describe('save-completed conduit (FIX #7a)', () => {
    it('the editor delegate reaches the host handler with { documentRecordId, fileName }', async () => {
      const hostHandler = jest.fn();
      const { result } = renderHook(
        () => {
          const notify = useComposeSaveCompleted();
          useRegisterComposeSaveCompletedHandler(hostHandler);
          return notify;
        },
        { wrapper }
      );

      await waitFor(() => expect(result.current).not.toBeNull());
      act(() => {
        result.current!({ documentRecordId: 'doc-123', fileName: 'Brief.docx' });
      });
      expect(hostHandler).toHaveBeenCalledWith({ documentRecordId: 'doc-123', fileName: 'Brief.docx' });
    });

    it('a delegate taken earlier reaches the handler registered then, not a later one', async () => {
      const first = jest.fn();
      const second = jest.fn();
      const { result, rerender } = renderHook(
        ({ handler }) => {
          const notify = useComposeSaveCompleted();
          useRegisterComposeSaveCompletedHandler(handler);
          return notify;
        },
        { wrapper, initialProps: { handler: first } }
      );
      await waitFor(() => expect(result.current).not.toBeNull());
      const taken = result.current!;
      rerender({ handler: second });

      act(() => taken({ documentRecordId: 'doc-1' }));
      expect(first).toHaveBeenCalledWith({ documentRecordId: 'doc-1' });
      expect(second).not.toHaveBeenCalled();

      act(() => result.current!({ documentRecordId: 'doc-2' }));
      expect(second).toHaveBeenCalledWith({ documentRecordId: 'doc-2' });
    });

    it('useComposeSaveCompleted is null with NO registered host handler (standalone mount)', () => {
      const { result } = renderHook(() => useComposeSaveCompleted(), { wrapper });
      expect(result.current).toBeNull();
    });
  });

  describe('withdrawing the active document', () => {
    const fileA = { docxBytes: new ArrayBuffer(3), fileName: 'A.docx', documentSessionId: 'doc-session-a' };

    const renderWithHost = () => {
      const host = jest.fn();
      const rendered = renderHook(
        () => {
          useRegisterComposeActiveDocumentHandler(host);
          return { bridge: useComposeActionBridge()!, withdraw: useWithdrawComposeActiveDocument() };
        },
        { wrapper }
      );
      return { host, ...rendered };
    };

    it('asks the host each time, naming no file and carrying no bytes', async () => {
      const { host, result } = renderWithHost();
      act(() => result.current.withdraw());
      await act(() => result.current.bridge.registerActiveDocument(fileA) as Promise<void>);
      act(() => result.current.withdraw());

      expect(host.mock.calls).toEqual([[{ visible: false }], [fileA], [{ visible: false }]]);
    });

    it('returns a stable function, inert without a provider or a host handler', () => {
      const bare = renderHook(() => useWithdrawComposeActiveDocument());
      const first = bare.result.current;
      bare.rerender();
      expect(bare.result.current).toBe(first);
      expect(() => first()).not.toThrow();

      const hostless = renderHook(() => useWithdrawComposeActiveDocument(), { wrapper });
      const stable = hostless.result.current;
      hostless.rerender();
      expect(hostless.result.current).toBe(stable);
      expect(() => stable()).not.toThrow();
    });
  });
});
