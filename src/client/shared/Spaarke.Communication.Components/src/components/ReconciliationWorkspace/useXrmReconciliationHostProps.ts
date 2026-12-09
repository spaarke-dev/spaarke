/**
 * useXrmReconciliationHostProps — the Xrm-backed host wiring every Dataverse mount of `ReconciliationWorkspace` needs
 * (#3099; the Reconciliation counterpart of `useXrmEmailHostProps`, #2973).
 *
 * `ReconciliationWorkspace` is host-agnostic (ADR-012): it takes its adapters as props. Its two full mounts — the
 * SpaarkeAi `communications-reconciliation` widget and the standalone `sprk_communicationreconciliation` code page — each
 * built the same set by hand: the `XrmDataverseClient`, the row → review and row → regarding adapters (with the BFF
 * re-file), the "New record" chooser hand-off and the `.eml` seeding of the launched wizard. This hook builds the set once.
 * Hosts spread `workspaceProps` onto the workspace, spread `chooserProps` onto `CreateRecordChooserModal` and add only what
 * differs per host: `webApi` (the widget fails closed when Xrm is absent; the page resolves Xrm lazily), `bffBaseUrl` for
 * the modal, `views`, and the layout around them.
 *
 * It lives here, not beside `useXrmEmailHostProps` in `@spaarke/ui-components`: `buildResolveReview`, `bffRefile` and
 * `resolveRegarding` are this package's, and this package depends on `ui-components`, so a hook there could not import them.
 */
import * as React from 'react';
import type { AuthenticatedFetchFn } from '@spaarke/auth';
import { XrmDataverseClient, type ChooserFileArgs, type CreateRecordChooserModalProps } from '@spaarke/ui-components';
import { bffAssociationStatus, bffRefile } from '../../logic/connections/ConnectionsWriteHandler';
import { buildResolveReview, resolveRegarding } from '../../logic/connections/reconciliationResolvers';
import type { CreatedRecordRef, EmlSource } from '../EmailAssociationsAndTracking/EmailAssociationsAndTracking.types';
import type { EmailWorkspaceWebApi } from '../EmailWorkspace/EmailWorkspace.types';
import type { ReconciliationWorkspaceProps } from './ReconciliationWorkspace';

const PRIMARY_ID_FIELD = 'sprk_communicationid';

/** Where the `.eml` hand-off keeps its chat session, for a host that already owns one (the Console's `AiSessionProvider`). */
export interface ReconciliationChatSession {
  get(): string | undefined;
  set(id: string): void;
}

export interface UseXrmReconciliationHostPropsOptions {
  /** Auth-aware fetch (ADR-028): the BFF re-file, queue-feed, apply / dismiss and `.eml` calls. */
  authenticatedFetch: AuthenticatedFetchFn;
  /**
   * BFF base URL (host only, no `/api`). A function is read when a call is made and never during render: a host whose
   * runtime config is set after its first render passes its config getter, and reading it earlier throws and blanks the
   * page (owner UAT 2026-10-11). A string may be `null`, `undefined` or empty while it is still resolving.
   */
  bffBaseUrl: string | null | undefined | (() => string);
  /** Fired after a Related-to association is confirmed. A host that refreshes the grid by remount bumps its key here. */
  onAssociationsChanged: () => void;
  /**
   * The Xrm.WebApi-compatible bridge, resolved by the host. `undefined` ⇒ `resolveReview` is `undefined` too (the host is
   * expected to fail closed).
   */
  webApi: EmailWorkspaceWebApi | undefined;
  /**
   * Chat session for the `.eml` hand-off. Omitted ⇒ the hook keeps an ephemeral session of its own for the mount (a code
   * page has no session provider).
   */
  chatSession?: ReconciliationChatSession;
}

export interface XrmReconciliationHostProps {
  /** Spread onto `<ReconciliationWorkspace>`. */
  workspaceProps: Pick<
    ReconciliationWorkspaceProps,
    | 'dataverseClient'
    | 'authenticatedFetch'
    | 'resolveReview'
    | 'resolveRegarding'
    | 'onAssociationsChanged'
    | 'onLaunchCreateRecord'
    | 'resolveEmlSource'
  >;
  /** Spread onto `<CreateRecordChooserModal>`, which also needs the host's `bffBaseUrl`. */
  chooserProps: Pick<CreateRecordChooserModalProps, 'open' | 'fileArgs' | 'onResult' | 'onClose'>;
}

/** Read a string field off an untyped grid row. */
function str(record: Record<string, unknown>, field: string): string | null {
  const v = record[field];
  return typeof v === 'string' ? v : v == null ? null : String(v);
}

/**
 * Build the Xrm-backed props for a Reconciliation mount. The Xrm client is created once per mount; `resolveReview` is
 * rebuilt when `webApi`, `onAssociationsChanged`, `authenticatedFetch` or `bffBaseUrl` changes; the chooser handlers are
 * stable.
 */
export function useXrmReconciliationHostProps({
  authenticatedFetch,
  bffBaseUrl,
  onAssociationsChanged,
  webApi,
  chatSession,
}: UseXrmReconciliationHostPropsOptions): XrmReconciliationHostProps {
  // One Xrm-backed client per mount (`XrmDataverseClient` is meant to be instantiated once).
  const dataverseClient = React.useMemo(() => new XrmDataverseClient(), []);

  const resolveReview = React.useMemo(
    () =>
      webApi
        ? // UAC-r2 task 147 r1 (owner round 28 item 1): regarding writes re-file through the BFF.
          buildResolveReview(
            webApi,
            onAssociationsChanged,
            bffRefile(authenticatedFetch, bffBaseUrl ?? ''),
            // Task 158 part 3c: the Confirm and Undo status changes go through the same route, from the same fetch.
            bffAssociationStatus(authenticatedFetch, bffBaseUrl ?? '')
          )
        : undefined,
    [webApi, onAssociationsChanged, authenticatedFetch, bffBaseUrl]
  );

  // ── "New record" → full Quick Start menu → confirmable candidate ──
  // The chooser (shared `CreateRecordChooserModal`) opens on "New record"; a committed record resolves the launcher
  // promise, and `ReconciliationWorkspace` files it via the shared confirm path (NFR-10).
  const [chooserOpen, setChooserOpen] = React.useState(false);
  const [chooserFileArgs, setChooserFileArgs] = React.useState<ChooserFileArgs | undefined>(undefined);
  const chooserResolveRef = React.useRef<((ref: CreatedRecordRef | null) => void) | null>(null);

  // The latest host inputs, read at call time so the handlers below keep one identity across renders.
  const latest = React.useRef({ authenticatedFetch, bffBaseUrl, chatSession });
  latest.current = { authenticatedFetch, bffBaseUrl, chatSession };
  // Ephemeral session for a host that supplies none.
  const ownSessionIdRef = React.useRef<string | undefined>(undefined);

  // E1c: materialize the reconciled email's archived `.eml` into a chat session so the launched wizard's AI-prepopulate
  // step opens pre-seeded. Best-effort (NFR-04): any failure → undefined and the wizard opens un-seeded (E1b still confirms).
  // `authenticatedFetch` throws on a non-2xx answer (AuthenticatedFetchFn), so a failed call lands in the catch.
  const buildEmlFileArgs = React.useCallback(async (emlSource?: EmlSource): Promise<ChooserFileArgs | undefined> => {
    const idBody = emlSource?.communicationId
      ? { communicationId: emlSource.communicationId }
      : emlSource?.documentId
        ? { documentId: emlSource.documentId }
        : null;
    const { authenticatedFetch: fetchBff, bffBaseUrl: base, chatSession: session } = latest.current;
    const bffUrl = typeof base === 'function' ? base() : base;
    if (!idBody || !bffUrl) return undefined;
    try {
      let sid = session ? session.get() : ownSessionIdRef.current;
      if (!sid) {
        const created = await fetchBff(`${bffUrl}/api/ai/chat/sessions`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({}),
        });
        sid = ((await created.json()) as { sessionId?: string }).sessionId ?? undefined;
        if (sid) {
          if (session) session.set(sid);
          else ownSessionIdRef.current = sid;
        }
      }
      if (!sid) return undefined;
      const res = await fetchBff(`${bffUrl}/api/ai/chat/sessions/${encodeURIComponent(sid)}/documents/from-document`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(idBody),
      });
      const { fileId, fileName } = (await res.json()) as { fileId: string; fileName: string };
      return {
        fileIds: [fileId],
        source: { sessionId: sid },
        provenance: { sourceFiles: fileName ? [fileName] : [] },
      };
    } catch {
      return undefined;
    }
  }, []);

  const onLaunchCreateRecord = React.useCallback(
    async (ctx: { emlSource?: EmlSource }): Promise<CreatedRecordRef | null> => {
      const fileArgs = await buildEmlFileArgs(ctx.emlSource);
      return new Promise<CreatedRecordRef | null>(resolve => {
        chooserResolveRef.current = resolve;
        setChooserFileArgs(fileArgs);
        setChooserOpen(true);
      });
    },
    [buildEmlFileArgs]
  );

  // E1c: pass the row's `sprk_communicationid` (ALWAYS present) — the BFF resolves that communication's archived `.eml`
  // sprk_document server-side, so no grid-column / client-side document lookup is needed. A communication with no
  // archived `.eml` simply opens the wizard un-seeded.
  const resolveEmlSource = React.useCallback((record: Record<string, unknown>): EmlSource | undefined => {
    const communicationId = str(record, PRIMARY_ID_FIELD);
    return communicationId ? { communicationId } : undefined;
  }, []);

  const onResult = React.useCallback((ref: CreatedRecordRef | null): void => {
    chooserResolveRef.current?.(ref);
    chooserResolveRef.current = null;
    setChooserOpen(false);
  }, []);
  const onClose = React.useCallback((): void => setChooserOpen(false), []);

  return {
    workspaceProps: React.useMemo(
      () => ({
        dataverseClient,
        authenticatedFetch,
        resolveReview,
        resolveRegarding,
        onAssociationsChanged,
        onLaunchCreateRecord,
        resolveEmlSource,
      }),
      [
        dataverseClient,
        authenticatedFetch,
        resolveReview,
        onAssociationsChanged,
        onLaunchCreateRecord,
        resolveEmlSource,
      ]
    ),
    chooserProps: React.useMemo(
      () => ({ open: chooserOpen, fileArgs: chooserFileArgs, onResult, onClose }),
      [chooserOpen, chooserFileArgs, onResult, onClose]
    ),
  };
}
