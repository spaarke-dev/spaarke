/**
 * #2693 - the record view's Copy link carries the tab's ACTIVE customer key, as the grant email's link does
 * (`{PortalUrl}/?customer={key}&record={type}:{id}`, GrantAccessNotifier.cs).
 *
 * Without the key, a CIAM user with several customers who opened a copied link in a new tab got the customer picker, could
 * pick the other customer and saw "no access". What runs for real: `recordLinkFor`, the active-backend seam in
 * `backend-selection.ts`, `resolveBackendSelection` (the reader of `?customer=`) and `RecordDeepLink` (the reader of
 * `?record=`); only the shared opener is a recording stub. The key only CHOOSES among backends the directory returns:
 * it is never a host, a URL or a scope.
 */
import * as React from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';

const h = vi.hoisted(() => ({ opened: [] as Array<{ entityName: string; recordId: string }> }));

// The shared opener: record which record the deep link asked for and report it settled (as the real modal does).
vi.mock('../src/components/detail/RecordOpener', () => ({
  useOpenRecord: () => (target: { entityName: string; recordId: string }, options?: { onTerminal?: () => void }) => {
    h.opened.push(target);
    options?.onTerminal?.();
  },
}));

import { RecordDeepLink } from '../src/components/detail/RecordDeepLink';
import { parseRecordLink, recordLinkFor } from '../src/components/detail/record-targets';
import {
  activateBackend,
  clearActiveBackend,
  resolveBackendSelection,
  type Backend,
  type BackendDirectory,
} from '../src/auth/backend-selection';

const ID = '3f2c9a10-5b6d-4e7f-8a9b-0c1d2e3f4a5b';
const BASE = { origin: 'https://portal.example.test', pathname: '/' };

const backend = (key: string): Backend => ({
  customerKey: key,
  displayName: key,
  bffBaseUrl: `https://bff-${key}.example.test`,
  bffAppId: 'aaaaaaaa-0000-0000-0000-00000000000a',
});
const ACME = backend('acme');
const BETA = backend('beta');
const directory = (known: Backend[]): BackendDirectory => ({
  resolveWorkforce: async () => known,
  resolveByKey: async key => known.find(b => b.customerKey === key) ?? null,
});

/** Two configured customers, as a multi-customer deployment lists them (dev config; the directory is the same shape). */
function configureTwoCustomers(): void {
  vi.stubEnv('VITE_BACKENDS', JSON.stringify([ACME, BETA]));
}

const Where: React.FC = () => {
  const location = useLocation();
  return <output data-testid="where">{location.pathname + location.search}</output>;
};

beforeEach(() => {
  h.opened.length = 0;
  sessionStorage.clear();
  localStorage.clear();
  clearActiveBackend();
});
afterEach(() => {
  clearActiveBackend();
  vi.unstubAllEnvs();
});

describe('Copy link carries the active customer key (#2693)', () => {
  it('must-fire: several customers -> the link is ?customer={active key}&record=..., and the round trip opens the record under that customer', async () => {
    configureTwoCustomers();
    activateBackend('ciam', BETA);

    const link = recordLinkFor('sprk_matter', ID.toUpperCase(), BASE);
    expect(link).toBe(`https://portal.example.test/?customer=beta&record=matter:${ID}`);

    // A new tab opens the copied link: the customer picker is skipped (the key chooses BETA, not ACME) ...
    const { search, pathname } = new URL(link as string);
    clearActiveBackend();
    const selection = await resolveBackendSelection('ciam', { directory: directory([ACME, BETA]), search });
    expect(selection.kind).toBe('selected');
    if (selection.kind === 'selected') expect(selection.backend.customerKey).toBe('beta');

    // ... and the deep-link reader opens exactly the record the link names, keeping the customer in the address bar.
    render(
      <MemoryRouter initialEntries={[pathname + search]}>
        <RecordDeepLink />
        <Where />
      </MemoryRouter>
    );
    await waitFor(() => expect(h.opened).toEqual([{ entityName: 'sprk_matter', recordId: ID }]));
    await waitFor(() => expect(screen.getByTestId('where').textContent).toBe('/?customer=beta'));
  });

  it('must-fire: the key is the ACTIVE one, so each customer tab copies its own', () => {
    configureTwoCustomers();
    activateBackend('ciam', ACME);
    expect(recordLinkFor('sprk_project', ID, BASE)).toBe(
      `https://portal.example.test/?customer=acme&record=project:${ID}`
    );
    activateBackend('ciam', BETA);
    expect(recordLinkFor('sprk_project', ID, BASE)).toBe(
      `https://portal.example.test/?customer=beta&record=project:${ID}`
    );
  });

  it('must-fire: the same key opens the same record on the workforce plane too', () => {
    configureTwoCustomers();
    activateBackend('workforce', ACME);
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(
      `https://portal.example.test/?customer=acme&record=matter:${ID}`
    );
  });

  it("must-not-fire: a single-customer deployment keeps today's link exactly", () => {
    // one configured backend (VITE_BFF_API_URL fallback, key "default") ...
    activateBackend('ciam', backend('default'));
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(`https://portal.example.test/?record=matter:${ID}`);
    // ... a named customer that is the only one configured ...
    clearActiveBackend();
    vi.stubEnv('VITE_BACKENDS', JSON.stringify([ACME]));
    activateBackend('ciam', ACME);
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(`https://portal.example.test/?record=matter:${ID}`);
    // ... and no active backend at all
    clearActiveBackend();
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(`https://portal.example.test/?record=matter:${ID}`);
  });

  it('must-fire: with the directory service on, the key is carried even for one customer (the directory, not the config, lists the customers)', () => {
    vi.stubEnv('VITE_USE_DIRECTORY_SERVICE', 'true');
    activateBackend('ciam', ACME);
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(
      `https://portal.example.test/?customer=acme&record=matter:${ID}`
    );
    // a directory customer whose key happens to be "default" is a real customer there, not the config fallback
    activateBackend('ciam', backend('default'));
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(
      `https://portal.example.test/?customer=default&record=matter:${ID}`
    );
  });

  it('must-fire: a configured customer whose key is "default" (one of several) keeps its key (PR #3599 review)', () => {
    const DEFAULT_CUSTOMER = backend('default');
    vi.stubEnv('VITE_BACKENDS', JSON.stringify([DEFAULT_CUSTOMER, BETA]));
    activateBackend('ciam', DEFAULT_CUSTOMER);
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(
      `https://portal.example.test/?customer=default&record=matter:${ID}`
    );
  });

  it("must-not-fire: a single configured customer on the workforce plane keeps today's link", () => {
    vi.stubEnv('VITE_BACKENDS', JSON.stringify([ACME]));
    activateBackend('workforce', ACME);
    expect(recordLinkFor('sprk_matter', ID, BASE)).toBe(`https://portal.example.test/?record=matter:${ID}`);
  });

  it('an explicit null asks for no customer key, whatever is active; an explicit key is used as given', () => {
    configureTwoCustomers();
    activateBackend('ciam', BETA);
    expect(recordLinkFor('sprk_matter', ID, BASE, null)).toBe(`https://portal.example.test/?record=matter:${ID}`);
    expect(recordLinkFor('sprk_matter', ID, BASE, 'acme')).toBe(
      `https://portal.example.test/?customer=acme&record=matter:${ID}`
    );
  });

  it('must-not-fire: a key that is not a well-formed key (a URL, a host) never reaches the link', () => {
    for (const bad of ['https://evil.example', 'a/b', 'a&record=x', '', ' ']) {
      expect(recordLinkFor('sprk_matter', ID, BASE, bad), JSON.stringify(bad)).toBe(
        `https://portal.example.test/?record=matter:${ID}`
      );
    }
  });

  it('a link that cannot be made is still null (no token, or not a GUID), key or not', () => {
    configureTwoCustomers();
    activateBackend('ciam', BETA);
    expect(recordLinkFor('sprk_gridconfiguration', ID, BASE)).toBeNull();
    expect(recordLinkFor('sprk_matter', 'not-a-guid', BASE)).toBeNull();
  });

  it('an unknown customer key falls back to the picker and discloses nothing', async () => {
    const dir = directory([ACME, BETA]);
    const withoutKey = await resolveBackendSelection('ciam', { directory: dir, search: `?record=matter:${ID}` });
    const unknown = await resolveBackendSelection('ciam', {
      directory: dir,
      search: `?customer=gamma&record=matter:${ID}`,
    });
    expect(withoutKey.kind).toBe('pick');
    expect(unknown).toEqual(withoutKey); // the unknown key changed nothing: same picker, same options
    // the link's record still parses on its own (the reader of ?record= does not depend on the key)
    expect(parseRecordLink(`?customer=gamma&record=matter:${ID}`)).toEqual({ entityName: 'sprk_matter', recordId: ID });
  });
});
