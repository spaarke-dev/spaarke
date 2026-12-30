/**
 * The record view's command bar is the labelled variant of the shared `RecordCommandBar` (owner 2026-12-02): icon with text,
 * left-aligned, like the model-driven form's command bar, for every record type.
 *
 * What runs for real: `RecordTemplateModal`, the moved R3 read (`useRecord`), the canonical `SprkModal` and the shared
 * `RecordCommandBar`. What is substituted: the network seam (`bffApiCall`), the caller's `/me` read and the section
 * renderers (an empty labelled card per section). Setup is copied from RecordTemplateModal.test.tsx; the phone viewport
 * stub from MobileLayout.test.tsx. The base harness mounts no section hosts, so only Refresh and Copy link are offered;
 * every other action in a type's toolbar must be absent (hide, don't disable).
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const h = vi.hoisted(() => ({ bffApiCall: vi.fn(), getExternalUserContext: vi.fn() }));

// The Events and Files lists are the shared grid (R4 D-25, #2960): it reads its configuration and the host column metadata through this seam.
vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return { ...actual, bffApiCall: h.bffApiCall, getExternalUserContext: h.getExternalUserContext };
});

import { RECORD_DETAIL_ENTITIES } from '../src/components/detail/RecordDetailFields';
import { PHONE_MEDIA_QUERY } from '../src/components/phoneLayout';
import { RECORD_ACTION_TEXT, RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { RECORD_SECTION_LABELS, type RecordSectionId } from '../src/components/record/recordTemplate.types';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';

const ENTITIES = [
  'sprk_project',
  'sprk_matter',
  'sprk_workassignment',
  'sprk_invoice',
  'sprk_servicerequest',
  'sprk_document',
  'sprk_event',
] as const;

const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const ID = guid(201);

/** A row for any of the seven entities: its id column, a number and a name (an event's is the BFF's DTO shape). */
function rowFor(entity: string, id: string): Record<string, unknown> {
  const detail = RECORD_DETAIL_ENTITIES[entity];
  const config = RECORD_TEMPLATES[entity];
  return {
    [detail.idAttribute]: id,
    [config.nameAttribute]: `${config.label} name`,
    ...(config.titleNumberAttribute ? { [config.titleNumberAttribute]: 'NUM-1' } : {}),
  };
}

/** Answers the record read (the module fetch, or an event's own `GET /events/{id}`) with a row for the entity. */
function installRead(): void {
  h.bffApiCall.mockImplementation(async (path: string, options?: RequestInit) => {
    const eventById = /\/api\/v1\/external\/events\/([^/]+)$/.exec(path);
    if (eventById) return rowFor('sprk_event', eventById[1]);
    if (!path.endsWith('/api/v1/external/api/dataverse/fetch')) throw new Error(`unexpected BFF call ${path}`);
    const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
    const id = /operator="eq" value="([^"]+)"/.exec(body.fetchXml)?.[1] ?? '';
    return { entities: [rowFor(body.entityName, id)], moreRecords: false };
  });
}

/** An empty labelled card per section (no reads of its own). */
const standInSection = (id: RecordSectionId): React.ReactNode => (
  <section aria-label={RECORD_SECTION_LABELS[id]} data-testid={`record-section-${id}`} />
);

async function openRecord(entity: string): Promise<HTMLElement> {
  render(
    <FluentProvider theme={webLightTheme}>
      <RecordTemplateModal
        open
        onClose={() => undefined}
        config={RECORD_TEMPLATES[entity]}
        recordIds={[ID]}
        index={0}
        onIndexChange={() => undefined}
        renderSection={standInSection}
      />
    </FluentProvider>
  );
  const dialog = await screen.findByRole('dialog');
  await within(dialog).findByTestId('record-template-columns');
  return dialog;
}

/** `useIsPhoneWidth` reads the phone query through `window.matchMedia`; jsdom has none, so the stub answers `phone`. */
function stubPhoneViewport(phone: boolean): void {
  vi.stubGlobal(
    'matchMedia',
    vi.fn((query: string) => ({
      matches: query === PHONE_MEDIA_QUERY ? phone : false,
      media: query,
      onchange: null,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
      addListener: () => undefined,
      removeListener: () => undefined,
      dispatchEvent: () => false,
    }))
  );
}

beforeEach(() => {
  h.bffApiCall.mockReset();
  h.getExternalUserContext.mockReset();
  h.getExternalUserContext.mockResolvedValue({
    contactId: guid(7),
    email: 'me@example.test',
    projects: [],
    records: [],
  });
  installRead();
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('the record command bar is the labelled variant (owner 2026-12-02)', () => {
  it('covers all seven record types', () => {
    expect(Object.keys(RECORD_TEMPLATES).sort()).toEqual([...ENTITIES].sort());
  });

  it.each(ENTITIES)(
    '%s: the bar is labelled, and Refresh then Copy link each show icon + text inline',
    async entity => {
      const dialog = await openRecord(entity);
      const bar = within(dialog).getByTestId('record-command-bar');
      expect(bar.getAttribute('data-variant')).toBe('labelled');

      const buttons = within(bar).getAllByRole('button');
      // Config order: Refresh before Copy link.
      expect(buttons.map(b => b.textContent)).toEqual([
        RECORD_ACTION_TEXT.refresh.label,
        RECORD_ACTION_TEXT.copyLink.label,
      ]);
      expect(buttons.map(b => b.textContent)).toEqual(['Refresh', 'Copy link']);
      for (const button of buttons) {
        // The text is visible content (not only an aria-label), with an icon beside it.
        expect(button.getAttribute('aria-label')).toBeNull();
        expect(button.querySelector('svg')).not.toBeNull();
        expect(button.querySelector('svg')?.textContent ?? '').toBe('');
      }
    }
  );

  it.each(ENTITIES)('%s: each inline button carries data-testid="record-action-{id}"', async entity => {
    const dialog = await openRecord(entity);
    const bar = within(dialog).getByTestId('record-command-bar');
    const ids = Array.from(bar.querySelectorAll('button')).map(b => b.getAttribute('data-testid'));
    expect(ids).toEqual(['record-action-refresh', 'record-action-copyLink']);
    expect(within(bar).getByRole('button', { name: 'Refresh' }).getAttribute('data-testid')).toBe(
      'record-action-refresh'
    );
    expect(within(bar).getByRole('button', { name: 'Copy link' }).getAttribute('data-testid')).toBe(
      'record-action-copyLink'
    );
  });

  it('the must-not-fire check below is not vacuous: a work assignment, service request, document and event list more actions', () => {
    for (const entity of ['sprk_workassignment', 'sprk_servicerequest', 'sprk_document', 'sprk_event']) {
      expect(
        RECORD_TEMPLATES[entity].toolbar.filter(id => id !== 'refresh' && id !== 'copyLink').length
      ).toBeGreaterThan(0);
    }
  });

  it.each(ENTITIES)(
    "%s: an action the caller may not use is absent, not disabled (hide, don't disable)",
    async entity => {
      const config = RECORD_TEMPLATES[entity];
      const dialog = await openRecord(entity);
      const bar = within(dialog).getByTestId('record-command-bar');
      const notOffered = config.toolbar.filter(id => id !== 'refresh' && id !== 'copyLink');
      for (const id of notOffered) {
        expect(bar.querySelector(`[data-testid="record-action-${id}"]`)).toBeNull();
        expect(within(bar).queryByRole('button', { name: RECORD_ACTION_TEXT[id].label })).toBeNull();
        expect(within(bar).queryByRole('button', { name: RECORD_ACTION_TEXT[id].tooltip })).toBeNull();
      }
      expect(Array.from(bar.querySelectorAll('button')).some(b => (b as HTMLButtonElement).disabled)).toBe(false);
      expect(Array.from(bar.querySelectorAll('button')).some(b => b.getAttribute('aria-disabled') === 'true')).toBe(
        false
      );
    }
  );

  it('phone width: Copy link is not an inline record-action-copyLink button but is in "More actions"; Refresh stays inline', async () => {
    stubPhoneViewport(true);
    const dialog = await openRecord('sprk_matter');
    const bar = within(dialog).getByTestId('record-command-bar');
    expect(bar.getAttribute('data-variant')).toBe('labelled');
    expect(bar.querySelector('[data-testid="record-action-copyLink"]')).toBeNull();
    expect(within(bar).queryByRole('button', { name: 'Copy link' })).toBeNull();
    expect(within(bar).getByRole('button', { name: 'Refresh' }).getAttribute('data-testid')).toBe(
      'record-action-refresh'
    );

    fireEvent.click(within(bar).getByRole('button', { name: 'More actions' }));
    const item = await screen.findByRole('menuitem', { name: 'Copy link' });
    // An overflowed action keeps the bar's own test id, not `record-action-*`.
    expect(item.getAttribute('data-testid')).toBe('record-command-bar-item-copyLink');
  });

  it('negative: wider than the phone breakpoint, Copy link is inline and there is no "More actions"', async () => {
    stubPhoneViewport(false);
    const dialog = await openRecord('sprk_matter');
    const bar = within(dialog).getByTestId('record-command-bar');
    expect(bar.querySelector('[data-testid="record-action-copyLink"]')).not.toBeNull();
    expect(within(bar).queryByRole('button', { name: 'More actions' })).toBeNull();
  });
});
