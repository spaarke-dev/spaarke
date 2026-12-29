/**
 * IpRightActionsDialog.test.tsx - the "Right actions" dialog (spaarke-ip-module-r1, right-actions slice).
 *
 * Drives the real dialog with a fake BFF and a fake data service:
 *   1. It shows the right's current values (stage and lifecycle, both dates, the key fields).
 *   2. Each section sends exactly its route's body, once: Change stage (an open stage; a closing stage with its reason), Set dates
 *      (set one, clear the other), Change key fields (only the changed fields).
 *   3. Success: `onChanged` then `onClose` (the launcher refreshes the form when the dialog closes).
 *   4. Negative: a 400/403/404/409/500 is shown verbatim (ProblemDetails title and detail), the dialog stays open, and nothing
 *      else is sent; a 409 that says the right changed offers Reload (which reads the right again), no other 409 does; nor does another refusal,
 *      except the one of a filing date shown as the PCT application's; a 400 ip_base_date_required on a stage move offers Set dates.
 *      A change that got no answer, or that the server could not confirm, may have been saved: every section offers Reload, and nothing
 *      can be sent until the right was read again. A refusal about one right is not shown on the next one.
 *   5. Negative: nothing is written through the data service (`Xrm.WebApi`) at any point; Apply is disabled while nothing changed.
 *   6. A right on a PCT phase route: the filing date is the international one, and its PCT application's date is shown, not edited.
 *      A filing type change into or out of those routes asks for the filing date, or shows the PCT application's.
 *   7. A change saved with notices keeps the dialog open on them until the person closes it. Saved dates of a PCT application also show
 *      what each right below it holds, by name, or as a number per outcome when the names can't all be read.
 *   8. Embedded (the code page) renders the same body and footer without a modal.
 *
 * ADR-038 class: MAINTAIN - the user-visible change flow of an IP right after create.
 */
import * as React from 'react';
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { IpRightActionsDialog } from '../IpRightActionsDialog';
import type { IDataService } from '../../../types/serviceInterfaces';

const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const RIGHT = G(1);
const PLANNED = 659490000;
const PENDING = 659490001;
const CLOSED = 659490003;
const F = '@OData.Community.Display.V1.FormattedValue';

const response = (body: unknown, status = 200): Response =>
  ({
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => (body === undefined ? '' : JSON.stringify(body)),
  }) as unknown as Response;

const RIGHT_ROW = {
  sprk_name: 'Widget patent',
  sprk_iptype: 659490000,
  _sprk_stageid_value: G(20),
  [`_sprk_stageid_value${F}`]: 'Draft',
  sprk_lifecycle: PLANNED,
  _sprk_filingtypeid_value: G(10),
  [`_sprk_filingtypeid_value${F}`]: 'Utility',
  _sprk_officeid_value: G(2),
  [`_sprk_officeid_value${F}`]: 'United States',
  _sprk_familyid_value: G(5),
  [`_sprk_familyid_value${F}`]: 'Family F',
  sprk_applicationnumber: '16/100',
  sprk_entitysize: 100000000,
  sprk_filingdate: null,
  sprk_nationalphaseentrydate: '2026-02-01',
};

function fakeDataService() {
  const write = jest.fn();
  const retrieveRecord = jest.fn(async () => ({ ...RIGHT_ROW }));
  const dataService = {
    retrieveRecord,
    retrieveMultipleRecords: jest.fn(async (entity: string) => {
      if (entity === 'sprk_ipstage_ref') {
        return {
          entities: [
            { sprk_ipstage_refid: G(20), sprk_name: 'Draft', sprk_lifecycle: PLANNED, sprk_order: 10 },
            { sprk_ipstage_refid: G(21), sprk_name: 'Filed', sprk_lifecycle: PENDING, sprk_order: 20 },
            { sprk_ipstage_refid: G(29), sprk_name: 'Abandoned', sprk_lifecycle: CLOSED, sprk_order: 90 },
          ],
        };
      }
      if (entity === 'sprk_ipclosedreason_ref') {
        return {
          entities: [
            {
              sprk_ipclosedreason_refid: G(40),
              sprk_code: 'ABANDONED',
              sprk_name: 'Abandoned by applicant',
              sprk_nonroutine: true,
            },
            { sprk_ipclosedreason_refid: G(41), sprk_code: 'EXPIRED', sprk_name: 'Expired', sprk_nonroutine: false },
          ],
        };
      }
      return { entities: [] };
    }),
    createRecord: write,
    updateRecord: write,
    deleteRecord: write,
  } as unknown as IDataService;
  return { dataService, write, retrieveRecord };
}

interface ICall {
  url: string;
  method: string;
  body?: Record<string, unknown>;
}

/** A fake BFF: the lookups answer lists; a PATCH answers `patchAnswer` (default 204). */
function fakeBff(patchAnswer: () => Promise<Response> = async () => response(undefined, 204)) {
  const calls: ICall[] = [];
  const fetch = jest.fn(async (url: string, init?: RequestInit) => {
    const method = init?.method ?? 'GET';
    calls.push({ url, method, body: init?.body ? JSON.parse(init.body as string) : undefined });
    if (url.includes('/api/ip/lookups/offices')) {
      return response({
        items: [
          { id: G(2), code: 'US', name: 'United States' },
          { id: G(3), code: 'EP', name: 'Europe' },
        ],
      });
    }
    if (url.includes('/api/ip/lookups/filing-types') && url.includes('office=US')) {
      return response({
        items: [
          { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'optional', parentSameOffice: false },
          { id: G(12), code: 'CON', name: 'Continuation', parentRule: 'required', parentSameOffice: true },
        ],
      });
    }
    if (url.includes('/api/ip/lookups/filing-types')) {
      return response({
        items: [{ id: G(13), code: 'EP-PAT', name: 'European patent', parentRule: 'none', parentSameOffice: false }],
      });
    }
    if (url.includes('/api/ip/lookups/allowed-parents')) {
      return response({
        items: [{ id: G(30), referenceNumber: 'P-0001', applicationNumber: '15/900', filingTypeCode: 'UTILITY' }],
      });
    }
    if (method === 'PATCH') return patchAnswer();
    throw new Error(`unexpected request ${method} ${url}`);
  });
  return { fetch, calls, patches: () => calls.filter(c => c.method === 'PATCH') };
}

function renderDialog(over: { patchAnswer?: () => Promise<Response>; embedded?: boolean } = {}) {
  const bff = fakeBff(over.patchAnswer);
  const data = fakeDataService();
  const onClose = jest.fn();
  const onChanged = jest.fn();
  renderWithProviders(
    <IpRightActionsDialog
      open
      onClose={onClose}
      onChanged={onChanged}
      rightId={RIGHT}
      dataService={data.dataService}
      authenticatedFetch={bff.fetch}
      bffBaseUrl="https://bff.test"
      embedded={over.embedded}
    />
  );
  return { bff, data, onClose, onChanged };
}

const combo = (name: RegExp) => screen.getByRole('combobox', { name });
const choose = (name: RegExp, value: string) => fireEvent.change(combo(name), { target: { value } });
const applyButton = (name: string) => screen.getByRole('button', { name });

async function ready() {
  await screen.findByText('Widget patent');
}

describe('IpRightActionsDialog', () => {
  test('shows the current stage and lifecycle, and the dates and key fields as the right holds them', async () => {
    renderDialog();
    await ready();
    expect(screen.getByText(/Current stage: Draft · Planned/)).toBeInTheDocument();
    expect((combo(/^Stage/) as HTMLSelectElement).value).toBe(G(20));

    fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
    expect((screen.getByLabelText('National-phase entry date') as HTMLInputElement).value).toBe('2026-02-01');
    expect((screen.getByLabelText('Filing date') as HTMLInputElement).value).toBe('');

    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'Utility' });
    expect((combo(/^Office/) as HTMLSelectElement).value).toBe(G(2));
    expect((combo(/^Filing type/) as HTMLSelectElement).value).toBe(G(10));
    expect((combo(/^Entity size/) as HTMLSelectElement).value).toBe('100000000');
    expect((screen.getByLabelText('Application number') as HTMLInputElement).value).toBe('16/100');
  });

  test('Change stage sends the stage alone, once, then closes (the launcher refreshes the form)', async () => {
    const { bff, data, onClose, onChanged } = renderDialog();
    await ready();
    expect(applyButton('Change stage')).toBeDisabled();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));

    await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(bff.patches()).toEqual([
      { url: `https://bff.test/api/ip/rights/${RIGHT}/stage`, method: 'PATCH', body: { sprk_stageid: G(21) } },
    ]);
    expect(data.write).not.toHaveBeenCalled();
  });

  test('a closing stage asks for the reason and sends it; a non-routine reason says it is a decision', async () => {
    const { bff, onClose } = renderDialog();
    await ready();
    choose(/^Stage/, G(29));
    expect(applyButton('Change stage')).toBeDisabled();
    choose(/^Closed reason/, G(40));
    expect(screen.getByText(/recorded in the Decision Record/)).toBeInTheDocument();
    fireEvent.click(applyButton('Change stage'));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_stageid: G(29), sprk_closedreasonid: G(40) }]);
  });

  test('Set dates sends the set date and the cleared one (null), once', async () => {
    const { bff, onClose } = renderDialog();
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
    expect(applyButton('Save dates')).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Filing date'), { target: { value: '2026-01-15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Clear the national-phase entry date' }));
    fireEvent.click(applyButton('Save dates'));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches()).toEqual([
      {
        url: `https://bff.test/api/ip/rights/${RIGHT}/base-date`,
        method: 'PATCH',
        body: { sprk_filingdate: '2026-01-15', sprk_nationalphaseentrydate: null },
      },
    ]);
  });

  test('Set dates sends an unchanged date again only when that is chosen', async () => {
    const { bff, onClose } = renderDialog();
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
    const name = 'Set the national-phase entry date again without changing it';
    // No date is there to set again.
    expect(screen.queryByRole('checkbox', { name: 'Set the filing date again without changing it' })).toBeNull();
    fireEvent.click(screen.getByRole('checkbox', { name }));
    fireEvent.click(screen.getByRole('checkbox', { name }));
    expect(applyButton('Save dates')).toBeDisabled();
    fireEvent.click(screen.getByRole('checkbox', { name }));
    fireEvent.click(applyButton('Save dates'));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_nationalphaseentrydate: '2026-02-01' }]);
  });

  test('Change key fields sends only the changed fields, in the route shapes', async () => {
    const { bff, onClose } = renderDialog();
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'Utility' });
    expect(applyButton('Save key fields')).toBeDisabled();

    choose(/^Filing type/, G(12));
    await screen.findByRole('option', { name: /P-0001/ });
    choose(/^Parent right/, G(30));
    fireEvent.change(screen.getByLabelText('Application number'), { target: { value: ' 16/200 ' } });
    choose(/^Entity size/, '');
    fireEvent.click(applyButton('Save key fields'));

    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches()).toEqual([
      {
        url: `https://bff.test/api/ip/sprk_ipright/${RIGHT}/key-fields`,
        method: 'PATCH',
        body: {
          sprk_filingtypeid: G(12),
          sprk_parentrightid: G(30),
          sprk_applicationnumber: '16/200',
          sprk_entitysize: null,
        },
      },
    ]);
  });

  test('a new office asks for a filing type valid there before anything can be sent', async () => {
    const { bff } = renderDialog();
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'Utility' });
    choose(/^Office/, G(3));
    await screen.findByRole('option', { name: 'European patent' });
    expect(applyButton('Save key fields')).toBeDisabled();
    expect(screen.getByText('Choose a filing type valid at the office.')).toBeInTheDocument();
    choose(/^Filing type/, G(13));
    expect(applyButton('Save key fields')).not.toBeDisabled();
    expect(bff.calls.some(c => c.url.endsWith('/api/ip/lookups/filing-types?ipType=659490000&office=EP'))).toBe(true);
  });

  test.each([
    [
      400,
      'Invalid request',
      'Nothing was changed: the right needs its filing date before it leaves Planned.',
      'ip_base_date_required',
    ],
    [
      403,
      'Not permitted',
      'You do not have permission to make this change, so nothing was changed.',
      'ip_access_denied',
    ],
    [404, 'Not found', 'The record was not found.', 'ip_record_not_found'],
    [409, 'Conflict', 'The right changed since it was read, so nothing was changed.', 'ip_change_conflict'],
    [500, 'Internal Server Error', 'A check could not be completed, so nothing was changed.', 'ip_check_failed'],
  ])('negative: a %i is shown verbatim and the dialog stays open', async (status, title, detail, code) => {
    const { bff, data, onClose } = renderDialog({
      patchAnswer: async () => response({ title, detail, errorCode: code }, status),
    });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));

    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText(title)).toBeInTheDocument();
    expect(within(alert).getByText(detail)).toBeInTheDocument();
    expect(onClose).not.toHaveBeenCalled();
    expect(bff.patches()).toHaveLength(1);
    expect(data.write).not.toHaveBeenCalled();
    if (status === 409) {
      expect(within(alert).getByText(/Reload to see its current values/)).toBeInTheDocument();
    } else {
      expect(within(alert).queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
    }
  });

  test('a 409 Reload reads the right again and clears the error', async () => {
    const { data } = renderDialog({
      patchAnswer: async () =>
        response({ title: 'Conflict', detail: 'The right changed.', errorCode: 'ip_change_conflict' }, 409),
    });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    const alert = await screen.findByRole('alert');
    expect(data.retrieveRecord).toHaveBeenCalledTimes(1);
    fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(data.retrieveRecord).toHaveBeenCalledTimes(2));
    await ready();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  test.each<[string, string | undefined, boolean]>([
    ['ip_change_conflict', 'ip_change_conflict', true],
    ['no code', undefined, true],
    ['ip_identity_duplicate', 'ip_identity_duplicate', false],
    ['a code this dialog does not know', 'ip_some_other_refusal', false],
  ])('a 409 with %s: "changed since" and Reload only when the right changed', async (_name, errorCode, changed) => {
    const detail = 'The words of the server.';
    renderDialog({ patchAnswer: async () => response({ title: 'Conflict', detail, errorCode }, 409) });
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    fireEvent.change(screen.getByRole('textbox', { name: 'Application number' }), { target: { value: '16/200' } });
    fireEvent.click(applyButton('Save key fields'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText(detail)).toBeInTheDocument();
    expect(within(alert).queryAllByText(/changed since this dialog read it/)).toHaveLength(changed ? 1 : 0);
    expect(within(alert).queryAllByRole('button', { name: 'Reload' })).toHaveLength(changed ? 1 : 0);
    if (!changed) expect(alert).toHaveTextContent(/^ConflictThe words of the server\.$/);
  });

  test('a change that got no answer may have been saved: Reload reads the right again, and closing tells the launcher', async () => {
    const { data, onChanged, onClose } = renderDialog({
      patchAnswer: async () => {
        throw new TypeError('Failed to fetch');
      },
    });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('The change may have been saved')).toBeInTheDocument();
    expect(alert).toHaveTextContent('The server gave no answer. Reload to see the current values.');
    expect(alert).not.toHaveTextContent(/could not be sent|Failed to fetch/);
    expect(onChanged).not.toHaveBeenCalled();

    fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
    await waitFor(() => expect(data.retrieveRecord).toHaveBeenCalledTimes(2));
    await ready();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  const NOT_CONFIRMED = {
    title: 'The save could not be confirmed',
    detail: 'The words of the server.',
    errorCode: 'ip_save_not_confirmed',
  };
  const SECTIONS: Array<[string, string, () => unknown]> = [
    ['Change stage', 'Change stage', () => choose(/^Stage/, G(21))],
    [
      'Set dates',
      'Save dates',
      () => fireEvent.change(screen.getByLabelText('Filing date'), { target: { value: '2026-01-15' } }),
    ],
    [
      'Change key fields',
      'Save key fields',
      () =>
        fireEvent.change(screen.getByRole('textbox', { name: 'Application number' }), {
          target: { value: '16/200' },
        }),
    ],
  ];

  describe.each(SECTIONS)('%s', (section, save, change) => {
    test.each<[string, () => Promise<Response>, string, string]>([
      [
        'got no answer',
        async () => {
          throw new TypeError('Failed to fetch');
        },
        'The change may have been saved',
        'The server gave no answer. Reload to see the current values.',
      ],
      [
        'could not be confirmed by the server',
        async () => response(NOT_CONFIRMED, 500),
        NOT_CONFIRMED.title,
        NOT_CONFIRMED.detail,
      ],
    ])(
      'a change that %s: Reload is offered, and nothing can be sent until the right was read again',
      async (...row) => {
        const [, first, title, detail] = row;
        let answer = first;
        const { bff, data, onChanged, onClose } = renderDialog({ patchAnswer: () => answer() });
        await ready();
        fireEvent.click(screen.getByRole('tab', { name: section }));
        change();
        fireEvent.click(applyButton(save));

        const alert = await screen.findByRole('alert');
        expect(within(alert).getByText(title)).toBeInTheDocument();
        expect(within(alert).getByText(detail)).toBeInTheDocument();
        expect(applyButton(save)).toBeDisabled();
        // No other section is a way around it.
        screen.getAllByRole('tab').forEach(tab => expect(tab).toBeDisabled());
        expect(onClose).not.toHaveBeenCalled();
        expect(onChanged).not.toHaveBeenCalled();

        // The read of the right is still running: nothing can be sent.
        let answerRead: () => void = () => undefined;
        data.retrieveRecord.mockImplementationOnce(
          () => new Promise(resolve => (answerRead = () => resolve({ ...RIGHT_ROW })))
        );
        fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
        await waitFor(() => expect(data.retrieveRecord).toHaveBeenCalledTimes(2));
        expect(applyButton(save)).toBeDisabled();
        expect(bff.patches()).toHaveLength(1);

        answerRead();
        await ready();
        expect(screen.queryByRole('alert')).not.toBeInTheDocument();
        answer = async () => response(undefined, 204);
        change();
        fireEvent.click(applyButton(save));
        await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
        expect(bff.patches()).toHaveLength(2);
      }
    );
  });

  test('a change that the server could not confirm: closing tells the launcher, which reads the right again', async () => {
    const { onChanged, onClose } = renderDialog({ patchAnswer: async () => response(NOT_CONFIRMED, 500) });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    await screen.findByRole('alert');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  // The two answers of the key-fields route for an owner that was not settled: after a parent change, and after a move to another family
  // (the dialog sends no family itself; the answer is the route's).
  test.each<[string, string, () => unknown]>([
    [
      'a change of the parent',
      'Who owns this IP right could not be settled after the change, so the change may or may not be saved. Reload the record and check it.',
      () => choose(/^Parent/, G(30)),
    ],
    [
      'a move to another family',
      'The IP right was changed by someone else while it was being re-filed, so where it is filed and who owns it could not be settled. Reload it and try again.',
      () =>
        fireEvent.change(screen.getByRole('textbox', { name: 'Application number' }), { target: { value: '16/200' } }),
    ],
  ])(
    'the owner was not settled after %s: the words of the server, Reload, and closing tells the launcher',
    async (_name, detail, change) => {
      const { bff, data, onChanged, onClose } = renderDialog({
        patchAnswer: async () =>
          response({ title: 'Record changed concurrently', detail, reasonCode: 'record_owner_unsettled' }, 409),
      });
      await ready();
      fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
      await screen.findByRole('option', { name: /P-0001/ });
      change();
      fireEvent.click(applyButton('Save key fields'));

      const alert = await screen.findByRole('alert');
      expect(within(alert).getByText(detail)).toBeInTheDocument();
      expect(alert).not.toHaveTextContent(/changed since this dialog read it/);
      expect(applyButton('Save key fields')).toBeDisabled();
      expect(onChanged).not.toHaveBeenCalled();

      fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
      await waitFor(() => expect(data.retrieveRecord).toHaveBeenCalledTimes(2));
      await ready();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
      expect(onChanged).toHaveBeenCalledTimes(1);
      expect(onClose).toHaveBeenCalledTimes(1);
      expect(bff.patches()).toHaveLength(1);
    }
  );

  test('the owner was not settled: closing without Reload tells the launcher too', async () => {
    const { onChanged, onClose } = renderDialog({
      patchAnswer: async () =>
        response({ title: 'Record changed concurrently', reasonCode: 'record_owner_unsettled' }, 409),
    });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    await screen.findByRole('alert');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onChanged).toHaveBeenCalledTimes(1);
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  test('a change that certainly was not sent says so, without Reload, and closing tells nothing', async () => {
    const { onChanged, onClose } = renderDialog({
      patchAnswer: async () => {
        throw Object.assign(new Error('No access token could be acquired.'), { name: 'AuthError', code: 'no_token' });
      },
    });
    await ready();
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('The change could not be sent')).toBeInTheDocument();
    expect(within(alert).queryByRole('button')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(onChanged).not.toHaveBeenCalled();
  });

  test('a stage move refused for its base date offers Set dates, which opens that section', async () => {
    renderDialog({
      patchAnswer: async () =>
        response(
          {
            title: 'Invalid request',
            detail: 'Nothing was changed: set the filing date first.',
            errorCode: 'ip_base_date_required',
          },
          400
        ),
    });
    await ready();
    choose(/^Stage/, G(21));
    expect(screen.getByText(/Leaving Planned needs the base date/)).toBeInTheDocument();
    fireEvent.click(applyButton('Change stage'));
    const alert = await screen.findByRole('alert');
    fireEvent.click(within(alert).getByRole('button', { name: 'Set dates' }));
    expect(screen.getByRole('tab', { name: 'Set dates', selected: true })).toBeInTheDocument();
    expect(screen.getByLabelText('Filing date')).toBeInTheDocument();
  });

  test.each(['answers', 'fails'])(
    'a read that %s after the dialog moved to another right changes nothing on screen',
    async how => {
      const bff = fakeBff();
      const { dataService, retrieveRecord } = fakeDataService();
      let settleFirst: () => void = () => undefined;
      retrieveRecord.mockImplementationOnce(
        () =>
          new Promise((resolve, reject) => {
            settleFirst = () =>
              how === 'answers'
                ? resolve({ ...RIGHT_ROW, sprk_name: 'The earlier right' })
                : reject(new Error('Forbidden'));
          })
      );
      const dialogFor = (rightId: string) => (
        <IpRightActionsDialog
          open
          onClose={jest.fn()}
          rightId={rightId}
          dataService={dataService}
          authenticatedFetch={bff.fetch}
          bffBaseUrl="https://bff.test"
        />
      );
      const view = renderWithProviders(dialogFor(RIGHT));
      view.rerender(dialogFor(G(7)));
      await ready();

      await act(async () => {
        settleFirst();
        await new Promise(resolve => setTimeout(resolve, 0));
      });
      expect(screen.getByText('Widget patent')).toBeInTheDocument();
      expect(screen.queryByText('The earlier right')).not.toBeInTheDocument();
      expect(screen.queryByText(/The right could not be read/)).not.toBeInTheDocument();
    }
  );

  test('negative: a right that cannot be read says so and nothing can be sent', async () => {
    const bff = fakeBff();
    const { dataService, write } = fakeDataService();
    (dataService.retrieveRecord as jest.Mock).mockRejectedValueOnce(new Error('Not found'));
    renderWithProviders(
      <IpRightActionsDialog
        open
        onClose={jest.fn()}
        rightId={RIGHT}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    await screen.findByText('The right could not be read: Not found');
    expect(applyButton('Change stage')).toBeDisabled();
    expect(bff.patches()).toHaveLength(0);
    expect(write).not.toHaveBeenCalled();
  });

  test('negative: no right named says so and reads nothing', async () => {
    const { dataService } = fakeDataService();
    renderWithProviders(
      <IpRightActionsDialog
        open
        onClose={jest.fn()}
        rightId=""
        dataService={dataService}
        authenticatedFetch={jest.fn()}
        bffBaseUrl="https://bff.test"
      />
    );
    await screen.findByText(/No IP right was named/);
    expect(dataService.retrieveRecord).not.toHaveBeenCalled();
  });

  test.each([
    ['a path-like id', 'x/../../api/ip/admin/stages'],
    ['a GUID with a trailing /x', `${RIGHT}/x`],
  ])('must fire (uac-r2): %s names no right; nothing is read or fetched', async (_label, bad) => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    renderWithProviders(
      <IpRightActionsDialog
        open
        onClose={jest.fn()}
        rightId={bad}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    await screen.findByText(/No IP right was named/);
    expect(applyButton('Change stage')).toBeDisabled();
    expect(dataService.retrieveRecord).not.toHaveBeenCalled();
    expect(bff.fetch).not.toHaveBeenCalled();
  });

  test('must not fire (uac-r2): a braced upper-case GUID is accepted, read and sent bare lower-case', async () => {
    const bff = fakeBff();
    const { dataService } = fakeDataService();
    const onClose = jest.fn();
    renderWithProviders(
      <IpRightActionsDialog
        open
        onClose={onClose}
        rightId={`{${RIGHT.toUpperCase()}}`}
        dataService={dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    await ready();
    expect(screen.queryByText(/No IP right was named/)).not.toBeInTheDocument();
    expect((dataService.retrieveRecord as jest.Mock).mock.calls[0][1]).toBe(RIGHT);
    choose(/^Stage/, G(21));
    fireEvent.click(applyButton('Change stage'));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.url)).toEqual([`https://bff.test/api/ip/rights/${RIGHT}/stage`]);
  });

  test('embedded (the code page): the same body and footer, no modal; Cancel closes without a call', async () => {
    const { bff, onClose } = renderDialog({ embedded: true });
    await ready();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(bff.patches()).toHaveLength(0);
  });
});

describe('IpRightActionsDialog: the international filing date', () => {
  const NS = G(15);
  const PCT_TYPE = G(16);
  const PCT_APPLICATION = G(30);
  const PHASE_ROW = {
    ...RIGHT_ROW,
    _sprk_filingtypeid_value: NS,
    [`_sprk_filingtypeid_value${F}`]: 'National stage',
    _sprk_parentrightid_value: PCT_APPLICATION,
    [`_sprk_parentrightid_value${F}`]: 'PCT-1',
    sprk_filingdate: '2024-05-06',
  };
  const PLAIN_ROW = { ...RIGHT_ROW, sprk_filingdate: '2026-01-15' };
  type Parent = { code: string; date: string | null } | 'unreadable';

  /** The dialog on `row`; `parent` is what a read of the right P-0001 gives the person. */
  function renderRight(
    row: Record<string, unknown>,
    parent: Parent,
    over: { patchAnswer?: () => Promise<Response>; embedded?: boolean; typesFail?: boolean } = {}
  ) {
    const bff = fakeBff(over.patchAnswer);
    const lookups = bff.fetch.getMockImplementation() as (url: string, init?: RequestInit) => Promise<Response>;
    bff.fetch.mockImplementation(async (url: string, init?: RequestInit) =>
      url.includes('/api/ip/lookups/filing-types')
        ? response({
            items: [
              { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'optional', parentSameOffice: false },
              { id: NS, code: 'US-PAT-NS', name: 'National stage', parentRule: 'optional', parentSameOffice: false },
            ],
          })
        : lookups(url, init)
    );
    const data = fakeDataService();
    const lists = (data.dataService.retrieveMultipleRecords as jest.Mock).getMockImplementation() as (
      entity: string
    ) => Promise<unknown>;
    (data.dataService.retrieveMultipleRecords as jest.Mock).mockImplementation(async (entity: string) => {
      if (entity !== 'sprk_ipfilingtype_ref') return lists(entity);
      if (over.typesFail) throw new Error('Forbidden');
      return {
        entities: [
          { sprk_ipfilingtype_refid: G(10), sprk_route: 659490000 },
          { sprk_ipfilingtype_refid: NS, sprk_route: 659490002 },
        ],
      };
    });
    (data.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) => {
      if (id === RIGHT) return { ...row };
      if (parent === 'unreadable') throw new Error('You are not allowed to read right P-SECRET.');
      return table === 'sprk_ipright'
        ? { sprk_filingdate: parent.date, _sprk_filingtypeid_value: PCT_TYPE }
        : { sprk_code: parent.code };
    });
    const onClose = jest.fn();
    const onChanged = jest.fn();
    const dialogFor = (rightId: string) => (
      <IpRightActionsDialog
        open
        onClose={onClose}
        onChanged={onChanged}
        rightId={rightId}
        dataService={data.dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
        embedded={over.embedded}
      />
    );
    const view = renderWithProviders(dialogFor(RIGHT));
    const openRight = (rightId: string) => view.rerender(dialogFor(rightId));
    return { bff, data, onClose, onChanged, write: data.write, openRight };
  }
  const PCT: Parent = { code: 'WO-PAT-PCT', date: '2024-05-06' };
  const NO_DATE: Parent = { code: 'WO-PAT-PCT', date: null };
  const shownDate = () => screen.findByRole('group', { name: 'International filing date' });
  const openTab = (name: string) => fireEvent.click(screen.getByRole('tab', { name }));
  async function openKeys() {
    await ready();
    openTab('Change key fields');
    await screen.findByRole('option', { name: 'National stage' });
  }

  describe('Set dates', () => {
    test('the date of a PCT application the person can read is shown, not editable; the entry date is still changed alone', async () => {
      const { bff, onClose } = renderRight(PHASE_ROW, PCT);
      await ready();
      openTab('Set dates');
      expect(await shownDate()).toHaveTextContent('6 May 2024');
      expect(screen.getByText('From the PCT application')).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Clear the international filing date' })).not.toBeInTheDocument();
      expect(screen.queryByText(/always allowed/)).not.toBeInTheDocument();
      expect(applyButton('Save dates')).toBeDisabled();

      fireEvent.change(screen.getByLabelText('National-phase entry date'), { target: { value: '2026-02-02' } });
      fireEvent.click(applyButton('Save dates'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_nationalphaseentrydate: '2026-02-02' }]);
    });

    test("a right that holds another date than its PCT application says so, and saving sends the application's", async () => {
      const { bff, onClose } = renderRight({ ...PHASE_ROW, sprk_filingdate: '2026-02-01' }, PCT);
      await ready();
      openTab('Set dates');
      expect(await shownDate()).toHaveTextContent('6 May 2024');
      expect(screen.getByText('From the PCT application. Currently: 2026-02-01')).toBeInTheDocument();
      fireEvent.click(applyButton('Save dates'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingdate: '2024-05-06' }]);
    });

    const SAVE_PARENT = 'Save this as the filing date of this right';
    const saveParent = () => screen.getByRole('checkbox', { name: SAVE_PARENT });
    const changeEntryDate = () =>
      fireEvent.change(screen.getByLabelText('National-phase entry date'), { target: { value: '2026-02-02' } });

    describe.each<[string, string | null, string]>([
      ['with another filing date than its PCT application', '2026-02-01', 'The filing date stays 2026-02-01.'],
      ['without a filing date, under a PCT application that has one', null, 'This right stays without a filing date.'],
    ])('a right %s', (_how, stored, stays) => {
      async function openSetDates(patchAnswer?: () => Promise<Response>) {
        const rendered = renderRight({ ...PHASE_ROW, sprk_filingdate: stored }, PCT, { patchAnswer });
        await ready();
        openTab('Set dates');
        await shownDate();
        return rendered;
      }
      async function saved(rendered: { bff: ReturnType<typeof fakeBff>; onClose: jest.Mock }) {
        fireEvent.click(applyButton('Save dates'));
        await waitFor(() => expect(rendered.onClose).toHaveBeenCalled());
        return rendered.bff.patches().map(c => c.body);
      }

      test('the box starts ticked: the entry date is saved with the application date', async () => {
        const rendered = await openSetDates();
        expect(saveParent()).toBeChecked();
        expect(screen.queryByText(stays)).not.toBeInTheDocument();
        changeEntryDate();
        expect(await saved(rendered)).toEqual([
          { sprk_filingdate: '2024-05-06', sprk_nationalphaseentrydate: '2026-02-02' },
        ]);
      });

      test('unticked: the entry date is saved alone, and what the right keeps is said', async () => {
        const rendered = await openSetDates();
        fireEvent.click(saveParent());
        expect(saveParent()).not.toBeChecked();
        expect(screen.getByText(stays)).toBeInTheDocument();
        expect(screen.queryByRole('checkbox', { name: /filing date again/ })).toBeNull();
        changeEntryDate();
        expect(await saved(rendered)).toEqual([{ sprk_nationalphaseentrydate: '2026-02-02' }]);
      });

      test('unticked with nothing else changed there is nothing to save; ticked again there is', async () => {
        const rendered = await openSetDates();
        expect(applyButton('Save dates')).toBeEnabled();
        fireEvent.click(saveParent());
        expect(applyButton('Save dates')).toBeDisabled();
        fireEvent.click(saveParent());
        expect(await saved(rendered)).toEqual([{ sprk_filingdate: '2024-05-06' }]);
      });

      test('unticked: a refusal is not taken to be about the application date', async () => {
        await openSetDates(async () =>
          response({ title: 'Invalid request', detail: 'Refused.', errorCode: 'ip_filing_date_not_pct' }, 400)
        );
        fireEvent.click(saveParent());
        changeEntryDate();
        fireEvent.click(applyButton('Save dates'));
        const alert = await screen.findByRole('alert');
        expect(alert).not.toHaveTextContent(/changed since this dialog read it/);
        expect(within(alert).queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
      });
    });

    test('a right that holds the date of its PCT application: no box, and the filing date is not sent', async () => {
      const { bff, onClose } = renderRight(PHASE_ROW, PCT);
      await ready();
      openTab('Set dates');
      await shownDate();
      expect(screen.queryByRole('checkbox', { name: SAVE_PARENT })).not.toBeInTheDocument();
      changeEntryDate();
      fireEvent.click(applyButton('Save dates'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_nationalphaseentrydate: '2026-02-02' }]);
    });

    test("the PCT application's date, shown and not editable, can be set again", async () => {
      const { bff, onClose } = renderRight(PHASE_ROW, PCT);
      await ready();
      openTab('Set dates');
      await shownDate();
      fireEvent.click(
        screen.getByRole('checkbox', { name: 'Set the international filing date again without changing it' })
      );
      fireEvent.click(applyButton('Save dates'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingdate: '2024-05-06' }]);
    });

    test.each<[string, Parent]>([
      ['has no date', NO_DATE],
      ['cannot be read', 'unreadable'],
    ])(
      'a parent that %s: the international filing date is a field, and nothing is said about the parent',
      async (_how, parent) => {
        const detail = "The filing date comes from the PCT application, which you can't open.";
        const { bff, onClose } = renderRight(PHASE_ROW, parent, {
          patchAnswer: async () =>
            response({ title: 'Invalid request', detail, errorCode: 'ip_filing_date_from_pct' }, 400),
        });
        await ready();
        openTab('Set dates');
        const field = screen.getByLabelText('International filing date') as HTMLInputElement;
        expect(field.value).toBe('2024-05-06');
        expect(screen.queryByLabelText('Filing date')).not.toBeInTheDocument();
        expect(screen.getByRole('button', { name: 'Clear the international filing date' })).toBeEnabled();
        expect(screen.queryByText(/PCT application|P-SECRET|could not be/)).not.toBeInTheDocument();

        // The server decides; its words reach the person unchanged.
        fireEvent.change(field, { target: { value: '2024-07-08' } });
        fireEvent.click(applyButton('Save dates'));
        const alert = await screen.findByRole('alert');
        expect(within(alert).getByText(detail)).toBeInTheDocument();
        expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingdate: '2024-07-08' }]);
        expect(onClose).not.toHaveBeenCalled();
      }
    );

    test.each<[string, Parent, string, boolean]>([
      ["the PCT application's date is shown", PCT, 'ip_filing_date_not_pct', true],
      ['the date is a field', NO_DATE, 'ip_filing_date_not_pct', false],
      ["the PCT application's date is shown", PCT, 'ip_filing_date_has_action', false],
    ])('%s (%j) and the server refuses with %s: Reload offered: %s', async (_name, parent, errorCode, offered) => {
      const detail = 'The filing date must be the filing date of the PCT application.';
      const { data } = renderRight({ ...PHASE_ROW, sprk_filingdate: '2026-02-01' }, parent, {
        patchAnswer: async () => response({ title: 'Invalid request', detail, errorCode }, 400),
      });
      await ready();
      openTab('Set dates');
      if (parent === NO_DATE)
        fireEvent.change(screen.getByLabelText('International filing date'), { target: { value: '2024-07-08' } });
      fireEvent.click(applyButton('Save dates'));
      const alert = await screen.findByRole('alert');
      expect(within(alert).getByText(detail)).toBeInTheDocument();
      expect(within(alert).queryAllByText(/changed since this dialog read it/)).toHaveLength(offered ? 1 : 0);
      expect(within(alert).queryAllByRole('button', { name: 'Reload' })).toHaveLength(offered ? 1 : 0);
      if (!offered) return;

      const newer = (data.retrieveRecord as jest.Mock).getMockImplementation() as (t: string, id: string) => unknown;
      (data.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) =>
        table === 'sprk_ipright' && id === PCT_APPLICATION
          ? { sprk_filingdate: '2024-06-07', _sprk_filingtypeid_value: PCT_TYPE }
          : newer(table, id)
      );
      fireEvent.click(within(alert).getByRole('button', { name: 'Reload' }));
      await waitFor(async () => expect(await shownDate()).toHaveTextContent('7 June 2024'));
      expect(screen.getByRole('tab', { name: 'Set dates', selected: true })).toBeInTheDocument();
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    });

    test('a refusal about one right is not shown on the next one', async () => {
      const { data, openRight } = renderRight({ ...PHASE_ROW, sprk_filingdate: '2026-02-01' }, PCT, {
        patchAnswer: async () =>
          response({ title: 'Invalid request', detail: 'Refused.', errorCode: 'ip_filing_date_not_pct' }, 400),
      });
      await ready();
      openTab('Set dates');
      fireEvent.click(applyButton('Save dates'));
      expect(await screen.findByRole('alert')).toHaveTextContent(/Refused\..*changed since this dialog read it/);

      const first = (data.retrieveRecord as jest.Mock).getMockImplementation() as (t: string, id: string) => unknown;
      (data.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) =>
        id === G(7) ? { ...PHASE_ROW, sprk_name: 'The next right' } : first(table, id)
      );
      openRight(G(7));
      await screen.findByText('The next right');
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      expect(screen.queryByText(/Refused\.|changed since this dialog read it/)).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'Reload' })).not.toBeInTheDocument();
    });

    test('routes that could not be read are said, and the date keeps its plain name', async () => {
      renderRight(PHASE_ROW, PCT, { typesFail: true });
      await ready();
      openTab('Set dates');
      expect(screen.getByText('The routes of the filing types could not be loaded: Forbidden')).toBeInTheDocument();
      expect(screen.getByLabelText('Filing date')).toBeInTheDocument();
    });
  });

  describe('Change key fields', () => {
    test('a type that enters the PCT phase asks for the date and sends it with the change', async () => {
      const { bff, onClose } = renderRight(PLAIN_ROW, PCT);
      await openKeys();
      expect(screen.queryByLabelText(/filing date/i)).not.toBeInTheDocument();
      choose(/^Filing type/, NS);
      const field = screen.getByLabelText(/^International filing date/) as HTMLInputElement;
      expect(field.value).toBe('');
      expect(field).toBeRequired();
      expect(screen.getByText('For the new filing type. Currently: 2026-01-15')).toBeInTheDocument();
      expect(screen.getByText('Give the filing date for the new filing type.')).toBeInTheDocument();
      expect(applyButton('Save key fields')).toBeDisabled();

      fireEvent.change(field, { target: { value: '2024-05-06' } });
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS, sprk_filingdate: '2024-05-06' }]);
    });

    test.each([
      ['Planned', 659490000],
      ['Pending', 659490001],
      ['In force', 659490002],
      ['Closed', 659490003],
    ])(
      '%s: "No filing date yet" on a PCT phase route disables the date and sends null with the change',
      async (_name, lifecycle) => {
        const { bff, onClose } = renderRight({ ...PLAIN_ROW, sprk_lifecycle: lifecycle }, NO_DATE);
        await openKeys();
        expect(screen.queryByRole('checkbox', { name: 'No filing date yet' })).not.toBeInTheDocument();
        choose(/^Filing type/, NS);
        const box = () => screen.getByRole('checkbox', { name: 'No filing date yet' });
        const field = () => screen.getByLabelText(/^International filing date/) as HTMLInputElement;
        const hint = () =>
          screen.queryByText("Without this date, deadlines and renewals that depend on it can't be calculated.");
        expect(box()).not.toBeChecked();
        expect(applyButton('Save key fields')).toBeDisabled();
        expect(hint()).toBeInTheDocument();

        fireEvent.change(field(), { target: { value: '2024-05-06' } });
        expect(hint()).not.toBeInTheDocument();
        fireEvent.click(box());
        expect(hint()).toBeInTheDocument();
        expect(field()).toBeDisabled();
        expect(field().value).toBe('');
        expect(screen.queryByText('Give the filing date for the new filing type.')).not.toBeInTheDocument();
        // Unchecked again, the date is asked for again.
        fireEvent.click(box());
        expect(field()).toBeEnabled();
        expect(applyButton('Save key fields')).toBeDisabled();
        // The answer belongs to the filing type it was given for.
        fireEvent.click(box());
        choose(/^Filing type/, G(10));
        choose(/^Filing type/, NS);
        expect(box()).not.toBeChecked();

        fireEvent.click(box());
        fireEvent.click(applyButton('Save key fields'));
        await waitFor(() => expect(onClose).toHaveBeenCalled());
        expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS, sprk_filingdate: null }]);
      }
    );

    test('another route asks an active right for the date without "No filing date yet"', async () => {
      renderRight({ ...PHASE_ROW, sprk_lifecycle: 659490001 }, NO_DATE);
      await openKeys();
      choose(/^Filing type/, G(10));
      expect(screen.getByLabelText(/^Filing date/)).toBeRequired();
      expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
      expect(screen.queryByText(/^Without this date/)).not.toBeInTheDocument();
      expect(applyButton('Save key fields')).toBeDisabled();
    });

    test('an active right without the entry date: the refusal of the server is shown', async () => {
      const detail = 'Nothing was changed: the right needs its national-phase entry date.';
      const { bff } = renderRight(
        { ...PLAIN_ROW, sprk_lifecycle: 659490001, sprk_nationalphaseentrydate: null },
        NO_DATE,
        {
          patchAnswer: async () =>
            response({ title: 'Invalid request', detail, errorCode: 'ip_base_date_required' }, 400),
        }
      );
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(screen.getByRole('checkbox', { name: 'No filing date yet' }));
      fireEvent.click(applyButton('Save key fields'));
      expect(await screen.findByRole('alert')).toHaveTextContent(detail);
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS, sprk_filingdate: null }]);
    });

    test('a PCT application with a date takes the place of "No filing date yet", also when it was checked', async () => {
      const { bff, onClose } = renderRight(PLAIN_ROW, PCT);
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(screen.getByRole('checkbox', { name: 'No filing date yet' }));
      await screen.findByRole('option', { name: /P-0001/ });
      choose(/^Parent right/, PCT_APPLICATION);
      await shownDate();
      expect(screen.queryByRole('checkbox')).not.toBeInTheDocument();
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS, sprk_parentrightid: PCT_APPLICATION }]);
    });

    test('a type that leaves the PCT phase asks for the Filing date; the stored type again asks for nothing', async () => {
      const { bff, onClose } = renderRight(PHASE_ROW, PCT);
      await openKeys();
      choose(/^Filing type/, G(10));
      fireEvent.change(screen.getByLabelText(/^Filing date/), { target: { value: '2026-02-01' } });
      choose(/^Filing type/, NS);
      expect(screen.queryByLabelText(/filing date/i)).not.toBeInTheDocument();
      expect(applyButton('Save key fields')).toBeDisabled();
      choose(/^Filing type/, G(10));
      const field = screen.getByLabelText(/^Filing date/) as HTMLInputElement;
      expect(field.value).toBe('');
      fireEvent.change(field, { target: { value: '2026-02-01' } });
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: G(10), sprk_filingdate: '2026-02-01' }]);
    });

    test('a PCT application with a date after the change: its date is shown instead, and not sent', async () => {
      const { bff, onClose } = renderRight(PLAIN_ROW, PCT);
      await openKeys();
      choose(/^Filing type/, NS);
      await screen.findByRole('option', { name: /P-0001/ });
      choose(/^Parent right/, PCT_APPLICATION);
      expect(await shownDate()).toHaveTextContent('6 May 2024');
      expect(screen.getByText('From the PCT application. Currently: 2026-01-15')).toBeInTheDocument();
      await waitFor(() => expect(applyButton('Save key fields')).toBeEnabled());
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS, sprk_parentrightid: PCT_APPLICATION }]);
    });

    test('a parent the person cannot read: the date is asked for, and nothing is said about the parent', async () => {
      renderRight(PLAIN_ROW, 'unreadable');
      await openKeys();
      choose(/^Filing type/, NS);
      await screen.findByRole('option', { name: /P-0001/ });
      choose(/^Parent right/, PCT_APPLICATION);
      expect(await screen.findByLabelText(/^International filing date/)).toBeInTheDocument();
      expect(screen.queryByText(/PCT application|P-SECRET|could not be/)).not.toBeInTheDocument();
    });

    test('a right with no filing date is not asked for one', async () => {
      const { bff, onClose } = renderRight(RIGHT_ROW, PCT);
      await openKeys();
      choose(/^Filing type/, NS);
      expect(screen.queryByLabelText(/filing date/i)).not.toBeInTheDocument();
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalled());
      expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: NS }]);
    });

    test.each([
      [400, 'ip_filing_date_required_with_type', 'Give the filing date for the new filing type.'],
      [
        400,
        'ip_filing_date_has_action',
        'The right has an Action that runs from the filing date. Change the filing date on its own, in a separate change. Nothing was changed.',
      ],
      [409, 'ip_filing_date_has_action', 'Refusal A, as the server words it.'],
      [409, 'ip_filing_type_has_action', 'Refusal B, as the server words it.'],
    ])('a %i %s is shown verbatim, with no offer to reload', async (status, errorCode, detail) => {
      const { onClose } = renderRight(RIGHT_ROW, PCT, {
        patchAnswer: async () => response({ title: 'Refused', detail, errorCode }, status),
      });
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(applyButton('Save key fields'));
      const alert = await screen.findByRole('alert');
      expect(alert).toHaveTextContent(new RegExp(`^Refused${detail.replace(/\./g, '\\.')}$`));
      expect(within(alert).queryByRole('button')).not.toBeInTheDocument();
      expect(onClose).not.toHaveBeenCalled();
    });
  });

  describe('notices of a saved change', () => {
    const NOTICES = [
      { code: 'one', message: 'The first message, as sent.' },
      { code: 'two', message: 'The second message, as sent.' },
    ];

    test.each([false, true])('embedded %s: every message stays until the person closes the dialog', async embedded => {
      const { bff, onClose, onChanged } = renderRight(RIGHT_ROW, PCT, {
        embedded,
        patchAnswer: async () => response({ notices: NOTICES }, 200),
      });
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(applyButton('Save key fields'));

      const warnings = await screen.findAllByRole('alert');
      expect(warnings.map(w => w.textContent)).toEqual(NOTICES.map(n => n.message));
      expect(screen.getByText('The change was saved.')).toBeInTheDocument();
      expect(onChanged).toHaveBeenCalledTimes(1);
      expect(onClose).not.toHaveBeenCalled();
      expect(screen.queryByRole('button', { name: /^(Save|Cancel)/ })).not.toBeInTheDocument();

      fireEvent.click(screen.getAllByRole('button', { name: 'Close' }).pop() as HTMLElement);
      expect(onClose).toHaveBeenCalledTimes(1);
      expect(onChanged).toHaveBeenCalledTimes(1);
      expect(bff.patches()).toHaveLength(1);
    });

    const FOLLOW = [
      { code: 'ip_filing_date.others_follow', message: 'What the other rights hold, as sent.' },
      { code: 'ip_filing_date.tasks_keep_dates', message: 'What the Tasks keep, as sent.' },
    ];

    test('the two sentences about a corrected PCT filing date are shown for key fields too', async () => {
      renderRight(RIGHT_ROW, PCT, { patchAnswer: async () => response({ notices: FOLLOW }, 200) });
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(applyButton('Save key fields'));
      expect((await screen.findAllByRole('alert')).map(w => w.textContent)).toEqual(FOLLOW.map(n => n.message));
    });

    const RIGHTS = [
      { id: G(61), outcome: 'NOT_YET' },
      { id: G(62), outcome: 'FOLLOWED' },
      { id: G(63), outcome: 'OTHER_DATE' },
      { id: G(64), outcome: 'FOLLOWED' },
    ];
    const NAMES = RIGHTS.map((right, i) => ({ sprk_iprightid: right.id, sprk_name: `Phase right ${i + 1}` }));

    /** Saves dates; the server answers `body`, and the names of the rights below are `names` (a read that fails without them). */
    async function saveDates(body: unknown, names?: Array<Record<string, unknown>>) {
      const rendered = renderRight(RIGHT_ROW, PCT, { patchAnswer: async () => response(body, 200) });
      const retrieve = rendered.data.dataService.retrieveMultipleRecords as jest.Mock;
      const lists = retrieve.getMockImplementation() as (entity: string, options: string) => Promise<unknown>;
      retrieve.mockImplementation(async (entity: string, options: string) => {
        if (entity !== 'sprk_ipright') return lists(entity, options);
        if (!names) throw new Error('Forbidden');
        return { entities: names };
      });
      await ready();
      fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
      fireEvent.change(screen.getByLabelText('National-phase entry date'), { target: { value: '2026-03-01' } });
      fireEvent.click(applyButton('Save dates'));
      return { ...rendered, retrieve };
    }
    const items = async () =>
      within(await screen.findByRole('list', { name: 'Rights that take this date' }))
        .getAllByRole('listitem')
        .map(item => item.textContent);

    test('saved dates of a PCT application show the sentences and each right by name with its outcome', async () => {
      const { onClose, onChanged, retrieve } = await saveDates({ rights: RIGHTS, notices: FOLLOW }, NAMES);
      expect((await screen.findAllByRole('alert')).map(w => w.textContent)).toEqual(FOLLOW.map(n => n.message));
      await waitFor(async () =>
        expect(await items()).toEqual([
          'Phase right 2: Followed',
          'Phase right 4: Followed',
          'Phase right 3: Has another date',
          'Phase right 1: Not changed yet',
        ])
      );
      const reads = retrieve.mock.calls.filter(([entity]) => entity === 'sprk_ipright');
      expect(reads).toHaveLength(1);
      expect(reads[0][1]).toBe(
        `?$select=sprk_iprightid,sprk_name&$filter=${RIGHTS.map(right => `sprk_iprightid eq ${right.id}`).join(' or ')}`
      );
      expect(onChanged).toHaveBeenCalledTimes(1);
      expect(onClose).not.toHaveBeenCalled();
    });

    test.each<[string, Array<Record<string, unknown>> | undefined]>([
      ['cannot be read', undefined],
      ['are not all there', NAMES.slice(1)],
    ])('when the names %s, the number of rights per outcome is shown', async (_, names) => {
      const { retrieve } = await saveDates({ rights: RIGHTS, notices: FOLLOW }, names);
      await waitFor(() => expect(retrieve.mock.calls.filter(([entity]) => entity === 'sprk_ipright')).toHaveLength(1));
      await act(async () => undefined);
      expect(await items()).toEqual(['Followed: 2', 'Has another date: 1', 'Not changed yet: 1']);
    });

    test('saved dates about which the server says nothing close the dialog', async () => {
      const { onClose } = await saveDates({ rights: [], notices: [] }, NAMES);
      await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
    });

    test.each(['ip_pct_filing_date_not_available', 'ip_change_not_available'])(
      "a 503 %s shows the server's own text, for dates and for key fields",
      async errorCode => {
        const { onClose } = renderRight(RIGHT_ROW, PCT, {
          patchAnswer: async () =>
            response({ title: 'Not available', detail: `The text of ${errorCode}.`, errorCode }, 503),
        });
        await ready();
        fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
        fireEvent.change(screen.getByLabelText('National-phase entry date'), { target: { value: '2026-03-01' } });
        fireEvent.click(applyButton('Save dates'));
        expect(await screen.findByText(new RegExp(`The text of ${errorCode}`))).toBeInTheDocument();
        await openKeys();
        choose(/^Filing type/, NS);
        fireEvent.click(applyButton('Save key fields'));
        expect(await screen.findByText(new RegExp(`The text of ${errorCode}`))).toBeInTheDocument();
        expect(onClose).not.toHaveBeenCalled();
      }
    );

    test('a 200 whose body cannot be read is a saved change: the dialog closes', async () => {
      const { onClose, onChanged } = renderRight(RIGHT_ROW, PCT, {
        patchAnswer: async () =>
          ({ ok: true, status: 200, text: async () => '<html>', json: async () => undefined }) as unknown as Response,
      });
      await openKeys();
      choose(/^Filing type/, NS);
      fireEvent.click(applyButton('Save key fields'));
      await waitFor(() => expect(onClose).toHaveBeenCalledTimes(1));
      expect(onChanged).toHaveBeenCalledTimes(1);
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    });
  });
});

describe('IpRightActionsDialog: the filing date of a validation or a unitary patent', () => {
  const VAL = G(17);
  const UP = G(18);
  const EP_TYPE = G(19);
  const EP_PATENT = G(31);
  const row = (type: string, filingDate: string | null = '2019-03-04') => ({
    ...RIGHT_ROW,
    _sprk_filingtypeid_value: type,
    [`_sprk_filingtypeid_value${F}`]: 'Validation',
    _sprk_parentrightid_value: EP_PATENT,
    [`_sprk_parentrightid_value${F}`]: 'EP-1',
    sprk_filingdate: filingDate,
    sprk_nationalphaseentrydate: null,
  });
  type Parent = { date: string | null } | 'unreadable';

  function renderRight(right: Record<string, unknown>, parent: Parent, patchAnswer?: () => Promise<Response>) {
    const bff = fakeBff(patchAnswer);
    const lookups = bff.fetch.getMockImplementation() as (url: string, init?: RequestInit) => Promise<Response>;
    bff.fetch.mockImplementation(async (url: string, init?: RequestInit) =>
      url.includes('/api/ip/lookups/filing-types')
        ? response({
            items: [
              { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'optional', parentSameOffice: false },
              { id: VAL, code: 'XX-PAT-VAL', name: 'Validation', parentRule: 'optional', parentSameOffice: false },
            ],
          })
        : lookups(url, init)
    );
    const data = fakeDataService();
    const lists = (data.dataService.retrieveMultipleRecords as jest.Mock).getMockImplementation() as (
      entity: string
    ) => Promise<unknown>;
    (data.dataService.retrieveMultipleRecords as jest.Mock).mockImplementation(async (entity: string) =>
      entity !== 'sprk_ipfilingtype_ref'
        ? lists(entity)
        : {
            entities: [
              { sprk_ipfilingtype_refid: G(10), sprk_route: 659490000 },
              { sprk_ipfilingtype_refid: VAL, sprk_route: 659490006 },
              { sprk_ipfilingtype_refid: UP, sprk_route: 659490005 },
            ],
          }
    );
    (data.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) => {
      if (id === RIGHT) return { ...right };
      if (parent === 'unreadable') throw new Error('You are not allowed to read right P-SECRET.');
      return table === 'sprk_ipright'
        ? { sprk_filingdate: parent.date, _sprk_filingtypeid_value: EP_TYPE }
        : { sprk_code: 'EP-PAT-APP' };
    });
    const onClose = jest.fn();
    renderWithProviders(
      <IpRightActionsDialog
        open
        onClose={onClose}
        rightId={RIGHT}
        dataService={data.dataService}
        authenticatedFetch={bff.fetch}
        bffBaseUrl="https://bff.test"
      />
    );
    return { bff, data, onClose };
  }
  async function openDates() {
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Set dates' }));
  }

  test.each([
    ['a validation', VAL],
    ['a unitary patent', UP],
  ])('%s: the date of the European patent is shown, not editable, and saving sends it', async (_, type) => {
    const { bff, onClose } = renderRight(row(type, '2026-02-01'), { date: '2019-03-04' });
    await openDates();
    expect(await screen.findByRole('group', { name: 'Filing date' })).toHaveTextContent('4 March 2019');
    expect(screen.getByText('From the European patent. Currently: 2026-02-01')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Clear the filing date' })).not.toBeInTheDocument();
    expect(screen.queryByText(/always allowed|PCT application|International filing date/)).not.toBeInTheDocument();
    fireEvent.click(applyButton('Save dates'));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingdate: '2019-03-04' }]);
  });

  test.each<[string, Parent]>([
    ['has no date', { date: null }],
    ['cannot be read', 'unreadable'],
  ])('a European patent that %s: the filing date is a field, and nothing is said about it', async (_, parent) => {
    const detail = "The filing date comes from the European patent, which you can't open.";
    const { bff } = renderRight(row(VAL), parent, async () =>
      response({ title: 'Invalid request', detail, errorCode: 'ip_filing_date_from_european' }, 400)
    );
    await openDates();
    const field = screen.getByLabelText('Filing date') as HTMLInputElement;
    expect(field.value).toBe('2019-03-04');
    expect(screen.queryByText(/European patent|P-SECRET|could not be|always allowed/)).not.toBeInTheDocument();
    fireEvent.change(field, { target: { value: '2019-07-08' } });
    fireEvent.click(applyButton('Save dates'));
    expect(within(await screen.findByRole('alert')).getByText(detail)).toBeInTheDocument();
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingdate: '2019-07-08' }]);
  });

  test('the server says the date is no longer that of the European patent: says so and offers Reload', async () => {
    const detail = 'The filing date must be the filing date of the European patent.';
    renderRight(row(VAL, '2026-02-01'), { date: '2019-03-04' }, async () =>
      response({ title: 'Invalid request', detail, errorCode: 'ip_filing_date_not_european' }, 400)
    );
    await openDates();
    await screen.findByRole('group', { name: 'Filing date' });
    fireEvent.click(applyButton('Save dates'));
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText(detail)).toBeInTheDocument();
    expect(alert).toHaveTextContent(
      'The filing date of the European patent changed since this dialog read it. Reload to see its current date.'
    );
    expect(within(alert).getByRole('button', { name: 'Reload' })).toBeInTheDocument();
  });

  test('a direct national filing keeps an ordinary date field; a change to a validation with no parent asks for the filing date', async () => {
    const { bff, onClose } = renderRight(
      { ...row(G(10), '2026-01-15'), _sprk_parentrightid_value: null },
      { date: null }
    );
    await openDates();
    expect((screen.getByLabelText('Filing date') as HTMLInputElement).value).toBe('2026-01-15');
    expect(
      screen.getByText('Clearing the date the filing type needs while the right is in an active stage is refused.')
    ).toBeInTheDocument();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'Validation' });
    choose(/^Filing type/, VAL);
    expect((screen.getByLabelText(/^Filing date/) as HTMLInputElement).value).toBe('');
    expect(
      screen.getByText("Without this date, deadlines and renewals that depend on it can't be calculated.")
    ).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/^Filing date/), { target: { value: '2019-03-04' } });
    fireEvent.click(applyButton('Save key fields'));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: VAL, sprk_filingdate: '2019-03-04' }]);
  });

  test('a change to a validation under a European patent the person can read shows its date and does not send it', async () => {
    const { bff, onClose } = renderRight(row(G(10), '2026-01-15'), { date: '2019-03-04' });
    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'Validation' });
    choose(/^Filing type/, VAL);
    expect(await screen.findByRole('group', { name: 'Filing date' })).toHaveTextContent('4 March 2019');
    expect(screen.getByText('From the European patent. Currently: 2026-01-15')).toBeInTheDocument();
    expect(screen.queryByLabelText(/^Filing date/, { selector: 'input' })).not.toBeInTheDocument();
    fireEvent.click(applyButton('Save key fields'));
    await waitFor(() => expect(onClose).toHaveBeenCalled());
    expect(bff.patches().map(c => c.body)).toEqual([{ sprk_filingtypeid: VAL }]);
  });

  test('from a PCT source to a European one while the first read runs: only the answer of the later choice is shown', async () => {
    const PCT_TYPE = G(16);
    const PCT_APPLICATION = G(32);
    const PHASE = G(14);
    const { bff, data } = renderRight(
      { ...row(G(10), '2026-01-15'), _sprk_parentrightid_value: PCT_APPLICATION },
      { date: null }
    );
    const lists = (data.dataService.retrieveMultipleRecords as jest.Mock).getMockImplementation() as (
      entity: string
    ) => Promise<{ entities: unknown[] }>;
    (data.dataService.retrieveMultipleRecords as jest.Mock).mockImplementation(async (entity: string) => {
      const read = await lists(entity);
      return entity === 'sprk_ipfilingtype_ref'
        ? { entities: [...read.entities, { sprk_ipfilingtype_refid: PHASE, sprk_route: 659490002 }] }
        : read;
    });
    const lookups = bff.fetch.getMockImplementation() as (url: string, init?: RequestInit) => Promise<Response>;
    bff.fetch.mockImplementation(async (url: string, init?: RequestInit) =>
      url.includes('/api/ip/lookups/filing-types')
        ? response({
            items: [
              { id: PHASE, code: 'US-PAT-NS', name: 'National stage', parentRule: 'optional', parentSameOffice: false },
              { id: VAL, code: 'XX-PAT-VAL', name: 'Validation', parentRule: 'optional', parentSameOffice: false },
            ],
          })
        : lookups(url, init)
    );
    let answerPct: () => void = () => undefined;
    const pctRead = new Promise<Record<string, unknown>>(resolve => {
      answerPct = () => resolve({ sprk_filingdate: '2024-05-06', _sprk_filingtypeid_value: PCT_TYPE });
    });
    (data.retrieveRecord as jest.Mock).mockImplementation(async (table: string, id: string) => {
      if (table === 'sprk_ipfilingtype_ref') return { sprk_code: id === PCT_TYPE ? 'WO-PAT-PCT' : 'EP-PAT-APP' };
      if (id === PCT_APPLICATION) return pctRead;
      return { sprk_filingdate: '2019-03-04', _sprk_filingtypeid_value: EP_TYPE };
    });

    await ready();
    fireEvent.click(screen.getByRole('tab', { name: 'Change key fields' }));
    await screen.findByRole('option', { name: 'National stage' });
    choose(/^Filing type/, PHASE);
    expect(data.retrieveRecord).toHaveBeenCalledWith('sprk_ipright', PCT_APPLICATION, expect.any(String));
    choose(/^Filing type/, VAL);
    await screen.findByRole('option', { name: /P-0001/ });
    choose(/^Parent right/, G(30));
    expect(await screen.findByRole('group', { name: 'Filing date' })).toHaveTextContent('4 March 2019');

    await act(async () => {
      answerPct();
      await new Promise(resolve => setTimeout(resolve, 0));
    });
    expect(screen.getByRole('group', { name: 'Filing date' })).toHaveTextContent('4 March 2019');
    expect(screen.queryByRole('group', { name: 'International filing date' })).not.toBeInTheDocument();
    expect(screen.queryByText(/6 May 2024|From the PCT application/)).not.toBeInTheDocument();
    expect(applyButton('Save key fields')).toBeEnabled();
  });
});
