/**
 * InAppWizardHost.formHost.test.tsx — the host as the form-level wizard host mounts it
 * (spaarke-mda-darkmode-theme-r3 task 060; FR-20; spike A answers 1 and 5).
 *
 * - The published opener (`publishInAppWizardOpener`) opens a REAL Report Card wizard in one SprkModal with the host's
 *   uiScale and explicit dismiss, and resolves `closed` when it closes.
 * - Record pre-link: a launch from a Matter form passes that Matter to Create Event, locked, as the code page does;
 *   a launch with no record (the Console's) passes nothing.
 * - Lookup side pane: in the top window, while a lookup the host handed the wizard is pending, the wizard's SprkModal
 *   yields (no backdrop taking pointer input, inert) and returns to blocking when it settles; typed values stay;
 *   Escape never closes it. Framed (the Console's code page), nothing changes.
 *
 * Review round 1 (2026-12-08) adds: Summarize Files' platform dialog yields like a lookup (1); a host crash is contained by
 * the shared error boundary and its launch ends `not-handled` (2); the Report Card record pre-link (3); a record name
 * with `&`, `=`, `%` or `+` reaches the wizard intact and cannot inject launch parameters (4); an invalid record id or
 * type pre-links nothing (5).
 *
 * Classification (ADR-038 §7): MAINTAIN.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { InAppWizardHost } from '../InAppWizardHost';
import { SprkModal } from '../../SprkModal/SprkModal';
import {
  IN_APP_WIZARD_OPENER_GLOBAL,
  publishInAppWizardOpener,
  type IPublishedInAppWizardOpener,
} from '../../WorkspaceShell/wizardLaunchers';
import { isFramedWindow } from '../../../utils/focusReturn';
import { WidgetErrorBoundary } from '../../WidgetErrorBoundary/WidgetErrorBoundary';

jest.mock('../../../utils/focusReturn', () => {
  const actual = jest.requireActual('../../../utils/focusReturn');
  return { ...actual, isFramedWindow: jest.fn(actual.isFramedWindow) };
});

const openLookup = jest.fn();
const openDialog = jest.fn();
jest.mock('../../../utils/adapters/xrmDataServiceAdapter', () => ({
  createXrmDataService: () => require('../../../__mocks__/mockDataService').createMockDataService(),
}));
jest.mock('../../../utils/adapters/xrmNavigationServiceAdapter', () => ({
  createXrmNavigationService: () => ({
    openRecord: jest.fn(),
    openDialog: (...args: unknown[]) => openDialog(...args),
    closeDialog: jest.fn(),
    openLookup: (...args: unknown[]) => openLookup(...args),
  }),
}));
const onLookupRecipients = jest.fn();
jest.mock('../../EmailComposer/createXrmEmailComposeHandlers', () => ({
  createXrmEmailComposeHandlers: () => ({
    onLookupRecipients: (...args: unknown[]) => onLookupRecipients(...args),
  }),
}));

let eventShouldThrow = false;
// Create Event is a stub that renders a REAL SprkModal (as the wizard's WizardShell does) and records its props.
const mockEventProps: { current: any } = { current: null };
jest.mock('../../CreateEventWizard/CreateEventWizard', () => ({
  CreateEventWizard: (p: any) => {
    mockEventProps.current = p;
    if (eventShouldThrow) throw new Error('wizard render crashed');
    return (
      <SprkModal open title="Create New Event" dismiss="explicit" uiScale={p.uiScale} onClose={p.onClose}>
        <input aria-label="Event name" defaultValue="" />
        <button
          onClick={() => void p.navigationService.openLookup({ entityTypes: ['contact'] }).catch(() => undefined)}
        >
          stub-lookup
        </button>
        <button onClick={() => void p.emailComposeHandlers.onLookupRecipients('to')}>stub-recipients</button>
        <button onClick={p.onClose}>stub-cancel</button>
      </SprkModal>
    );
  },
}));

// Summarize Files is a stub with a SprkModal and the button its "Work on Analysis" step has: navigationService.openDialog.
jest.mock('../../SummarizeFilesWizard/SummarizeFilesDialog', () => ({
  SummarizeFilesDialog: (p: any) => (
    <SprkModal open title="Summarize Files" dismiss="explicit" onClose={p.onClose}>
      <input aria-label="Notes" defaultValue="" />
      <button
        onClick={() =>
          void p.navigationService.openDialog('sprk_playbooklibrary', 'documentIds=1').catch(() => undefined)
        }
      >
        stub-open-dialog
      </button>
    </SprkModal>
  ),
}));

// Report Card is the REAL wizard; the wrapper only records the props the host gives it.
const mockReportCardProps: { current: any } = { current: null };
jest.mock('../../CreateReportCardWizard/CreateReportCardWizard', () => {
  const actual = jest.requireActual('../../CreateReportCardWizard/CreateReportCardWizard');
  const React = require('react');
  return {
    ...actual,
    CreateReportCardWizard: (p: any) => {
      mockReportCardProps.current = p;
      return React.createElement(actual.CreateReportCardWizard, p);
    },
  };
});

// Create IP Right (spaarke-ip-module-r1 task 042) is a stub that records the props the host gives it.
const mockIpRightProps: { current: any } = { current: null };
jest.mock('../../CreateIpRightWizard/CreateIpRightWizard', () => ({
  CreateIpRightWizard: (p: any) => {
    mockIpRightProps.current = p;
    return (
      <SprkModal open title="Create IP Right" dismiss="explicit" uiScale={p.uiScale} onClose={p.onClose}>
        <button onClick={p.onClose}>ip-stub-close</button>
      </SprkModal>
    );
  },
}));

let navigateTo: jest.Mock;
let unpublish: (() => void) | null = null;

beforeEach(() => {
  openLookup.mockReset();
  openDialog.mockReset();
  onLookupRecipients.mockReset();
  mockEventProps.current = null;
  mockReportCardProps.current = null;
  mockIpRightProps.current = null;
  eventShouldThrow = false;
  (isFramedWindow as jest.Mock).mockImplementation(jest.requireActual('../../../utils/focusReturn').isFramedWindow);
  navigateTo = jest.fn().mockResolvedValue(undefined);
  (window as unknown as { Xrm?: unknown }).Xrm = {
    WebApi: {
      retrieveRecord: jest.fn(async (entity: string) =>
        entity === 'systemuser' ? { _businessunitid_value: 'bu-1' } : { sprk_containerid: 'container-1' }
      ),
    },
    Utility: {
      lookupObjects: jest.fn(),
      getGlobalContext: () => ({ userSettings: { userId: '{11111111-1111-1111-1111-111111111111}' } }),
    },
    Navigation: { navigateTo },
  };
  unpublish = publishInAppWizardOpener(window);
});

afterEach(() => {
  unpublish?.();
  unpublish = null;
  delete (window as unknown as { Xrm?: unknown }).Xrm;
});

function opener(): IPublishedInAppWizardOpener {
  return (window as unknown as Record<string, IPublishedInAppWizardOpener>)[IN_APP_WIZARD_OPENER_GLOBAL];
}

const host = (
  <InAppWizardHost
    authenticatedFetch={
      jest.fn(async () => ({ ok: true, status: 200, json: async () => [] })) as unknown as typeof fetch
    }
    bffBaseUrl="https://bff.example"
    tenantId="tenant-1"
    uiScale={1.5}
  />
);

/** True when a modal backdrop exists and takes pointer input (it would sit over the Dataverse lookup pane). */
function backdropTakesPointer(): boolean {
  const backdrop = document.querySelector('.fui-DialogSurface__backdrop');
  return backdrop !== null && window.getComputedStyle(backdrop).pointerEvents !== 'none';
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(r => {
    resolve = r;
  });
  return { promise, resolve };
}

describe('the published opener drives the host', () => {
  it('opens the real Report Card wizard in one SprkModal (uiScale, explicit dismiss) and resolves "closed" on Cancel', async () => {
    renderWithProviders(host);
    let status: string | undefined;
    act(() => {
      void opener()
        .open('sprk_createreportcardwizard', 'bffBaseUrl=https%3A%2F%2Fbff.example')
        .then(s => {
          status = s;
        });
    });

    const dialog = await screen.findByRole('dialog');
    expect(document.querySelectorAll('.fui-DialogSurface')).toHaveLength(1);
    expect(document.getElementById(dialog.getAttribute('aria-labelledby')!)).toHaveTextContent(
      'Create New Report Card'
    );
    // `wizard` = 62vw × min(74vh, 760px) at scale 1; the host's uiScale 1.5 reaches the modal.
    expect(dialog.style.width).toBe('62vw');
    expect(dialog.style.height).toBe('min(74vh, 1140px)');

    fireEvent.keyDown(dialog, { key: 'Escape', code: 'Escape' });
    expect(screen.getByRole('dialog')).toBeInTheDocument();
    expect(status).toBeUndefined();

    fireEvent.click(screen.getByRole('button', { name: /^cancel$/i }));
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(status).toBe('closed'));
    expect(navigateTo).not.toHaveBeenCalled();
  });

  it('a second launch while the wizard is open reports "busy" and keeps the open wizard', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createeventwizard', '');
    });
    await screen.findByRole('dialog');
    let second: string | undefined;
    await act(async () => {
      second = await opener().open('sprk_createreportcardwizard', '');
    });
    expect(second).toBe('busy');
    expect(document.querySelectorAll('.fui-DialogSurface')).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'stub-cancel' })).toBeInTheDocument();
  });

  it('after the host unmounts, the opener reports "not-handled" (the script falls back to navigateTo)', async () => {
    const { unmount } = renderWithProviders(host);
    unmount();
    await expect(opener().open('sprk_createeventwizard', '')).resolves.toBe('not-handled');
  });
});

describe('record pre-link (step 4.2)', () => {
  it('a Create Event launch from a Matter form passes that Matter, locked, as the code page does', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open(
        'sprk_createeventwizard',
        'entityType=sprk_matter&entityId=%7BAAAAAAAA-1111-4111-8111-111111111111%7D&recordName=Acme%20v.%20Roadrunner&bffBaseUrl=x'
      );
    });
    await screen.findByRole('dialog');
    expect(mockEventProps.current.initialAssociation).toEqual({
      entityType: 'sprk_matter',
      recordId: 'aaaaaaaa-1111-4111-8111-111111111111',
      recordName: 'Acme v. Roadrunner',
    });
    expect(mockEventProps.current.lockAssociation).toBe(true);
  });

  it('must not fire: a launch with no record (the Console) passes no association and no lock', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createeventwizard', 'bffBaseUrl=https%3A%2F%2Fbff.example');
    });
    await screen.findByRole('dialog');
    expect(mockEventProps.current.initialAssociation).toBeUndefined();
    expect(mockEventProps.current.lockAssociation).toBe(false);
  });
});

describe('lookup side pane above the hosted wizard (step 4.1)', () => {
  async function openEvent() {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createeventwizard', '');
    });
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(screen.getByLabelText('Event name'), { target: { value: 'Kick-off' } });
    return dialog;
  }

  it.each([
    ['navigationService.openLookup', 'stub-lookup', () => openLookup],
    ['emailComposeHandlers.onLookupRecipients', 'stub-recipients', () => onLookupRecipients],
  ])('in the top window, %s makes the modal yield only while pending', async (_label, button, mockFn) => {
    const pending = deferred<unknown>();
    mockFn().mockReturnValue(pending.promise);
    await openEvent();
    expect(backdropTakesPointer()).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: button }));
    await waitFor(() => expect(screen.getByRole('dialog')).toHaveAttribute('inert'));
    expect(backdropTakesPointer()).toBe(false);
    // Escape does not close the wizard while the pane is open.
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape', code: 'Escape' });
    expect(screen.getByRole('dialog')).toBeInTheDocument();

    await act(async () => {
      pending.resolve([]);
      await pending.promise;
    });
    await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveAttribute('inert'));
    expect(backdropTakesPointer()).toBe(true);
    expect(screen.getByLabelText('Event name')).toHaveValue('Kick-off');
    expect(mockFn()).toHaveBeenCalledTimes(1);
  });

  it('a lookup that fails still ends the yield (the wizard blocks again)', async () => {
    const pending = deferred<unknown>();
    openLookup.mockReturnValue(pending.promise.then(() => Promise.reject(new Error('pane failed'))));
    await openEvent();
    fireEvent.click(screen.getByRole('button', { name: 'stub-lookup' }));
    await waitFor(() => expect(screen.getByRole('dialog')).toHaveAttribute('inert'));
    await act(async () => {
      pending.resolve(undefined);
      await pending.promise.catch(() => undefined);
    });
    await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveAttribute('inert'));
    expect(backdropTakesPointer()).toBe(true);
  });

  it('must not fire: framed (the Console code page), a pending lookup leaves the modal blocking as before', async () => {
    (isFramedWindow as jest.Mock).mockReturnValue(true);
    const pending = deferred<unknown>();
    openLookup.mockReturnValue(pending.promise);
    await openEvent();

    fireEvent.click(screen.getByRole('button', { name: 'stub-lookup' }));
    await act(async () => {
      await Promise.resolve();
    });
    expect(openLookup).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('dialog')).not.toHaveAttribute('inert');
    expect(backdropTakesPointer()).toBe(true);
    await act(async () => {
      pending.resolve([]);
      await pending.promise;
    });
  });
});

// ---------------------------------------------------------------------------------------------------------------
// Review round 1
// ---------------------------------------------------------------------------------------------------------------

const MATTER_ID = 'aaaaaaaa-1111-4111-8111-111111111111';

/** Launch data as the ribbon (`sprk_wizard_commands.js`) builds it: each value encoded once. */
function ribbonData(recordName: string, entityType = 'sprk_matter', entityId = MATTER_ID): string {
  return `entityType=${entityType}&entityId=${encodeURIComponent(entityId)}&recordName=${encodeURIComponent(recordName)}&bffBaseUrl=${encodeURIComponent('https://bff.example')}`;
}

describe('Summarize Files platform dialog yields like a lookup (finding 1)', () => {
  async function openSummarize() {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_summarizefileswizard', 'bffBaseUrl=x');
    });
    await screen.findByRole('dialog');
    fireEvent.change(screen.getByLabelText('Notes'), { target: { value: 'keep me' } });
  }

  it('in the top window, navigationService.openDialog makes the modal yield only while the dialog is open', async () => {
    const pending = deferred<unknown>();
    openDialog.mockReturnValue(pending.promise);
    await openSummarize();
    expect(backdropTakesPointer()).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: 'stub-open-dialog' }));
    await waitFor(() => expect(screen.getByRole('dialog')).toHaveAttribute('inert'));
    expect(backdropTakesPointer()).toBe(false);
    expect(openDialog).toHaveBeenCalledWith('sprk_playbooklibrary', 'documentIds=1');

    await act(async () => {
      pending.resolve({ confirmed: true });
      await pending.promise;
    });
    await waitFor(() => expect(screen.getByRole('dialog')).not.toHaveAttribute('inert'));
    expect(backdropTakesPointer()).toBe(true);
    expect(screen.getByLabelText('Notes')).toHaveValue('keep me');
  });

  it('must not fire: framed (the Console), the dialog opens above the frame and the modal keeps blocking', async () => {
    (isFramedWindow as jest.Mock).mockReturnValue(true);
    const pending = deferred<unknown>();
    openDialog.mockReturnValue(pending.promise);
    await openSummarize();
    fireEvent.click(screen.getByRole('button', { name: 'stub-open-dialog' }));
    await act(async () => {
      await Promise.resolve();
    });
    expect(openDialog).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('dialog')).not.toHaveAttribute('inert');
    expect(backdropTakesPointer()).toBe(true);
    await act(async () => {
      pending.resolve({ confirmed: false });
      await pending.promise;
    });
  });
});

describe('Report Card record pre-link (finding 3)', () => {
  it('a launch from a Matter form passes that Matter, locked, as CreateReportCardWizard/main.tsx does', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createreportcardwizard', ribbonData('Acme v. Roadrunner'));
    });
    await screen.findByRole('dialog');
    expect(mockReportCardProps.current.initialAssociation).toEqual({
      entityType: 'sprk_matter',
      recordId: MATTER_ID,
      recordName: 'Acme v. Roadrunner',
    });
    expect(mockReportCardProps.current.lockAssociation).toBe(true);
  });

  it('must not fire: a launch with no record passes no association and no lock', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createreportcardwizard', 'bffBaseUrl=x');
    });
    await screen.findByRole('dialog');
    expect(mockReportCardProps.current.initialAssociation).toBeUndefined();
    expect(mockReportCardProps.current.lockAssociation).toBe(false);
  });
});

describe('Create IP Right launch (spaarke-ip-module-r1 task 042)', () => {
  const FAMILY_ID = 'bbbbbbbb-2222-4222-8222-222222222222';

  it('opens the IP wizard in the host modal and hands it the BFF, the fetch and the launch seed', async () => {
    renderWithProviders(host);
    let status: string | undefined;
    act(() => {
      void opener()
        .open(
          'sprk_createiprightwizard',
          `ipType=patent&familyId=%7B${FAMILY_ID.toUpperCase()}%7D&familyName=Family%20F&bffBaseUrl=https%3A%2F%2Fbff.example`
        )
        .then(s => {
          status = s;
        });
    });
    await screen.findByRole('dialog');
    expect(mockIpRightProps.current.bffBaseUrl).toBeDefined();
    expect(typeof mockIpRightProps.current.authenticatedFetch).toBe('function');
    expect(mockIpRightProps.current.embedded).toBe(false);
    expect(mockIpRightProps.current.seed).toEqual({
      ipType: 659490000,
      family: { id: FAMILY_ID, name: 'Family F' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'ip-stub-close' }));
    await waitFor(() => expect(status).toBe('closed'));
  });

  it('must not fire: a launch with no seed passes an empty seed (the user starts from a blank form)', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createiprightwizard', 'bffBaseUrl=x');
    });
    await screen.findByRole('dialog');
    expect(mockIpRightProps.current.seed).toEqual({});
  });

  it('must not fire: an id that is not a GUID is dropped, never passed on', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createiprightwizard', 'familyId=not-a-guid&matterId=%27%3Bdrop&bffBaseUrl=x');
    });
    await screen.findByRole('dialog');
    expect(mockIpRightProps.current.seed).toEqual({});
  });
});

describe('Right actions launch (spaarke-ip-module-r1, right-actions slice)', () => {
  const RIGHT_ID = 'cccccccc-3333-4333-8333-333333333333';

  it('opens the real Right actions dialog in the host SprkModal; Cancel closes it and the launch resolves closed', async () => {
    renderWithProviders(host);
    let status: string | undefined;
    act(() => {
      void opener()
        .open('sprk_iprightactions', `rightId=%7B${RIGHT_ID.toUpperCase()}%7D&bffBaseUrl=https%3A%2F%2Fbff.example`)
        .then(s => {
          status = s;
        });
    });
    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('Right actions');
    expect(screen.queryByText(/No IP right was named/)).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => expect(status).toBe('closed'));
  });

  it('must not fire: a rightId that is not a GUID names no right (the dialog says so)', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_iprightactions', 'rightId=%27%3Bdrop&bffBaseUrl=x');
    });
    await screen.findByRole('dialog');
    await screen.findByText(/No IP right was named/);
  });
});

describe('launch values are decoded once (finding 4)', () => {
  it.each([
    ['an ampersand', 'Smith & Jones'],
    ['an equals sign', 'a=b'],
    ['a percent sign', '100% Owned'],
    ['a plus sign', 'C++ Licensing'],
    ['an injected parameter', 'x&entityId=bbbbbbbb-2222-4222-8222-222222222222&entityType=sprk_project'],
  ])('a record name with %s reaches the wizard intact and the pre-link is the real record', async (_label, name) => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createeventwizard', ribbonData(name));
    });
    await screen.findByRole('dialog');
    expect(mockEventProps.current.initialAssociation).toEqual({
      entityType: 'sprk_matter',
      recordId: MATTER_ID,
      recordName: name,
    });
    expect(mockEventProps.current.lockAssociation).toBe(true);
  });
});

describe('pre-link validation (finding 5)', () => {
  it.each([
    ['a record id that is not a GUID', ribbonData('N', 'sprk_matter', 'not-a-guid')],
    ['a GUID with trailing text', ribbonData('N', 'sprk_matter', `${MATTER_ID}&x`)],
    ['a table name with illegal characters', ribbonData('N', 'sprk_matter; drop', MATTER_ID)],
    ['a table name that starts with a digit', ribbonData('N', '1matter', MATTER_ID)],
  ])('%s gives no pre-link (the wizard opens unlinked)', async (_label, data) => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createeventwizard', data);
    });
    await screen.findByRole('dialog');
    expect(mockEventProps.current.initialAssociation).toBeUndefined();
    expect(mockEventProps.current.lockAssociation).toBe(false);
  });

  it('Report Card validates the same way', async () => {
    renderWithProviders(host);
    act(() => {
      void opener().open('sprk_createreportcardwizard', ribbonData('N', 'sprk_matter', 'zzz'));
    });
    await screen.findByRole('dialog');
    expect(mockReportCardProps.current.initialAssociation).toBeUndefined();
    expect(mockReportCardProps.current.lockAssociation).toBe(false);
  });
});

describe('a host crash is contained (finding 2)', () => {
  let consoleError: jest.SpyInstance;
  beforeEach(() => {
    consoleError = jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });
  afterEach(() => {
    consoleError.mockRestore();
  });

  it('the shared boundary shows nothing, the open launch ends "not-handled", and later launches are not "busy"', async () => {
    // As FormWizardHostRoot composes it: opener with a liveness the boundary's onError flips, boundary with an empty fallback.
    unpublish?.();
    let crashed = false;
    unpublish = publishInAppWizardOpener(window, () => !crashed);
    const onError = jest.fn(() => {
      crashed = true;
    });
    const { container } = renderWithProviders(
      <WidgetErrorBoundary widgetType="FormWizardHost" onError={onError} fallback={() => null}>
        {host}
      </WidgetErrorBoundary>
    );

    eventShouldThrow = true;
    let first: string | undefined;
    act(() => {
      void opener()
        .open('sprk_createeventwizard', ribbonData('Acme'))
        .then(status => {
          first = status;
        });
    });
    await waitFor(() => expect(first).toBeDefined());

    expect(onError).toHaveBeenCalledTimes(1);
    expect(first).toBe('not-handled');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(container.textContent).toBe('');
    // The host unmounted and released its registration: the next launch is not "busy" and not swallowed.
    eventShouldThrow = false;
    await expect(opener().open('sprk_createtodowizard', '')).resolves.toBe('not-handled');
    await expect(opener().open('sprk_createeventwizard', '')).resolves.toBe('not-handled');
    expect(navigateTo).not.toHaveBeenCalled();
  });
});
