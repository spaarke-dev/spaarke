/**
 * CreateIpRightWizard.test.tsx - spaarke-ip-module-r1 task 042 (FR-25, FR-28, FR-07).
 *
 * Drives the real wizard (CreateRecordWizard + CreateIpRightStep) with a fake BFF:
 *   1. The pickers depend on each other: nothing is offered until the answer above it is given, and a filing type that needs
 *      a parent cannot start a new family.
 *   2. A right with no matter and a new family is created with ONE POST whose payload names neither a family nor a matter
 *      (the BFF makes the one-member family); with an existing family and a matter it names both.
 *   3. Negative: a BFF refusal is shown with its message, the wizard stays open on the form, and the fetch saw exactly
 *      the one create call (nothing else was written).
 *   4. Negative: nothing is written through the data service (`Xrm.WebApi`) at any point.
 *
 * ADR-038 class: MAINTAIN - the user-visible create flow of the IP module.
 */
import * as React from 'react';
import { fireEvent, screen, waitFor } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { createMockNavigationService } from '../../../__mocks__/mockNavigationService';
import { CreateIpRightWizard } from '../CreateIpRightWizard';
import type { IDataService } from '../../../types/serviceInterfaces';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const PATENT = 659490000;

const response = (body: unknown, status = 200): Response =>
  ({ ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) }) as unknown as Response;

const OFFICES = [{ id: G(1), code: 'US', name: 'United States' }];
const FILING_TYPES = [
  { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'none', parentSameOffice: false },
  { id: G(12), code: 'DIV', name: 'Divisional', parentRule: 'required', parentSameOffice: true },
];
const PARENTS = [{ id: G(30), referenceNumber: 'P-0001', applicationNumber: '16/100', filingTypeCode: 'UTILITY' }];

interface IFakeBff {
  fetch: jest.Mock;
  calls: Array<{ url: string; method: string; body?: Record<string, unknown> }>;
}

/** A fake BFF: lookups answer from the lists above; the create answers `createAnswer` (default: created). */
function fakeBff(createAnswer: () => Promise<Response> = async () => response({ id: G(40) }, 201)): IFakeBff {
  const calls: IFakeBff['calls'] = [];
  const fn = jest.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    calls.push({ url, method, body: init?.body ? JSON.parse(init.body as string) : undefined });
    if (url.includes('/api/ip/lookups/offices')) return response({ items: OFFICES });
    if (url.includes('/api/ip/lookups/filing-types')) return response({ items: FILING_TYPES });
    if (url.includes('/api/ip/lookups/allowed-parents')) return response({ items: PARENTS });
    if (url.includes('/api/v1/child-records/sprk_ipright') && method === 'POST') return createAnswer();
    throw new Error(`unexpected request ${method} ${url}`);
  });
  return { fetch: fn, calls };
}

function fakeDataService() {
  const write = jest.fn();
  const dataService = {
    retrieveMultipleRecords: jest.fn(async (entity: string) =>
      entity === 'sprk_ipstage_ref'
        ? { entities: [{ sprk_ipstage_refid: G(20), sprk_code: 'DRAFT', sprk_name: 'Draft', sprk_lifecycle: 659490000, sprk_order: 10 }] }
        : { entities: [] }
    ),
    retrieveRecord: jest.fn(async () => ({ sprk_referencenumber: 'PAT-0001' })),
    createRecord: write,
    updateRecord: write,
    deleteRecord: write,
  } as unknown as IDataService;
  return { dataService, write };
}

const combo = (name: RegExp) => screen.getByRole('combobox', { name });
const choose = (name: RegExp, value: string) => fireEvent.change(combo(name), { target: { value } });

async function fillToFilingType(filingType: string) {
  await screen.findByRole('combobox', { name: /^Type/ });
  choose(/^Type/, String(PATENT));
  await waitFor(() => expect(combo(/^Office/)).not.toBeDisabled());
  await screen.findByRole('option', { name: /US · United States/ });
  choose(/^Office/, 'US');
  await screen.findByRole('option', { name: 'Utility' });
  choose(/^Filing type/, filingType);
}

describe('CreateIpRightWizard', () => {
  test('offers each list only once the answer above it is given', async () => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    renderWithProviders(
      <CreateIpRightWizard open onClose={jest.fn()} dataService={dataService} authenticatedFetch={bff.fetch} bffBaseUrl="https://bff.test" />
    );
    await screen.findByRole('combobox', { name: /^Type/ });
    expect(screen.queryByRole('combobox', { name: /^Office/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: /^Filing type/ })).not.toBeInTheDocument();

    choose(/^Type/, String(PATENT));
    await screen.findByRole('combobox', { name: /^Office/ });
    expect(screen.queryByRole('combobox', { name: /^Filing type/ })).not.toBeInTheDocument();
    expect(bff.calls.some(c => c.url.endsWith('/api/ip/lookups/offices?ipType=659490000'))).toBe(true);

    await screen.findByRole('option', { name: /US · United States/ });
    choose(/^Office/, 'US');
    await screen.findByRole('combobox', { name: /^Filing type/ });
    expect(bff.calls.some(c => c.url.endsWith('/api/ip/lookups/filing-types?ipType=659490000&office=US'))).toBe(true);
  });

  test('a filing type that needs a parent cannot start a new family and asks for the parent', async () => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    const nav = createMockNavigationService();
    nav.openLookup.mockResolvedValue([{ id: G(5), name: 'Family F', entityType: 'sprk_ipfamily' }]);
    renderWithProviders(
      <CreateIpRightWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        navigationService={nav}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    await fillToFilingType('DIV');
    expect(screen.getByRole('radio', { name: 'New family' })).toBeDisabled();
    expect(screen.getByRole('radio', { name: 'Existing family' })).toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: /Select Family/ }));
    await screen.findByRole('combobox', { name: /^Parent right/ });
    await screen.findByRole('option', { name: /P-0001 · 16\/100 \(UTILITY\)/ });
    expect(bff.calls.some(c => c.url.includes(`/api/ip/lookups/allowed-parents?filingType=DIV&familyId=${G(5)}&office=US`))).toBe(true);
  });

  test('a new family and no matter: ONE post with neither key, then the success screen; nothing goes to the data service', async () => {
    const bff = fakeBff();
    const { dataService, write } = fakeDataService();
    const onCreated = jest.fn();
    renderWithProviders(
      <CreateIpRightWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
        onCreated={onCreated}
      />
    );
    await fillToFilingType('UTILITY');
    await screen.findByRole('textbox', { name: /^Title/ });
    fireEvent.change(screen.getByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
    await waitFor(() => expect(screen.getByRole('button', { name: /Finish|Create/ })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: /Finish|Create/ }));

    await screen.findByText('IP right created!');
    const posts = bff.calls.filter(c => c.method === 'POST');
    expect(posts).toHaveLength(1);
    expect(posts[0].url).toBe('https://bff.test/api/v1/child-records/sprk_ipright');
    expect(posts[0].body).toMatchObject({
      sprk_name: 'Widget',
      sprk_iptype: PATENT,
      'sprk_OfficeId@odata.bind': `/sprk_countryregion_refs(${G(1)})`,
      'sprk_FilingTypeId@odata.bind': `/sprk_ipfilingtype_refs(${G(10)})`,
      'sprk_StageId@odata.bind': `/sprk_ipstage_refs(${G(20)})`,
    });
    expect(posts[0].body).not.toHaveProperty('sprk_FamilyId@odata.bind');
    expect(posts[0].body).not.toHaveProperty('sprk_MatterId@odata.bind');
    expect(onCreated).toHaveBeenCalledWith(G(40));
    expect(write).not.toHaveBeenCalled();
  });

  test('with a matter chosen the one post carries it', async () => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    const nav = createMockNavigationService();
    nav.openLookup.mockResolvedValue([{ id: G(7), name: 'Matter M', entityType: 'sprk_matter' }]);
    renderWithProviders(
      <CreateIpRightWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        navigationService={nav}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    await fillToFilingType('UTILITY');
    await screen.findByRole('textbox', { name: /^Title/ });
    fireEvent.change(screen.getByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
    fireEvent.click(screen.getByRole('button', { name: /Select Matter/ }));
    await screen.findByText('Matter M');
    await waitFor(() => expect(screen.getByRole('button', { name: /Finish|Create/ })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: /Finish|Create/ }));

    await screen.findByText('IP right created!');
    const posts = bff.calls.filter(c => c.method === 'POST');
    expect(posts).toHaveLength(1);
    expect(posts[0].body).toMatchObject({ 'sprk_MatterId@odata.bind': `/sprk_matters(${G(7)})` });
    expect(nav.openLookup).toHaveBeenCalledWith(expect.objectContaining({ entityType: 'sprk_matter' }));
  });

  test('negative: a BFF refusal is shown with its message and the wizard stays open on the form', async () => {
    const bff = fakeBff(async () =>
      response({ detail: 'This filing type is not valid at this office.', reasonCode: 'ip.filing_type_office' }, 400)
    );
    const { dataService, write } = fakeDataService();
    const onClose = jest.fn();
    renderWithProviders(
      <CreateIpRightWizard open onClose={onClose} dataService={dataService} authenticatedFetch={bff.fetch} bffBaseUrl="https://bff.test" />
    );
    await fillToFilingType('UTILITY');
    await screen.findByRole('textbox', { name: /^Title/ });
    fireEvent.change(screen.getByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
    await waitFor(() => expect(screen.getByRole('button', { name: /Finish|Create/ })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: /Finish|Create/ }));

    await screen.findByText(/This filing type is not valid at this office\./);
    expect(screen.queryByText('IP right created!')).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /^Title/ })).toHaveValue('Widget');
    expect(onClose).not.toHaveBeenCalled();
    expect(bff.calls.filter(c => c.method === 'POST')).toHaveLength(1);
    expect(write).not.toHaveBeenCalled();
  });

  test('a launch that names a type and a family starts on them', async () => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    renderWithProviders(
      <CreateIpRightWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
        seed={{ ipType: PATENT, family: { id: G(5), name: 'Family F' } }}
      />
    );
    await screen.findByRole('option', { name: /US · United States/ });
    expect(combo(/^Type/)).toHaveValue(String(PATENT));
    choose(/^Office/, 'US');
    await screen.findByRole('option', { name: 'Utility' });
    choose(/^Filing type/, 'UTILITY');
    expect(await screen.findByRole('radio', { name: 'Existing family' })).toBeChecked();
    expect(screen.getByText('Family F')).toBeInTheDocument();
  });
});
