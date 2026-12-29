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
 *   5. A right on a PCT phase route shows its PCT application's filing date and sends none, or asks for it (optional).
 *
 * ADR-038 class: MAINTAIN - the user-visible create flow of the IP module.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { createMockNavigationService } from '../../../__mocks__/mockNavigationService';
import { CreateIpRightWizard, OPEN_REFUSAL_WAIT_MS } from '../CreateIpRightWizard';
import type { IDataService } from '../../../types/serviceInterfaces';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const PATENT = 659490000;

const response = (body: unknown, status = 200): Response =>
  ({
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => JSON.stringify(body),
  }) as unknown as Response;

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
        ? {
            entities: [
              {
                sprk_ipstage_refid: G(20),
                sprk_code: 'DRAFT',
                sprk_name: 'Draft',
                sprk_lifecycle: 659490000,
                sprk_order: 10,
              },
            ],
          }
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
      <CreateIpRightWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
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
    expect(
      bff.calls.some(c => c.url.includes(`/api/ip/lookups/allowed-parents?filingType=DIV&familyId=${G(5)}&office=US`))
    ).toBe(true);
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
      <CreateIpRightWizard
        open
        onClose={onClose}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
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

  describe('View IP Right on the success screen', () => {
    afterEach(() => {
      jest.useRealTimers();
    });

    async function createThenSuccess(nav: ReturnType<typeof createMockNavigationService>) {
      const bff = fakeBff();
      const { dataService } = fakeDataService();
      const onClose = jest.fn();
      renderWithProviders(
        <CreateIpRightWizard
          open
          onClose={onClose}
          dataService={dataService}
          navigationService={nav}
          authenticatedFetch={bff.fetch}
          bffBaseUrl="https://bff.test"
        />
      );
      await fillToFilingType('UTILITY');
      await screen.findByRole('textbox', { name: /^Title/ });
      fireEvent.change(screen.getByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
      await waitFor(() => expect(screen.getByRole('button', { name: /Finish|Create/ })).toBeEnabled());
      fireEvent.click(screen.getByRole('button', { name: /Finish|Create/ }));
      await screen.findByText('IP right created!');
      return { onClose };
    }
    const view = () => screen.getByRole('button', { name: 'View the new IP right' });
    const NOT_OPENED = /it could not be opened/;

    test('an open that succeeds closes the wizard and reports nothing', async () => {
      const nav = createMockNavigationService();
      const { onClose } = await createThenSuccess(nav);
      fireEvent.click(view());
      await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
      expect(nav.openRecord).toHaveBeenCalledWith('sprk_ipright', G(40));
      expect(screen.queryByText(NOT_OPENED)).not.toBeInTheDocument();
    });

    test('an open that fails keeps the wizard up and says the right was created but not opened', async () => {
      const nav = createMockNavigationService();
      nav.openRecord.mockRejectedValue(new Error('refused'));
      const { onClose } = await createThenSuccess(nav);
      fireEvent.click(view());
      expect(await screen.findByText(NOT_OPENED)).toHaveTextContent('The IP right was created');
      expect(onClose).not.toHaveBeenCalled();
      expect(screen.getByText('IP right created!')).toBeInTheDocument();
    });

    test('a host that never answers the open still closes the wizard, after the wait', async () => {
      const nav = createMockNavigationService();
      nav.openRecord.mockReturnValue(new Promise<void>(() => undefined));
      const { onClose } = await createThenSuccess(nav);
      jest.useFakeTimers();
      fireEvent.click(view());
      act(() => {
        jest.advanceTimersByTime(OPEN_REFUSAL_WAIT_MS - 1);
      });
      expect(onClose).not.toHaveBeenCalled();
      act(() => {
        jest.advanceTimersByTime(1);
      });
      expect(onClose).toHaveBeenCalledTimes(1);
    });
  });

  describe('the base date of a create into an active stage (owner decision 2026-12-20)', () => {
    const FILING = 'ASSET.FILING.RECORDED';
    const NPE = 'ASSET.NATIONAL_PHASE_ENTRY.RECORDED';

    /** Stages: Draft (Planned) and Filed (Pending); the filing type's creating Action code is `actionCode`. */
    function dataServiceWith(actionCode: string | null) {
      const { dataService, write } = fakeDataService();
      (dataService.retrieveMultipleRecords as jest.Mock).mockImplementation(async (entity: string) =>
        entity === 'sprk_ipstage_ref'
          ? {
              entities: [
                {
                  sprk_ipstage_refid: G(20),
                  sprk_code: 'DRAFT',
                  sprk_name: 'Draft',
                  sprk_lifecycle: 659490000,
                  sprk_order: 10,
                },
                {
                  sprk_ipstage_refid: G(21),
                  sprk_code: 'FILED',
                  sprk_name: 'Filed',
                  sprk_lifecycle: 659490001,
                  sprk_order: 20,
                },
              ],
            }
          : { entities: [] }
      );
      const retrieveRecord = dataService.retrieveRecord as jest.Mock;
      retrieveRecord.mockImplementation(async (entity: string) =>
        entity === 'sprk_ipfilingtype_ref'
          ? { sprk_creatingactioncode: actionCode }
          : { sprk_referencenumber: 'PAT-0001' }
      );
      return { dataService, write, retrieveRecord };
    }

    async function openAndTitle(bff: IFakeBff, dataService: IDataService) {
      renderWithProviders(
        <CreateIpRightWizard
          open
          onClose={jest.fn()}
          dataService={dataService}
          authenticatedFetch={bff.fetch}
          bffBaseUrl="https://bff.test"
        />
      );
      await fillToFilingType('UTILITY');
      await screen.findByRole('textbox', { name: /^Title/ });
      fireEvent.change(screen.getByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
      await screen.findByRole('option', { name: 'Filed' });
    }
    const createButton = () => screen.getByRole('button', { name: /Finish|Create/ });

    test.each([
      [FILING, 'Filing Date', 'sprk_filingdate', 'sprk_nationalphaseentrydate'],
      [NPE, 'National Phase Entry Date', 'sprk_nationalphaseentrydate', 'sprk_filingdate'],
    ])(
      'an active stage and %s: the %s field appears, is required, and the post carries it as %s',
      async (code, label, column, other) => {
        const bff = fakeBff();
        const { dataService } = dataServiceWith(code);
        await openAndTitle(bff, dataService);
        // Planned (Draft): no date field.
        expect(screen.queryByLabelText(new RegExp(label))).not.toBeInTheDocument();

        choose(/^Stage/, G(21));
        const field = await screen.findByLabelText(new RegExp(`^${label}`));
        expect(field).toBeRequired();
        // Only that one date.
        expect(screen.queryAllByLabelText(/Date/)).toHaveLength(1);
        // Required: Create stays disabled until it is filled.
        expect(createButton()).toBeDisabled();

        fireEvent.change(field, { target: { value: '2026-03-04' } });
        await waitFor(() => expect(createButton()).toBeEnabled());
        fireEvent.click(createButton());

        await screen.findByText('IP right created!');
        const posts = bff.calls.filter(c => c.method === 'POST');
        expect(posts).toHaveLength(1);
        expect(posts[0].body).toMatchObject({
          [column]: '2026-03-04',
          'sprk_StageId@odata.bind': `/sprk_ipstage_refs(${G(21)})`,
        });
        expect(posts[0].body).not.toHaveProperty(other);
      }
    );

    test('a date before 1753-01-01 keeps Create blocked and says why; 1753-01-01 is accepted', async () => {
      const bff = fakeBff();
      const { dataService } = dataServiceWith(FILING);
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      const field = await screen.findByLabelText(/^Filing Date/);
      fireEvent.change(field, { target: { value: '1752-12-31' } });
      await screen.findByText("'sprk_filingdate' must be on or after 1753-01-01.");
      expect(createButton()).toBeDisabled();
      fireEvent.change(field, { target: { value: '1753-01-01' } });
      await waitFor(() => expect(createButton()).toBeEnabled());
      expect(screen.queryByText("'sprk_filingdate' must be on or after 1753-01-01.")).not.toBeInTheDocument();
    });

    test('Planned: no date field, and no date is sent', async () => {
      const bff = fakeBff();
      const { dataService } = dataServiceWith(FILING);
      await openAndTitle(bff, dataService);
      await waitFor(() => expect(createButton()).toBeEnabled());
      expect(screen.queryAllByLabelText(/Date/)).toHaveLength(0);
      fireEvent.click(createButton());
      await screen.findByText('IP right created!');
      const body = bff.calls.filter(c => c.method === 'POST')[0].body as Record<string, unknown>;
      expect(body).not.toHaveProperty('sprk_filingdate');
      expect(body).not.toHaveProperty('sprk_nationalphaseentrydate');
    });

    test('a date typed for an active stage is not sent once the stage is moved back to Planned', async () => {
      const bff = fakeBff();
      const { dataService } = dataServiceWith(FILING);
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      fireEvent.change(await screen.findByLabelText(/^Filing Date/), { target: { value: '2026-03-04' } });
      choose(/^Stage/, G(20));
      await waitFor(() => expect(screen.queryByLabelText(/^Filing Date/)).not.toBeInTheDocument());
      await waitFor(() => expect(createButton()).toBeEnabled());
      fireEvent.click(createButton());
      await screen.findByText('IP right created!');
      expect(bff.calls.filter(c => c.method === 'POST')[0].body).not.toHaveProperty('sprk_filingdate');
    });

    test('NONE: an active stage shows no date field, requires none, and sends none', async () => {
      const bff = fakeBff();
      const { dataService } = dataServiceWith('NONE');
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      await waitFor(() => expect(createButton()).toBeEnabled());
      expect(screen.queryAllByLabelText(/Date/)).toHaveLength(0);
      fireEvent.click(createButton());
      await screen.findByText('IP right created!');
      const body = bff.calls.filter(c => c.method === 'POST')[0].body as Record<string, unknown>;
      expect(body).not.toHaveProperty('sprk_filingdate');
      expect(body).not.toHaveProperty('sprk_nationalphaseentrydate');
    });

    test('the code is read as the caller from the filing type row; nothing is written through the data service', async () => {
      const bff = fakeBff();
      const { dataService, write, retrieveRecord } = dataServiceWith(FILING);
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      await screen.findByLabelText(/^Filing Date/);
      expect(retrieveRecord).toHaveBeenCalledWith(
        'sprk_ipfilingtype_ref',
        G(10),
        '?$select=sprk_creatingactioncode,sprk_route'
      );
      expect(write).not.toHaveBeenCalled();
    });

    test('a code that cannot be read blocks Create and says why (no guessed date)', async () => {
      const bff = fakeBff();
      const { dataService, retrieveRecord } = dataServiceWith(FILING);
      retrieveRecord.mockImplementation(async (entity: string) => {
        if (entity === 'sprk_ipfilingtype_ref') throw new Error('Forbidden');
        return { sprk_referencenumber: 'PAT-0001' };
      });
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      await screen.findByText(/The date this filing type needs could not be read: Forbidden/);
      expect(createButton()).toBeDisabled();
      expect(screen.queryAllByLabelText(/Date/)).toHaveLength(0);
    });

    test("the server's refusal (ip_base_date_required) is shown verbatim and the form stays open", async () => {
      const detail = 'Set the filing date before creating the right in an active stage. Nothing was created.';
      const bff = fakeBff(async () => response({ detail, reasonCode: 'ip_base_date_required' }, 400));
      const { dataService } = dataServiceWith(FILING);
      await openAndTitle(bff, dataService);
      choose(/^Stage/, G(21));
      fireEvent.change(await screen.findByLabelText(/^Filing Date/), { target: { value: '2026-03-04' } });
      await waitFor(() => expect(createButton()).toBeEnabled());
      fireEvent.click(createButton());
      await screen.findByText(detail);
      expect(screen.queryByText('IP right created!')).not.toBeInTheDocument();
      expect(screen.getByLabelText(/^Filing Date/)).toHaveValue('2026-03-04');
    });
  });

  describe('a filing type on a PCT phase route', () => {
    const NOT_ENTERED = "Without this date, deadlines and renewals that depend on it can't be calculated.";
    const PHASE_TYPES = [
      { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'none', parentSameOffice: false },
      { id: G(13), code: 'US-PAT-NS', name: 'National stage', parentRule: 'optional', parentSameOffice: false },
    ];

    /**
     * The wizard on the national stage type, titled, in an active stage unless `planned`. `parent` is what a read of the parent (P-0001)
     * gives the person: its filing type's code and its filing date, or a refusal.
     */
    async function openPhase(
      parent: { code: string; date: string | null } | 'unreadable',
      over: { createAnswer?: () => Promise<Response>; planned?: boolean } = {}
    ) {
      const bff = fakeBff(over.createAnswer);
      const lookups = bff.fetch.getMockImplementation() as (url: string, init?: RequestInit) => Promise<Response>;
      bff.fetch.mockImplementation(async (url: string, init?: RequestInit) =>
        url.includes('/api/ip/lookups/filing-types') ? response({ items: PHASE_TYPES }) : lookups(url, init)
      );
      const { dataService, write } = fakeDataService();
      (dataService.retrieveMultipleRecords as jest.Mock).mockResolvedValue({
        entities: [
          { sprk_ipstage_refid: G(20), sprk_name: 'Draft', sprk_lifecycle: 659490000, sprk_order: 10 },
          { sprk_ipstage_refid: G(21), sprk_name: 'Filed', sprk_lifecycle: 659490001, sprk_order: 20 },
        ],
      });
      (dataService.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) => {
        if (table === 'sprk_ipfilingtype_ref') {
          if (id === G(99)) return { sprk_code: parent === 'unreadable' ? '' : parent.code };
          return id === G(13)
            ? { sprk_creatingactioncode: 'ASSET.NATIONAL_PHASE_ENTRY.RECORDED', sprk_route: 659490002 }
            : { sprk_creatingactioncode: 'ASSET.FILING.RECORDED', sprk_route: 659490000 };
        }
        if (table === 'sprk_ipright' && id === G(30)) {
          if (parent === 'unreadable') throw new Error('You are not allowed to read right P-SECRET.');
          return { sprk_filingdate: parent.date, _sprk_filingtypeid_value: G(99) };
        }
        return { sprk_referencenumber: 'PAT-0001' };
      });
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
      choose(/^Office/, 'US');
      await screen.findByRole('option', { name: 'National stage' });
      choose(/^Filing type/, 'US-PAT-NS');
      fireEvent.change(await screen.findByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
      await screen.findByRole('option', { name: 'Filed' });
      await screen.findByRole('option', { name: /P-0001/ });
      if (!over.planned) choose(/^Stage/, G(21));
      return { bff, write };
    }
    const international = () => screen.findByLabelText(/^International Filing Date/);
    const enterEntryDate = async (value = '2026-03-04') =>
      fireEvent.change(await screen.findByLabelText(/^National Phase Entry Date/), { target: { value } });
    const createButton = () => screen.getByRole('button', { name: /Finish|Create/ });
    async function create(bff: IFakeBff) {
      await waitFor(() => expect(createButton()).toBeEnabled());
      fireEvent.click(createButton());
      await screen.findByText('IP right created!');
      const posts = bff.calls.filter(c => c.method === 'POST');
      expect(posts).toHaveLength(1);
      return posts[0].body as Record<string, unknown>;
    }

    test('the parent is a PCT application with a date: it is shown as text and no filing date is sent', async () => {
      const { bff, write } = await openPhase({ code: 'WO-PAT-PCT', date: '2024-05-06' });
      choose(/^Parent right/, G(30));
      await enterEntryDate();
      expect(await screen.findByRole('group', { name: 'International Filing Date' })).toHaveTextContent('6 May 2024');
      expect(screen.getByText('From the PCT application')).toBeInTheDocument();
      expect(screen.queryByText(NOT_ENTERED)).not.toBeInTheDocument();
      expect(screen.queryAllByLabelText(/Date/).filter(e => e.tagName === 'INPUT')).toHaveLength(1);

      const body = await create(bff);
      expect(body).toMatchObject({
        sprk_nationalphaseentrydate: '2026-03-04',
        'sprk_ParentRightId@odata.bind': `/sprk_iprights(${G(30)})`,
      });
      expect(body).not.toHaveProperty('sprk_filingdate');
      expect(write).not.toHaveBeenCalled();
    });

    test('no parent: the date is asked for beside the entry date and is sent', async () => {
      const { bff } = await openPhase({ code: 'WO-PAT-PCT', date: '2024-05-06' });
      await enterEntryDate();
      const field = await international();
      expect(field).not.toBeRequired();
      expect(screen.getByText(NOT_ENTERED)).toBeInTheDocument();
      expect(screen.queryByLabelText(/^Filing Date/)).not.toBeInTheDocument();
      fireEvent.change(field, { target: { value: '2024-05-06' } });
      expect(screen.queryByText(NOT_ENTERED)).not.toBeInTheDocument();
      expect(await create(bff)).toMatchObject({
        sprk_nationalphaseentrydate: '2026-03-04',
        sprk_filingdate: '2024-05-06',
      });
    });

    test('left empty: the form says what depends on it, and the right is created without it', async () => {
      const { bff } = await openPhase({ code: 'WO-PAT-PCT', date: null });
      choose(/^Parent right/, G(30));
      await enterEntryDate();
      await international();
      expect(screen.getByText(NOT_ENTERED)).toBeInTheDocument();
      expect(await create(bff)).not.toHaveProperty('sprk_filingdate');
    });

    test('the entry date as the filing date: said before anything is sent', async () => {
      const { bff } = await openPhase({ code: 'WO-PAT-PCT', date: null });
      await enterEntryDate();
      fireEvent.change(await international(), { target: { value: '2026-03-04' } });
      await screen.findByText('This is the entry date. Enter the filing date of the PCT application.');
      expect(createButton()).toBeDisabled();
      expect(bff.calls.filter(c => c.method === 'POST')).toHaveLength(0);
      fireEvent.change(await international(), { target: { value: '2024-05-06' } });
      expect(await create(bff)).toMatchObject({ sprk_filingdate: '2024-05-06' });
    });

    test('a parent the person cannot read looks like none: the date is asked for and nothing is said about the parent', async () => {
      const said = (['log', 'warn', 'error', 'info'] as const).map(name =>
        jest.spyOn(console, name).mockImplementation(() => undefined)
      );
      await openPhase('unreadable');
      choose(/^Parent right/, G(30));
      await enterEntryDate();
      await international();
      expect(screen.getByText(NOT_ENTERED)).toBeInTheDocument();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.queryByText(/could not be read|P-SECRET|From the PCT application/)).not.toBeInTheDocument();
      expect(JSON.stringify(said.map(spy => spy.mock.calls.map(String)))).not.toContain('P-SECRET');
      said.forEach(spy => spy.mockRestore());
    });

    test('a parent that is no PCT application gives no date', async () => {
      await openPhase({ code: 'US-PAT-UTL', date: '2024-05-06' });
      choose(/^Parent right/, G(30));
      await international();
      expect(screen.queryByText('From the PCT application')).not.toBeInTheDocument();
    });

    test('Planned: the date can be given although no entry date is asked for', async () => {
      const { bff } = await openPhase({ code: 'WO-PAT-PCT', date: null }, { planned: true });
      fireEvent.change(await international(), { target: { value: '2024-05-06' } });
      expect(screen.queryByLabelText(/^National Phase Entry Date/)).not.toBeInTheDocument();
      const body = await create(bff);
      expect(body).toMatchObject({ sprk_filingdate: '2024-05-06' });
      expect(body).not.toHaveProperty('sprk_nationalphaseentrydate');
    });

    test('another filing type asks for the Filing Date again, and a date typed for the phase type is not sent', async () => {
      const { bff } = await openPhase({ code: 'WO-PAT-PCT', date: null });
      fireEvent.change(await international(), { target: { value: '2024-05-06' } });
      choose(/^Filing type/, 'UTILITY');
      const field = await screen.findByLabelText(/^Filing Date/);
      expect(screen.queryByLabelText(/^International Filing Date/)).not.toBeInTheDocument();
      fireEvent.change(field, { target: { value: '2026-01-02' } });
      expect(await create(bff)).toMatchObject({ sprk_filingdate: '2026-01-02' });
    });

    test("the server's refusal of the date is shown verbatim and the form stays open", async () => {
      const detail =
        'The filing date is after the national-phase entry date. Give the filing date of the PCT application. Nothing was created.';
      const { bff } = await openPhase(
        { code: 'WO-PAT-PCT', date: null },
        { createAnswer: async () => response({ detail, reasonCode: 'ip_filing_date_after_entry' }, 400) }
      );
      await enterEntryDate();
      fireEvent.change(await international(), { target: { value: '2026-04-01' } });
      await waitFor(() => expect(createButton()).toBeEnabled());
      fireEvent.click(createButton());
      await screen.findByText(detail);
      expect(bff.calls.filter(c => c.method === 'POST')).toHaveLength(1);
      expect(await international()).toHaveValue('2026-04-01');
    });
  });

  describe('a validation and a unitary patent (the date of their European patent)', () => {
    const NOT_ENTERED = "Without this date, deadlines and renewals that depend on it can't be calculated.";
    const EUROPEAN_TYPES = [
      { id: G(14), code: 'XX-PAT-VAL', name: 'Validation', parentRule: 'optional', parentSameOffice: false },
      { id: G(15), code: 'EP-PAT-UP', name: 'Unitary patent', parentRule: 'optional', parentSameOffice: false },
    ];

    /** The wizard on a validation or a unitary patent, titled, in an active stage unless `planned`; `parent` as in `openPhase`. */
    async function openEuropean(
      parent: { code: string; date: string | null } | 'unreadable',
      over: { type?: 'XX-PAT-VAL' | 'EP-PAT-UP'; planned?: boolean } = {}
    ) {
      const type = over.type ?? 'XX-PAT-VAL';
      const bff = fakeBff();
      const lookups = bff.fetch.getMockImplementation() as (url: string, init?: RequestInit) => Promise<Response>;
      bff.fetch.mockImplementation(async (url: string, init?: RequestInit) =>
        url.includes('/api/ip/lookups/filing-types') ? response({ items: EUROPEAN_TYPES }) : lookups(url, init)
      );
      const { dataService } = fakeDataService();
      (dataService.retrieveMultipleRecords as jest.Mock).mockResolvedValue({
        entities: [
          { sprk_ipstage_refid: G(20), sprk_name: 'Draft', sprk_lifecycle: 659490000, sprk_order: 10 },
          { sprk_ipstage_refid: G(21), sprk_name: 'Filed', sprk_lifecycle: 659490001, sprk_order: 20 },
        ],
      });
      (dataService.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) => {
        if (table === 'sprk_ipfilingtype_ref') {
          if (id === G(99)) return { sprk_code: parent === 'unreadable' ? '' : parent.code };
          return id === G(14)
            ? { sprk_creatingactioncode: 'ASSET.FILING.RECORDED', sprk_route: 659490006 }
            : { sprk_creatingactioncode: 'NONE', sprk_route: 659490005 };
        }
        if (table === 'sprk_ipright' && id === G(30)) {
          if (parent === 'unreadable') throw new Error('You are not allowed to read right P-SECRET.');
          return { sprk_filingdate: parent.date, _sprk_filingtypeid_value: G(99) };
        }
        return { sprk_referencenumber: 'PAT-0001' };
      });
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
      choose(/^Office/, 'US');
      await screen.findByRole('option', { name: 'Validation' });
      choose(/^Filing type/, type);
      fireEvent.change(await screen.findByRole('textbox', { name: /^Title/ }), { target: { value: 'Widget' } });
      await screen.findByRole('option', { name: 'Filed' });
      await screen.findByRole('option', { name: /P-0001/ });
      if (!over.planned) choose(/^Stage/, G(21));
      return { bff };
    }
    const filingDate = () => screen.findByLabelText(/^Filing Date/);
    const createButton = () => screen.getByRole('button', { name: /Finish|Create/ });
    async function create(bff: IFakeBff) {
      await waitFor(() => expect(createButton()).toBeEnabled());
      fireEvent.click(createButton());
      await screen.findByText('IP right created!');
      return bff.calls.filter(c => c.method === 'POST')[0].body as Record<string, unknown>;
    }

    test.each<['XX-PAT-VAL' | 'EP-PAT-UP']>([['XX-PAT-VAL'], ['EP-PAT-UP']])(
      '%s: the date of the European patent is shown as text and no filing date is sent',
      async type => {
        const { bff } = await openEuropean({ code: 'EP-PAT-EPCT', date: '2019-03-04' }, { type });
        choose(/^Parent right/, G(30));
        expect(await screen.findByRole('group', { name: 'Filing Date' })).toHaveTextContent('4 March 2019');
        expect(screen.getByText('From the European patent')).toBeInTheDocument();
        expect(screen.queryByText(/PCT application|International Filing Date/)).not.toBeInTheDocument();
        expect(screen.queryAllByLabelText(/Date/).filter(e => e.tagName === 'INPUT')).toHaveLength(0);
        expect(await create(bff)).not.toHaveProperty('sprk_filingdate');
      }
    );

    test('a European patent with no recorded date: an active validation requires the date, and sends it', async () => {
      const { bff } = await openEuropean({ code: 'EP-PAT-APP', date: null });
      choose(/^Parent right/, G(30));
      const field = await filingDate();
      expect(field).toBeRequired();
      expect(createButton()).toBeDisabled();
      expect(screen.queryByText(NOT_ENTERED)).not.toBeInTheDocument();
      expect(screen.queryByLabelText(/^National Phase Entry Date/)).not.toBeInTheDocument();
      fireEvent.change(field, { target: { value: '2019-03-04' } });
      expect(await create(bff)).toMatchObject({ sprk_filingdate: '2019-03-04' });
    });

    test('Planned: the date is optional and the form says what depends on it', async () => {
      const { bff } = await openEuropean({ code: 'EP-PAT-APP', date: null }, { planned: true });
      choose(/^Parent right/, G(30));
      expect(await filingDate()).not.toBeRequired();
      expect(screen.getByText(NOT_ENTERED)).toBeInTheDocument();
      expect(await create(bff)).not.toHaveProperty('sprk_filingdate');
    });

    test('a European patent the person cannot read: the date is a field and nothing is said about the parent', async () => {
      await openEuropean('unreadable');
      choose(/^Parent right/, G(30));
      expect(await filingDate()).toBeRequired();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.queryByText(/could not be read|P-SECRET|From the European patent/)).not.toBeInTheDocument();
    });
  });
});
