/**
 * #3099: the shared host wiring for the Reconciliation surface's Dataverse mounts (SpaarkeAi widget and the
 * `sprk_communicationreconciliation` code page). The real review / re-file resolvers run; only the fetch and the Xrm bridge
 * are faked.
 */
import { act, renderHook } from '@testing-library/react';
import { XrmDataverseClient } from '@spaarke/ui-components';
import { advanceAssociationStatus } from '../../../logic/connections/ConnectionsWriteHandler';
import { resolveRegarding } from '../../../logic/connections/reconciliationResolvers';
import type { EmailWorkspaceWebApi } from '../../EmailWorkspace/EmailWorkspace.types';
import {
  useXrmReconciliationHostProps,
  type ReconciliationChatSession,
  type UseXrmReconciliationHostPropsOptions,
} from '../useXrmReconciliationHostProps';

const BFF = 'https://bff.example';
const COMMUNICATION_ID = '11111111-2222-3333-4444-555555555555';
const ROW = { sprk_communicationid: COMMUNICATION_ID };

type FetchMock = jest.Mock<Promise<unknown>, [string, RequestInit?]>;

function jsonResponse(body: unknown): unknown {
  return { ok: true, status: 200, json: async () => body };
}

/** A BFF stand-in: creates chat session `new-session` and materializes the `.eml` as file `file-1`. */
function bffFetch(): FetchMock {
  return jest.fn(async (url: string) => {
    if (url.endsWith('/api/ai/chat/sessions')) return jsonResponse({ sessionId: 'new-session' });
    if (url.endsWith('/documents/from-document')) return jsonResponse({ fileId: 'file-1', fileName: 'mail.eml' });
    return jsonResponse({});
  });
}

function asFetch(fn: FetchMock): UseXrmReconciliationHostPropsOptions['authenticatedFetch'] {
  return fn as unknown as UseXrmReconciliationHostPropsOptions['authenticatedFetch'];
}

const webApi = {
  retrieveMultipleRecords: jest.fn(),
  retrieveRecord: jest.fn(),
  updateRecord: jest.fn(),
} as unknown as EmailWorkspaceWebApi;

function options(over: Partial<UseXrmReconciliationHostPropsOptions> = {}): UseXrmReconciliationHostPropsOptions {
  return {
    authenticatedFetch: asFetch(bffFetch()),
    bffBaseUrl: BFF,
    onAssociationsChanged: jest.fn(),
    webApi,
    ...over,
  };
}

/**
 * Open the chooser from the host's launcher. Returns the promise the workspace is awaiting inside an object: it settles only on a
 * chooser result, so awaiting it directly would hang.
 */
async function launch(result: { current: ReturnType<typeof useXrmReconciliationHostProps> }) {
  let pending!: Promise<unknown>;
  await act(async () => {
    pending = result.current.workspaceProps.onLaunchCreateRecord!({ emlSource: { communicationId: COMMUNICATION_ID } });
    // The launcher opens the chooser only after the `.eml` hand-off settled.
    await new Promise(resolve => setTimeout(resolve, 0));
  });
  return { pending };
}

describe('useXrmReconciliationHostProps', () => {
  it('returns every prop the workspace takes from its host', () => {
    const opts = options();
    const { result } = renderHook(() => useXrmReconciliationHostProps(opts));

    const { workspaceProps, chooserProps } = result.current;
    expect(workspaceProps.dataverseClient).toBeInstanceOf(XrmDataverseClient);
    expect(workspaceProps.authenticatedFetch).toBe(opts.authenticatedFetch);
    expect(workspaceProps.onAssociationsChanged).toBe(opts.onAssociationsChanged);
    expect(workspaceProps.resolveRegarding).toBe(resolveRegarding);
    expect(typeof workspaceProps.resolveReview).toBe('function');
    expect(typeof workspaceProps.onLaunchCreateRecord).toBe('function');
    expect(workspaceProps.resolveEmlSource!({ sprk_communicationid: COMMUNICATION_ID })).toEqual({
      communicationId: COMMUNICATION_ID,
    });
    expect(workspaceProps.resolveEmlSource!({})).toBeUndefined();
    expect(chooserProps.open).toBe(false);
    expect(chooserProps.fileArgs).toBeUndefined();
  });

  it('leaves resolveReview undefined without a webApi, so the host can fail closed', () => {
    const { result } = renderHook(() => useXrmReconciliationHostProps(options({ webApi: undefined })));
    expect(result.current.workspaceProps.resolveReview).toBeUndefined();
  });

  it('passes onAssociationsChanged and the webApi through to the review the grid row opens', () => {
    const onAssociationsChanged = jest.fn();
    const { result } = renderHook(() => useXrmReconciliationHostProps(options({ onAssociationsChanged })));

    const review = result.current.workspaceProps.resolveReview!(ROW);

    expect(review.communicationId).toBe(COMMUNICATION_ID);
    expect(review.onAssociationsChanged).toBe(onAssociationsChanged);
    expect(review.pickerWebApi).toBe(webApi);
    expect(review.writeContext.webApi).toBe(webApi);
    expect(review.writeContext.hostEntity).toBe('sprk_communication');
    expect(review.writeContext.hostRecordId).toBe(COMMUNICATION_ID);
    expect(typeof review.writeContext.refileThroughBff).toBe('function');
  });

  it("sends the review's Confirm to the BFF filing route with a status-only body (task 158 part 3c)", async () => {
    const authenticatedFetch = bffFetch();
    const updateRecord = jest.fn();
    const { result } = renderHook(() =>
      useXrmReconciliationHostProps(
        options({
          authenticatedFetch: asFetch(authenticatedFetch),
          webApi: { ...webApi, updateRecord } as unknown as EmailWorkspaceWebApi,
        })
      )
    );

    const review = result.current.workspaceProps.resolveReview!(ROW);
    const confirmed = await advanceAssociationStatus(review.writeContext);

    expect(confirmed.success).toBe(true);
    expect(authenticatedFetch).toHaveBeenCalledTimes(1);
    const [url, init] = authenticatedFetch.mock.calls[0];
    expect(url).toBe(`${BFF}/api/communications/${COMMUNICATION_ID}/filing`);
    expect(init?.method).toBe('PATCH');
    expect(JSON.parse(String(init?.body))).toEqual({ sprk_associationstatus: 100000000 });
    expect(updateRecord).not.toHaveBeenCalled();
  });

  it('does not call a bffBaseUrl getter during render, only when the re-file or the .eml hand-off runs', async () => {
    const getBffBaseUrl = jest.fn(() => BFF);
    const authenticatedFetch = bffFetch();
    const { result, rerender } = renderHook(() =>
      useXrmReconciliationHostProps(
        options({ authenticatedFetch: asFetch(authenticatedFetch), bffBaseUrl: getBffBaseUrl })
      )
    );
    rerender();
    // A getter called on render throws before the host's runtime config exists, which blanked the page (UAT 2026-10-11).
    expect(getBffBaseUrl).not.toHaveBeenCalled();

    const review = result.current.workspaceProps.resolveReview!(ROW);
    expect(getBffBaseUrl).not.toHaveBeenCalled();
    await review.writeContext.refileThroughBff!('sprk_communication', COMMUNICATION_ID, {});
    expect(getBffBaseUrl).toHaveBeenCalledTimes(1);
    expect(authenticatedFetch.mock.calls[0][0]).toContain(BFF);

    await launch(result);
    expect(getBffBaseUrl.mock.calls.length).toBeGreaterThan(1);
  });

  it('reads the getter at call time, so a config that resolves after the first render is used', async () => {
    let base = '';
    const authenticatedFetch = bffFetch();
    const { result } = renderHook(() =>
      useXrmReconciliationHostProps(
        options({ authenticatedFetch: asFetch(authenticatedFetch), bffBaseUrl: () => base })
      )
    );
    base = 'https://late.example';

    await launch(result);

    expect(authenticatedFetch.mock.calls[0][0]).toBe('https://late.example/api/ai/chat/sessions');
  });

  describe('"New record" hand-off', () => {
    it('opens the chooser seeded with the .eml, creating a chat session through the accessor, and resolves the launcher with the result', async () => {
      const authenticatedFetch = bffFetch();
      const chatSession: ReconciliationChatSession = { get: jest.fn(() => undefined), set: jest.fn() };
      const { result } = renderHook(() =>
        useXrmReconciliationHostProps(options({ authenticatedFetch: asFetch(authenticatedFetch), chatSession }))
      );

      const { pending } = await launch(result);

      expect(chatSession.set).toHaveBeenCalledTimes(1);
      expect(chatSession.set).toHaveBeenCalledWith('new-session');
      expect(authenticatedFetch.mock.calls.map(c => c[0])).toEqual([
        `${BFF}/api/ai/chat/sessions`,
        `${BFF}/api/ai/chat/sessions/new-session/documents/from-document`,
      ]);
      expect(JSON.parse(String(authenticatedFetch.mock.calls[1][1]?.body))).toEqual({
        communicationId: COMMUNICATION_ID,
      });
      expect(result.current.chooserProps.open).toBe(true);
      expect(result.current.chooserProps.fileArgs).toEqual({
        fileIds: ['file-1'],
        source: { sessionId: 'new-session' },
        provenance: { sourceFiles: ['mail.eml'] },
      });

      const created = { entityType: 'sprk_matter', recordId: 'm-1', recordName: 'Matter' };
      act(() => result.current.chooserProps.onResult(created as never));
      await expect(pending).resolves.toBe(created);
      expect(result.current.chooserProps.open).toBe(false);
    });

    it('reuses the session the accessor already holds, and does not set it', async () => {
      const authenticatedFetch = bffFetch();
      const chatSession: ReconciliationChatSession = { get: jest.fn(() => 'held-session'), set: jest.fn() };
      const { result } = renderHook(() =>
        useXrmReconciliationHostProps(options({ authenticatedFetch: asFetch(authenticatedFetch), chatSession }))
      );

      await launch(result);

      expect(chatSession.set).not.toHaveBeenCalled();
      expect(authenticatedFetch.mock.calls.map(c => c[0])).toEqual([
        `${BFF}/api/ai/chat/sessions/held-session/documents/from-document`,
      ]);
    });

    it('keeps one ephemeral session of its own when the host supplies no accessor', async () => {
      const authenticatedFetch = bffFetch();
      const { result } = renderHook(() =>
        useXrmReconciliationHostProps(options({ authenticatedFetch: asFetch(authenticatedFetch) }))
      );

      await launch(result);
      await launch(result);

      const urls = authenticatedFetch.mock.calls.map(c => c[0]);
      expect(urls.filter(u => u.endsWith('/api/ai/chat/sessions'))).toHaveLength(1);
      expect(urls.filter(u => u.endsWith('/documents/from-document'))).toHaveLength(2);
    });

    it('opens the chooser un-seeded while the BFF URL is unresolved', async () => {
      const authenticatedFetch = bffFetch();
      const { result } = renderHook(() =>
        useXrmReconciliationHostProps(options({ authenticatedFetch: asFetch(authenticatedFetch), bffBaseUrl: null }))
      );

      await launch(result);

      expect(authenticatedFetch).not.toHaveBeenCalled();
      expect(result.current.chooserProps.open).toBe(true);
      expect(result.current.chooserProps.fileArgs).toBeUndefined();
    });

    it('opens the chooser un-seeded when the .eml hand-off fails', async () => {
      // The injected fetch throws on a non-2xx answer (AuthenticatedFetchFn).
      const authenticatedFetch = jest.fn(async () => {
        throw new Error('BFF unavailable');
      }) as unknown as FetchMock;
      const { result } = renderHook(() =>
        useXrmReconciliationHostProps(options({ authenticatedFetch: asFetch(authenticatedFetch) }))
      );

      await launch(result);

      expect(result.current.chooserProps.open).toBe(true);
      expect(result.current.chooserProps.fileArgs).toBeUndefined();
    });

    it('closes the chooser without resolving the launcher on a visual close', async () => {
      const { result } = renderHook(() => useXrmReconciliationHostProps(options({ bffBaseUrl: null })));
      await launch(result);
      expect(result.current.chooserProps.open).toBe(true);

      act(() => result.current.chooserProps.onClose());

      expect(result.current.chooserProps.open).toBe(false);
    });
  });

  it('returns the same props across renders when nothing changed', () => {
    const opts = options();
    const { result, rerender } = renderHook(() => useXrmReconciliationHostProps(opts));
    const first = result.current;
    rerender();
    expect(result.current.workspaceProps).toBe(first.workspaceProps);
    expect(result.current.chooserProps).toBe(first.chooserProps);
    expect(result.current.workspaceProps.dataverseClient).toBe(first.workspaceProps.dataverseClient);
  });

  it('rebuilds resolveReview, not the Xrm client, when the BFF URL changes', () => {
    const { result, rerender } = renderHook(
      (o: UseXrmReconciliationHostPropsOptions) => useXrmReconciliationHostProps(o),
      {
        initialProps: options({ bffBaseUrl: null }),
      }
    );
    const before = result.current.workspaceProps;

    rerender(
      options({
        authenticatedFetch: before.authenticatedFetch!,
        onAssociationsChanged: before.onAssociationsChanged as () => void,
        bffBaseUrl: BFF,
      })
    );

    expect(result.current.workspaceProps.resolveReview).not.toBe(before.resolveReview);
    expect(result.current.workspaceProps.dataverseClient).toBe(before.dataverseClient);
  });
});
