/**
 * R4 D-53 (#3469) review: a sign-in fault (a 503 naming a binder-fault code, FR-28) on a link's first server calls.
 *
 * The retired Project page wrapped its first read in `withBinderFaultRetry`. In the record view the two first calls of an
 * opening are the record read (`useRecord`) and `/me` (`useCallerContext`); both retry a binder fault three times
 * (1 s, 2 s, 4 s) and the record read, once the retries are used up, shows BINDER_FAULT_MESSAGE with the view's own Try
 * again. A `/me` that failed is read again on Try again / Refresh (it never is when it succeeded), so Upload, Add event and
 * Invite user can come back.
 *
 * What runs for real: `RecordTemplateModal`, `useRecord`, `useCallerContext`, `withBinderFaultRetry`, the real Contacts
 * section and the `invite` action host. Substituted: the network seams (`bffApiCall` for the record read,
 * `getExternalUserContext` for `/me`, the contacts calls) and the other sections (stand-ins). The retry waits are the
 * real `window.setTimeout` calls of `withBinderFaultRetry`; the 1 s / 2 s / 4 s ones run at once (and are recorded) so a
 * test does not sit through 7 s, every other timer is untouched.
 *
 * Must-fire: binder fault twice then success loads with no error; every time shows the binder message and Try again;
 * `/me` failing once is read again by Refresh and by Try again. Must-not-fire: a plain 503 and a 500 are not retried (one
 * call); a `/me` that succeeded is not read again by Refresh.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

const h = vi.hoisted(() => ({
  bffApiCall: vi.fn(),
  getExternalUserContext: vi.fn(),
  listContactGrants: vi.fn(),
  getContacts: vi.fn(),
  getOrganizations: vi.fn(),
}));

vi.mock('../src/auth/bff-client', async () => {
  const actual = await vi.importActual<typeof import('../src/auth/bff-client')>('../src/auth/bff-client');
  return {
    ...actual,
    bffApiCall: h.bffApiCall,
    getExternalUserContext: h.getExternalUserContext,
    listContactGrants: h.listContactGrants,
  };
});

vi.mock('../src/api/web-api-client', async () => {
  const actual = await vi.importActual<typeof import('../src/api/web-api-client')>('../src/api/web-api-client');
  return { ...actual, getContacts: h.getContacts, getOrganizations: h.getOrganizations };
});

import { BINDER_FAULT_MESSAGE, BINDER_FAULT_RETRY_DELAYS_MS } from '../src/api/me-client';
import { ApiError } from '../src/types';
import { RECORD_DETAIL_ENTITIES } from '../src/components/detail/RecordDetailFields';
import { RECORD_TEMPLATES } from '../src/components/record/recordTemplates';
import { RecordTemplateModal } from '../src/components/record/RecordTemplateModal';
import { renderRecordSection } from '../src/components/record/sections';
import type { RecordSectionId } from '../src/components/record/recordTemplate.types';
import { installLayout, uninstallLayout } from './jsdomLayout';

const SLOW = { timeout: 60000 };
const WAIT = { timeout: 12000 };
const guid = (n: number): string => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const PROJECT = guid(101);
const LOOKUP = 'sdap.access.deny.contact_lookup_failed';
const GENERIC = 'This record could not be loaded just now.';

const binderFault = (): ApiError =>
  new ApiError(503, JSON.stringify({ status: 503, reasonCode: LOOKUP, errorCode: LOOKUP, detail: 'x' }));

const me = {
  contactId: guid(7),
  email: 'g@firm-a.example',
  // #3576: Invite user follows the BFF's own canInvite / canListIssuedGrants on the entry.
  projects: [{ projectId: PROJECT, accessLevel: 'Collaborate', canInvite: true, canListIssuedGrants: true }],
};

/** The waits `withBinderFaultRetry` asked for (the retry delays only). */
let waits: number[] = [];
/** The record read (`/dataverse/fetch`) calls. */
let fetchCalls = 0;
/** What each record read does: a function of the 1-based call number. */
let recordRead: (call: number) => unknown = () => ({});

function entityRow(entity: string, id: string): Record<string, unknown> {
  const detail = RECORD_DETAIL_ENTITIES[entity];
  const config = RECORD_TEMPLATES[entity];
  return { [detail.idAttribute]: id, [config.nameAttribute]: `${config.label} name` };
}

beforeEach(() => {
  installLayout();
  for (const mock of Object.values(h)) mock.mockReset();
  waits = [];
  fetchCalls = 0;
  recordRead = () => ({});
  h.listContactGrants.mockResolvedValue({ grants: [] });
  h.getContacts.mockResolvedValue({ items: [], truncated: false });
  h.getOrganizations.mockResolvedValue({ items: [], truncated: false });
  h.getExternalUserContext.mockResolvedValue(me);
  h.bffApiCall.mockImplementation(async (apiPath: string, options?: RequestInit) => {
    if (!apiPath.endsWith('/api/dataverse/fetch')) throw new Error(`unexpected BFF call ${apiPath}`);
    fetchCalls += 1;
    const outcome = recordRead(fetchCalls);
    if (outcome instanceof Error) throw outcome;
    const body = JSON.parse(String(options?.body)) as { entityName: string; fetchXml: string };
    const id = /operator="eq" value="([^"]+)"/.exec(body.fetchXml)?.[1] ?? '';
    return { entities: [entityRow(body.entityName, id)], moreRecords: false };
  });
  vi.spyOn(console, 'error').mockImplementation(() => undefined);
  const realSetTimeout = window.setTimeout.bind(window);
  vi.spyOn(window, 'setTimeout').mockImplementation(((fn: TimerHandler, ms?: number, ...args: unknown[]) => {
    const retryWait = typeof ms === 'number' && BINDER_FAULT_RETRY_DELAYS_MS.includes(ms);
    if (retryWait) waits.push(ms);
    return realSetTimeout(fn, retryWait ? 0 : ms, ...args);
  }) as typeof window.setTimeout);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  uninstallLayout();
});

const standIn = (id: RecordSectionId): React.ReactNode => (
  <section aria-label={id} data-testid={`record-section-${id}`} />
);

function renderProject(): void {
  render(
    <FluentProvider theme={webLightTheme}>
      <RecordTemplateModal
        open
        onClose={() => undefined}
        config={RECORD_TEMPLATES.sprk_project}
        recordIds={[PROJECT]}
        index={0}
        onIndexChange={() => undefined}
        renderSection={(section, ctx) =>
          section === 'contacts' ? renderRecordSection(section, ctx) : standIn(section)
        }
      />
    </FluentProvider>
  );
}

const settle = (ms = 80): Promise<void> =>
  act(async () => void (await new Promise(resolve => setTimeout(resolve, ms))));

const inviteButton = (): HTMLElement | null => screen.queryByRole('button', { name: 'Invite user' });

describe('the record read retries a sign-in fault', () => {
  it(
    'must-fire: binder fault twice then success loads the record with no error shown (waits 1 s, 2 s)',
    async () => {
      recordRead = call => (call <= 2 ? binderFault() : {});
      renderProject();

      expect(await screen.findByTestId('record-template-columns', undefined, WAIT)).toBeTruthy();
      expect(fetchCalls).toBe(3);
      expect(waits).toEqual([1000, 2000]);
      expect(screen.queryByTestId('record-detail-error')).toBeNull();
      expect(screen.queryByText(BINDER_FAULT_MESSAGE)).toBeNull();
      expect(screen.queryByText(GENERIC)).toBeNull();
    },
    SLOW
  );

  it(
    'must-fire: a fault every time shows the binder message with Try again after 1 + 3 calls (1 s, 2 s, 4 s), and Try again reads again',
    async () => {
      recordRead = call => (call <= 4 ? binderFault() : {});
      renderProject();

      const error = await screen.findByTestId('record-detail-error', undefined, WAIT);
      expect(within(error).getByText(BINDER_FAULT_MESSAGE)).toBeTruthy();
      expect(screen.queryByText(GENERIC)).toBeNull();
      expect(fetchCalls).toBe(4);
      expect(waits).toEqual([1000, 2000, 4000]);

      fireEvent.click(within(error).getByRole('button', { name: 'Try again' }));
      expect(await screen.findByTestId('record-template-columns', undefined, WAIT)).toBeTruthy();
      expect(fetchCalls).toBe(5);
      expect(screen.queryByTestId('record-detail-error')).toBeNull();
    },
    SLOW
  );

  it.each([
    ['a plain 503 with no binder code', new ApiError(503, 'down')],
    ['a 503 with another code', new ApiError(503, JSON.stringify({ reasonCode: 'sdap.something.else' }))],
    ['a 500', new ApiError(500, '')],
    ['a binder code on a 500', new ApiError(500, JSON.stringify({ reasonCode: LOOKUP }))],
  ])(
    'must-not-fire: %s is not retried (one call, the generic message, Try again)',
    async (_label, failure) => {
      recordRead = () => failure;
      renderProject();

      const error = await screen.findByTestId('record-detail-error', undefined, WAIT);
      expect(within(error).getByText(GENERIC)).toBeTruthy();
      expect(within(error).getByRole('button', { name: 'Try again' })).toBeTruthy();
      expect(screen.queryByText(BINDER_FAULT_MESSAGE)).toBeNull();
      await settle(150);
      expect(fetchCalls).toBe(1);
      expect(waits).toEqual([]);
    },
    SLOW
  );
});

describe('`/me` retries a sign-in fault and is read again when it failed', () => {
  it(
    'must-fire: a binder fault on `/me` is retried and Invite user is offered with no Refresh',
    async () => {
      h.getExternalUserContext.mockRejectedValueOnce(binderFault());
      renderProject();

      expect(await screen.findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      expect(h.getExternalUserContext).toHaveBeenCalledTimes(2);
      expect(waits).toEqual([1000]);
    },
    SLOW
  );

  it(
    'must-fire: `/me` fails once (hidden Invite user), then Refresh reads it again and the action comes back',
    async () => {
      h.getExternalUserContext.mockRejectedValueOnce(new ApiError(500, ''));
      renderProject();
      await screen.findByTestId('record-template-columns', undefined, WAIT);
      await waitFor(() => expect(h.getExternalUserContext).toHaveBeenCalledTimes(1), WAIT);
      await settle(150);
      expect(inviteButton()).toBeNull();

      fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));

      expect(await screen.findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      expect(h.getExternalUserContext).toHaveBeenCalledTimes(2);
    },
    SLOW
  );

  it(
    'must-fire: the record read and `/me` both fail, and Try again restores the record AND the create actions',
    async () => {
      recordRead = call => (call === 1 ? new ApiError(500, '') : {});
      h.getExternalUserContext.mockRejectedValueOnce(new ApiError(500, ''));
      renderProject();

      const error = await screen.findByTestId('record-detail-error', undefined, WAIT);
      await waitFor(() => expect(h.getExternalUserContext).toHaveBeenCalledTimes(1), WAIT);
      await settle(100);
      fireEvent.click(within(error).getByRole('button', { name: 'Try again' }));

      expect(await screen.findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      expect(h.getExternalUserContext).toHaveBeenCalledTimes(2);
    },
    SLOW
  );

  it(
    'must-not-fire: a `/me` that succeeded is not read again by Refresh',
    async () => {
      renderProject();
      expect(await screen.findByRole('button', { name: 'Invite user' }, WAIT)).toBeTruthy();
      expect(h.getExternalUserContext).toHaveBeenCalledTimes(1);

      fireEvent.click(screen.getByRole('button', { name: 'Refresh' }));
      await waitFor(() => expect(fetchCalls).toBe(2), WAIT);
      await settle(150);

      expect(h.getExternalUserContext).toHaveBeenCalledTimes(1);
      expect(inviteButton()).not.toBeNull();
    },
    SLOW
  );
});
