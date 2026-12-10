/**
 * TodoWizardDialog — the in-app host's create reaches the BFF route (field-mapping-server-write-path-r1 task 024, FR-16).
 *
 * The generic shell is a stub that hands over its config; the test calls the real `onFinish` and checks that the to do is
 * created through `POST /api/v1/child-records/sprk_todo` with the host's `authenticatedFetch` (never
 * `dataService.createRecord`, i.e. Xrm.WebApi), and that the LegalWorkspace To Do widget is still told to refetch
 * (`sprk_todo:created`), which the host's data-service wrapper can no longer do for this create.
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import { TodoWizardDialog } from '../TodoWizardDialog';
import { SPRK_TODO_CHANNEL_NAME, SPRK_TODO_CREATED } from '../todoWizardHostSupport';
import { EMPTY_COMPOSED_EMAIL } from '../../EmailComposer/composeOnlySend';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

const NEW_ID = '0b0b0b0b-0000-0000-0000-000000000124';

function makeDataService() {
  return {
    createRecord: jest.fn(),
    retrieveRecord: jest.fn(),
    retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
    updateRecord: jest.fn(),
    deleteRecord: jest.fn(),
  };
}

function finishContext(): IFinishContext {
  return {
    association: null,
    uploadedFiles: [],
    selectedActions: [],
    followOn: { email: { to: [] } },
  } as unknown as IFinishContext;
}

describe('TodoWizardDialog — onFinish creates through the BFF route', () => {
  const posted: Array<{ name: string; message: unknown }> = [];
  const RealBroadcastChannel = (globalThis as { BroadcastChannel?: unknown }).BroadcastChannel;

  beforeEach(() => {
    mockShell.config = undefined;
    posted.length = 0;
    (globalThis as { BroadcastChannel?: unknown }).BroadcastChannel = class {
      constructor(private readonly name: string) {}
      postMessage(message: unknown) {
        posted.push({ name: this.name, message });
      }
      close() {}
    };
  });
  afterEach(() => {
    (globalThis as { BroadcastChannel?: unknown }).BroadcastChannel = RealBroadcastChannel;
  });

  it('posts the sprk_todo create to the child-records route, never dataService.createRecord, and broadcasts sprk_todo:created', async () => {
    const dataService = makeDataService();
    const fetchMock = jest.fn(
      async () =>
        ({ ok: true, status: 201, json: async () => ({ id: NEW_ID }), text: async () => '' }) as unknown as Response
    );
    renderWithProviders(
      <TodoWizardDialog
        open
        onClose={jest.fn()}
        dataService={dataService as unknown as IDataService}
        authenticatedFetch={fetchMock as never}
        bffBaseUrl="https://bff.example.test"
      />
    );

    const success = await mockShell.config!.onFinish(finishContext());

    expect(success.title).toBe('To Do created!');
    expect(dataService.createRecord).not.toHaveBeenCalled();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
    expect(url).toBe('https://bff.example.test/api/v1/child-records/sprk_todo');
    expect(init.method).toBe('POST');
    expect(posted).toEqual([{ name: SPRK_TODO_CHANNEL_NAME, message: { type: SPRK_TODO_CREATED, todoId: NEW_ID } }]);
  });

  it('broadcasts nothing and throws the server message when the create is refused', async () => {
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
    const dataService = makeDataService();
    const fetchMock = jest.fn(
      async () =>
        ({
          ok: false,
          status: 403,
          json: async () => ({}),
          text: async () => JSON.stringify({ title: 'Forbidden', status: 403, detail: 'You may not create this.' }),
        }) as unknown as Response
    );
    renderWithProviders(
      <TodoWizardDialog
        open
        onClose={jest.fn()}
        dataService={dataService as unknown as IDataService}
        authenticatedFetch={fetchMock as never}
        bffBaseUrl="https://bff.example.test"
      />
    );

    await expect(mockShell.config!.onFinish(finishContext())).rejects.toThrow(/You may not create this/);
    expect(dataService.createRecord).not.toHaveBeenCalled();
    expect(posted).toEqual([]);
  });

  // bff-performance-r1 FR-03 (task 033): the dialog hands the Finish email to the create, which sends it as soon as its
  // inputs exist; the dialog shows the email's warnings after the create's own, as it did when it sent the email itself.
  describe('the Finish email', () => {
    const sends: Array<Record<string, unknown>> = [];
    function bff(sendStatus: number) {
      sends.length = 0;
      return jest.fn(async (url: string, init?: RequestInit) => {
        if (String(url).endsWith('/api/communications/send')) {
          sends.push(JSON.parse(String(init?.body)));
          return {
            ok: sendStatus < 300,
            status: sendStatus,
            json: async () => (sendStatus < 300 ? { communicationId: 'c-1' } : {}),
            text: async () => (sendStatus < 300 ? '' : JSON.stringify({ title: 'Failed', status: sendStatus })),
          } as unknown as Response;
        }
        return {
          ok: true,
          status: 201,
          json: async () => ({ id: NEW_ID, warnings: ['create warning'] }),
          text: async () => '',
        } as unknown as Response;
      });
    }
    function open(fetchMock: jest.Mock) {
      renderWithProviders(
        <TodoWizardDialog
          open
          onClose={jest.fn()}
          dataService={makeDataService() as unknown as IDataService}
          authenticatedFetch={fetchMock as never}
          bffBaseUrl="https://bff.example.test"
        />
      );
    }
    const withEmail = (selectedActions: string[], to: Array<{ email: string }>): IFinishContext =>
      ({
        ...finishContext(),
        selectedActions,
        followOn: { email: { ...EMPTY_COMPOSED_EMAIL, to, subject: 'About the to do' } },
      }) as unknown as IFinishContext;

    beforeEach(() => jest.spyOn(console, 'error').mockImplementation(() => undefined));
    afterEach(() => jest.restoreAllMocks());

    it('is sent once, filed under the new to do, when Send Email is chosen with a recipient', async () => {
      const fetchMock = bff(200);
      open(fetchMock);

      const success = await mockShell.config!.onFinish(withEmail(['send-email'], [{ email: 'a@example.test' }]));

      expect(sends).toHaveLength(1);
      expect(sends[0].associations).toEqual([expect.objectContaining({ entityType: 'sprk_todo', entityId: NEW_ID })]);
      expect(success.warnings).toEqual(['create warning']);
    });

    it('a failed send is shown after the create’s own warnings', async () => {
      const fetchMock = bff(500);
      open(fetchMock);

      const success = await mockShell.config!.onFinish(withEmail(['send-email'], [{ email: 'a@example.test' }]));

      expect(sends).toHaveLength(1);
      expect(success.warnings).toHaveLength(2);
      expect(success.warnings![0]).toBe('create warning');
    });

    it('is not sent without a recipient, or when Send Email is not chosen (negative)', async () => {
      const fetchMock = bff(200);
      open(fetchMock);
      await mockShell.config!.onFinish(withEmail(['send-email'], []));
      await mockShell.config!.onFinish(withEmail([], [{ email: 'a@example.test' }]));

      expect(sends).toHaveLength(0);
    });
  });
});
