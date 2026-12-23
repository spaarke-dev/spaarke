/**
 * R3 task 054 (FR-24 documents on the detail view, FR-26 delete own) - what the SPA shows and does.
 *
 * What runs for real: `DocumentLibrary`, `EventsCalendar`, `RecordTemplateModal` (R4 task 005; was R3's
 * `RecordDetailModal`) and the six widget bodies,
 * the shared `SprkModal` / `ConfirmModal`, `RecordMessages`, `delete-own` (the creator rule and the failure messages),
 * `web-api-client` (routes) and Fluent v9. What is substituted: the network seam (`bffApiCall` / `bffApiBlob`, answering
 * the external routes and throwing `ApiError` exactly as bff-client builds it: the raw ProblemDetails body is the
 * message), MSAL's `useMsal` (BffAccessState reads it), the shared grid (reports its rows, opens one on click) and two
 * browser-only helpers jsdom lacks.
 *
 * The SERVER is the authority for every one of these actions (task 031 / 032). These tests prove the SPA offers an
 * action only where it should, asks before a delete, reflects the server's answer, and never hides a refusal.
 */
import * as React from 'react';
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const { bffApiCall, bffApiBlob, gridSpecs, gridMounts } = vi.hoisted(() => ({
  bffApiCall: vi.fn(),
  bffApiBlob: vi.fn(),
  /** How many times the fake grid has mounted (a remount is a fresh data read). */
  gridMounts: { count: 0 },
  gridSpecs: {} as Record<
    string,
    { entityName: string; idAttribute: string; nameAttribute: string; rows: Array<Record<string, unknown>> }
  >,
}));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  // `getExternalUserContext` calls the module's own bffApiCall, so it is routed to the substituted seam as well.
  return { ...actual, bffApiCall, bffApiBlob, getExternalUserContext: () => bffApiCall('/api/v1/external/me') };
});

const { loginRedirect } = vi.hoisted(() => ({ loginRedirect: vi.fn() }));
vi.mock('@azure/msal-react', () => ({
  useMsal: () => ({ instance: { loginRedirect }, accounts: [], inProgress: 'none' }),
}));

vi.mock('@spaarke/ui-components/utils/themeStorage', () => ({
  resolveCodePageTheme: () => null,
  setupCodePageThemeListener: () => () => undefined,
}));
// The Documents list's grid (task 023c) is the REAL grid over a stub client serving its committed configuration; the stand-in
// below is every other (widget) grid.
vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

// The shared grid, as in RecordTemplateSections.test.tsx: reports its rows and opens one through `onRecordOpen`.
vi.mock('../src/widgets/ExternalDataGrid', async () => {
  const R = await import('react');
  const { documentsGridOr } = await import('./documentsGridHarness');
  return {
    ExternalDataGrid: await documentsGridOr(
      (props: {
        configId: string;
        onRecordsLoaded?: (rows: ReadonlyArray<Record<string, unknown>>) => void;
        onRecordOpen?: (id: string, row: Record<string, unknown>, ctx: Record<string, unknown>) => void;
      }) => {
        const spec = gridSpecs[props.configId];
        const { onRecordsLoaded } = props;
        R.useEffect(() => {
          gridMounts.count += 1;
        }, []);
        R.useEffect(() => {
          onRecordsLoaded?.(spec.rows);
        }, [onRecordsLoaded, spec.rows]);
        return R.createElement(
          'ul',
          { 'data-testid': 'fake-grid' },
          spec.rows.map(row =>
            R.createElement(
              'li',
              { key: String(row[spec.idAttribute]) },
              R.createElement(
                'button',
                {
                  onClick: () =>
                    props.onRecordOpen?.(String(row[spec.idAttribute]), row, {
                      configId: props.configId,
                      entityName: spec.entityName,
                      selectedIds: [],
                    }),
                },
                String(row[spec.nameAttribute])
              )
            )
          )
        );
      }
    ),
  };
});

import { AccessLevel, ApiError } from '../src/types';
import { DocumentLibrary } from '../src/components/DocumentLibrary';
import { EventsCalendar } from '../src/components/EventsCalendar';
import { RecordMessages } from '../src/components/detail/RecordMessages';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';
import { RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import {
  callerIdentityOf,
  deleteFailureOf,
  isCreatedByCaller,
  isRequestedByCaller,
  isServiceRequestClosed,
  requestedByIdOf,
  type CallerIdentity,
} from '../src/api/delete-own';
import InvoicesWidgetBody from '../src/widgets/InvoicesWidget';
import MattersWidgetBody from '../src/widgets/MattersWidget';
import ProjectsWidgetBody from '../src/widgets/ProjectsWidget';
import ServiceRequestsWidgetBody from '../src/widgets/ServiceRequestsWidget';
import WorkAssignmentsWidgetBody from '../src/widgets/WorkAssignmentsWidget';
import DocumentsWidgetBody from '../src/widgets/DocumentsWidget';
import { documentRow, rowAction } from './documentsGridHarness';

// ---------------------------------------------------------------------------
// Fixtures
// ---------------------------------------------------------------------------

const SLOW = { timeout: 60000 };

/**
 * The service request's Delete button in the record bar. The bar is the labelled variant, so the button is named by its text
 * ("Delete"); the longer "Delete request" is its accessible description.
 */
const deleteRequestButton = async (dialog: HTMLElement): Promise<HTMLElement> =>
  within(await within(dialog).findByTestId('record-command-bar', undefined, SLOW)).findByRole(
    'button',
    { name: 'Delete' },
    SLOW
  );

/** The record bar has no Delete button (hide, don't disable): no record-action-delete, and none named Delete in the bar. */
function expectNoDeleteRequest(dialog: HTMLElement): void {
  expect(within(dialog).queryByTestId('record-action-delete')).toBeNull();
  const bar = within(dialog).queryByTestId('record-command-bar');
  if (bar) expect(within(bar).queryByRole('button', { name: 'Delete' })).toBeNull();
}
const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

const ME = guid(7); // the signed-in contact
const SOMEONE = guid(8); // another contact
const SYSTEM_USER = guid(9); // a workforce user (systemuser)
const STAFF = guid(10); // a systemuser who is not the caller

const PROJECT = guid(101);
const MATTER = guid(201);
const WORK_ASSIGNMENT = guid(301);
const SERVICE_REQUEST = guid(601);
const INVOICE = guid(501);

const asContact: CallerIdentity = { contactId: ME, systemUserId: null };
const asSystemUser: CallerIdentity = { contactId: null, systemUserId: SYSTEM_USER };

const problem = (status: number, extra: Record<string, unknown> = {}): string =>
  JSON.stringify({ status, title: 'refused', ...extra });

interface DocRow {
  sprk_documentid: string;
  sprk_name: string;
  sprk_documenttype?: string;
  createdon: string;
  _sprk_createdbycontact_value?: string;
  _sprk_createdbyperson_value?: string;
  /** #3433, D-58 (#3744): the row's own delete answer; `unknown` so a malformed value can be sent. A row that does not name it
   *  gets the server's answer (`withServerRowAnswers`); name it `undefined` to send a row without one. */
  canDelete?: unknown;
}

/**
 * The BFF's per-row `canDelete` (D-58, #3744: written on every document row for every caller), as these fixtures' server answers
 * it: the list-level answer AND the row being the signed-in caller's own (`ME`'s contact stamp or `SYSTEM_USER`'s person stamp),
 * filed nowhere else. A row that names its own `canDelete` (even `undefined`) is sent as it is.
 */
function withServerRowAnswers<
  T extends { _sprk_createdbycontact_value?: unknown; _sprk_createdbyperson_value?: unknown },
>(rows: T[], listCanDelete: boolean | null | undefined): T[] {
  return rows.map(row =>
    'canDelete' in row
      ? row
      : {
          ...row,
          canDelete:
            listCanDelete === true &&
            (row._sprk_createdbycontact_value === ME || row._sprk_createdbyperson_value === SYSTEM_USER),
        }
  );
}

const doc = (n: number, name: string, stamps: Partial<DocRow> = {}): DocRow => ({
  sprk_documentid: guid(900 + n),
  sprk_name: name,
  createdon: '2026-03-01T10:00:00Z',
  ...stamps,
});

/** Four documents: the caller's own (contact stamp), someone else's, staff-created (person stamp) and an unstamped one. */
function mixedDocs(): DocRow[] {
  return [
    doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME }),
    doc(2, 'Theirs.pdf', { _sprk_createdbycontact_value: SOMEONE }),
    doc(3, 'ByStaff.pdf', { _sprk_createdbyperson_value: STAFF }),
    doc(4, 'Unstamped.pdf'),
  ];
}

const deleteCalls = (): unknown[][] =>
  bffApiCall.mock.calls.filter(c => (c[1] as RequestInit | undefined)?.method === 'DELETE');

/** The Delete action of a named row (undefined-safe). */
const deleteButton = (aria: string): HTMLElement | null => screen.queryByRole('button', { name: aria });

type Scope = Pick<typeof screen, 'queryByRole'>;
/** A row action (Download, Version history, Delete) of the document row whose Name cell shows docName; null if the row or the action is absent. */
const docAction = (scope: Scope, docName: string, label: string): HTMLElement | null => {
  const row = scope.queryByRole('button', { name: docName })?.closest<HTMLElement>('[role="row"]');
  return row ? rowAction(row, label) : null;
};
/** Waits for the Delete row action of a document (the identity read behind it may still be in flight). */
const findDeleteDoc = (docName: string, scope: Scope): Promise<HTMLElement> =>
  waitFor(() => {
    const button = deleteDoc(docName, scope);
    if (!button) throw new Error(`no Delete on ${docName} yet`);
    return button;
  }, SLOW);
/** The Delete row action of a document in the Documents grid. */
const deleteDoc = (docName: string, scope: Scope = screen): HTMLElement | null => docAction(scope, docName, 'Delete');

function renderInTheme(ui: React.ReactElement) {
  return render(<FluentProvider theme={webLightTheme}>{ui}</FluentProvider>);
}

/**
 * jsdom does no layout: every element reports `offsetParent === null` and the body a 0x0 rect. Tabster (Fluent v9's focus
 * and modal manager) then treats every element as display:none, so a Dialog finds no focusable child, falls back to focusing
 * its own surface, and the NESTED confirmation's modalizer is never activated. 250 ms later tabster hides that surface
 * (`aria-hidden="true"`) and `getByRole` cannot see Delete/Cancel. Probed (task 054 review fix): with these two geometry
 * stubs and no other change, the confirmation takes over as the active modalizer, focus lands on a button inside it, and it
 * stays unhidden; without them the same test fails. It is jsdom's missing layout, not a defect in SprkModal/ConfirmModal
 * (a browser reports real geometry). The stubs give jsdom the geometry a browser has; nothing else is changed.
 */
const realOffsetParent = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'offsetParent');
function installLayout(): void {
  Object.defineProperty(HTMLElement.prototype, 'offsetParent', {
    configurable: true,
    get(this: HTMLElement) {
      return this.parentNode;
    },
  });
  vi.spyOn(document.body, 'getBoundingClientRect').mockReturnValue({
    x: 0,
    y: 0,
    top: 0,
    left: 0,
    right: 1024,
    bottom: 768,
    width: 1024,
    height: 768,
    toJSON: () => ({}),
  });
}
function uninstallLayout(): void {
  if (realOffsetParent) Object.defineProperty(HTMLElement.prototype, 'offsetParent', realOffsetParent);
}

/**
 * A button on the page once the page is reachable again: while a modal is open tabster hides everything behind it, and lifts
 * that on a 250 ms debounce after the modal closes, so a query made at the instant of closing can still see nothing.
 */
const reachableButton = (name: string | RegExp): Promise<HTMLElement> =>
  screen.findByRole('button', { name }, { timeout: 5000 });

/**
 * Waits for tabster's aria-hidden pass for `dialog` (it runs on a debounce after a modal opens: every top-level element of
 * the page that does not hold the dialog is then aria-hidden, the record dialog behind it included), then asserts the dialog
 * itself is not inside an aria-hidden subtree: what a keyboard or screen-reader user needs.
 */
async function expectReachableAfterHidePass(dialog: HTMLElement): Promise<void> {
  await waitFor(() => {
    const others = Array.from(document.body.children).filter(el => !el.contains(dialog));
    expect(others.length).toBeGreaterThan(0);
    for (const other of others) expect(other.getAttribute('aria-hidden')).toBe('true');
  });
  expect(dialog.closest('[aria-hidden="true"]')).toBeNull();
}

/**
 * The shared confirmation modal (ConfirmModal -> SprkModal): its dialog element, AFTER tabster has had its hide pass.
 * It must then be reachable by role (not `aria-hidden`): what a keyboard or screen-reader user needs, also when it is
 * nested over the record detail dialog.
 */
async function confirmDialog(title: RegExp = /^Delete (document|task|event)$/): Promise<HTMLElement> {
  const heading = await screen.findByText(title);
  // ConfirmModal is `dismiss="alert"`, which Fluent renders as an alertdialog.
  const dialog = heading.closest<HTMLElement>('[role="dialog"], [role="alertdialog"]');
  if (!dialog) throw new Error('confirmation title is not inside a dialog');
  await expectReachableAfterHidePass(dialog);
  return dialog;
}

beforeEach(() => {
  installLayout();
  bffApiCall.mockReset();
  bffApiBlob.mockReset();
  gridMounts.count = 0;
  loginRedirect.mockReset();
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
});

afterEach(() => {
  vi.restoreAllMocks();
  uninstallLayout();
});

// ---------------------------------------------------------------------------
// The creator rule and the failure messages (pure; the components below use them)
// ---------------------------------------------------------------------------

describe('which rows are "mine"', () => {
  it('a contact matches its own contact stamp, never a person stamp, never someone else', () => {
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME }, asContact)).toBe(true);
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: SOMEONE }, asContact)).toBe(false);
    // The principal kind decides: a person stamp equal to the contact's own id is not the contact's row.
    expect(isCreatedByCaller({ _sprk_createdbyperson_value: ME }, asContact)).toBe(false);
    expect(isCreatedByCaller({}, asContact)).toBe(false);
  });

  it('a systemuser matches its person stamp, or a contact stamp only through its own linked contact', () => {
    expect(isCreatedByCaller({ _sprk_createdbyperson_value: SYSTEM_USER }, asSystemUser)).toBe(true);
    expect(isCreatedByCaller({ _sprk_createdbyperson_value: STAFF }, asSystemUser)).toBe(false);
    // No linked contact known: a contact stamp never matches.
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME }, asSystemUser)).toBe(false);
    const linked: CallerIdentity = { contactId: ME, systemUserId: SYSTEM_USER };
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME }, linked)).toBe(true);
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: SOMEONE }, linked)).toBe(false);
  });

  it('ids compare case-insensitively; the empty guid and a missing identity never match', () => {
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME.toUpperCase() }, asContact)).toBe(true);
    const empty = '00000000-0000-0000-0000-000000000000';
    expect(callerIdentityOf({ contactId: empty })).toBeNull();
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: empty }, { contactId: empty, systemUserId: null })).toBe(
      false
    );
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME }, null)).toBe(false);
    expect(isCreatedByCaller({ _sprk_createdbycontact_value: ME }, undefined)).toBe(false);
    expect(callerIdentityOf(null)).toBeNull();
    expect(callerIdentityOf({ contactId: ME })).toEqual({ contactId: ME, systemUserId: null });
  });
});

describe('what a refused delete says', () => {
  const messageOf = (status: number, body: Record<string, unknown>, noun = 'document'): string => {
    const failure = deleteFailureOf(new ApiError(status, problem(status, body)), noun);
    if (failure.kind !== 'error') throw new Error('expected an error message');
    return failure.message;
  };

  it('403 says it was not deleted and why; 409 distinguishes checked-out from unverified storage', () => {
    expect(messageOf(403, { reasonCode: 'sdap.access.deny.delete_own' })).toMatch(
      /cannot delete this document.*Nothing was deleted/
    );
    expect(messageOf(409, { reasonCode: 'document_locked' })).toMatch(/checked out/);
    expect(messageOf(409, { reasonCode: 'document_storage_unverified' })).toMatch(
      /could not be verified.*Nothing was deleted/
    );
    expect(messageOf(409, { reasonCode: 'document_locked' })).not.toBe(
      messageOf(409, { reasonCode: 'document_storage_unverified' })
    );
  });

  it('503 says nothing was deleted and to retry; 500 says it may be partly removed; anything else is generic', () => {
    expect(messageOf(503, { reasonCode: 'sdap.access.delete_own_unavailable' })).toMatch(
      /nothing was deleted.*try again/i
    );
    expect(messageOf(500, { reasonCode: 'document_row_not_deleted' })).toMatch(/partly removed/);
    expect(messageOf(418, {})).toMatch(/could not be deleted/);
    // The noun follows the row type.
    expect(messageOf(403, {}, 'task')).toMatch(/this task/);
  });

  it('a 401 is the sign-in state, not a message; a server detail is never echoed', () => {
    expect(deleteFailureOf(new ApiError(401, ''), 'document')).toEqual({ kind: 'signin' });
    expect(messageOf(500, { detail: 'internal: SpeFileStore blew up' })).not.toMatch(/SpeFileStore/);
  });
});

// ---------------------------------------------------------------------------
// Documents: list / download / upload on every record type (FR-24)
// ---------------------------------------------------------------------------

describe('DocumentLibrary on each record type', () => {
  const ROOTS = [
    ['projects', PROJECT],
    ['matters', MATTER],
    ['workassignments', WORK_ASSIGNMENT],
    ['servicerequests', SERVICE_REQUEST],
  ] as const;

  beforeEach(() => {
    bffApiCall.mockImplementation(async (path: string) => {
      if (/\/documents$/.test(path)) return { value: [doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME })] };
      throw new Error(`unexpected BFF call ${path}`);
    });
  });

  it.each(ROOTS)(
    "%s: lists from, downloads through and uploads to the record's own documents route",
    async (root, id) => {
      const createObjectURL = vi.fn(() => 'blob:test');
      Object.assign(window.URL, { createObjectURL, revokeObjectURL: vi.fn() });
      vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
      bffApiBlob.mockResolvedValue(new Blob(['bytes']));

      renderInTheme(<DocumentLibrary root={root} recordId={id} canUpload canDownload />);
      await documentRow('Mine.pdf');
      expect(bffApiCall.mock.calls[0][0]).toBe(`/api/v1/external/${root}/${id}/documents`);

      // Download: the record's own content route, then the bytes are handed to the browser.
      fireEvent.click(docAction(screen, 'Mine.pdf', 'Download')!);
      await waitFor(() => expect(createObjectURL).toHaveBeenCalledTimes(1));
      expect(bffApiBlob).toHaveBeenCalledWith(`/api/v1/external/${root}/${id}/documents/${guid(901)}/content`);

      // Upload: a multipart POST to the same documents route; the record id is the route, never the body.
      bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
        if (options?.method === 'POST') return { sprk_documentid: guid(999) };
        if (/\/documents$/.test(path)) return { value: [] };
        throw new Error(`unexpected BFF call ${path}`);
      });
      fireEvent.click(screen.getByRole('button', { name: /Upload Document/ }));
      const input = await waitFor(() => {
        const el = document.querySelector('input[type="file"]');
        if (!el) throw new Error('no file input yet');
        return el as HTMLInputElement;
      });
      fireEvent.change(input, { target: { files: [new File(['%PDF'], 'new.pdf', { type: 'application/pdf' })] } });
      fireEvent.click(await screen.findByRole('button', { name: 'Upload' }));
      await waitFor(() => {
        const post = bffApiCall.mock.calls.find(c => (c[1] as RequestInit | undefined)?.method === 'POST');
        expect(post?.[0]).toBe(`/api/v1/external/${root}/${id}/documents`);
        expect((post?.[1] as RequestInit).body).toBeInstanceOf(FormData);
      });
    },
    SLOW
  );

  it(
    'a service request reads its documents only from the servicerequests route',
    async () => {
      renderInTheme(
        <DocumentLibrary root="servicerequests" recordId={SERVICE_REQUEST} canUpload={false} canDownload />
      );
      await documentRow('Mine.pdf');
      expect(bffApiCall.mock.calls.map(c => c[0])).toEqual([
        `/api/v1/external/servicerequests/${SERVICE_REQUEST}/documents`,
      ]);
    },
    SLOW
  );

  it.each([
    ['empty list', [] as DocRow[]],
    ['non-empty list', [doc(1, 'Mine.pdf')]],
  ])(
    'a caller with no Create right sees no upload control (%s)',
    async (_label, rows) => {
      bffApiCall.mockImplementation(async () => ({ value: rows }));
      renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canUpload={false} canDownload />);
      // The list has answered (a row, or the grid's empty state) before the absence of Upload means anything.
      if (rows.length > 0) await documentRow('Mine.pdf');
      else await screen.findByText('No Documents', undefined, { timeout: 15000 });
      expect(screen.queryByRole('button', { name: /Upload Document/ })).toBeNull();
      // Reading is still possible: the rows (and download) remain.
      if (rows.length > 0) expect(docAction(screen, 'Mine.pdf', 'Download')).toBeTruthy();
    },
    SLOW
  );

  it(
    'a forced upload with no Create right shows the server 403 as an error (no row appears)',
    async () => {
      bffApiCall.mockImplementation(async (_path: string, options?: RequestInit) => {
        if (options?.method === 'POST') throw new ApiError(403, problem(403, { reasonCode: 'insufficient_rights' }));
        return { value: [] };
      });
      renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canUpload canDownload />);
      fireEvent.click(await screen.findByRole('button', { name: /Upload Document/ }));
      const input = await waitFor(() => {
        const el = document.querySelector('input[type="file"]');
        if (!el) throw new Error('no file input yet');
        return el as HTMLInputElement;
      });
      fireEvent.change(input, { target: { files: [new File(['%PDF'], 'x.pdf', { type: 'application/pdf' })] } });
      fireEvent.click(await screen.findByRole('button', { name: 'Upload' }));

      expect(
        await screen.findByText('Your access level does not permit uploading documents to this matter.')
      ).toBeTruthy();
    },
    SLOW
  );

  it.each([
    [true, true],
    [false, false],
    [undefined, false],
  ])(
    "a matter with no host override follows the list's canCreate (%s): Upload shown = %s",
    async (canCreate, shown) => {
      bffApiCall.mockImplementation(async () => ({
        value: [doc(1, 'Mine.pdf')],
        ...(canCreate === undefined ? {} : { canCreate }),
      }));
      renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canDownload />);
      await documentRow('Mine.pdf');
      expect(screen.queryByRole('button', { name: /Upload Document/ }) !== null).toBe(shown);
    },
    SLOW
  );

  it(
    'a host override beats the list: canUpload={false} hides Upload even when the list says canCreate',
    async () => {
      bffApiCall.mockImplementation(async () => ({ value: [doc(1, 'Mine.pdf')], canCreate: true }));
      renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canUpload={false} canDownload />);
      await documentRow('Mine.pdf');
      expect(screen.queryByRole('button', { name: /Upload Document/ })).toBeNull();
    },
    SLOW
  );

  it(
    "a project shorthand (projectId) ignores the list's canCreate and follows the access level",
    async () => {
      bffApiCall.mockImplementation(async () => ({ value: [doc(1, 'Mine.pdf')], canCreate: true }));
      renderInTheme(<DocumentLibrary projectId={PROJECT} accessLevel={AccessLevel.ViewOnly} />);
      await documentRow('Mine.pdf');
      expect(screen.queryByRole('button', { name: /Upload Document/ })).toBeNull();
    },
    SLOW
  );

  it.each([
    ['an empty projectId', { projectId: '' }],
    ['an empty recordId', { root: 'matters', recordId: '' }],
  ])(
    '%s is an error state, not a spinner that never ends, and reads nothing',
    async (_label, props) => {
      bffApiCall.mockImplementation(async () => ({ value: [] }));
      renderInTheme(<DocumentLibrary {...(props as { projectId: string })} />);
      expect(await screen.findByText('Documents cannot be loaded: no record was given.')).toBeTruthy();
      expect(screen.queryByRole('grid')).toBeNull();
      expect(bffApiCall).not.toHaveBeenCalled();
    },
    SLOW
  );

  it(
    'without a caller identity, no row offers Delete (and no actions column appears for a non-downloader)',
    async () => {
      bffApiCall.mockImplementation(async () => ({ value: mixedDocs() }));
      renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canUpload={false} canDownload={false} />);
      await documentRow('Mine.pdf');
      expect(screen.queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      expect(screen.queryAllByRole('button', { name: /^Download(\s|$)/ })).toHaveLength(0);
      expect(screen.queryAllByRole('button', { name: /^View version history(\s|$)/ })).toHaveLength(0);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Delete own document (FR-26)
// ---------------------------------------------------------------------------

describe('delete own document', () => {
  function installList(rows: DocRow[], onDelete?: () => unknown, canDelete: boolean | null = true): void {
    // The list is the server's: a delete that the server accepts (no throw) is gone from the next read, which is what the
    // grid's re-read (rowSourceKey bump) shows. `canDelete` is the list's delete-route answer (R4 D-27); null omits it.
    const live = [...rows];
    bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
      if (options?.method === 'DELETE') {
        const answer = onDelete ? onDelete() : undefined; // a refusal throws; otherwise 204
        const at = live.findIndex(d => d.sprk_documentid === path.split('/').pop());
        if (at >= 0) live.splice(at, 1);
        return answer;
      }
      if (/\/documents$/.test(path)) {
        const value = withServerRowAnswers(live, canDelete);
        return canDelete === null ? { value } : { value, canDelete };
      }
      throw new Error(`unexpected BFF call ${path}`);
    });
  }

  const renderLibrary = (caller: CallerIdentity | null = asContact) =>
    renderInTheme(<DocumentLibrary root="matters" recordId={MATTER} canUpload canDownload caller={caller} />);

  // R4 review (#2961): a row with no name must not give its actions the name "Delete undefined".
  it.each([
    ['an empty name', ''],
    ['a blank name', '   '],
    ['no name member', undefined],
  ])(
    'a row with %s names its actions by the plain action, never "undefined"',
    async (_label, name) => {
      const nameless = { ...doc(7, 'x', { _sprk_createdbycontact_value: ME }), sprk_name: name } as unknown as DocRow;
      installList([nameless]);
      renderLibrary();

      const del = await screen.findByRole('button', { name: 'Delete' }, SLOW);
      expect(del).toBeTruthy();
      expect(screen.getByRole('button', { name: 'Download' })).toBeTruthy();
      expect(screen.getByRole('button', { name: 'View version history' })).toBeTruthy();
      expect(screen.queryAllByRole('button', { name: /undefined/ })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'shows Delete only on the rows the caller created',
    async () => {
      installList(mixedDocs());
      renderLibrary();
      await documentRow('Mine.pdf');

      expect(deleteDoc('Mine.pdf')).not.toBeNull();
      expect(deleteDoc('Theirs.pdf')).toBeNull();
      expect(deleteDoc('ByStaff.pdf')).toBeNull();
      expect(deleteDoc('Unstamped.pdf')).toBeNull();
      expect(screen.getAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1);
    },
    SLOW
  );

  // R4 D-27 (#2962): a workforce role that may create but not delete documents. The list says canCreate true and canDelete
  // false; the delete route would refuse with 403, so no row offers Delete (hidden, not disabled), while Upload stays.
  it.each([
    ['canDelete false', false],
    ['canDelete not said', null],
  ])(
    'the list says %s: no row offers Delete, not even the caller own row; Upload stays',
    async (_label, canDelete) => {
      installList(mixedDocs(), undefined, canDelete);
      renderLibrary();
      await documentRow('Mine.pdf');
      // The list has answered and the caller is known: give a late Delete the chance to show (hide, never disable).
      await new Promise(resolve => setTimeout(resolve, 100));

      expect(deleteDoc('Mine.pdf')).toBeNull();
      expect(screen.queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      expect(docAction(screen, 'Mine.pdf', 'Download')).not.toBeNull();
      expect(screen.getByRole('button', { name: /Upload Document/ })).toBeTruthy();
      expect(deleteCalls()).toHaveLength(0);
    },
    SLOW
  );

  it(
    'the list says canDelete true: Delete is on the caller own row only, as before',
    async () => {
      installList(mixedDocs(), undefined, true);
      renderLibrary();
      await documentRow('Mine.pdf');

      expect(await findDeleteDoc('Mine.pdf', screen)).toBeTruthy();
      for (const other of ['Theirs.pdf', 'ByStaff.pdf', 'Unstamped.pdf']) expect(deleteDoc(other)).toBeNull();
      expect(screen.getAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1);
    },
    SLOW
  );

  // #3433, D-58 (#3744): the BFF answers every row's own canDelete (the delete route's own row decision: the stamp, Read on EVERY
  // record the document is filed under, and for a Dataverse-decided caller Dataverse's Delete on the row). With the list's
  // canDelete true and the creator stamp the caller's, only a row whose own canDelete is an explicit true offers Delete; false,
  // absent, null or anything else hides it, so the creator stamp alone never offers a Delete the route would refuse.
  it(
    "a row's own canDelete decides: only an explicit true offers Delete; false, absent, null or malformed hide it",
    async () => {
      installList(
        [
          doc(1, 'Granted.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: true }),
          doc(2, 'Denied.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: false }),
          doc(3, 'NotSaid.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: undefined }),
          doc(4, 'NullSaid.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: null }),
          doc(5, 'Odd.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: 'true' }),
          doc(6, 'TheirsButTrue.pdf', { _sprk_createdbyperson_value: STAFF, canDelete: true }),
        ],
        undefined,
        true
      );
      renderLibrary(asSystemUser);
      await documentRow('Granted.pdf');

      expect(await findDeleteDoc('Granted.pdf', screen)).toBeTruthy();
      expect(deleteDoc('Denied.pdf')).toBeNull();
      expect(deleteDoc('NotSaid.pdf')).toBeNull(); // D-58: a row without its own answer offers no Delete
      expect(deleteDoc('NullSaid.pdf')).toBeNull();
      expect(deleteDoc('Odd.pdf')).toBeNull(); // only an explicit true allows
      expect(deleteDoc('TheirsButTrue.pdf')).toBeNull(); // the row answer never stands in for the creator stamp
      // Row actions are named for their row since #3612 (#2961): "Delete <document name>".
      expect(screen.getAllByRole('button', { name: /^Delete .+\.pdf$/ })).toHaveLength(1);
    },
    SLOW
  );

  // D-58 (#3744): a contact's own upload that staff also filed under a record the contact cannot read. The BFF says false for
  // that row (DELETE /documents/{id} would answer 403); the contact's other upload, filed only here, says true.
  it(
    "the caller's own row the BFF says false (also filed under a record they cannot read) offers no Delete; true does",
    async () => {
      installList(
        [
          doc(1, 'AlsoUnderAMatter.pdf', { _sprk_createdbycontact_value: ME, canDelete: false }),
          doc(2, 'OnlyHere.pdf', { _sprk_createdbycontact_value: ME, canDelete: true }),
          doc(3, 'NoAnswer.pdf', { _sprk_createdbycontact_value: ME, canDelete: undefined }),
        ],
        undefined,
        true
      );
      renderLibrary(asContact);
      await documentRow('OnlyHere.pdf');

      expect(await findDeleteDoc('OnlyHere.pdf', screen)).toBeTruthy();
      expect(deleteDoc('AlsoUnderAMatter.pdf')).toBeNull();
      expect(deleteDoc('NoAnswer.pdf')).toBeNull(); // the creator stamp alone never offers Delete
      expect(screen.getAllByRole('button', { name: /^Delete .+\.pdf$/ })).toHaveLength(1);
    },
    SLOW
  );

  it(
    "a row's own canDelete true does not stand in for the list's: no list canDelete, no Delete",
    async () => {
      installList(
        [doc(1, 'Granted.pdf', { _sprk_createdbyperson_value: SYSTEM_USER, canDelete: true })],
        undefined,
        null
      );
      renderLibrary(asSystemUser);
      await documentRow('Granted.pdf');
      await new Promise(resolve => setTimeout(resolve, 100));

      expect(deleteDoc('Granted.pdf')).toBeNull();
      expect(screen.queryAllByRole('button', { name: /^Delete\b/ })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'canDelete true does not stand in for the write verdict: no Upload right, no Delete',
    async () => {
      installList(mixedDocs(), undefined, true);
      renderInTheme(
        <DocumentLibrary root="matters" recordId={MATTER} canUpload={false} canDownload caller={asContact} />
      );
      await documentRow('Mine.pdf');
      await new Promise(resolve => setTimeout(resolve, 100));

      expect(screen.queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'a systemuser caller sees Delete on its person-stamped rows only',
    async () => {
      installList(mixedDocs().map((d, i) => (i === 2 ? { ...d, _sprk_createdbyperson_value: SYSTEM_USER } : d)));
      renderLibrary(asSystemUser);
      await documentRow('Mine.pdf');

      expect(deleteDoc('ByStaff.pdf')).not.toBeNull();
      expect(deleteDoc('Mine.pdf')).toBeNull(); // a contact stamp, and this systemuser has no linked contact
      expect(screen.getAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1);
    },
    SLOW
  );

  it(
    'asks first; Cancel changes nothing and sends nothing',
    async () => {
      installList(mixedDocs());
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      const dialog = await confirmDialog();
      expect(within(dialog).getByText(/Delete "Mine\.pdf"\?/)).toBeTruthy();
      expect(deleteCalls()).toHaveLength(0);

      fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByText(/^Delete document$/)).toBeNull());
      expect(deleteCalls()).toHaveLength(0);
      expect(screen.getByText('Mine.pdf')).toBeTruthy();
    },
    SLOW
  );

  it(
    'Confirm sends one DELETE by id; a 204 removes the row and the others stay',
    async () => {
      installList(mixedDocs());
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      const dialog = await confirmDialog();
      const confirm = within(dialog).getByRole('button', { name: 'Delete' });
      fireEvent.click(confirm);
      fireEvent.click(confirm); // a double click must not send twice

      await waitFor(() => expect(screen.queryByText('Mine.pdf')).toBeNull());
      expect(deleteCalls()).toEqual([[`/api/v1/external/documents/${guid(901)}`, { method: 'DELETE' }]]);
      expect(screen.getByText('Theirs.pdf')).toBeTruthy();
      expect(screen.queryByTestId('delete-own-error')).toBeNull();
      // The dialog leaves the DOM when its exit motion ends, after the render that removed the row.
      await waitFor(() => expect(screen.queryByText(/^Delete document$/)).toBeNull());
    },
    SLOW
  );

  it(
    'deleting the last document leaves the empty state (and the upload control)',
    async () => {
      installList([doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME })]);
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));

      await screen.findByText('No Documents', undefined, { timeout: 15000 });
      expect(await reachableButton(/Upload Document/)).toBeTruthy();
    },
    SLOW
  );

  it.each([
    [403, { reasonCode: 'sdap.access.deny.delete_own' }, /cannot delete this document.*Nothing was deleted/],
    [409, { reasonCode: 'document_locked' }, /checked out/],
    [409, { reasonCode: 'document_storage_unverified' }, /could not be verified/],
    [503, { reasonCode: 'sdap.access.delete_own_unavailable' }, /nothing was deleted.*try again/i],
    [500, { reasonCode: 'document_row_not_deleted' }, /partly removed/],
  ])(
    'a %s (%j) shows an error message and the row stays',
    async (status, body, message) => {
      installList(mixedDocs(), () => {
        throw new ApiError(status, problem(status, body));
      });
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));

      const error = await screen.findByTestId('delete-own-error');
      expect(error.textContent).toMatch(message);
      expect(screen.getByText('Mine.pdf')).toBeTruthy();
      // The dialog closed: it leaves the DOM when its exit motion ends, after the render that showed the error.
      await waitFor(() => expect(screen.queryByText(/^Delete document$/)).toBeNull());
      expect(deleteCalls()).toHaveLength(1);
      // The next attempt is possible: the action is still there.
      await waitFor(() => expect(deleteDoc('Mine.pdf')).not.toBeNull());
    },
    SLOW
  );

  it(
    'a network failure is an error with the row kept, and Dismiss clears it',
    async () => {
      installList(mixedDocs(), () => {
        throw new TypeError('Failed to fetch');
      });
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));
      const error = await screen.findByTestId('delete-own-error');
      expect(error.textContent).toMatch(/could not be deleted/);
      expect(screen.getByText('Mine.pdf')).toBeTruthy();

      fireEvent.click(await within(error).findByRole('button', { name: 'Dismiss' }, { timeout: 5000 }));
      await waitFor(() => expect(screen.queryByTestId('delete-own-error')).toBeNull());
    },
    SLOW
  );

  it(
    'a 401 is the shared sign-in state, not an error message, and the row stays',
    async () => {
      installList(mixedDocs(), () => {
        throw new ApiError(401, '');
      });
      renderLibrary();
      await documentRow('Mine.pdf');

      fireEvent.click(deleteDoc('Mine.pdf')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));

      expect(await screen.findByTestId('bff-access-signin')).toBeTruthy();
      expect(screen.queryByTestId('delete-own-error')).toBeNull();
      expect(screen.getByText('Mine.pdf')).toBeTruthy();
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Delete own event (FR-26; R4 task 009: the SPA has no to-do list)
// ---------------------------------------------------------------------------

describe('delete own event', () => {
  const event = (n: number, name: string, stamps: Record<string, string> = {}) => ({
    sprk_eventid: guid(800 + n),
    sprk_name: name,
    sprk_duedate: '2026-03-01',
    sprk_status: 659490001,
    ...stamps,
  });

  // R4 D-27 / task 090 fix 4: the events list answers a list-level `canDelete` (the delete route's workforce ceiling and, for a
  // Dataverse-decided caller, the sprk_event Delete privilege); the SPA offers Delete only on a known `true` AND the creator stamp.
  // `undefined` omits the member (an older BFF that does not say).
  // The Events list is the shared grid (R4 D-25): a delete re-reads the list, so the server stops listing a deleted event.
  // D-58 (#3744): each row also carries the BFF's own answer, as the server writes it for every caller: the list-level answer AND
  // the row being the caller's own, filed nowhere else.
  function install(onDelete?: () => unknown, answer: { canDelete?: boolean } = { canDelete: true }): void {
    const gone = new Set<string>();
    bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
      if (options?.method === 'DELETE') {
        const result = onDelete ? onDelete() : undefined;
        gone.add(path.split('/').pop() ?? '');
        return result;
      }
      if (path === `/api/v1/external/projects/${PROJECT}/events`) {
        const mine = answer.canDelete === true;
        return {
          ...answer,
          value: [
            { ...event(1, 'My call', { _sprk_createdbycontact_value: ME }), canDelete: mine },
            { ...event(2, 'Their call', { _sprk_createdbycontact_value: SOMEONE }), canDelete: false },
            { ...event(3, 'Staff call', { _sprk_createdbyperson_value: STAFF }), canDelete: false },
          ].filter(e => !gone.has(e.sprk_eventid)),
        };
      }
      throw new Error(`unexpected BFF call ${path}`);
    });
  }

  const renderEvents = (caller: CallerIdentity | null = asContact) =>
    renderInTheme(<EventsCalendar projectId={PROJECT} accessLevel={AccessLevel.ViewOnly} caller={caller} />);

  it(
    'shows Delete only on events the caller created',
    async () => {
      install();
      renderEvents();
      await screen.findByText('My call');
      expect(screen.getAllByRole('button', { name: /^Delete event / })).toHaveLength(1);
      expect(deleteButton('Delete event My call')).not.toBeNull();
    },
    SLOW
  );

  it.each([
    ['canDelete: false (a role ceiling without event Delete)', false],
    ['no canDelete (an older BFF: not said)', undefined],
  ])(
    "hides Delete on the caller's own event when the list says %s",
    async (_label, canDelete) => {
      install(undefined, canDelete === undefined ? {} : { canDelete });
      renderEvents();
      await screen.findByText('My call');
      // The list has answered: give a late Delete the chance to show (hide, never disable).
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(screen.queryAllByRole('button', { name: /^Delete event / })).toHaveLength(0);
    },
    SLOW
  );

  // #3433, D-58 (#3744): every event row carries its own canDelete (the delete route's own row decision: the stamp, Read on EVERY
  // record the event is filed under, and for a Dataverse-decided caller Dataverse's Delete on the row). With the list's canDelete
  // true and the caller's stamp, only an explicit true offers Delete: false, absent, null or a malformed value hide it.
  it.each([
    ['a Dataverse-decided caller', asSystemUser, { _sprk_createdbyperson_value: SYSTEM_USER }],
    ['a contact', asContact, { _sprk_createdbycontact_value: ME }],
  ] as Array<[string, CallerIdentity, Record<string, string>]>)(
    "a row's own canDelete decides for %s: only an explicit true offers Delete on the caller's own event",
    async (_label, caller, own) => {
      bffApiCall.mockImplementation(async (path: string) => {
        if (path === `/api/v1/external/projects/${PROJECT}/events`) {
          return {
            canDelete: true,
            value: [
              { ...event(1, 'Granted call', own), canDelete: true },
              // must-fire: the caller created it, but it is also filed under a record they cannot read (the route's 403)
              { ...event(2, 'Denied call', own), canDelete: false },
              // must-fire: no answer (an older BFF) offers nothing
              event(3, 'Unsaid call', own),
              { ...event(5, 'Null call', own), canDelete: null },
              { ...event(6, 'Malformed call', own), canDelete: 'true' },
              { ...event(4, 'Staff call', { _sprk_createdbyperson_value: STAFF }), canDelete: true },
            ],
          };
        }
        throw new Error(`unexpected BFF call ${path}`);
      });
      renderEvents(caller);
      await screen.findByText('Granted call');
      await new Promise(resolve => setTimeout(resolve, 100));

      expect(deleteButton('Delete event Granted call')).not.toBeNull();
      expect(deleteButton('Delete event Denied call')).toBeNull();
      expect(deleteButton('Delete event Unsaid call')).toBeNull();
      expect(deleteButton('Delete event Null call')).toBeNull();
      expect(deleteButton('Delete event Malformed call')).toBeNull();
      expect(deleteButton('Delete event Staff call')).toBeNull(); // the row answer never stands in for the creator stamp
      expect(screen.getAllByRole('button', { name: /^Delete event / })).toHaveLength(1);
    },
    SLOW
  );

  it(
    'asks, then a 204 removes it; the others stay',
    async () => {
      install();
      renderEvents();
      await screen.findByText('My call');

      fireEvent.click(deleteButton('Delete event My call')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));

      await waitFor(() => expect(screen.queryByText('My call')).toBeNull(), { timeout: 15000 });
      expect(deleteCalls()).toEqual([[`/api/v1/external/events/${guid(801)}`, { method: 'DELETE' }]]);
      expect(await screen.findByText('Their call', undefined, { timeout: 15000 })).toBeTruthy();
      expect(screen.getByText('Staff call')).toBeTruthy();
    },
    SLOW
  );

  it(
    'a 503 shows that nothing was deleted and the event stays',
    async () => {
      install(() => {
        throw new ApiError(503, problem(503, { reasonCode: 'sdap.access.delete_own_unavailable' }));
      });
      renderEvents();
      await screen.findByText('My call');

      fireEvent.click(deleteButton('Delete event My call')!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));

      expect((await screen.findByTestId('delete-own-error')).textContent).toMatch(/nothing was deleted/i);
      expect(screen.getByText('My call')).toBeTruthy();
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Messages have no Delete
// ---------------------------------------------------------------------------

describe('messages', () => {
  it(
    "a thread has no Delete action, not even on the caller's own message",
    async () => {
      bffApiCall.mockImplementation(async (path: string) => {
        if (path === `/api/v1/external/matters/${MATTER}/messages`) {
          return {
            value: [
              {
                sprk_communicationid: guid(950),
                sprk_body: 'Mine',
                sprk_bodyformat: 100000000,
                sendername: 'Me',
                isMine: true,
              },
              {
                sprk_communicationid: guid(951),
                sprk_body: 'Theirs',
                sprk_bodyformat: 100000000,
                sendername: 'Them',
                isMine: false,
              },
            ],
          };
        }
        throw new Error(`unexpected BFF call ${path}`);
      });
      renderInTheme(<RecordMessages entity="sprk_matter" recordId={MATTER} />);
      await screen.findByText('Mine');

      expect(screen.queryAllByRole('button', { name: /delete|remove/i })).toHaveLength(0);
      expect(deleteCalls()).toHaveLength(0);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// The detail view
// ---------------------------------------------------------------------------

const GRID = {
  project: {
    configId: '61711823-1092-f111-b8dc-7ced8ddc4a05',
    entity: 'sprk_project',
    id: 'sprk_projectid',
    name: 'sprk_projectnumber',
    recordId: PROJECT,
    Body: ProjectsWidgetBody,
  },
  matter: {
    configId: '583a2a33-1092-f111-b8dc-7ced8ddc4a05',
    entity: 'sprk_matter',
    id: 'sprk_matterid',
    name: 'sprk_matternumber',
    recordId: MATTER,
    Body: MattersWidgetBody,
  },
  wa: {
    configId: '42f4102c-1092-f111-b8dc-7ced8ddc4a05',
    entity: 'sprk_workassignment',
    id: 'sprk_workassignmentid',
    name: 'sprk_workassignmentnumber',
    recordId: WORK_ASSIGNMENT,
    Body: WorkAssignmentsWidgetBody,
  },
  sr: {
    configId: '403e5d37-cb94-f111-b8db-00224835447a',
    entity: 'sprk_servicerequest',
    id: 'sprk_servicerequestid',
    name: 'sprk_name',
    recordId: SERVICE_REQUEST,
    Body: ServiceRequestsWidgetBody,
  },
  invoice: {
    configId: '3ff4102c-1092-f111-b8dc-7ced8ddc4a05',
    entity: 'sprk_invoice',
    id: 'sprk_invoiceid',
    name: 'sprk_name',
    recordId: INVOICE,
    Body: InvoicesWidgetBody,
  },
  document: {
    configId: '3af4102c-1092-f111-b8dc-7ced8ddc4a05',
    entity: 'sprk_document',
    id: 'sprk_documentid',
    name: 'sprk_documentname',
    recordId: guid(990),
    Body: DocumentsWidgetBody,
  },
} as const;

type GridKey = keyof typeof GRID;

const RECORD_ROW: Record<string, Record<string, unknown>> = {
  sprk_project: { sprk_projectname: 'Project P', sprk_projectnumber: 'PRJ-1' },
  sprk_matter: { sprk_mattername: 'Matter M', sprk_matternumber: 'MAT-1' },
  sprk_workassignment: { sprk_name: 'Work W', sprk_workassignmentnumber: 'WA-1' },
  sprk_servicerequest: { sprk_name: 'Request R', sprk_servicerequestnumber: 'SR-1' },
  sprk_invoice: { sprk_name: 'Invoice I', sprk_invoicenumber: 'INV-1' },
  sprk_document: { sprk_documentname: 'A document', sprk_documenttype: 'Contract' },
};

interface DetailNet {
  /** `/me` answer; `null` makes the call fail. */
  me: {
    contactId: string;
    projects: Array<{ projectId: string; accessLevel: string }>;
    /** Task 036 fix round 1: the caller's write access is decided per record. */
    writeAccessPerRecord?: boolean;
  } | null;
  documents: DocRow[];
  /** The BFF's `canCreate` on the document list; `undefined` omits the member (a BFF that does not say). */
  documentsCanCreate?: boolean;
  /** The BFF's `canDelete` on the document list (R4 D-27); `undefined` omits the member. */
  documentsCanDelete?: boolean;
  /** The BFF's `canDelete` on the event list (R4 task 090 fix 4, the D-27 rule); `undefined` omits the member. */
  eventsCanDelete?: boolean;
  events: Array<Record<string, unknown>>;
  messages: Array<Record<string, unknown>>;
  onDelete?: (path: string) => unknown;
  /** Extra columns on the opened record's row (for example the service request's `sprk_requestedby`). */
  record?: Record<string, unknown>;
  /** A POST to the record's message thread; its answer is the 201 body. Absent = the post is not expected. */
  onPostMessage?: (path: string, body: unknown) => unknown;
}

function installDetailNet(key: GridKey, net: DetailNet): void {
  const g = GRID[key];
  // The documents are the server's: one it accepts a delete of (no throw) is gone from the next read, which is what the grid's
  // re-read (rowSourceKey bump) shows.
  const liveDocuments = [...net.documents];
  bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
    if (options?.method === 'DELETE') {
      const answer = net.onDelete ? net.onDelete(path) : undefined;
      const at = liveDocuments.findIndex(d => d.sprk_documentid === path.split('/').pop());
      if (at >= 0) liveDocuments.splice(at, 1);
      return answer;
    }
    if (path === '/api/v1/external/me') {
      if (!net.me) throw new ApiError(500, 'boom');
      return { email: 'me@example.test', ...net.me };
    }
    if (path.endsWith('/api/dataverse/fetch')) {
      const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
      if (body.entityName === g.entity)
        return { entities: [{ [g.id]: g.recordId, ...RECORD_ROW[g.entity], ...net.record }], moreRecords: false };
      return { entities: [], moreRecords: false };
    }
    if (/\/documents$/.test(path)) {
      return {
        value: withServerRowAnswers(liveDocuments, net.documentsCanDelete),
        ...(net.documentsCanCreate === undefined ? {} : { canCreate: net.documentsCanCreate }),
        ...(net.documentsCanDelete === undefined ? {} : { canDelete: net.documentsCanDelete }),
      };
    }
    if (/\/events$/.test(path))
      return {
        // D-58 (#3744): every event row carries the BFF's own answer too, as for documents.
        value: withServerRowAnswers(net.events, net.eventsCanDelete),
        ...(net.eventsCanDelete === undefined ? {} : { canDelete: net.eventsCanDelete }),
      };
    if (/\/messages$/.test(path)) {
      if (options?.method === 'POST') {
        if (!net.onPostMessage) throw new Error(`unexpected message POST ${path}`);
        return net.onPostMessage(path, JSON.parse(String(options.body)));
      }
      return { value: net.messages };
    }
    throw new Error(`unexpected BFF call ${options?.method ?? 'GET'} ${path}`);
  });
}

function emptyNet(over: Partial<DetailNet> = {}): DetailNet {
  return {
    me: { contactId: ME, projects: [{ projectId: PROJECT, accessLevel: 'Collaborate' }] },
    documents: [],
    documentsCanCreate: true,
    documentsCanDelete: true,
    eventsCanDelete: true,
    events: [],
    messages: [],
    ...over,
  };
}

async function openDetail(key: GridKey): Promise<HTMLElement> {
  const g = GRID[key];
  gridSpecs[g.configId] = {
    entityName: g.entity,
    idAttribute: g.id,
    nameAttribute: g.name,
    rows: [{ [g.id]: g.recordId, [g.name]: `grid-${key}` }],
  };
  const Body = g.Body as React.ComponentType<{ title: string }>;
  renderInTheme(<Body title="widget" />);
  fireEvent.click(screen.getByRole('button', { name: `grid-${key}` }));
  const dialog = await screen.findByRole('dialog');
  await within(dialog).findByTestId('record-detail-fields');
  return dialog;
}

describe('the record detail view', () => {
  it(
    "Project, Collaborate: Upload is offered; Delete only on the caller's own document and event",
    async () => {
      installDetailNet(
        'project',
        emptyNet({
          documents: mixedDocs(),
          events: [
            { sprk_eventid: guid(801), sprk_name: 'My call', _sprk_createdbycontact_value: ME },
            { sprk_eventid: guid(802), sprk_name: 'Their call', _sprk_createdbycontact_value: SOMEONE },
          ],
          messages: [
            { sprk_communicationid: guid(950), sprk_body: 'My note', sprk_bodyformat: 100000000, isMine: true },
          ],
        })
      );
      const dialog = await openDetail('project');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      const events = within(dialog).getByTestId('record-detail-events');
      await within(events).findByText('My call');

      expect(await within(dialog).findByRole('button', { name: 'Upload documents' })).toBeTruthy();
      // Delete appears exactly on the caller's rows - once the identity read (/me) has returned.
      await waitFor(() =>
        expect(within(dialog).getAllByRole('button', { name: /^Delete( event | )\S/ })).toHaveLength(2)
      );
      expect(deleteDoc('Mine.pdf', within(dialog))!).toBeTruthy();
      expect(within(dialog).getByRole('button', { name: 'Delete event My call' })).toBeTruthy();
      expect(
        within(dialog).queryAllByRole('button', {
          name: /^Delete event Their call$/,
        })
      ).toHaveLength(0);
      for (const other of ['Theirs.pdf', 'ByStaff.pdf', 'Unstamped.pdf'])
        expect(deleteDoc(other, within(dialog))).toBeNull();

      // No message has a Delete action.
      const messages = within(dialog).getByTestId('record-detail-messages');
      await within(messages).findByText('My note');
      expect(within(messages).queryAllByRole('button', { name: /delete|remove/i })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'Project, ViewOnly: no Upload and no Delete (not even on their own row); downloads remain',
    async () => {
      installDetailNet(
        'project',
        emptyNet({
          me: { contactId: ME, projects: [{ projectId: PROJECT, accessLevel: 'ViewOnly' }] },
          documents: mixedDocs(),
        })
      );
      const dialog = await openDetail('project');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);

      await waitFor(() => expect(docAction(within(docs), 'Theirs.pdf', 'Download')).toBeTruthy());
      // The list has answered and /me has settled: give a late Delete the chance to show (hide, never disable).
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(within(docs).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
    },
    SLOW
  );

  it(
    'Project, level unknown (/me fails): no Upload and no Delete anywhere, but the documents still list',
    async () => {
      installDetailNet('project', emptyNet({ me: null, documents: mixedDocs() }));
      const dialog = await openDetail('project');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      await new Promise(resolve => setTimeout(resolve, 50));

      expect(within(dialog).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
    },
    SLOW
  );

  it(
    'Matter, the BFF says the caller can create: the matter documents route, Upload offered, Delete on own only',
    async () => {
      installDetailNet('matter', emptyNet({ documents: mixedDocs(), documentsCanCreate: true }));
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);

      expect(await within(dialog).findByRole('button', { name: 'Upload documents' })).toBeTruthy();
      await waitFor(() => expect(within(docs).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1));
      expect(bffApiCall.mock.calls.map(c => String(c[0]))).toContain(`/api/v1/external/matters/${MATTER}/documents`);
    },
    SLOW
  );

  // R4 D-27 (#2962): a workforce role with Create but not Delete on documents. The Documents section offers Upload and no
  // Delete on any row (the delete route would answer 403); with canDelete true the caller's own row has it again.
  it.each([
    [false, 0],
    [true, 1],
  ])(
    'Matter, canCreate true and canDelete %s: Upload offered, Delete on %i row(s)',
    async (canDelete, deletes) => {
      installDetailNet(
        'matter',
        emptyNet({ documents: mixedDocs(), documentsCanCreate: true, documentsCanDelete: canDelete })
      );
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);

      expect(await within(dialog).findByRole('button', { name: 'Upload documents' })).toBeTruthy();
      if (deletes > 0) {
        expect(await findDeleteDoc('Mine.pdf', within(docs))).toBeTruthy();
      } else {
        // The list has answered and /me has settled: give a late Delete the chance to show (hide, never disable).
        await new Promise(resolve => setTimeout(resolve, 100));
      }
      expect(within(docs).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(deletes);
      for (const other of ['Theirs.pdf', 'ByStaff.pdf', 'Unstamped.pdf'])
        expect(deleteDoc(other, within(docs))).toBeNull();
    },
    SLOW
  );

  it(
    'Matter, a ViewOnly reader (canCreate false): no Upload and no Delete (not even on their own row); downloads remain',
    async () => {
      installDetailNet('matter', emptyNet({ documents: mixedDocs(), documentsCanCreate: false }));
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);

      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
      expect(docAction(within(docs), 'Theirs.pdf', 'Download')).toBeTruthy();
      // The list has answered and /me has settled: give a late Delete the chance to show (hide, never disable).
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(within(docs).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'Work assignment, a ViewOnly reader (canCreate false): no Upload; a Collaborate one (true) has it',
    async () => {
      installDetailNet('wa', emptyNet({ documents: mixedDocs(), documentsCanCreate: false }));
      const viewOnly = await openDetail('wa');
      const docs = await within(viewOnly).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      expect(within(viewOnly).queryByRole('button', { name: 'Upload documents' })).toBeNull();
      cleanup();

      installDetailNet('wa', emptyNet({ documents: mixedDocs(), documentsCanCreate: true }));
      const collaborate = await openDetail('wa');
      const docs2 = await within(collaborate).findByTestId('record-detail-documents');
      await within(docs2).findByText('Mine.pdf', undefined, SLOW);
      expect(await within(collaborate).findByRole('button', { name: 'Upload documents' })).toBeTruthy();
    },
    SLOW
  );

  it(
    'Matter, a ViewOnly reader and no documents: no Upload in the empty state either',
    async () => {
      installDetailNet('matter', emptyNet({ documents: [], documentsCanCreate: false }));
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('No Documents', undefined, SLOW);
      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
    },
    SLOW
  );

  it(
    'Matter, a BFF that does not say (no canCreate member): fail closed, no Upload',
    async () => {
      installDetailNet('matter', emptyNet({ documents: mixedDocs(), documentsCanCreate: undefined }));
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
    },
    SLOW
  );

  it(
    "Project: the level from /me still decides Upload and Delete; the list's canCreate does not override it",
    async () => {
      installDetailNet(
        'project',
        emptyNet({
          me: { contactId: ME, projects: [{ projectId: PROJECT, accessLevel: 'ViewOnly' }] },
          documents: mixedDocs(),
          documentsCanCreate: true,
        })
      );
      const dialog = await openDetail('project');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      // The list has answered and /me has settled: give a late Delete the chance to show (hide, never disable).
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(within(docs).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      expect(within(dialog).queryByRole('button', { name: 'Upload documents' })).toBeNull();
    },
    SLOW
  );

  it.each([
    [true, true],
    [false, false],
  ])(
    'Project, per-record caller (task 036 fix round 2, F3): the list canCreate=%s decides Upload and own-row Delete (offered: %s) over a ViewOnly level',
    async (canCreate, offered) => {
      installDetailNet(
        'project',
        emptyNet({
          me: {
            contactId: ME,
            projects: [{ projectId: PROJECT, accessLevel: 'ViewOnly' }],
            writeAccessPerRecord: true,
          },
          documents: mixedDocs(),
          documentsCanCreate: canCreate,
        })
      );
      const dialog = await openDetail('project');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      // /me has returned once the caller's own Delete shows (canCreate true); with canCreate false there is none to wait for.
      if (offered)
        await waitFor(() => expect(within(docs).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1));
      else {
        // The list has answered and /me has settled: give a late Delete the chance to show (hide, never disable).
        await new Promise(resolve => setTimeout(resolve, 100));
        expect(within(docs).queryAllByRole('button', { name: /^Delete(\s|$)/ })).toHaveLength(0);
      }

      expect(within(dialog).queryByRole('button', { name: 'Upload documents' }) !== null).toBe(offered);
      expect(docAction(within(docs), 'Theirs.pdf', 'Download')).toBeTruthy();
    },
    SLOW
  );

  it(
    'Service request (caller is not the requester): documents via the servicerequests route, deletable like any other; the request itself has no Delete',
    async () => {
      installDetailNet('sr', emptyNet({ documents: mixedDocs() }));
      const dialog = await openDetail('sr');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      await waitFor(() => expect(within(dialog).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1));

      // The only Delete in the whole dialog is the caller's own document: nothing deletes the request or a message.
      expect(deleteDoc('Mine.pdf', within(dialog))!).toBeTruthy();
      expect(within(dialog).queryAllByRole('button', { name: /delete|remove/i })).toHaveLength(1);

      const calls = bffApiCall.mock.calls.map(c => String(c[0]));
      expect(calls).toContain(`/api/v1/external/servicerequests/${SERVICE_REQUEST}/documents`);
      // Never the module fetch for the documents of a service request.
      const moduleDocumentReads = bffApiCall.mock.calls
        .filter(c => String(c[0]).endsWith('/api/dataverse/fetch'))
        .filter(
          c => (JSON.parse(String((c[1] as RequestInit).body)) as { entityName: string }).entityName === 'sprk_document'
        );
      expect(moduleDocumentReads).toHaveLength(0);
    },
    SLOW
  );

  it(
    'Service request with no documents of its own: no Delete control exists in the dialog at all',
    async () => {
      installDetailNet(
        'sr',
        emptyNet({ documents: [doc(2, 'Theirs.pdf', { _sprk_createdbycontact_value: SOMEONE })] })
      );
      const dialog = await openDetail('sr');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Theirs.pdf', undefined, SLOW);
      await new Promise(resolve => setTimeout(resolve, 50));

      expect(within(dialog).queryAllByRole('button', { name: /delete|remove/i })).toHaveLength(0);
    },
    SLOW
  );

  it(
    "a document's own detail has no documents section and no Delete",
    async () => {
      installDetailNet('document', emptyNet());
      const dialog = await openDetail('document');
      await new Promise(resolve => setTimeout(resolve, 50));
      expect(within(dialog).queryByTestId('record-detail-documents')).toBeNull();
      expect(within(dialog).queryAllByRole('button', { name: /delete|remove/i })).toHaveLength(0);
    },
    SLOW
  );

  it(
    'confirm then delete in the detail view: the DELETE goes to the external plane, the row disappears, then a 403 keeps the next',
    async () => {
      let refuse = false;
      installDetailNet(
        'matter',
        emptyNet({
          documents: [
            doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME }),
            doc(5, 'Mine too.pdf', { _sprk_createdbycontact_value: ME }),
          ],
          onDelete: () => {
            if (refuse) throw new ApiError(403, problem(403, { reasonCode: 'sdap.access.deny.delete_own' }));
            return undefined;
          },
        })
      );
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('Mine.pdf', undefined, SLOW);
      await waitFor(() => expect(within(docs).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(2));

      // The confirmation appears on top of the detail view; nothing is sent until Delete is pressed.
      fireEvent.click(deleteDoc('Mine.pdf', within(docs))!);
      const confirm = await confirmDialog();
      expect(deleteCalls()).toHaveLength(0);
      fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
      await waitFor(() => expect(within(docs).queryByText('Mine.pdf')).toBeNull());
      expect(deleteCalls().map(c => c[0])).toEqual([`/api/v1/external/documents/${guid(901)}`]);
      expect(within(docs).getByText('Mine too.pdf')).toBeTruthy();

      // The detail dialog is reachable again once the confirmation has closed (tabster lifts its aria-hidden on a debounce).
      refuse = true;
      fireEvent.click(await findDeleteDoc('Mine too.pdf', within(docs)));
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));
      expect((await within(dialog).findByTestId('delete-own-error', undefined, SLOW)).textContent).toMatch(
        /cannot delete this document/
      );
      expect(within(docs).getByText('Mine too.pdf')).toBeTruthy();
    },
    SLOW
  );

  it(
    'cancel, then delete in one detail view: the second confirmation is reachable by role and works',
    async () => {
      installDetailNet(
        'matter',
        emptyNet({
          documents: [
            doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME }),
            doc(5, 'Mine too.pdf', { _sprk_createdbycontact_value: ME }),
          ],
        })
      );
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await waitFor(() => expect(within(docs).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(2));

      // First confirmation: Cancel sends nothing and closes it.
      fireEvent.click(deleteDoc('Mine.pdf', within(docs))!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByText(/^Delete document$/)).toBeNull());
      expect(deleteCalls()).toHaveLength(0);

      // Second confirmation, same detail view: found by role (not aria-hidden), and Delete works.
      fireEvent.click(await findDeleteDoc('Mine.pdf', within(docs)));
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));
      await waitFor(() => expect(within(docs).queryByText('Mine.pdf')).toBeNull());
      expect(deleteCalls().map(c => c[0])).toEqual([`/api/v1/external/documents/${guid(901)}`]);
      expect(within(docs).getByText('Mine too.pdf')).toBeTruthy();
    },
    SLOW
  );

  it(
    'two consecutive deletes in one detail view: both confirmations are reachable by role and both rows go',
    async () => {
      installDetailNet(
        'matter',
        emptyNet({
          documents: [
            doc(1, 'Mine.pdf', { _sprk_createdbycontact_value: ME }),
            doc(5, 'Mine too.pdf', { _sprk_createdbycontact_value: ME }),
          ],
        })
      );
      const dialog = await openDetail('matter');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await waitFor(() => expect(within(docs).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(2));

      fireEvent.click(deleteDoc('Mine.pdf', within(docs))!);
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));
      await waitFor(() => expect(within(docs).queryByText('Mine.pdf')).toBeNull());

      fireEvent.click(await findDeleteDoc('Mine too.pdf', within(docs)));
      fireEvent.click(within(await confirmDialog()).getByRole('button', { name: 'Delete' }));
      await waitFor(() => expect(within(docs).queryByText('Mine too.pdf')).toBeNull());

      expect(deleteCalls().map(c => c[0])).toEqual([
        `/api/v1/external/documents/${guid(901)}`,
        `/api/v1/external/documents/${guid(905)}`,
      ]);
      expect(within(dialog).queryByTestId('delete-own-error')).toBeNull();
    },
    SLOW
  );

  it(
    'paging to the next record does not read /me again (identity does not change per record)',
    async () => {
      installDetailNet('matter', emptyNet({ documents: mixedDocs() }));
      const NEXT = guid(202);
      const Host: React.FC = () => {
        const [index, setIndex] = React.useState(0);
        return (
          <RecordTemplateModal
            open
            onClose={() => undefined}
            config={RECORD_TEMPLATES.sprk_matter}
            recordIds={[MATTER, NEXT]}
            index={index}
            onIndexChange={setIndex}
          />
        );
      };
      renderInTheme(<Host />);
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByTestId('record-detail-fields');
      await within(dialog).findByText('Mine.pdf', undefined, SLOW);
      await waitFor(() => expect(within(dialog).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1));

      fireEvent.click(within(dialog).getByRole('button', { name: 'Next record' }));
      await within(dialog).findByText('2 of 2');
      await within(dialog).findByTestId('record-detail-fields');
      await within(dialog).findByText('Mine.pdf', undefined, SLOW);
      // Delete is still offered on the second record: the identity from the one read is kept.
      await waitFor(() => expect(within(dialog).queryAllByRole('button', { name: /^Delete \S/ })).toHaveLength(1));

      expect(bffApiCall.mock.calls.filter(c => c[0] === '/api/v1/external/me')).toHaveLength(1);
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Owner decisions 2026-10-11: delete a service request (the requester), recall when it has activity
// ---------------------------------------------------------------------------

const SR_ROUTE = `/api/v1/external/servicerequests/${SERVICE_REQUEST}`;
const SR_MESSAGES = `${SR_ROUTE}/messages`;
const HAS_ACTIVITY_DETAIL =
  "This request already has activity (documents, messages or other records), so it can't be deleted. You can ask legal to recall it by sending a request to recall.";

/** A request the signed-in caller (ME) requested; the module fetch serialises the lookup as an entity reference. */
const requestedByMe = { sprk_requestedby: { id: ME, logicalName: 'contact', name: 'Me Myself' } };
const requestedBySomeone = { sprk_requestedby: { id: SOMEONE, logicalName: 'contact', name: 'Someone Else' } };

const messagePosts = (): unknown[][] =>
  bffApiCall.mock.calls.filter(
    c => (c[1] as RequestInit | undefined)?.method === 'POST' && /\/messages$/.test(String(c[0]))
  );
const messageReads = (): unknown[][] =>
  bffApiCall.mock.calls.filter(
    c => (c[1] as RequestInit | undefined)?.method === undefined && String(c[0]) === SR_MESSAGES
  );

const hasRelatedRecords = (): ApiError =>
  new ApiError(
    409,
    problem(409, {
      reasonCode: 'has_related_records',
      title: 'Service request has activity',
      detail: HAS_ACTIVITY_DETAIL,
    })
  );

/** The "Send recall request" box (a nested modal): found once tabster has finished its hide pass. */
async function recallDialog(): Promise<HTMLElement> {
  const dialog = await screen.findByRole('dialog', { name: 'Send recall request' }, { timeout: 5000 });
  await expectReachableAfterHidePass(dialog);
  return dialog;
}

/** Requester, a request with no related record: Delete, confirm, and the server's answer. */
async function deleteTheRequest(dialog: HTMLElement): Promise<void> {
  fireEvent.click(await deleteRequestButton(dialog));
  const confirm = await confirmDialog(/^Delete service request$/);
  fireEvent.click(within(confirm).getByRole('button', { name: 'Delete' }));
}

describe('service request: who sees Delete', () => {
  it(
    'the requester sees Delete (named for the request); nothing else in the dialog deletes it',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe }));
      const dialog = await openDetail('sr');
      const button = await deleteRequestButton(dialog);
      expect(button).toBeTruthy();
      expect(within(dialog).getAllByRole('button', { name: /delete|remove/i })).toHaveLength(1);
      // Nothing is sent until the user confirms.
      expect(deleteCalls()).toHaveLength(0);
    },
    SLOW
  );

  it.each([
    ['someone else requested it', { record: requestedBySomeone }],
    ['the record names no requester', { record: {} }],
    ['the caller identity could not be read (/me fails)', { record: requestedByMe, me: null }],
  ])(
    'a non-requester sees no Delete: %s',
    async (_label, over) => {
      installDetailNet('sr', emptyNet(over as Partial<DetailNet>));
      const dialog = await openDetail('sr');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('No Documents', undefined, SLOW);
      await new Promise(resolve => setTimeout(resolve, 100));
      expectNoDeleteRequest(dialog);
      expect(within(dialog).queryByTestId('service-request-actions')).toBeNull();
    },
    SLOW
  );

  it(
    'no other record type offers Delete on the record itself, even where the caller is named as requester',
    async () => {
      installDetailNet('matter', emptyNet({ record: requestedByMe }));
      const dialog = await openDetail('matter');
      await within(dialog).findByTestId('record-detail-documents');
      await new Promise(resolve => setTimeout(resolve, 100));
      expectNoDeleteRequest(dialog);
    },
    SLOW
  );

  it('the requester rule reads an id, never a name, and fails closed', () => {
    const me = { contactId: ME, systemUserId: null } as CallerIdentity;
    expect(isRequestedByCaller(requestedByMe, me)).toBe(true);
    expect(isRequestedByCaller({ sprk_requestedby: { Id: ME.toUpperCase() } }, me)).toBe(true);
    expect(isRequestedByCaller({ _sprk_requestedby_value: ME }, me)).toBe(true);
    expect(isRequestedByCaller(requestedBySomeone, me)).toBe(false);
    // A name that looks like the caller is not an identity.
    expect(isRequestedByCaller({ sprk_requestedby: { name: 'Me Myself' } }, me)).toBe(false);
    expect(isRequestedByCaller({}, me)).toBe(false);
    expect(isRequestedByCaller(requestedByMe, null)).toBe(false);
    // A systemuser principal with no linked contact never matches (the server's gate is the contact).
    expect(isRequestedByCaller(requestedByMe, asSystemUser)).toBe(false);
    expect(requestedByIdOf({ sprk_requestedby: { id: '00000000-0000-0000-0000-000000000000' } })).toBeNull();
  });
});

describe('service request: delete', () => {
  it(
    'asks first; Cancel sends nothing',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe }));
      const dialog = await openDetail('sr');
      fireEvent.click(await deleteRequestButton(dialog));
      const confirm = await confirmDialog(/^Delete service request$/);
      expect(within(confirm).getByText(/Delete "Request R"\?/)).toBeTruthy();
      fireEvent.click(within(confirm).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByText(/^Delete service request$/)).toBeNull());
      expect(deleteCalls()).toHaveLength(0);
      expect(await deleteRequestButton(dialog)).toBeTruthy();
    },
    SLOW
  );

  it(
    '204: one DELETE to the request route, then the request is shown as deleted and its actions and thread go',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe, onDelete: () => undefined }));
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);

      expect(await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW)).toBeTruthy();
      expect(within(dialog).getByText('This service request was deleted')).toBeTruthy();
      expect(deleteCalls()).toEqual([[SR_ROUTE, { method: 'DELETE' }]]);
      expectNoDeleteRequest(dialog);
      expect(within(dialog).queryByTestId('record-detail-messages')).toBeNull();
      expect(within(dialog).queryByTestId('service-request-has-activity')).toBeNull();
    },
    SLOW
  );

  it(
    '403: the shared denial message, the request stays, and Delete is still offered',
    async () => {
      installDetailNet(
        'sr',
        emptyNet({
          record: requestedByMe,
          onDelete: () => {
            throw new ApiError(403, problem(403, { reasonCode: 'sdap.access.deny.delete_own' }));
          },
        })
      );
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);

      const error = await within(dialog).findByTestId('delete-own-error', undefined, SLOW);
      expect(error.textContent).toMatch(
        /^Only the person who submitted this request can delete it\. Nothing was deleted\.$/
      );
      expect(within(dialog).queryByTestId('service-request-has-activity')).toBeNull();
      expect(within(dialog).queryByTestId('record-detail-deleted')).toBeNull();
      expect(await deleteRequestButton(dialog)).toBeTruthy();
    },
    SLOW
  );

  it(
    '503: says nothing was deleted and to retry; Delete is still offered and a retry that succeeds deletes it',
    async () => {
      let unavailable = true;
      installDetailNet(
        'sr',
        emptyNet({
          record: requestedByMe,
          onDelete: () => {
            if (unavailable) {
              throw new ApiError(503, problem(503, { reasonCode: 'sdap.access.delete_own_unavailable' }));
            }
            return undefined;
          },
        })
      );
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);

      const error = await within(dialog).findByTestId('delete-own-error', undefined, SLOW);
      expect(error.textContent).toMatch(/nothing was deleted.*try again in a moment/i);
      expect(within(dialog).queryByTestId('service-request-has-activity')).toBeNull();
      expect(within(dialog).queryByRole('button', { name: 'Send recall request' })).toBeNull();

      unavailable = false;
      await deleteTheRequest(dialog);
      expect(await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW)).toBeTruthy();
      expect(deleteCalls()).toHaveLength(2);
    },
    SLOW
  );

  it('403 wording: a service request names its submitter; every other noun keeps the creator wording', () => {
    const forbidden = (): ApiError => new ApiError(403, problem(403, { reasonCode: 'sdap.access.deny.delete_own' }));
    const sr = deleteFailureOf(forbidden(), 'service request');
    if (sr.kind !== 'error') throw new Error('expected an error message');
    expect(sr.message).toBe('Only the person who submitted this request can delete it. Nothing was deleted.');
    for (const noun of ['document', 'task', 'event']) {
      const other = deleteFailureOf(forbidden(), noun);
      if (other.kind !== 'error') throw new Error('expected an error message');
      expect(other.message).toMatch(new RegExp(`cannot delete this ${noun}: only the person who created it`));
    }
  });

  it('the refusal wording: 409 has_related_records is the activity message, never the stored-file one', () => {
    const failure = deleteFailureOf(hasRelatedRecords(), 'service request');
    if (failure.kind !== 'error') throw new Error('expected an error message');
    expect(failure.reasonCode).toBe('has_related_records');
    expect(failure.message).toMatch(/already has activity/);
    expect(failure.message).toMatch(/can't be deleted/);
    expect(failure.message).not.toMatch(/stored file/);
    // The server's own detail is never echoed; the client's wording stands.
    expect(failure.message).not.toBe(HAS_ACTIVITY_DETAIL);
  });
});

// Owner decision 2026-10-12: a closed service request cannot be deleted (409 service_request_closed).
const SR_CLOSED_MESSAGE = "This request is closed, so it can't be deleted. Nothing was deleted.";

const serviceRequestClosed = (): ApiError =>
  new ApiError(
    409,
    problem(409, {
      reasonCode: 'service_request_closed',
      title: 'Service request is closed',
      detail: "This request is closed, so it can't be deleted.",
    })
  );

describe('service request: closed (owner decision 2026-10-12)', () => {
  it.each([
    ['statecode 1', { statecode: 1 }],
    ['statuscode 2 (the closed status reason)', { statuscode: 2 }],
    // The module fetch serialises an option set as the SDK object, not a bare number (measured on live data).
    ['statecode 1 as the SDK object', { statecode: { value: 1, extensionData: null } }],
    ['statuscode 2 as the SDK object', { statuscode: { value: 2, extensionData: null } }],
  ])(
    'a closed request (%s) shows no Delete, even to its requester',
    async (_label, closedColumns) => {
      installDetailNet('sr', emptyNet({ record: { ...requestedByMe, ...closedColumns } }));
      const dialog = await openDetail('sr');
      const docs = await within(dialog).findByTestId('record-detail-documents');
      await within(docs).findByText('No Documents', undefined, SLOW);
      await new Promise(resolve => setTimeout(resolve, 100));
      expectNoDeleteRequest(dialog);
      expect(within(dialog).queryByTestId('service-request-actions')).toBeNull();
    },
    SLOW
  );

  it(
    'an open request (statecode 0, statuscode 1) still shows Delete',
    async () => {
      installDetailNet('sr', emptyNet({ record: { ...requestedByMe, statecode: 0, statuscode: 1 } }));
      const dialog = await openDetail('sr');
      expect(await deleteRequestButton(dialog)).toBeTruthy();
    },
    SLOW
  );

  it(
    'the detail read asks for statecode, and statecode is not shown as a field',
    async () => {
      installDetailNet('sr', emptyNet({ record: { ...requestedByMe, statecode: 0 } }));
      const dialog = await openDetail('sr');
      const fetches = bffApiCall.mock.calls
        .filter(c => String(c[0]).endsWith('/api/dataverse/fetch'))
        .map(c => JSON.parse(String((c[1] as RequestInit).body)) as { entityName: string; fetchXml: string })
        .filter(b => b.entityName === 'sprk_servicerequest');
      expect(fetches.length).toBeGreaterThan(0);
      for (const f of fetches) expect(f.fetchXml).toContain('<attribute name="statecode"/>');
      expect(within(dialog).getByTestId('record-detail-fields').textContent).not.toMatch(/statecode/i);
    },
    SLOW
  );

  it(
    '409 service_request_closed (a stale read): the closed message, nothing deleted, no retry, Delete withdrawn',
    async () => {
      installDetailNet(
        'sr',
        emptyNet({
          record: requestedByMe,
          onDelete: () => {
            throw serviceRequestClosed();
          },
        })
      );
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);

      const error = await within(dialog).findByTestId('delete-own-error', undefined, SLOW);
      expect(error.textContent).toBe(SR_CLOSED_MESSAGE);
      expect(error.textContent).not.toMatch(/try again|stored file/i);
      // The toolbar's Delete belongs to the record bar, which hears of the withdrawal through
      // ServiceRequestActions' onDeleteActionChange effect: one render after the error is shown. Wait for it.
      await waitFor(() => expectNoDeleteRequest(dialog));
      expect(within(dialog).queryByTestId('service-request-has-activity')).toBeNull();
      expect(within(dialog).queryByRole('button', { name: 'Send recall request' })).toBeNull();
      expect(within(dialog).queryByTestId('record-detail-deleted')).toBeNull();
      expect(deleteCalls()).toHaveLength(1);
    },
    SLOW
  );

  it('the refusal wording: 409 service_request_closed is the closed message, never the stored-file one', () => {
    const failure = deleteFailureOf(serviceRequestClosed(), 'service request');
    if (failure.kind !== 'error') throw new Error('expected an error message');
    expect(failure.reasonCode).toBe('service_request_closed');
    expect(failure.message).toBe(SR_CLOSED_MESSAGE);
    expect(failure.message).not.toMatch(/stored file|try again/i);
  });

  it('the closed rule reads statecode 1 or statuscode 2 and fails open on an unread state (the server decides)', () => {
    expect(isServiceRequestClosed({ statecode: 1 })).toBe(true);
    expect(isServiceRequestClosed({ statuscode: 2 })).toBe(true);
    expect(isServiceRequestClosed({ statecode: 0, statuscode: 1 })).toBe(false);
    expect(isServiceRequestClosed({})).toBe(false);
    expect(isServiceRequestClosed(null)).toBe(false);
  });

  it('the closed rule reads the SDK object the module fetch returns ({ value, extensionData }), and only that shape', () => {
    const sdk = (value: number | null) => ({ value, extensionData: null });
    // Must-fire: the measured live shape.
    expect(isServiceRequestClosed({ statecode: sdk(1) })).toBe(true);
    expect(isServiceRequestClosed({ statuscode: sdk(2) })).toBe(true);
    expect(isServiceRequestClosed({ statecode: { Value: 1 } })).toBe(true);
    // Must-not-fire: an open request in the same shape, and values that are not whole numbers.
    expect(isServiceRequestClosed({ statecode: sdk(0), statuscode: sdk(1) })).toBe(false);
    expect(isServiceRequestClosed({ statecode: sdk(2), statuscode: sdk(1) })).toBe(false);
    expect(isServiceRequestClosed({ statecode: sdk(null), statuscode: {} })).toBe(false);
    expect(isServiceRequestClosed({ statecode: 'Inactive', statuscode: 'Closed' })).toBe(false);
  });
});

describe('service request: 409 has_related_records and the recall request', () => {
  /** A request that has activity; the recall post answers 201 (the thread re-read then carries the message). */
  function activityNet(over: Partial<DetailNet> = {}): DetailNet {
    return emptyNet({
      record: requestedByMe,
      onDelete: () => {
        throw hasRelatedRecords();
      },
      onPostMessage: () => ({ sprk_communicationid: guid(960), isMine: true }),
      ...over,
    });
  }

  it(
    '409: shows that the request has activity and cannot be deleted, keeps the request, and offers a recall',
    async () => {
      installDetailNet('sr', activityNet());
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);

      const notice = await within(dialog).findByTestId('service-request-has-activity', undefined, SLOW);
      expect(notice.textContent).toMatch(/already has activity/);
      expect(notice.textContent).toMatch(/can't be deleted/);
      // Reachable by role once tabster lifts the page's aria-hidden after the confirmation closes.
      expect(await within(notice).findByRole('button', { name: 'Send recall request' }, SLOW)).toBeTruthy();
      // The generic error bar is not shown beside it, and the request is still there.
      expect(within(dialog).queryByTestId('delete-own-error')).toBeNull();
      expect(within(dialog).queryByTestId('record-detail-deleted')).toBeNull();
      expect(within(dialog).getByTestId('record-detail-fields')).toBeTruthy();
      // Nothing has been posted: the recall is the user's choice.
      expect(messagePosts()).toHaveLength(0);
    },
    SLOW
  );

  it(
    'recall: the box is prefilled and editable; Send posts the EDITED text exactly once to the messages route',
    async () => {
      installDetailNet('sr', activityNet());
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);
      fireEvent.click(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW));

      const box = await recallDialog();
      const input = within(box).getByRole('textbox', { name: 'Recall request message' }) as HTMLTextAreaElement;
      expect(input.value).toBe('Please recall this request.');
      fireEvent.change(input, { target: { value: '  Raised in error - please recall this request.  ' } });
      await waitFor(() => expect(input.value).toBe('  Raised in error - please recall this request.  '));

      // A double click is one post (the server has no idempotency guard).
      const send = within(box).getByRole('button', { name: 'Send' });
      fireEvent.click(send);
      fireEvent.click(send);

      await waitFor(() => expect(messagePosts()).toHaveLength(1));
      expect(messagePosts()[0][0]).toBe(SR_MESSAGES);
      expect(JSON.parse(String((messagePosts()[0][1] as RequestInit).body))).toEqual({
        sprk_body: 'Raised in error - please recall this request.',
      });
      // No delete was retried, and nothing but the one message post was written.
      expect(deleteCalls()).toHaveLength(1);
    },
    SLOW
  );

  it(
    'recall success: a confirmation that legal was asked, the box closes, the thread is re-read, Delete is withdrawn',
    async () => {
      installDetailNet('sr', activityNet());
      const dialog = await openDetail('sr');
      await within(dialog).findByTestId('record-messages-empty', undefined, SLOW);
      const readsBefore = messageReads().length;

      await deleteTheRequest(dialog);
      fireEvent.click(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW));
      fireEvent.click(within(await recallDialog()).getByRole('button', { name: 'Send' }));

      const done = await within(dialog).findByTestId('service-request-recalled', undefined, SLOW);
      expect(done.textContent).toMatch(
        /Your recall request was posted to this request's messages for the legal team\./
      );
      expect(done.textContent).not.toMatch(/Legal has been asked/);
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Send recall request' })).toBeNull());
      // The thread is re-read from the server (never appended from the 201 body).
      await waitFor(() => expect(messageReads().length).toBe(readsBefore + 1));
      // The request now has a message, so the delete (which would 409 again) and the 409 notice are gone.
      expectNoDeleteRequest(dialog);
      expect(within(dialog).queryByTestId('service-request-has-activity')).toBeNull();
      expect(messagePosts()).toHaveLength(1);
    },
    SLOW
  );

  it(
    'recall failure: an error is shown, the box stays open with the edited text, and a retry can still succeed',
    async () => {
      let fail = true;
      installDetailNet(
        'sr',
        activityNet({
          onPostMessage: () => {
            if (fail) throw new ApiError(500, problem(500, { errorCode: 'EXT_MESSAGES_POST_FAILED' }));
            return { sprk_communicationid: guid(961), isMine: true };
          },
        })
      );
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);
      fireEvent.click(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW));

      const box = await recallDialog();
      const input = within(box).getByRole('textbox', { name: 'Recall request message' }) as HTMLTextAreaElement;
      fireEvent.change(input, { target: { value: 'My own words' } });
      await waitFor(() => expect(input.value).toBe('My own words'));
      fireEvent.click(within(box).getByRole('button', { name: 'Send' }));

      const error = await within(box).findByTestId('recall-error', undefined, SLOW);
      expect(error.textContent).toMatch(/could not be sent just now/);
      // Still open, text kept, Send available again, no confirmation.
      expect(screen.getByRole('dialog', { name: 'Send recall request' })).toBeTruthy();
      expect(input.value).toBe('My own words');
      expect((within(box).getByRole('button', { name: 'Send' }) as HTMLButtonElement).disabled).toBe(false);
      expect(screen.queryByTestId('service-request-recalled')).toBeNull();
      expect(messagePosts()).toHaveLength(1);

      // Retry from the same box: the same text goes again, and now it works.
      fail = false;
      fireEvent.click(within(box).getByRole('button', { name: 'Send' }));
      expect(await within(dialog).findByTestId('service-request-recalled', undefined, SLOW)).toBeTruthy();
      expect(messagePosts()).toHaveLength(2);
      expect(JSON.parse(String((messagePosts()[1][1] as RequestInit).body))).toEqual({ sprk_body: 'My own words' });
    },
    SLOW
  );

  it(
    'recall: a blank or over-long message cannot be sent; Cancel closes the box and posts nothing',
    async () => {
      installDetailNet('sr', activityNet());
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);
      fireEvent.click(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW));

      const box = await recallDialog();
      const input = within(box).getByRole('textbox', { name: 'Recall request message' }) as HTMLTextAreaElement;
      const send = (): HTMLButtonElement => within(box).getByRole('button', { name: 'Send' }) as HTMLButtonElement;

      fireEvent.change(input, { target: { value: '   ' } });
      await waitFor(() => expect(send().disabled).toBe(true));
      fireEvent.change(input, { target: { value: 'x'.repeat(10_001) } });
      await waitFor(() => expect(within(box).getByTestId('recall-counter').textContent).toMatch(/1 over the 10,000/));
      expect(send().disabled).toBe(true);
      fireEvent.change(input, { target: { value: 'x'.repeat(10_000) } });
      await waitFor(() => expect(send().disabled).toBe(false));

      fireEvent.click(within(box).getByRole('button', { name: 'Cancel' }));
      await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Send recall request' })).toBeNull());
      expect(messagePosts()).toHaveLength(0);
      // The 409 notice (and its recall action) is still there for another try.
      expect(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW)).toBeTruthy();
    },
    SLOW
  );

  it(
    'a recall refused with 403 shows the thread wording and keeps the box',
    async () => {
      installDetailNet(
        'sr',
        activityNet({
          onPostMessage: () => {
            throw new ApiError(403, problem(403, { reasonCode: 'sdap.external.messages.record_not_accessible' }));
          },
        })
      );
      const dialog = await openDetail('sr');
      await deleteTheRequest(dialog);
      fireEvent.click(await within(dialog).findByRole('button', { name: 'Send recall request' }, SLOW));
      const box = await recallDialog();
      fireEvent.click(within(box).getByRole('button', { name: 'Send' }));

      const error = await within(box).findByTestId('recall-error', undefined, SLOW);
      expect(error.textContent).toMatch(/do not have permission to post messages on this record/);
      expect(screen.getByRole('dialog', { name: 'Send recall request' })).toBeTruthy();
    },
    SLOW
  );
});

// ---------------------------------------------------------------------------
// Review fixes (2026-10-12): a deleted request stays deleted when paged back to; the grid re-reads after a delete
// ---------------------------------------------------------------------------

describe('service request: after a delete (review fixes 2026-10-12)', () => {
  const SR_2 = guid(602);
  const SR_3 = guid(603);

  /** The id-filtered detail reads made for one request. */
  const readsOf = (id: string): unknown[][] =>
    bffApiCall.mock.calls.filter(c => {
      const path = String(c[0]);
      if (!path.endsWith('/api/dataverse/fetch')) return false;
      const body = JSON.parse(String((c[1] as RequestInit).body)) as { entityName: string; fetchXml: string };
      return body.entityName === 'sprk_servicerequest' && body.fetchXml.includes(id);
    });

  it(
    'paging away from a deleted request and back shows "was deleted", reads it no more, and never shows a denial',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe, onDelete: () => undefined }));
      // Like the real server, a deleted request is no longer in the caller's set: its read answers no row (a denial).
      const base = bffApiCall.getMockImplementation()!;
      let gone = false;
      bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
        if (gone && String(path).endsWith('/api/dataverse/fetch')) {
          const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
          if (body.entityName === 'sprk_servicerequest' && body.fetchXml.includes(SR_2)) {
            return { entities: [], moreRecords: false };
          }
        }
        const result = await base(path, options);
        if (options?.method === 'DELETE') gone = true;
        return result;
      });

      const Host: React.FC = () => {
        const [index, setIndex] = React.useState(1);
        return (
          <RecordTemplateModal
            open
            onClose={() => undefined}
            config={RECORD_TEMPLATES.sprk_servicerequest}
            recordIds={[SERVICE_REQUEST, SR_2, SR_3]}
            index={index}
            onIndexChange={setIndex}
          />
        );
      };
      renderInTheme(<Host />);
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByTestId('record-detail-fields');
      await within(dialog).findByText('2 of 3');
      await deleteTheRequest(dialog);
      expect(await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW)).toBeTruthy();
      const readsAfterDelete = readsOf(SR_2).length;

      fireEvent.click(within(dialog).getByRole('button', { name: 'Next record' }));
      await within(dialog).findByText('3 of 3');
      await within(dialog).findByTestId('record-detail-fields');
      expect(within(dialog).queryByTestId('record-detail-deleted')).toBeNull();

      fireEvent.click(within(dialog).getByRole('button', { name: 'Previous record' }));
      await within(dialog).findByText('2 of 3');
      expect(await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW)).toBeTruthy();
      expect(within(dialog).getByText('This service request was deleted')).toBeTruthy();
      // Give a wrongly started read time to land, then check there was none and no denial is shown.
      await new Promise(resolve => setTimeout(resolve, 100));
      expect(readsOf(SR_2)).toHaveLength(readsAfterDelete);
      expect(within(dialog).queryByTestId('record-detail-denied')).toBeNull();
      expect(within(dialog).queryByRole('alert')).toBeNull();
      expect(within(dialog).queryByTestId('record-detail-notfound')).toBeNull();
    },
    SLOW
  );

  it(
    'onRecordDeleted fires once on the 204 and not on a refused delete',
    async () => {
      let refuse = true;
      installDetailNet(
        'sr',
        emptyNet({
          record: requestedByMe,
          onDelete: () => {
            if (refuse) throw new ApiError(503, problem(503, { reasonCode: 'sdap.access.delete_own_unavailable' }));
            return undefined;
          },
        })
      );
      const onRecordDeleted = vi.fn();
      renderInTheme(
        <RecordTemplateModal
          open
          onClose={() => undefined}
          config={RECORD_TEMPLATES.sprk_servicerequest}
          recordIds={[SERVICE_REQUEST]}
          index={0}
          onIndexChange={() => undefined}
          onRecordDeleted={onRecordDeleted}
        />
      );
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByTestId('record-detail-fields');
      await deleteTheRequest(dialog);
      await within(dialog).findByTestId('delete-own-error', undefined, SLOW);
      expect(onRecordDeleted).not.toHaveBeenCalled();

      refuse = false;
      await deleteTheRequest(dialog);
      await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW);
      expect(onRecordDeleted).toHaveBeenCalledTimes(1);
    },
    SLOW
  );

  it(
    'the grid is remounted (re-reads) when the modal closes after a delete, and the deleted row is not reopenable',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe, onDelete: () => undefined }));
      const dialog = await openDetail('sr');
      expect(gridMounts.count).toBe(1);
      await deleteTheRequest(dialog);
      await within(dialog).findByTestId('record-detail-deleted', undefined, SLOW);
      // The grid is not re-read while the modal is open.
      expect(gridMounts.count).toBe(1);

      // What the server would now return on the grid's re-read: the request is gone.
      gridSpecs[GRID.sr.configId].rows = [];
      fireEvent.click(within(dialog).getAllByRole('button', { name: 'Close' })[0]);
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull(), SLOW);

      expect(gridMounts.count).toBe(2);
      expect(screen.queryByText('grid-sr')).toBeNull();
    },
    SLOW
  );

  it(
    'closing without a delete leaves the grid mounted (no needless re-read)',
    async () => {
      installDetailNet('sr', emptyNet({ record: requestedByMe, onDelete: () => undefined }));
      const dialog = await openDetail('sr');
      fireEvent.click(within(dialog).getAllByRole('button', { name: 'Close' })[0]);
      await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull(), SLOW);
      expect(gridMounts.count).toBe(1);
      expect(screen.getByText('grid-sr')).toBeTruthy();
    },
    SLOW
  );
});
