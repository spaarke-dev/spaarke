/**
 * ReconciliationWorkspace.test.tsx — the Pillar E reconciliation composition
 * (email-communication-intelligence-r2 task 061). Drives the closed acceptance set
 * through the REAL shipped components (grid + browse shell + reconcile tabs) with a
 * mock `IDataverseClient` (grid data) and a mocked `@spaarke/auth` seam (queue-feed
 * + apply/dismiss):
 *   • renders the framework grid via configId.
 *   • opening a row opens the SprkModal browse shell (two-pane + the A6 PanelSplitter).
 *   • NFR-10 — Fields/Tasks tabs are gated (disabled) until a Related-to record is
 *     confirmed; enabled + functional once `resolveRegarding` returns a regarding.
 *   • a Fields "Accept" invokes the apply path (POST /apply { overrideValue }).
 *   • NFR-11 — a Fields citation click lifts the citation into the shell reader,
 *     which highlights the exact passage.
 *   • the Related-to tab reuses the shipped RelatedToCell (052) when configured.
 *   • ADR-012 — the grid's injected onRecordOpen fires; Xrm.Navigation.navigateTo
 *     does NOT run.
 */
import * as React from 'react';
import { render, screen, fireEvent, waitFor, within, act } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import type {
  IDataverseClient,
  EntityMetadata,
  SavedQueryResult,
  SavedQuerySummary,
  FetchMultipleResult,
  DataGridConfiguration,
} from '@spaarke/ui-components';
import type { EmailConnectionsReviewProps } from '../../EmailAssociationsAndTracking/EmailAssociationsAndTracking.types';

const mockAuthenticatedFetch = jest.fn();
jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: (...args: [string, RequestInit?]) => mockAuthenticatedFetch(...args),
}));

import { ReconciliationWorkspace } from '../ReconciliationWorkspace';

const CONFIG_ID = '00000000-0000-4000-8000-000000005001';
const COMM_ID = 'comm-open-1';
const REGARDING = { entityType: 'sprk_matter', recordId: 'aaaaaaaa-0000-0000-0000-000000000001' };
const ENTITY_NAME = 'sprk_communication';

const CONFIG: DataGridConfiguration = {
  _version: '1.0',
  source: {
    type: 'inline',
    fetchXml:
      '<fetch><entity name="sprk_communication">' +
      '<attribute name="sprk_communicationid" /><attribute name="sprk_subject" />' +
      '<attribute name="sprk_body" /><attribute name="sprk_associationstatus" />' +
      '<attribute name="sprk_from" /><attribute name="sprk_to" />' +
      '</entity></fetch>',
    layoutXml:
      '<grid name="resultset"><row name="result" id="sprk_communicationid">' +
      '<cell name="sprk_subject" width="260" isfirstcell="true" />' +
      '<cell name="sprk_body" width="320" />' +
      '<cell name="sprk_associationstatus" width="140" />' +
      '<cell name="sprk_from" width="220" />' +
      '<cell name="sprk_to" width="220" />' +
      '</row></grid>',
  },
  display: { title: 'Reconciliation Queue', emptyStateMessage: 'No emails need review right now.' },
  columns: {
    sprk_subject: { label: 'Subject' },
    sprk_body: { label: 'Preview' },
    sprk_associationstatus: { label: 'Status' },
    sprk_from: { label: 'From' },
    sprk_to: { label: 'To' },
  },
};

const ENTITY_METADATA: EntityMetadata = {
  primaryIdAttribute: 'sprk_communicationid',
  primaryNameAttribute: 'sprk_name',
  attributes: {
    sprk_communicationid: { attributeType: 'String', isPrimaryId: true },
    sprk_subject: { attributeType: 'String', displayName: 'Subject' },
    sprk_body: { attributeType: 'String', displayName: 'Preview' },
    sprk_associationstatus: { attributeType: 'Picklist', displayName: 'Status' },
    sprk_from: { attributeType: 'String', displayName: 'From' },
    sprk_to: { attributeType: 'String', displayName: 'To' },
  },
};

interface SeedRow {
  sprk_communicationid: string;
  sprk_subject: string;
  sprk_body: string;
  sprk_associationstatus: number;
  sprk_from: string;
  sprk_to: string;
}

function makeRow(overrides: Partial<SeedRow> = {}): SeedRow {
  return {
    sprk_communicationid: COMM_ID,
    sprk_subject: 'Quarterly filing update',
    sprk_body: '<p>Please review the quarterly filing draft before the deadline.</p>',
    sprk_associationstatus: 100000001,
    sprk_from: 'jane.doe@example.com',
    sprk_to: 'counsel@spaarke.com',
    ...overrides,
  };
}

function makeMockClient(rows: SeedRow[]): IDataverseClient {
  return {
    retrieveRecord: jest.fn(async () => ({
      sprk_configjson: JSON.stringify(CONFIG),
    })) as unknown as IDataverseClient['retrieveRecord'],
    retrieveSavedQuery: jest.fn(async (): Promise<SavedQueryResult> => {
      throw new Error('not used by inline source');
    }),
    retrieveSavedQueriesForEntity: jest.fn(async (): Promise<SavedQuerySummary[]> => []),
    retrieveEntityMetadata: jest.fn(async (): Promise<EntityMetadata> => ENTITY_METADATA),
    retrieveMultipleRecords: jest.fn(
      async (): Promise<FetchMultipleResult> => ({ entities: rows, moreRecords: false })
    ),
  };
}

/** A queue-feed GET returning one Fields proposal for COMM_ID; any POST succeeds. */
function proposalItem(overrides: Record<string, unknown> = {}) {
  return {
    communicationId: COMM_ID,
    kind: 'pending-proposal',
    reviewLogId: 'rl-1',
    targetEntity: 'sprk_matter',
    targetField: 'sprk_closingdate',
    fieldType: 'DateTime',
    oldValue: '2026-01-01',
    newValue: '2026-08-15',
    proposalConfidence: 0.9,
    citationSource: 'body',
    citationLocator: 'body: sentence 1',
    citationQuotedText: 'quarterly filing draft',
    ...overrides,
  };
}
function wireAuth(items: unknown[] = [proposalItem()]) {
  mockAuthenticatedFetch.mockImplementation((_url: string, init?: RequestInit) => {
    if (!init || (init.method ?? 'GET') === 'GET') {
      return Promise.resolve({ ok: true, status: 200, json: async () => ({ items, count: items.length }) });
    }
    return Promise.resolve({ ok: true, status: 200, json: async () => ({ auditLogId: 'audit-1' }) });
  });
}

function renderWorkspace(
  props: Partial<React.ComponentProps<typeof ReconciliationWorkspace>> = {},
  rows = [makeRow()]
) {
  const client = makeMockClient(rows);
  const utils = render(
    <FluentProvider theme={webLightTheme}>
      <ReconciliationWorkspace configId={CONFIG_ID} dataverseClient={client} {...props} />
    </FluentProvider>
  );
  return { client, ...utils };
}

/** Open the first row's browse shell (clicks the Subject primary-name link). */
async function openFirstRow(subject = 'Quarterly filing update') {
  const link = await screen.findByRole('button', { name: subject });
  fireEvent.click(link);
  await screen.findByTestId('reconciliation-browse-two-pane');
}

describe('ReconciliationWorkspace', () => {
  beforeEach(() => {
    mockAuthenticatedFetch.mockReset();
    wireAuth();
  });
  afterEach(() => {
    // @ts-expect-error - test cleanup of a global test double
    delete window.Xrm;
    jest.restoreAllMocks();
  });

  it('renders the framework grid via configId', async () => {
    renderWorkspace();
    expect(await screen.findByRole('grid')).toBeInTheDocument();
    expect(screen.getByText('Quarterly filing update')).toBeInTheDocument();
  });

  it('opens the browse shell (two-pane + A6 PanelSplitter) on row-open; navigateTo does NOT run', async () => {
    const navigateTo = jest.fn();
    // @ts-expect-error - minimal Xrm shim for the default-navigateTo negative assertion
    window.Xrm = { Navigation: { navigateTo } };

    renderWorkspace();
    await openFirstRow();

    // The reader reflects the opened row.
    expect((await screen.findAllByText('Quarterly filing update')).length).toBeGreaterThan(0);
    // A6 — the drag-resize splitter is present (role="separator").
    //
    // Task 092, 2026-10-04 — traced, not just load-shrugged: `openFirstRow()`
    // (above) already awaits `findByTestId('reconciliation-browse-two-pane')`,
    // and `<PanelSplitter>` is an UNCONDITIONAL sibling of the reader content
    // inside that SAME container in `ReconciliationBrowseShell.tsx` (both
    // commit in one React render — no Suspense boundary, no conditional
    // gate on `current`/`queue` between them). So this is not a distinct
    // render-order bug to fix in the component; it's this assertion's own
    // wait budget. `findByRole`'s default 1000ms timeout occasionally isn't
    // enough for that single commit (layout effects + Griffel style
    // injection) to land under host CPU contention — measured 29/30 passing
    // in isolation with a concurrent `dotnet build` running on the same
    // machine throughout (vs ~87-93% during heavier multi-process
    // contention earlier); see the PR body for the full measurement
    // history, including whether a fully idle run was achieved. Explicit
    // `{ timeout: 4000 }` — the SAME budget already used for this reason
    // elsewhere in this test family (e.g.
    // `ConversationView.forward.test.tsx`'s `findByRole('alertdialog', …,
    // { timeout: 4000 })`) — rather than a global jest/testing-library
    // timeout change.
    //
    // Nightly #1906 (client-tests, 2026-10-15) — the actual failure was NOT the wait
    // budget: the splitter IS in the DOM, but the SprkModal's Fluent `DialogSurface`
    // carries `aria-hidden="true"` (tabster modalizer never activated — `activeId`
    // undefined — because jsdom focuses the surface before the modalizer API is
    // initialised; jsdom-only — in a real browser the surface is not aria-hidden,
    // verified 2026-10-15; .claude/FAILURE-MODES.md G-21). Testing Library's default role query
    // skips an aria-hidden subtree, so it can never find the splitter here no matter
    // how long it waits. The assertion is "the splitter is rendered inside the
    // two-pane body", so query the hidden-inclusive tree, scoped to that container.
    const twoPane = screen.getByTestId('reconciliation-browse-two-pane');
    expect(within(twoPane).getByRole('separator', { name: 'Resize panels', hidden: true })).toBeInTheDocument();
    // ADR-012 — the workspace's injected onRecordOpen handled it; no Xrm navigate.
    expect(navigateTo).not.toHaveBeenCalled();
  });

  it('NFR-10 — gates Fields/Tasks tabs until a Related-to record is confirmed', async () => {
    renderWorkspace({ resolveRegarding: () => null });
    await openFirstRow();

    expect(screen.getByTestId('reconcile-tab-fields')).toBeDisabled();
    expect(screen.getByTestId('reconcile-tab-tasks')).toBeDisabled();
  });

  it('enables Fields once a regarding is resolved and a Fields Accept invokes the apply path', async () => {
    renderWorkspace({ resolveRegarding: () => REGARDING });
    await openFirstRow();

    const fieldsTab = screen.getByTestId('reconcile-tab-fields');
    expect(fieldsTab).not.toBeDisabled();
    fireEvent.click(fieldsTab);

    // The real FieldUpdateReconcileTab loads the confirmed record's proposal.
    const card = await screen.findByTestId('field-reconcile-card');
    fireEvent.click(within(card).getByTestId('field-reconcile-accept'));

    await waitFor(() =>
      expect(mockAuthenticatedFetch).toHaveBeenCalledWith(
        '/communications/proposals/rl-1/apply',
        expect.objectContaining({ method: 'POST' })
      )
    );
    const applyCall = mockAuthenticatedFetch.mock.calls.find(c => String(c[0]).endsWith('/apply'));
    expect(JSON.parse(applyCall![1].body)).toEqual({ overrideValue: '2026-08-15' });
  });

  it('NFR-11 — a Fields citation click lifts the citation into the shell reader (highlight)', async () => {
    renderWorkspace({ resolveRegarding: () => REGARDING });
    await openFirstRow();

    fireEvent.click(screen.getByTestId('reconcile-tab-fields'));
    fireEvent.click(await screen.findByTestId('field-reconcile-citation'));

    // The shell reader highlights the exact cited passage (task 054 / NFR-11).
    const mark = await screen.findByTestId('citation-highlight-mark');
    expect(mark).toHaveTextContent('quarterly filing draft');
  });

  it('renders the full EmailConnectionsReview INLINE in the Related-to tab (UAT Fix #2 — not the RelatedToCell modal)', async () => {
    const resolveReview = () =>
      ({
        communicationId: COMM_ID,
        writeContext: { webApi: {}, hostEntity: ENTITY_NAME, hostRecordId: COMM_ID },
      }) as unknown as EmailConnectionsReviewProps;

    renderWorkspace({ resolveReview, resolveRegarding: () => null });
    await openFirstRow();

    // The browse tab renders the FULL review surface inline — same as the email form —
    // NOT the compact RelatedToCell hidden behind a "Requires review" + open-picker modal.
    const tabBody = await screen.findByTestId('reconcile-tab-body');
    expect(within(tabBody).getByTestId('email-connections-review')).toBeInTheDocument();
    // The manual "Lookup Records" pane is present inline (the side-pane the email page shows).
    expect(within(tabBody).getByTestId('link-another-record')).toBeInTheDocument();
    // And the old modal-behind-a-picker affordance is gone from the tab body.
    expect(within(tabBody).queryByTestId('related-to-open-picker')).not.toBeInTheDocument();
  });

  // Item 2 (owner UAT 2026-08-19): the "Email Review views" now render INSIDE the grid's
  // native toolbar selector (via DataGrid `externalViews`), not in a separate bar above.
  it('passes the Email Review views into the grid toolbar selector with the default view active', async () => {
    renderWorkspace({
      views: [
        { id: 'view-needs-review', name: 'Needs Review', isDefault: true },
        { id: 'view-all', name: 'Email Review All' },
        { id: 'view-completed', name: 'Email Review Completed' },
      ],
    });

    // The grid's native ViewSelector shows the active (default) reconciliation view.
    expect(await screen.findByLabelText(/Select view \(currently Needs Review\)/)).toBeInTheDocument();
  });

  it('omitting `views` renders no Email-Review view selector in the toolbar', async () => {
    renderWorkspace();
    await screen.findByTestId('reconciliation-workspace');
    // The reconciliation view names only reach the toolbar via `externalViews`.
    expect(screen.queryByText('Email Review All')).not.toBeInTheDocument();
    expect(screen.queryByText('Email Review Completed')).not.toBeInTheDocument();
  });

  describe('"Submit as request" card (intake-pipeline-r1 task 041)', () => {
    const NEXT_ID = 'comm-open-2';
    const rows = () => [makeRow(), makeRow({ sprk_communicationid: NEXT_ID, sprk_subject: 'Second email' })];
    const suggestion = (communicationId: string, file: string) => ({
      communicationId,
      kind: 'submit-as-request',
      reviewLogId: `rl-${communicationId}`,
      attachmentNames: [file],
      attachmentCount: 1,
      requestExists: false,
    });
    const answer = (items: unknown[]) => ({
      ok: true,
      status: 200,
      json: async () => ({ items, count: items.length }),
    });
    const reads = () =>
      mockAuthenticatedFetch.mock.calls.map(c => String(c[0])).filter(url => url.includes('?communicationId='));

    it('is shown above the tabs while Fields and Tasks are gated', async () => {
      wireAuth([suggestion(COMM_ID, 'first.docx')]);
      renderWorkspace({ resolveRegarding: () => null });
      await openFirstRow();

      const card = await screen.findByTestId('submit-as-request-card');
      expect(screen.getByTestId('reconcile-tab-fields')).toBeDisabled();
      const tab = screen.getByTestId('reconcile-tab-related');
      expect(card.compareDocumentPosition(tab) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    });

    it('reads again for the next email', async () => {
      mockAuthenticatedFetch.mockImplementation(async (url: string) =>
        answer(
          url.endsWith(COMM_ID)
            ? [suggestion(COMM_ID, 'first.docx')]
            : url.endsWith(NEXT_ID)
              ? [suggestion(NEXT_ID, 'second.docx')]
              : []
        )
      );
      renderWorkspace({}, rows());
      await openFirstRow();
      expect(await screen.findByText('first.docx')).toBeInTheDocument();

      fireEvent.click(screen.getByRole('button', { name: 'Next record', hidden: true }));

      expect(await screen.findByText('second.docx')).toBeInTheDocument();
      expect(screen.queryByText('first.docx')).not.toBeInTheDocument();
      expect(reads()).toEqual([
        `/communications/queue-feed?communicationId=${COMM_ID}`,
        `/communications/queue-feed?communicationId=${NEXT_ID}`,
      ]);
    });

    it('ignores the late answer for the email the reviewer has left', async () => {
      let release: (value: unknown) => void = () => {};
      mockAuthenticatedFetch.mockImplementation((url: string) =>
        url.endsWith(`?communicationId=${COMM_ID}`)
          ? new Promise(resolve => (release = resolve))
          : Promise.resolve(answer(url.endsWith(NEXT_ID) ? [suggestion(NEXT_ID, 'second.docx')] : []))
      );
      renderWorkspace({}, rows());
      await openFirstRow();
      fireEvent.click(screen.getByRole('button', { name: 'Next record', hidden: true }));
      expect(await screen.findByText('second.docx')).toBeInTheDocument();

      await act(async () => release(answer([suggestion(COMM_ID, 'first.docx')])));

      expect(screen.getByText('second.docx')).toBeInTheDocument();
      expect(screen.queryByText('first.docx')).not.toBeInTheDocument();
    });
  });

  describe('Invoice tab (ebilling-r1 task 118)', () => {
    /** An OData read: the email's attachment rows, then the documents' file flags. */
    function odataFor(attachmentNames: string[]) {
      return {
        retrieveMultipleRecords: jest.fn(async (entity: string) => {
          if (entity === 'sprk_communicationattachment') {
            return {
              entities: attachmentNames.map((name, i) => ({
                sprk_communicationattachmentid: `aaaaaaaa-0000-0000-0000-00000000000${i + 1}`,
                sprk_name: name,
                sprk_attachmenttype: 100000000,
                _sprk_document_value: `dddddddd-0000-0000-0000-00000000000${i + 1}`,
              })),
            };
          }
          if (entity === 'sprk_document') {
            return {
              entities: attachmentNames.map((_n, i) => ({
                sprk_documentid: `dddddddd-0000-0000-0000-00000000000${i + 1}`,
                sprk_hasfile: true,
                sprk_graphitemid: `item-${i + 1}`,
              })),
            };
          }
          return { entities: [] };
        }),
      };
    }

    it('offers an "Invoice" tab when the email has a PDF attachment, and it opens the one Submit Invoice flow', async () => {
      const dataService = odataFor(['invoice-2026.pdf', 'cover.docx']);
      renderWorkspace({ dataService });
      await openFirstRow();

      const tab = await screen.findByTestId('reconcile-tab-invoice');
      expect(tab).toHaveTextContent('Invoice');
      fireEvent.click(tab);
      expect(await screen.findByTestId('invoice-submit-tab')).toBeInTheDocument();
      expect(await screen.findByTestId('submit-invoice-flow')).toBeInTheDocument();
    });

    it('reads the email attachments once: the tab-presence probe is not repeated and the opened tab reuses its list', async () => {
      const dataService = odataFor(['invoice-2026.pdf', 'cover.docx']);
      renderWorkspace({ dataService });
      await openFirstRow();

      fireEvent.click(await screen.findByTestId('reconcile-tab-invoice'));
      // The flow lists the cached attachments (a text span; no second read).
      await waitFor(() =>
        expect(screen.getAllByText('invoice-2026.pdf', { selector: 'span' }).length).toBeGreaterThanOrEqual(1)
      );
      const attachmentReads = (dataService.retrieveMultipleRecords as jest.Mock).mock.calls.filter(
        c => c[0] === 'sprk_communicationattachment'
      );
      expect(attachmentReads).toHaveLength(1);
    });

    it('negative: no "Invoice" tab when the email has no PDF attachment', async () => {
      const dataService = odataFor(['cover.docx', 'logo.png']);
      renderWorkspace({ dataService });
      await openFirstRow();
      await waitFor(() => expect(dataService.retrieveMultipleRecords).toHaveBeenCalled());
      // Let the best-effort attachment probe settle before asserting absence.
      await waitFor(() =>
        expect(dataService.retrieveMultipleRecords).toHaveBeenCalledWith('sprk_document', expect.any(String))
      );
      expect(screen.queryByTestId('reconcile-tab-invoice')).not.toBeInTheDocument();
    });

    it('negative: no "Invoice" tab when the attachment read fails (best-effort, never a broken dialog)', async () => {
      const dataService = { retrieveMultipleRecords: jest.fn().mockRejectedValue(new Error('boom')) };
      renderWorkspace({ dataService });
      await openFirstRow();
      await waitFor(() => expect(dataService.retrieveMultipleRecords).toHaveBeenCalled());
      expect(screen.queryByTestId('reconcile-tab-invoice')).not.toBeInTheDocument();
      expect(screen.getByTestId('reconcile-tab-fields')).toBeInTheDocument();
    });

    it('the Invoice tab is reachable while Fields/Tasks are gated (no confirmed Related-to is needed)', async () => {
      const dataService = odataFor(['invoice-2026.pdf']);
      renderWorkspace({ dataService, resolveRegarding: () => null });
      await openFirstRow();
      const tab = await screen.findByTestId('reconcile-tab-invoice');
      expect(tab).not.toBeDisabled();
      expect(screen.getByTestId('reconcile-tab-fields')).toBeDisabled();
    });
  });
});
