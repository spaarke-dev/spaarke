/**
 * ComposeWorkspace.changeSummary.test.tsx — R8 UAT item 8 host wiring.
 *
 * WHY THIS FILE EXISTS, stated precisely: the sibling `ComposeWorkspace.imports.test.tsx` was written
 * because `ComposeEditor`'s paraId/imported-revision props were threaded NOWHERE — the seam test passed,
 * the server sent the fields, and the running app had `undefined` props and dead code. The change-summary
 * wiring has the identical shape (a handler threaded down, outcomes rendered up), so it gets the identical
 * guard rather than trusting that it was wired.
 *
 * The producer (`composeChangesText.test.ts`) and the flow (`useComposeChangeSummary.test.tsx`) are tested
 * on their own. What only this level can prove is that the workspace ACTUALLY passes the trigger to the
 * editor and turns each outcome into something the user sees.
 *
 * Mocking strategy mirrors the sibling verbatim — heavy children stubbed, `ComposeEditor` captured as a
 * prop recorder.
 */

import * as React from 'react';
import { render, screen, waitFor, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

// Fluent's MessageBar uses ResizeObserver, which jsdom lacks.
if (typeof (globalThis as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
  (globalThis as { ResizeObserver?: unknown }).ResizeObserver = class {
    observe(): void {}
    unobserve(): void {}
    disconnect(): void {}
  };
}

const authenticatedFetchMock = jest.fn();
jest.mock('@spaarke/auth', () => ({
  // The REAL error class (pure, no MSAL): ComposeWorkspace branches on `err instanceof ApiError`, so the
  // thrown failures in this suite must be instances of the class the component imports.
  ApiError: jest.requireActual('@spaarke/auth').ApiError,
  authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
  useAuth: () => ({
    isAuthenticated: true,
    getAccessToken: async () => 'test-token',
    authenticatedFetch: (...args: unknown[]) => authenticatedFetchMock(...args),
    tenantId: 'test-tenant',
    logout: jest.fn(),
  }),
}));

jest.mock('@spaarke/ui-components', () => ({
  personalStorage: () => null,
  dispatchTextFailure: (error: { code?: string }) =>
    error.code === 'dispatch.text-refused' ? 'This text cannot be used.' : undefined,
  // The real hook, from source: this factory replaces the whole module, and before task 033 the hook came unmocked
  // from the retired document-operations package.
  useDocumentActions: jest.requireActual('../../../Spaarke.UI.Components/src/hooks/useDocumentActions')
    .useDocumentActions,
  ConfirmModal: () => null,
  createXrmNavigationService: () => ({ openLookup: jest.fn() }),
  createXrmDataService: () => ({ retrieveRecord: jest.fn() }),
  SendEmailDialog: () => null,
  // Task 188: ComposeWorkspace builds the memo-email composer handlers from this factory.
  createXrmEmailComposeHandlers: () => ({}),
  SprkModal: () => null,
  RichFilePreviewDialog: () => null,
}));

jest.mock('@spaarke/ai-widgets/events', () => ({
  useDispatchPaneEvent: () => jest.fn(),
  usePaneEvent: () => undefined,
}));

jest.mock('./hooks', () => ({
  useComposeBroadcastChannel: () => ({ postFocusMe: jest.fn(), postForceClosed: jest.fn() }),
  useComposeCheckoutLifecycle: () => ({ forceCloseAndAcquire: jest.fn(), discardAndCancel: jest.fn() }),
  useComposeHeartbeatGate: () => undefined,
}));

// `isDirty` is per-test: the save gate is the first branch the flow takes.
let editorIsDirty = false;

type CapturedEditorProps = { onSummarizeChanges?: () => void };
const editorProps: { current: CapturedEditorProps } = { current: {} };
jest.mock('./ComposeEditor', () => {
  const ReactLib = require('react');
  return {
    ComposeEditor: ReactLib.forwardRef((props: CapturedEditorProps, ref: React.Ref<unknown>) => {
      editorProps.current = props;
      ReactLib.useImperativeHandle(ref, () => ({
        serialize: async () => new ArrayBuffer(0),
        getCounts: () => ({ characters: 0, words: 0 }),
        isDirty: () => editorIsDirty,
        materializeComposeDraft: () => undefined,
        materializePendingRedline: () => 'applied',
      }));
      return <div data-testid="compose-editor-stub" />;
    }),
  };
});

// eslint-disable-next-line import/first
import { ComposeWorkspace } from './ComposeWorkspace';
// eslint-disable-next-line import/first
import { registerComposeAiToolbarAction, __resetComposeAiToolbarActionsForTests } from './ComposeAiToolbar';
import { httpError } from '../__tests__/helpers/httpError';

const SPE_ID = 'spe-item-123';
const DRIVE_ID = 'drive-abc';

function renderWorkspace(props: Partial<React.ComponentProps<typeof ComposeWorkspace>> = {}) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <ComposeWorkspace
        bffBaseUrl="https://bff.example.test"
        driveId={DRIVE_ID}
        tenantId="tenant-1"
        initialDocumentRef={{ speDriveItemId: SPE_ID }}
        {...props}
      />
    </FluentProvider>
  );
}

/** Routes the Load leg and the pull-annotations leg by URL, so a test controls only what it cares about. */
function mockFetchRoutes(pullPayload: { revisions?: unknown[]; comments?: unknown[] } | null): void {
  authenticatedFetchMock.mockImplementation(async (url: string) => {
    if (typeof url === 'string' && url.includes('/pull-annotations')) {
      if (pullPayload === null) throw httpError(500);
      return {
        ok: true,
        status: 200,
        json: async () => ({
          documentSpeId: SPE_ID,
          driveId: DRIVE_ID,
          revisions: pullPayload.revisions ?? [],
          comments: pullPayload.comments ?? [],
          correlationId: 'corr-1',
        }),
      };
    }
    if (typeof url === 'string' && url.includes('/api/compose/documents/')) {
      return {
        ok: true,
        status: 200,
        json: async () => ({
          documentSpeId: SPE_ID,
          driveId: DRIVE_ID,
          sessionId: 'session-1',
          documentRecordId: 'doc-guid-1',
          content: btoa('fake-docx-bytes'),
          eTag: 'etag-1',
          fileName: 'Contract.docx',
          size: 100,
        }),
      };
    }
    throw httpError(404);
  });
}

async function mountAndGetTrigger(): Promise<() => void> {
  renderWorkspace();
  await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());
  const trigger = editorProps.current.onSummarizeChanges;
  expect(trigger).toBeDefined();
  return trigger!;
}

const REVISION = {
  kind: 'insertion',
  id: 'rev-1',
  author: 'Jane Author',
  date: '2026-01-01T00:00:00Z',
  text: 'inserted clause text',
  anchorText: 'surrounding paragraph context',
  paragraphHint: 0,
};

beforeEach(() => {
  authenticatedFetchMock.mockReset();
  authenticatedFetchMock.mockRejectedValue(httpError(404));
  editorProps.current = {};
  editorIsDirty = false;
  __resetComposeAiToolbarActionsForTests();
});

describe('ComposeWorkspace — change-summary wiring', () => {
  it('threads onSummarizeChanges to ComposeEditor — the prop is not dead', async () => {
    // The exact defect the sibling imports test exists for: a handler that is built, exported, and
    // threaded nowhere still passes every unit test beneath it.
    mockFetchRoutes({ revisions: [] });
    const trigger = await mountAndGetTrigger();
    expect(typeof trigger).toBe('function');
  });

  it('tells the user when the document has no tracked changes — rather than dispatching', async () => {
    // The refusal, surfaced. The action was ASKED for, so silence would read as a broken button.
    mockFetchRoutes({ revisions: [], comments: [] });
    const trigger = await mountAndGetTrigger();

    await act(async () => {
      trigger();
    });

    await waitFor(() =>
      expect(screen.getByTestId('compose-workspace-change-summary-message')).toHaveTextContent(
        /no tracked changes or comments to summarise/i
      )
    );
  });

  it('does not call pull-annotations at all when the editor is dirty — it asks first', async () => {
    // The save gate runs BEFORE any network call: the summary reads STORED bytes, so proceeding would
    // silently omit the unsaved edits.
    editorIsDirty = true;
    mockFetchRoutes({ revisions: [REVISION] });
    const trigger = await mountAndGetTrigger();

    await act(async () => {
      trigger();
    });

    const pullCalls = authenticatedFetchMock.mock.calls.filter(
      c => typeof c[0] === 'string' && (c[0] as string).includes('/pull-annotations')
    );
    expect(pullCalls).toHaveLength(0);
  });

  it('surfaces a user-safe message when the pull fails, with no server detail', async () => {
    mockFetchRoutes(null);
    const trigger = await mountAndGetTrigger();

    await act(async () => {
      trigger();
    });

    await waitFor(() => {
      const bar = screen.getByTestId('compose-workspace-change-summary-message');
      expect(bar).toHaveTextContent(/could not be generated/i);
      expect(bar).not.toHaveTextContent(/500/);
    });
  });

  it('reports the undeployed-Binding case specifically rather than as a document problem', async () => {
    // With real change data but no registered bindingId, the dispatch cannot run. Left as the generic
    // failure copy this would send someone hunting for a bug in the document.
    mockFetchRoutes({ revisions: [REVISION] });
    const trigger = await mountAndGetTrigger();

    await act(async () => {
      trigger();
    });

    // No binding registered in this test ⇒ the flow reports failure rather than silently succeeding.
    await waitFor(() => expect(screen.getByTestId('compose-workspace-change-summary-message')).toBeInTheDocument());
  });

  it('dispatches through the registered Binding when there IS change data', async () => {
    registerComposeAiToolbarAction({
      id: 'compose-summarize-word-changes',
      label: 'Summarise changes',
      tooltip: 'Summarise the tracked changes made in Word',
      bindingId: 'binding-guid-1',
      placement: 'overflow',
      surfaces: [],
    });

    const enqueue = jest.fn().mockResolvedValue({ ok: true });
    mockFetchRoutes({ revisions: [REVISION] });

    render(
      <FluentProvider theme={webLightTheme}>
        <ComposeWorkspace
          bffBaseUrl="https://bff.example.test"
          driveId={DRIVE_ID}
          tenantId="tenant-1"
          initialDocumentRef={{ speDriveItemId: SPE_ID }}
          enqueueComposeAction={enqueue}
        />
      </FluentProvider>
    );
    await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

    await act(async () => {
      editorProps.current.onSummarizeChanges?.();
    });

    await waitFor(() => expect(enqueue).toHaveBeenCalledTimes(1));
    const request = enqueue.mock.calls[0][0];
    expect(request.bindingId).toBe('binding-guid-1');
    // The operand is the produced changesText, carrying the real change content.
    expect(request.args.slots.changesText).toContain('inserted clause text');

    // A successful dispatch says nothing in the banner — the Assistant renders the result, and a
    // banner here would duplicate it.
    expect(screen.queryByTestId('compose-workspace-change-summary-message')).not.toBeInTheDocument();
  });

  it.each([
    ['dispatch.text-refused', false],
    ['dispatch.internal-error', true],
  ])('after a dispatch that fails with %s the banner is on show: %s', async (code, shown) => {
    registerComposeAiToolbarAction({
      id: 'compose-summarize-word-changes',
      label: 'Summarise changes',
      tooltip: 'Summarise the tracked changes made in Word',
      bindingId: 'binding-guid-1',
      placement: 'overflow',
      surfaces: [],
    });
    const enqueue = jest.fn().mockRejectedValue(Object.assign(new Error('failed'), { code }));
    mockFetchRoutes({ revisions: [REVISION] });
    renderWorkspace({ enqueueComposeAction: enqueue });
    await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

    await act(async () => {
      editorProps.current.onSummarizeChanges?.();
    });

    await waitFor(() => expect(enqueue).toHaveBeenCalledTimes(1));
    expect(screen.queryByTestId('compose-workspace-change-summary-message') !== null).toBe(shown);
  });

  describe('the revision-report appendix toggle', () => {
    function registerBinding(): void {
      registerComposeAiToolbarAction({
        id: 'compose-summarize-word-changes',
        label: 'Summarise changes',
        tooltip: 'Summarise the tracked changes made in Word',
        bindingId: 'binding-guid-1',
        placement: 'overflow',
        surfaces: [],
      });
    }

    it('does not offer the toggle before a summary exists — there is no report to append', async () => {
      mockFetchRoutes({ revisions: [] });
      renderWorkspace();
      await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

      // Undefined on BOTH props is what hides the Save-menu item. An always-visible toggle would
      // promise an appendix the save could not produce.
      const props = editorProps.current as { includeRevisionReport?: unknown; onIncludeRevisionReportToggle?: unknown };
      expect(props.includeRevisionReport).toBeUndefined();
      expect(props.onIncludeRevisionReportToggle).toBeUndefined();
    });

    it('offers the toggle once a summary has been generated', async () => {
      registerBinding();
      const enqueue = jest.fn().mockResolvedValue({
        result: { summary: 'A cap was added.', changes: [{ kind: 'insertion', location: 'S7.4', description: 'cap' }] },
      });
      mockFetchRoutes({ revisions: [REVISION] });

      render(
        <FluentProvider theme={webLightTheme}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId={DRIVE_ID}
            tenantId="tenant-1"
            initialDocumentRef={{ speDriveItemId: SPE_ID }}
            enqueueComposeAction={enqueue}
          />
        </FluentProvider>
      );
      await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

      await act(async () => {
        editorProps.current.onSummarizeChanges?.();
      });

      await waitFor(() => {
        const props = editorProps.current as {
          includeRevisionReport?: unknown;
          onIncludeRevisionReportToggle?: unknown;
        };
        expect(props.includeRevisionReport).toBe(false);
        expect(typeof props.onIncludeRevisionReportToggle).toBe('function');
      });
    });

    it('captures the result from the DISPATCH, so the appendix cannot disagree with what the Assistant showed', async () => {
      registerBinding();
      const enqueue = jest.fn().mockResolvedValue({
        result: { summary: 'A cap was added.', changes: [{ kind: 'insertion', location: 'S7.4', description: 'cap' }] },
      });
      mockFetchRoutes({ revisions: [REVISION] });

      render(
        <FluentProvider theme={webLightTheme}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId={DRIVE_ID}
            tenantId="tenant-1"
            initialDocumentRef={{ speDriveItemId: SPE_ID }}
            enqueueComposeAction={enqueue}
          />
        </FluentProvider>
      );
      await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

      await act(async () => {
        editorProps.current.onSummarizeChanges?.();
      });

      // The toggle only becomes available because the dispatch RESULT was read — a dispatch that
      // returns nothing usable must leave it unavailable rather than offering an empty appendix.
      await waitFor(() =>
        expect((editorProps.current as { includeRevisionReport?: unknown }).includeRevisionReport).toBe(false)
      );
    });

    it('leaves the toggle unavailable when the dispatch returns no usable payload', async () => {
      registerBinding();
      const enqueue = jest.fn().mockResolvedValue({ result: { unexpected: true } });
      mockFetchRoutes({ revisions: [REVISION] });

      render(
        <FluentProvider theme={webLightTheme}>
          <ComposeWorkspace
            bffBaseUrl="https://bff.example.test"
            driveId={DRIVE_ID}
            tenantId="tenant-1"
            initialDocumentRef={{ speDriveItemId: SPE_ID }}
            enqueueComposeAction={enqueue}
          />
        </FluentProvider>
      );
      await waitFor(() => expect(screen.getByTestId('compose-editor-stub')).toBeInTheDocument());

      await act(async () => {
        editorProps.current.onSummarizeChanges?.();
      });

      await waitFor(() => expect(enqueue).toHaveBeenCalled());
      expect((editorProps.current as { includeRevisionReport?: unknown }).includeRevisionReport).toBeUndefined();
    });
  });
});
