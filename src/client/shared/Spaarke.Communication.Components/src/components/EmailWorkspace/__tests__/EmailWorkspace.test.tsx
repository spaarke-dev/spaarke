/**
 * EmailWorkspace.test.tsx
 *
 * Smoke + dual-mount-parity tests for `<EmailWorkspace />` (email-
 * communication-solution-r5 task 040, spec FR-01 / NFR-06 / Success
 * Criterion 1). Verifies the composition renders the two-pane surface,
 * selection wires the correct id through the Phase-3 sub-views, dark mode
 * renders cleanly (ADR-021), and the closed negative set holds: no mount-
 * specific branching, no self-mounted `FluentProvider`, no `as
 * React.ComponentType` cast, no `ComponentFramework` import (NFR-05).
 */
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { FluentProvider, webDarkTheme, webLightTheme } from '@fluentui/react-components';

// `EmailBodyView` (task 033, mounted by this component's `renderBody` slot)
// imports the free-function `authenticatedFetch` from `@spaarke/auth` as its
// DEFAULT (this workspace supplies its own via props, but the module-level
// import still executes at load time). This package never calls `initAuth()`,
// so the real function throws — mock it, mirroring `EmailBodyView.test.tsx`.
jest.mock('@spaarke/auth', () => ({
  authenticatedFetch: jest.fn(),
}));

import { EmailWorkspace } from '../EmailWorkspace';
import type { EmailWorkspaceProps } from '../EmailWorkspace.types';
import type {
  IDataverseClient,
  IDataService,
  INavigationService,
  SavedQuerySummary,
  SavedQueryResult,
} from '@spaarke/ui-components';

// jsdom has no `ResizeObserver` implementation; Fluent's `MessageBar` reflow
// hook (used by `EmailViewSelector`'s error state and `EmailConnectionsReview`)
// needs one — mirrors the stub already established in the task-035 test suite.
beforeAll(() => {
  if (typeof (global as unknown as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
    class ResizeObserverStub {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    }
    (global as unknown as { ResizeObserver: unknown }).ResizeObserver = ResizeObserverStub;
  }
});

beforeEach(() => {
  window.localStorage.clear();
});

const COMMUNICATION_ID = '11111111-1111-1111-1111-111111111111';

const VIEW_SUMMARY: SavedQuerySummary = {
  id: 'view-1',
  name: 'Email — Inbox',
  isDefault: true,
  queryType: 0,
};

const VIEW_RESULT: SavedQueryResult = {
  entityName: 'sprk_communication',
  fetchXml: '<fetch><entity name="sprk_communication"></entity></fetch>',
  layoutXml: '<grid/>',
  name: 'Email — Inbox',
};

const VIEW_ROW = {
  sprk_communicationid: COMMUNICATION_ID,
  sprk_from: 'jane.doe@example.com',
  sprk_subject: 'Quarterly filing update',
  sprk_body: '<p>Please find attached the <b>latest draft</b> for review.</p>',
  sprk_receiveddate: '2026-07-20T10:00:00Z',
  sprk_communicationtype: 100000000,
};

const FULL_RECORD: Record<string, unknown> = {
  sprk_communicationid: COMMUNICATION_ID,
  sprk_subject: 'Quarterly filing update',
  sprk_from: 'jane.doe@example.com',
  sprk_to: 'legal-team@example.com',
  sprk_body: '<p>Please find attached the <b>latest draft</b> for review.</p>',
  sprk_regardingrecordname: 'Acme v Beta',
  sprk_associationstatus: 100000001,
  sprk_associationprovenance: null,
  sprk_ismonitored: true,
  sprk_ishighpriority: false,
  sprk_accesspermission: 100000000,
};

function makeDataverseClient(): IDataverseClient {
  return {
    retrieveSavedQuery: jest.fn().mockResolvedValue(VIEW_RESULT),
    retrieveSavedQueriesForEntity: jest.fn().mockResolvedValue([VIEW_SUMMARY]),
    retrieveEntityMetadata: jest.fn().mockResolvedValue({
      primaryIdAttribute: 'sprk_communicationid',
      primaryNameAttribute: 'sprk_subject',
      attributes: {},
    }),
    retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [VIEW_ROW], moreRecords: false }),
    retrieveRecord: jest.fn().mockResolvedValue(VIEW_ROW),
  };
}

function makeDataService(): IDataService {
  return {
    createRecord: jest.fn().mockResolvedValue(COMMUNICATION_ID),
    retrieveRecord: jest.fn().mockResolvedValue(FULL_RECORD),
    // Backs BOTH the `.eml` archive-document lookup (no archive → degrade to
    // `sprk_body`, task 033) and `EmailReadingAttachments`' attachment list
    // (empty → empty state) — an empty result is a safe default for either.
    retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
    updateRecord: jest.fn().mockResolvedValue(undefined),
    deleteRecord: jest.fn().mockResolvedValue(undefined),
  };
}

function makeNavigationService(): INavigationService {
  return {
    openRecord: jest.fn().mockResolvedValue(undefined),
    openRecordModal: jest.fn().mockResolvedValue(undefined),
    openDialog: jest.fn().mockResolvedValue({ confirmed: true }),
    closeDialog: jest.fn(),
    openLookup: jest.fn().mockResolvedValue([]),
  };
}

function makeWebApi(): EmailWorkspaceProps['webApi'] {
  return {
    updateRecord: jest.fn().mockResolvedValue({}),
    retrieveMultipleRecords: jest.fn().mockResolvedValue({ entities: [] }),
  } as unknown as EmailWorkspaceProps['webApi'];
}

function baseProps(overrides: Partial<EmailWorkspaceProps> = {}): EmailWorkspaceProps {
  return {
    dataverseClient: makeDataverseClient(),
    dataService: makeDataService(),
    navigationService: makeNavigationService(),
    webApi: makeWebApi(),
    authenticatedFetch: jest
      .fn()
      .mockResolvedValue({ ok: true, status: 200, text: async () => '<p>rendered</p>' } as unknown as Response),
    bffBaseUrl: 'https://bff.example.com',
    ...overrides,
  };
}

function renderWorkspace(overrides: Partial<EmailWorkspaceProps> = {}, theme = webLightTheme) {
  return render(
    <FluentProvider theme={theme}>
      <EmailWorkspace {...baseProps(overrides)} />
    </FluentProvider>
  );
}

describe('EmailWorkspace', () => {
  it('composes the two-pane surface and auto-selects the first email on load (owner UAT R2 item 3)', async () => {
    renderWorkspace();

    // The card renders in the left list...
    const listPane = await screen.findByTestId('email-list-pane');
    expect(await within(listPane).findByText('Quarterly filing update')).toBeInTheDocument();
    expect(screen.getByTestId('email-workspace')).toBeInTheDocument();
    expect(screen.getByTestId('email-reading-pane')).toBeInTheDocument();
    // ...and the first email is auto-selected (item 3): the reading header paints
    // and the "Select an email" placeholder is gone — no user click required.
    expect(await screen.findByTestId('email-reading-header')).toBeInTheDocument();
    expect(screen.queryByText('Select an email')).not.toBeInTheDocument();
  });

  it('single-record mode (hideList + id) hides ALL list chrome — the list pane AND the view-selector row — so it reads as one email, not the workspace (owner UAT 2026-07-31)', async () => {
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID });

    // The reading pane still renders the pre-selected email...
    expect(await screen.findByTestId('email-reading-pane')).toBeInTheDocument();
    // ...but the list chrome is gone: no card list AND no "Email — Inbox" view selector.
    expect(screen.queryByTestId('email-list-pane')).not.toBeInTheDocument();
    expect(screen.queryByText('Email — Inbox')).not.toBeInTheDocument();
  });

  it('list mode still renders the view-selector row (regression guard for the single-mode hide)', async () => {
    renderWorkspace();
    expect(await screen.findByText('Email — Inbox')).toBeInTheDocument();
    expect(await screen.findByTestId('email-list-pane')).toBeInTheDocument();
  });

  it('auto-selects the FIRST of several rows and drives the per-selection read for it (owner UAT R2 item 3)', async () => {
    const ROW_A = {
      ...VIEW_ROW,
      sprk_communicationid: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
      sprk_subject: 'First email',
    };
    const ROW_B = {
      ...VIEW_ROW,
      sprk_communicationid: 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
      sprk_subject: 'Second email',
    };
    const dataverseClient = makeDataverseClient();
    (dataverseClient.retrieveMultipleRecords as jest.Mock).mockResolvedValue({
      entities: [ROW_A, ROW_B],
      moreRecords: false,
    });
    const dataService = makeDataService();

    renderWorkspace({ dataverseClient, dataService });

    // The per-selection record read fires for the FIRST row's id — the first email
    // is auto-selected on load, not a later one and not none.
    await waitFor(() =>
      expect(dataService.retrieveRecord).toHaveBeenCalledWith(
        'sprk_communication',
        'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'
      )
    );
  });

  it('selecting a card paints the header from the record and swaps the body into the reading pane', async () => {
    renderWorkspace();

    // Click the card in the LEFT list (the subject now also appears in the reading
    // pane once auto-selected, so scope the click to the list pane to stay unambiguous).
    const listPane = await screen.findByTestId('email-list-pane');
    fireEvent.click(await within(listPane).findByText('Quarterly filing update'));

    // Title bar paints from the record (EmailReadingHeader) — the subject appears
    // on its own light-gray row (no tracking trio, no from/to/cc/bcc here).
    await waitFor(() => expect(screen.getByTestId('email-reading-header')).toBeInTheDocument());
    // The tracking trio was REMOVED from the reading pane entirely (redesign).
    expect(screen.queryByTestId('email-tracking-panel')).not.toBeInTheDocument();
    // Recipients block reflects the record's From/To — Cc/Bcc rows are absent
    // since FULL_RECORD carries neither (the mapping reads them defensively from
    // the same no-`$select` read, never throwing).
    const recipients = await screen.findByTestId('email-recipients');
    expect(within(recipients).getByText('jane.doe@example.com')).toBeInTheDocument();
    expect(within(recipients).getByText('legal-team@example.com')).toBeInTheDocument();
    expect(within(recipients).queryByText('Cc')).not.toBeInTheDocument();
    expect(within(recipients).queryByText('Bcc')).not.toBeInTheDocument();
    // Body degrades to sanitized `sprk_body` (no `.eml` archive in this fixture — a normal
    // state) — scope to the reading pane since the left card list's preview text also
    // contains a snippet of the same sentence.
    const readingPane = screen.getByTestId('email-reading-pane');
    await waitFor(() => expect(within(readingPane).getByText(/latest draft/i)).toBeInTheDocument());
    // "Open full form" was removed from the toolbar per owner UAT (2026-07-29).
    expect(screen.queryByRole('button', { name: 'Open full form' })).not.toBeInTheDocument();
    // The collapsible sections render with their headers. "Related to" is the
    // merged association section (open by default) that BOTH shows the primary
    // association state and resolves it — the old separate "Association" section
    // is gone (single-primary redesign 2026-07-29).
    expect(screen.getByText('Attachments')).toBeInTheDocument();
    expect(screen.getByText('Related to')).toBeInTheDocument();
    expect(screen.queryByText('Association')).not.toBeInTheDocument();
    // "Related to" is open by default, so the redesigned resolver is already
    // mounted; with no engine provenance in this fixture it shows the candidate
    // slots + the "Link another record" affordance.
    expect(await screen.findByTestId('email-connections-review')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /link another record/i })).toBeInTheDocument();
  });

  it('renders a Subject line directly above the message body (owner UAT #4)', async () => {
    renderWorkspace();

    const listPane = await screen.findByTestId('email-list-pane');
    fireEvent.click(await within(listPane).findByText('Quarterly filing update'));

    // A dedicated subject line lives in the body region (above EmailBodyView),
    // carrying the same subject value the title bar shows (populated once the
    // per-selection record read resolves).
    await waitFor(() => expect(screen.getByTestId('email-body-subject')).toHaveTextContent('Quarterly filing update'));
  });

  it('collapses the "Related to" section by default once the primary is CONFIRMED (owner UAT #7)', async () => {
    const dataService = makeDataService();
    // Resolved association status → confirmed (🟢). The section starts collapsed.
    (dataService.retrieveRecord as jest.Mock).mockResolvedValue({
      ...FULL_RECORD,
      sprk_associationstatus: 100000000,
    });

    renderWorkspace({ dataService });
    const listPane = await screen.findByTestId('email-list-pane');
    fireEvent.click(await within(listPane).findByText('Quarterly filing update'));

    await waitFor(() =>
      expect(screen.getByTestId('section-toggle-related-to')).toHaveAttribute('aria-expanded', 'false')
    );
    // Collapsed → the resolver body is not mounted.
    expect(screen.queryByTestId('email-connections-review')).not.toBeInTheDocument();
  });

  it('given a selected card WITH a `.eml` archive, resolves the archive document id and renders the server-rendered body (loading→loaded transition)', async () => {
    const EML_DOCUMENT_ID = '99999999-9999-9999-9999-999999999999';
    const authenticatedFetch = jest.fn().mockResolvedValue({
      ok: true,
      status: 200,
      text: async () => '<p>Server-rendered .eml content</p>',
    } as unknown as Response);

    const dataService = makeDataService();
    // Resolve the `.eml` archive lookup (`sprk_document`, `sprk_isemailarchive = true`) to a real id
    // instead of the default empty-result stub — this is the acceptance-criterion-3 "WITH a `.eml`
    // archive" path (the base fixture in the prior test exercises the archive-LESS degrade path).
    (dataService.retrieveMultipleRecords as jest.Mock).mockResolvedValue({
      entities: [{ sprk_documentid: EML_DOCUMENT_ID }],
    });

    renderWorkspace({ dataService, authenticatedFetch });

    const listPane = await screen.findByTestId('email-list-pane');
    fireEvent.click(await within(listPane).findByText('Quarterly filing update'));

    // Loading: a skeleton renders while the eml-render fetch is in flight (EmailBodyView, task 033).
    // Loaded: the resolved archive id flows through to `EmailBodyView`, which calls `authenticatedFetch`
    // against the `eml-render` endpoint for THAT document id — proving the wiring (not a re-test of
    // EmailBodyView's own render-branch logic, already covered by its task-033 suite).
    await waitFor(() => expect(authenticatedFetch).toHaveBeenCalledWith(`/documents/${EML_DOCUMENT_ID}/eml-render`));
    // Server HTML lands in the sandboxed iframe's `srcdoc` (EmailBodyView, task 033 —
    // content is NOT queryable via RTL text matchers since it's inside a real iframe).
    const iframe = await screen.findByTestId('email-body-iframe');
    expect(iframe.getAttribute('srcdoc')).toContain('Server-rendered .eml content');
    expect(iframe).toHaveAttribute('sandbox', '');
  });

  it('dual-mount parity: two independent host wrappers around the SAME component render an identical surface', async () => {
    const props = baseProps();
    const first = render(
      <FluentProvider theme={webLightTheme}>
        <div data-testid="widget-host-wrapper">
          <EmailWorkspace {...props} />
        </div>
      </FluentProvider>
    );
    // Await a SETTLED reading-pane marker (item 3 auto-selects the first email, so
    // both mounts reach the same loaded state before we snapshot the HTML).
    await within(await screen.findByTestId('email-reading-pane')).findByText(/latest draft/i);
    const widgetHtml = first.container.querySelector('[data-testid="email-workspace"]')?.outerHTML;
    first.unmount();

    const second = render(
      <FluentProvider theme={webLightTheme}>
        <main data-testid="code-page-host-wrapper">
          <EmailWorkspace {...baseProps()} />
        </main>
      </FluentProvider>
    );
    await within(await screen.findByTestId('email-reading-pane')).findByText(/latest draft/i);
    const codePageHtml = second.container.querySelector('[data-testid="email-workspace"]')?.outerHTML;

    // Now that item 3 auto-loads the reading pane, the surface mounts Fluent
    // components (Menu / CollapsibleSection) that mint INSTANCE-SCOPED `useId`
    // values — those legitimately differ between two sequential mounts and are not
    // a parity break. Strip the generated-id attributes before comparing so the
    // assertion tests structural parity (NFR-06), not id-counter timing.
    const stripVolatileIds = (html: string | undefined): string =>
      (html ?? '').replace(
        /\s(?:id|for|aria-controls|aria-labelledby|aria-describedby|aria-owns|aria-activedescendant)="[^"]*"/g,
        ''
      );

    expect(widgetHtml).toBeTruthy();
    expect(stripVolatileIds(widgetHtml)).toEqual(stripVolatileIds(codePageHtml));
  });

  it('the left-list Refresh button re-runs the active view fetch (owner UAT 2026-08-03 Item 2)', async () => {
    const dataverseClient = makeDataverseClient();
    renderWorkspace({ dataverseClient });

    // Initial load runs the active view's FetchXML once.
    const listPane = await screen.findByTestId('email-list-pane');
    expect(await within(listPane).findByText('Quarterly filing update')).toBeInTheDocument();
    await waitFor(() => expect(dataverseClient.retrieveMultipleRecords).toHaveBeenCalledTimes(1));

    // Clicking Refresh re-runs the SAME view's FetchXML (no view change) — the
    // rows-fetch fires a second time.
    fireEvent.click(within(listPane).getByRole('button', { name: 'Refresh' }));
    await waitFor(() => expect(dataverseClient.retrieveMultipleRecords).toHaveBeenCalledTimes(2));
  });

  it('renders correctly under a dark FluentProvider theme (ADR-021) with no console errors', async () => {
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => {});
    renderWorkspace({}, webDarkTheme);

    // First email auto-selects (item 3) → the reading header paints in dark mode
    // with no console errors, no user click required.
    await waitFor(() => expect(screen.getByTestId('email-reading-header')).toBeInTheDocument());

    expect(errorSpy).not.toHaveBeenCalled();
    errorSpy.mockRestore();
  });
});

describe('Save to SharePoint: attachments the archive refused (PR #2248)', () => {
  /** An authenticatedFetch whose archive POST answers `archiveResult`; every other call is the rendered-body read. */
  function fetchAnswering(archiveResult: Record<string, unknown>): jest.Mock {
    return jest
      .fn()
      .mockImplementation(async (url: string) =>
        String(url).endsWith('/archive')
          ? ({ ok: true, status: 200, json: async () => archiveResult } as unknown as Response)
          : ({ ok: true, status: 200, text: async () => '<p>rendered</p>' } as unknown as Response)
      );
  }

  async function saveToSharePoint(authenticatedFetch: jest.Mock): Promise<void> {
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID, authenticatedFetch });
    fireEvent.click(await screen.findByRole('button', { name: 'Save to SharePoint' }));
    await waitFor(() =>
      expect(authenticatedFetch).toHaveBeenCalledWith(`/communications/${COMMUNICATION_ID}/archive`, { method: 'POST' })
    );
  }

  it('says how many attachments could not be verified and were not saved', async () => {
    const authenticatedFetch = fetchAnswering({
      alreadyArchived: true,
      attachmentDocumentsCreated: 1,
      attachmentsRefusedUnverified: 2,
    });

    await saveToSharePoint(authenticatedFetch);

    expect(await screen.findByTestId('archive-refused-notice')).toHaveTextContent(
      '2 attachments could not be verified and were not saved.'
    );
  });

  it('shows nothing when no attachment was refused', async () => {
    const authenticatedFetch = fetchAnswering({
      alreadyArchived: false,
      attachmentDocumentsCreated: 1,
      attachmentsRefusedUnverified: 0,
    });

    await saveToSharePoint(authenticatedFetch);

    // The record re-read after a successful archive is the last thing the handler does.
    await waitFor(() => expect(screen.getByTestId('email-reading-header')).toBeInTheDocument());
    expect(screen.queryByTestId('archive-refused-notice')).not.toBeInTheDocument();
    expect(screen.queryByTestId('archive-failure-notice')).not.toBeInTheDocument();
  });
});

describe('Save to SharePoint: a refused save is shown, not only logged (ISS-010 part E run 3)', () => {
  const IN_PROGRESS = {
    type: 'https://spaarke.com/errors/archive_in_progress',
    title: 'Archive in progress',
    detail: 'This email is being saved to SharePoint already. Try again shortly.',
    status: 409,
    extensions: { code: 'archive_in_progress' },
  };

  /** An authenticatedFetch whose archive POST fails as `failure` (a thrown ApiError, as `@spaarke/auth` does, or a non-ok answer). */
  function fetchFailing(
    failure: { thrown: true; status: number; problem: unknown } | { thrown: false; status: number; problem: unknown }
  ): jest.Mock {
    return jest.fn().mockImplementation(async (url: string) => {
      if (!String(url).endsWith('/archive'))
        return { ok: true, status: 200, text: async () => '<p>rendered</p>' } as unknown as Response;
      if (failure.thrown)
        throw Object.assign(new Error(`HTTP ${failure.status}`), {
          name: 'ApiError',
          status: failure.status,
          problemDetails: failure.problem,
        });
      return { ok: false, status: failure.status, json: async () => failure.problem } as unknown as Response;
    });
  }

  async function saveToSharePoint(authenticatedFetch: jest.Mock): Promise<HTMLElement> {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID, authenticatedFetch });
    fireEvent.click(await screen.findByRole('button', { name: 'Save to SharePoint' }));
    return screen.findByTestId('archive-failure-notice');
  }

  afterEach(() => jest.restoreAllMocks());

  it.each([true, false])(
    'a 409 archive_in_progress says the email is already being saved, not "failed" (thrown: %s)',
    async thrown => {
      const notice = await saveToSharePoint(fetchFailing({ thrown, status: 409, problem: IN_PROGRESS }));

      expect(notice).toHaveTextContent('This email is being saved to SharePoint already. Try again shortly.');
      expect(notice).not.toHaveTextContent(/failed/i);
    }
  );

  it('any other refusal shows the server detail as a failure', async () => {
    const notice = await saveToSharePoint(
      fetchFailing({ thrown: true, status: 403, problem: { detail: 'You cannot add documents to this email.' } })
    );

    expect(notice).toHaveTextContent('Save to SharePoint failed (403): You cannot add documents to this email.');
  });
});

describe("The confirmed chip's remove uses the host's CURRENT fetch (task 158 part 3d)", () => {
  /** A fetch that answers the filing PATCH (204, and the status-only one 200) and every other call as the rendered body. */
  function fetchAnsweringTheFiling(): jest.Mock {
    return jest.fn().mockImplementation(async (url: string, init?: RequestInit) =>
      String(url).includes('/filing')
        ? ({
            ok: true,
            status: String(init?.body ?? '').includes('sprk_associationstatus') ? 200 : 204,
            json: async () => ({ documentsLeftBehind: 0 }),
            text: async () => '',
          } as unknown as Response)
        : ({ ok: true, status: 200, text: async () => '<p>rendered</p>' } as unknown as Response)
    );
  }

  const filingCalls = (fetchFn: jest.Mock): unknown[][] =>
    fetchFn.mock.calls.filter(([url]) => String(url).includes(`/communications/${COMMUNICATION_ID}/filing`));

  it('a re-render with a new authenticatedFetch sends the remove through the new one, never the old one', async () => {
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    const dataService = makeDataService();
    // Resolved → the confirmed chip (with its remove) is in the "Related to" header.
    (dataService.retrieveRecord as jest.Mock).mockResolvedValue({ ...FULL_RECORD, sprk_associationstatus: 100000000 });
    const props = baseProps({ hideList: true, initialSelectedId: COMMUNICATION_ID, dataService });
    const oldFetch = fetchAnsweringTheFiling();
    const newFetch = fetchAnsweringTheFiling();

    const { rerender } = render(
      <FluentProvider theme={webLightTheme}>
        <EmailWorkspace {...props} authenticatedFetch={oldFetch} />
      </FluentProvider>
    );
    await screen.findByTestId('association-confirmed');

    // The host swaps its fetch (a re-authenticated client, a new runtime config).
    rerender(
      <FluentProvider theme={webLightTheme}>
        <EmailWorkspace {...props} authenticatedFetch={newFetch} />
      </FluentProvider>
    );
    fireEvent.click(within(await screen.findByTestId('association-confirmed')).getByRole('button', { name: 'Remove' }));

    await waitFor(() => expect(filingCalls(newFetch).length).toBeGreaterThan(0));
    expect(filingCalls(oldFetch)).toHaveLength(0);
    jest.restoreAllMocks();
  });
});

describe("The confirmed chip's remove shows what it came to (task 158 fix round 3, item 1)", () => {
  /** A fetch whose filing clear and status reset answer as each test says; every other call is the rendered body. */
  function filingFetch(answers: {
    clear: { status: number; body?: unknown };
    reset: Array<{ status: number; body?: unknown }>;
  }): jest.Mock {
    const resets = [...answers.reset];
    return jest.fn().mockImplementation(async (url: string, init?: RequestInit) => {
      if (!String(url).includes('/filing')) {
        return { ok: true, status: 200, text: async () => '<p>rendered</p>' } as unknown as Response;
      }
      const isReset = String(init?.body ?? '').includes('sprk_associationstatus');
      const answer = isReset ? (resets.shift() ?? { status: 200, body: {} }) : answers.clear;
      const body =
        answer.body ?? (answer.status >= 400 ? { title: 'Forbidden', detail: 'You cannot change this email.' } : {});
      return {
        ok: answer.status >= 200 && answer.status < 300,
        status: answer.status,
        json: async () => body,
        text: async () => JSON.stringify(body),
        headers: new Headers({ 'content-type': 'application/json' }),
      } as unknown as Response;
    });
  }

  const resetCalls = (fetchFn: jest.Mock): unknown[][] =>
    fetchFn.mock.calls.filter(
      ([url, init]) =>
        String(url).includes('/filing') && String((init as RequestInit)?.body ?? '').includes('sprk_associationstatus')
    );

  async function removeThroughTheChip(fetchFn: jest.Mock): Promise<{ dataService: IDataService }> {
    const dataService = makeDataService();
    (dataService.retrieveRecord as jest.Mock).mockResolvedValue({ ...FULL_RECORD, sprk_associationstatus: 100000000 });
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID, dataService, authenticatedFetch: fetchFn });
    fireEvent.click(within(await screen.findByTestId('association-confirmed')).getByRole('button', { name: 'Remove' }));
    return { dataService };
  }

  it('a refused remove is shown as an error, with no retry', async () => {
    const fetchFn = filingFetch({ clear: { status: 403 }, reset: [] });

    await removeThroughTheChip(fetchFn);

    const notice = await screen.findByTestId('association-remove-notice');
    expect(notice.textContent ?? '').not.toBe('');
    expect(screen.queryByTestId('association-remove-status-reset-retry')).toBeNull();
    expect(resetCalls(fetchFn)).toHaveLength(0);
  });

  it('a cleared filing whose status reset fails says so and offers a Retry that resets only the status', async () => {
    const fetchFn = filingFetch({
      clear: { status: 200, body: { documentsLeftBehind: 0 } },
      reset: [{ status: 403 }, { status: 200, body: {} }],
    });

    await removeThroughTheChip(fetchFn);

    const notice = await screen.findByTestId('association-remove-notice');
    expect(notice).toHaveTextContent('The filing was cleared, but the review status was not reset');
    const clearsBefore =
      fetchFn.mock.calls.filter(([url]) => String(url).includes('/filing')).length - resetCalls(fetchFn).length;
    fireEvent.click(screen.getByTestId('association-remove-status-reset-retry'));

    await waitFor(() => expect(resetCalls(fetchFn)).toHaveLength(2));
    const [, init] = resetCalls(fetchFn)[1] as [string, RequestInit];
    expect(JSON.parse(String(init.body))).toEqual({ sprk_associationstatus: null });
    const clearsAfter =
      fetchFn.mock.calls.filter(([url]) => String(url).includes('/filing')).length - resetCalls(fetchFn).length;
    expect(clearsAfter).toBe(clearsBefore);
    await waitFor(() => expect(screen.queryByTestId('association-remove-notice')).toBeNull());
  });

  it('a successful remove shows the documents the clear left behind', async () => {
    const fetchFn = filingFetch({
      clear: { status: 200, body: { documentsLeftBehind: 2 } },
      reset: [{ status: 200, body: {} }],
    });

    await removeThroughTheChip(fetchFn);

    expect(await screen.findByTestId('association-remove-notice')).toHaveTextContent(
      'Undone. 2 documents from this email stayed where they were, because you cannot change them.'
    );
  });
});

describe('Submit Invoice entry points (ebilling-r1 task 118)', () => {
  const DOC_ID = 'dddddddd-0000-0000-0000-000000000001';

  /** Attachment rows for the reading pane and the flow: one flagged PDF. */
  function dataServiceWithPdf(): IDataService {
    const ds = makeDataService();
    (ds.retrieveMultipleRecords as jest.Mock).mockImplementation(async (entity: string) => {
      if (entity === 'sprk_communicationattachment') {
        return {
          entities: [
            {
              sprk_communicationattachmentid: 'aaaaaaaa-0000-0000-0000-000000000001',
              sprk_name: 'invoice-2026.pdf',
              sprk_attachmenttype: 100000000,
              _sprk_document_value: DOC_ID,
            },
          ],
        };
      }
      if (entity === 'sprk_document') {
        // sprk_documenttype 100000001 = Invoice (the profile's flag).
        return {
          entities: [
            { sprk_documentid: DOC_ID, sprk_hasfile: true, sprk_graphitemid: 'item-1', sprk_documenttype: 100000001 },
          ],
        };
      }
      return { entities: [] };
    });
    return ds;
  }

  it('the toolbar says "Submit Invoice" (no "Link Invoice") and opens the flow dialog; no sprk_invoice is created from the UI', async () => {
    const dataService = dataServiceWithPdf();
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID, dataService });

    expect(screen.queryByRole('button', { name: 'Link Invoice' })).not.toBeInTheDocument();
    fireEvent.click(await screen.findByRole('button', { name: 'Submit Invoice' }));

    // The shared flow mounts inside the modal (jsdom marks the surface aria-hidden: query by test id).
    expect(await screen.findByTestId('submit-invoice-flow')).toBeInTheDocument();
    // The flow's marking list names the PDF (a text span; the reading pane lists it as a link button).
    await waitFor(() =>
      expect(screen.getAllByText('invoice-2026.pdf', { selector: 'span' }).length).toBeGreaterThanOrEqual(1)
    );
    expect(dataService.createRecord).not.toHaveBeenCalledWith('sprk_invoice', expect.anything());
  });

  it('a flagged attachment shows the Invoice badge and "Submit as invoice" opens the flow with that PDF marked Invoice', async () => {
    renderWorkspace({ hideList: true, initialSelectedId: COMMUNICATION_ID, dataService: dataServiceWithPdf() });

    expect(await screen.findByTestId('attachment-invoice-badge')).toBeInTheDocument();
    fireEvent.click(await screen.findByTestId('attachment-submit-as-invoice'));

    await screen.findByTestId('submit-invoice-flow');
    await waitFor(() => {
      const group = screen.getAllByRole('radiogroup', { name: 'invoice-2026.pdf', hidden: true });
      const invoice = group[group.length - 1].querySelector(
        'input[type="radio"][value="invoice"]'
      ) as HTMLInputElement | null;
      expect(invoice?.checked).toBe(true);
    });
  });
});

describe('Negative: dual-mount parity + NFR-05 + no self-mounted FluentProvider', () => {
  it('contains no mount-specific branch and mounts no FluentProvider of its own', () => {
    const src = fs.readFileSync(path.join(__dirname, '../EmailWorkspace.tsx'), 'utf8');

    expect(src).not.toMatch(/isWidget|isCodePage/);
    expect(src).not.toMatch(/from ['"]@fluentui\/react-components['"][^;]*FluentProvider/);
    expect(src).not.toMatch(/<FluentProvider/);
  });

  it('imports no PCF ComponentFramework type and introduces no `as React.ComponentType` cast (NFR-05)', () => {
    const files = ['../EmailWorkspace.tsx', '../useEmailWorkspaceRecord.ts', '../EmailWorkspace.mapping.ts'];
    for (const rel of files) {
      const src = fs.readFileSync(path.join(__dirname, rel), 'utf8');
      expect(src).not.toMatch(/ComponentFramework/);
      expect(src).not.toMatch(/as React\.ComponentType</);
      expect(src).not.toMatch(/from ['"]Xrm['"]|window\.Xrm/);
    }
  });
});
