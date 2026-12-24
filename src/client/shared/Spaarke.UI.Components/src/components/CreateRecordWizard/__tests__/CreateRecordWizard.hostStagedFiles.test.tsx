/**
 * Host-staged files and the host's nav-prop discovery fetch (spaarkeai-mcp-bff-api-r3 task 030, FR-04, FR-04g, FR-16).
 *
 * A host that already holds the files (the Copilot record-create widget, task 029) passes them as `hostStagedFiles`
 * and its own fetch for the Finish's nav-prop discovery as `navPropFetch`. Pinned:
 *   - Add file(s) lists the host's files as added and read-only: no drop zone, no remove button, no hand-off files;
 *   - the AI pre-fill runs once from them through the injected `authenticatedFetch` — their ids as JSON, no bytes — and
 *     its values merge as before (an AI value replaces a hint; an empty AI value keeps the hint);
 *   - Finish uploads nothing and creates no document (no OBO route, no `sprk_document`, no Dataverse create), and the
 *     create still completes;
 *   - with `navPropFetch` supplied the global fetch is never called on the matter or project Finish path.
 * With both props omitted the wizards behave as before; the pre-existing suites in the three `__tests__` folders prove it.
 *
 * Only the IDataService and the fetch functions are doubles (ADR-038): the wizards, their steps, `useAiPrefill` and the
 * matter / project services are the real ones.
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the host contract task 029 builds on.
 */
import * as React from 'react';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { CreateRecordWizard } from '../CreateRecordWizard';
import type { ICreateRecordWizardConfig, ICreateRecordWizardProps, IFinishContext } from '../types';
import type { IHostStagedFile, IUploadedFile } from '../../FileUpload/fileUploadTypes';
import type { IDataService } from '../../../types/serviceInterfaces';
import { CreateMatterWizard } from '../../CreateMatterWizard/CreateMatterWizard';
import { CreateProjectWizard } from '../../CreateProjectWizard/CreateProjectWizard';
import { _resetNavPropCacheForTests } from '../../../services/PolymorphicResolverService';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

const BFF = 'https://bff.example.test';
const MATTER_ID = 'e0300000-0000-4000-8000-000000000001';
const PROJECT_ID = 'f0300000-0000-4000-8000-000000000002';
const MATTER_TYPE_ID = 'a0300000-0000-4000-8000-000000000003';
const PRACTICE_AREA_ID = 'b0300000-0000-4000-8000-000000000004';
const PROJECT_TYPE_ID = 'c0300000-0000-4000-8000-000000000005';

const HOST_FILES: IHostStagedFile[] = [
  { hostFileId: 'staged-1', name: 'Engagement letter.pdf', sizeBytes: 2048, contentType: 'application/pdf' },
  {
    hostFileId: 'staged-2',
    name: 'Scope of work',
    sizeBytes: 1536,
    contentType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  },
];

const finishButton = () => screen.getByRole('button', { name: 'Finish' });
const nextButton = () => screen.getByRole('button', { name: 'Next' });
const dropZone = () => screen.queryByRole('button', { name: /Drop files here/ });
const fileInput = () => document.querySelector('input[type="file"]');

/** The Add file(s) step shows the two host files, added and read-only. */
function expectReadOnlyHostFiles(): void {
  expect(screen.getByText('Engagement letter.pdf')).toBeInTheDocument();
  expect(screen.getByText('Scope of work')).toBeInTheDocument();
  expect(screen.getByRole('list', { name: 'Uploaded files (2)' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: /^Remove / })).toBeNull();
  expect(dropZone()).toBeNull();
  expect(fileInput()).toBeNull();
}

const ok = (body: unknown, status = 200) =>
  ({ ok: true, status, json: async () => body, text: async () => JSON.stringify(body) }) as unknown as Response;

/** A lookup row for each reference table the pre-fill resolves; everything else empty. */
function makeDataService(): IDataService {
  return {
    createRecord: jest.fn(async () => 'should-not-be-called'),
    retrieveRecord: jest.fn(async () => ({})),
    retrieveMultipleRecords: jest.fn(async (entity: string) => {
      switch (entity) {
        case 'sprk_mattertype_ref':
          return { entities: [{ sprk_mattertype_refid: MATTER_TYPE_ID, sprk_mattertypename: 'Litigation' }] };
        case 'sprk_practicearea_ref':
          return { entities: [{ sprk_practicearea_refid: PRACTICE_AREA_ID, sprk_practiceareaname: 'Employment' }] };
        case 'sprk_projecttype_ref':
          return { entities: [{ sprk_projecttype_refid: PROJECT_TYPE_ID, sprk_name: 'Advisory' }] };
        default:
          return { entities: [] };
      }
    }),
    updateRecord: jest.fn(async () => undefined),
    deleteRecord: jest.fn(),
  } as unknown as IDataService;
}

interface IRecordedRequest {
  method: string;
  url: string;
  body: unknown;
}

/** The host's authenticatedFetch: answers the pre-fill and the create; records every request. */
function makeHostFetch(requests: IRecordedRequest[], prefillAnswer: Record<string, unknown>) {
  return throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
    requests.push({ method: init?.method ?? 'GET', url, body: init?.body });
    if (url.endsWith('/pre-fill')) return ok(prefillAnswer);
    if (url.startsWith(`${BFF}/api/v1/child-records/sprk_matter`)) return ok({ id: MATTER_ID, warnings: [] }, 201);
    if (url.startsWith(`${BFF}/api/v1/child-records/sprk_project`)) return ok({ id: PROJECT_ID, warnings: [] }, 201);
    return ok({}, 204);
  });
}

/** The host's discovery fetch: answers the metadata read with no relationships (binds fall back to column names). */
const makeNavPropFetch = () => jest.fn(async (_url: RequestInfo | URL, _init?: RequestInit) => ok({ value: [] }));

/** Every recorded request that would upload a file or create a document. */
const uploadRequests = (requests: IRecordedRequest[]) =>
  requests.filter(r => r.url.includes('/api/obo/') || r.url.includes('sprk_document') || r.url.includes('/upload'));

// ---------------------------------------------------------------------------
// CreateRecordWizard — the Add file(s) step
// ---------------------------------------------------------------------------

const noopWebApi: ICreateRecordWizardProps['webApi'] = {
  retrieveMultipleRecords: async () => ({ entities: [] }),
  retrieveRecord: async () => ({}),
  createRecord: async () => ({ id: 'stub' }),
};

function handoffFile(): IUploadedFile {
  return {
    id: 'handoff-1',
    name: 'Handoff.pdf',
    sizeBytes: 10,
    fileType: 'pdf',
    file: new File(['0123456789'], 'Handoff.pdf', { type: 'application/pdf' }),
  };
}

function buildConfig(
  overrides: Partial<ICreateRecordWizardConfig>,
  onFinish: ICreateRecordWizardConfig['onFinish'] = jest.fn()
): ICreateRecordWizardConfig {
  return {
    title: 'Create New Thing',
    entityLabel: 'thing',
    hideNextSteps: true,
    infoStep: { id: 'create-record', label: 'Thing Details', canAdvance: () => true, renderContent: () => <div /> },
    onFinish,
    ...overrides,
  };
}

describe('CreateRecordWizard — hostStagedFiles in the Add file(s) step', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('control: without hostStagedFiles the drop zone is shown, as before', () => {
    renderWithProviders(<CreateRecordWizard open onClose={jest.fn()} webApi={noopWebApi} config={buildConfig({})} />);

    expect(dropZone()).toBeInTheDocument();
  });

  it('lists the host files read-only, ignores initialFiles, and gives onFinish no file to upload', async () => {
    const onFinish = jest.fn(async (_ctx: IFinishContext) => ({
      icon: <span />,
      title: 'Thing created!',
      body: <div />,
      actions: <div />,
    }));
    renderWithProviders(
      <CreateRecordWizard
        open
        onClose={jest.fn()}
        webApi={noopWebApi}
        config={buildConfig({ hostStagedFiles: HOST_FILES, initialFiles: [handoffFile()] }, onFinish)}
      />
    );

    expectReadOnlyHostFiles();
    expect(screen.queryByText('Handoff.pdf')).toBeNull();
    expect(
      screen.getByText('These files are added to the thing and used to pre-fill its details.')
    ).toBeInTheDocument();

    await userEvent.click(nextButton());
    await userEvent.click(finishButton());

    await waitFor(() => expect(onFinish).toHaveBeenCalledTimes(1));
    expect(onFinish.mock.calls[0][0].uploadedFiles).toEqual([]);
  });

  it('an empty host list: no drop zone, no list, and the step says no files are added', () => {
    renderWithProviders(
      <CreateRecordWizard open onClose={jest.fn()} webApi={noopWebApi} config={buildConfig({ hostStagedFiles: [] })} />
    );

    expect(dropZone()).toBeNull();
    expect(fileInput()).toBeNull();
    expect(screen.queryByRole('list', { name: /Uploaded files/ })).toBeNull();
    expect(screen.getByText('No files are added to this thing.')).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// CreateMatterWizard / CreateProjectWizard — pre-fill, Finish, discovery
// ---------------------------------------------------------------------------

describe('CreateMatterWizard / CreateProjectWizard — hostStagedFiles and navPropFetch', () => {
  const realFetch = globalThis.fetch;
  let globalFetch: jest.Mock;

  beforeEach(() => {
    _resetNavPropCacheForTests();
    delete (window as unknown as { Xrm?: unknown }).Xrm;
    globalFetch = jest.fn(async () => ok({ value: [] }));
    (globalThis as unknown as { fetch: unknown }).fetch = globalFetch;
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
    jest.spyOn(console, 'error').mockImplementation(() => undefined);
  });
  afterEach(() => {
    jest.restoreAllMocks();
    (globalThis as unknown as { fetch: unknown }).fetch = realFetch;
  });

  it('matter: read-only files, one pre-fill from their ids, the AI value replaces a hint, Finish uploads nothing', async () => {
    const requests: IRecordedRequest[] = [];
    const authFetch = makeHostFetch(requests, {
      matterName: 'AI matter name',
      summary: '',
      matterTypeName: 'Litigation',
      practiceAreaName: 'Employment',
    });
    const navPropFetch = makeNavPropFetch();
    const dataService = makeDataService();

    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
        hideNextSteps
        initialFormValues={{ matterName: 'Hint name', summary: 'Hint summary' }}
        hostStagedFiles={HOST_FILES}
        navPropFetch={navPropFetch as unknown as typeof fetch}
      />
    );

    expectReadOnlyHostFiles();
    await userEvent.click(nextButton()); // Add file(s) → Enter Info (the last step)

    // The AI value replaces the hint; the empty AI summary keeps the hint.
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Matter Name' })).toHaveValue('AI matter name'));
    expect(screen.getByRole('textbox', { name: 'Matter Description' })).toHaveValue('Hint summary');

    const prefills = requests.filter(r => r.url === `${BFF}/api/workspace/matters/pre-fill`);
    expect(prefills).toHaveLength(1);
    expect(prefills[0].method).toBe('POST');
    expect(typeof prefills[0].body).toBe('string'); // ids as JSON, never a FormData carrying bytes
    expect(JSON.parse(prefills[0].body as string)).toEqual({ hostFileIds: ['staged-1', 'staged-2'] });

    await waitFor(() => expect(finishButton()).toBeEnabled());
    await userEvent.click(finishButton());
    expect(await screen.findByText('Matter created!')).toBeInTheDocument();

    expect(requests.filter(r => r.url.startsWith(`${BFF}/api/v1/child-records/sprk_matter`))).toHaveLength(1);
    expect(uploadRequests(requests)).toEqual([]);
    expect(dataService.createRecord).not.toHaveBeenCalled();
    expect(requests.filter(r => r.url.endsWith('/pre-fill'))).toHaveLength(1);
    expect(navPropFetch).toHaveBeenCalledWith(
      expect.stringContaining("EntityDefinitions(LogicalName='sprk_matter')"),
      expect.anything()
    );
    expect(globalFetch).not.toHaveBeenCalled();
  });

  it('project: read-only files, one pre-fill from their ids, the AI value replaces a hint, Finish uploads nothing', async () => {
    const requests: IRecordedRequest[] = [];
    const authFetch = makeHostFetch(requests, {
      projectName: 'AI project name',
      description: '',
      projectTypeName: 'Advisory',
    });
    const navPropFetch = makeNavPropFetch();
    const dataService = makeDataService();

    renderWithProviders(
      <CreateProjectWizard
        open
        onClose={jest.fn()}
        dataService={dataService}
        authenticatedFetch={authFetch as unknown as typeof fetch}
        bffBaseUrl={BFF}
        hideNextSteps
        initialFormValues={{ projectName: 'Hint name', description: 'Hint description' }}
        hostStagedFiles={HOST_FILES}
        navPropFetch={navPropFetch as unknown as typeof fetch}
      />
    );

    expectReadOnlyHostFiles();
    await userEvent.click(nextButton()); // Add file(s) → Enter Info (the last step)

    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Project Name' })).toHaveValue('AI project name'));
    expect(screen.getByRole('textbox', { name: 'Project Description' })).toHaveValue('Hint description');

    const prefills = requests.filter(r => r.url === `${BFF}/api/workspace/projects/pre-fill`);
    expect(prefills).toHaveLength(1);
    expect(prefills[0].method).toBe('POST');
    expect(typeof prefills[0].body).toBe('string');
    expect(JSON.parse(prefills[0].body as string)).toEqual({ hostFileIds: ['staged-1', 'staged-2'] });

    await waitFor(() => expect(finishButton()).toBeEnabled());
    await userEvent.click(finishButton());
    expect(await screen.findByText('Project created!')).toBeInTheDocument();

    expect(requests.filter(r => r.url.startsWith(`${BFF}/api/v1/child-records/sprk_project`))).toHaveLength(1);
    expect(uploadRequests(requests)).toEqual([]);
    expect(dataService.createRecord).not.toHaveBeenCalled();
    expect(requests.filter(r => r.url.endsWith('/pre-fill'))).toHaveLength(1);
    expect(navPropFetch).toHaveBeenCalledWith(
      expect.stringContaining("EntityDefinitions(LogicalName='sprk_project')"),
      expect.anything()
    );
    expect(globalFetch).not.toHaveBeenCalled();
  });

  // -- Fix round 1 (F1): Back then Next must not re-run the host pre-fill over the user's edit -------------------

  async function expectEditKeptAfterBackThenNext(
    requests: IRecordedRequest[],
    prefillUrl: string,
    nameBox: string,
    aiName: string
  ): Promise<void> {
    await userEvent.click(nextButton()); // Add file(s) → Enter Info
    const name = () => screen.getByRole('textbox', { name: nameBox });
    await waitFor(() => expect(name()).toHaveValue(aiName));
    await userEvent.clear(name());
    await userEvent.type(name(), 'User edit');
    expect(name()).toHaveValue('User edit');

    await userEvent.click(screen.getByRole('button', { name: 'Back' }));
    await userEvent.click(nextButton());

    await waitFor(() => expect(name()).toHaveValue('User edit'));
    expect(requests.filter(r => r.url === prefillUrl)).toHaveLength(1);
  }

  it('matter, host mode: Back then Next keeps the user edit and sends no second pre-fill', async () => {
    const requests: IRecordedRequest[] = [];
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={makeDataService()}
        authenticatedFetch={makeHostFetch(requests, { matterName: 'AI matter name' })}
        bffBaseUrl={BFF}
        hideNextSteps
        hostStagedFiles={HOST_FILES}
        navPropFetch={makeNavPropFetch() as unknown as typeof fetch}
      />
    );

    await expectEditKeptAfterBackThenNext(
      requests,
      `${BFF}/api/workspace/matters/pre-fill`,
      'Matter Name',
      'AI matter name'
    );
  });

  it('project, host mode: Back then Next keeps the user edit and sends no second pre-fill', async () => {
    const requests: IRecordedRequest[] = [];
    renderWithProviders(
      <CreateProjectWizard
        open
        onClose={jest.fn()}
        dataService={makeDataService()}
        authenticatedFetch={makeHostFetch(requests, { projectName: 'AI project name' }) as unknown as typeof fetch}
        bffBaseUrl={BFF}
        hideNextSteps
        hostStagedFiles={HOST_FILES}
        navPropFetch={makeNavPropFetch() as unknown as typeof fetch}
      />
    );

    await expectEditKeptAfterBackThenNext(
      requests,
      `${BFF}/api/workspace/projects/pre-fill`,
      'Project Name',
      'AI project name'
    );
  });

  // -- Fix round 1 (F4): the Console request (both props omitted) is unchanged: multipart, no Content-Type ---------

  async function addConsoleFileAndOpenEnterInfo(): Promise<void> {
    const input = fileInput() as HTMLInputElement;
    expect(input).not.toBeNull();
    await userEvent.upload(input, new File(['%PDF-1.4 console'], 'Console.pdf', { type: 'application/pdf' }));
    expect(await screen.findByText('Console.pdf')).toBeInTheDocument();
    await userEvent.click(nextButton());
  }

  function expectConsoleMultipartPrefill(requests: IRecordedRequest[], url: string, headers: unknown[]): void {
    const prefills = requests.filter(r => r.url === url);
    expect(prefills).toHaveLength(1);
    expect(prefills[0].method).toBe('POST');
    expect(prefills[0].body).toBeInstanceOf(FormData);
    expect((prefills[0].body as FormData).getAll('files')).toHaveLength(1);
    expect(((prefills[0].body as FormData).getAll('files')[0] as File).name).toBe('Console.pdf');
    expect(headers[0]).toBeUndefined(); // the browser sets Content-Type (with the boundary); the hook must not
  }

  it('control, matter (Console): one multipart pre-fill POST with the file, no Content-Type header', async () => {
    const requests: IRecordedRequest[] = [];
    const headers: unknown[] = [];
    const authFetch = throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
      requests.push({ method: init?.method ?? 'GET', url, body: init?.body });
      if (url.endsWith('/pre-fill')) headers.push(init?.headers);
      return url.endsWith('/pre-fill') ? ok({ matterName: 'AI matter name' }) : ok({}, 204);
    });
    renderWithProviders(
      <CreateMatterWizard
        open
        onClose={jest.fn()}
        dataService={makeDataService()}
        authenticatedFetch={authFetch}
        bffBaseUrl={BFF}
      />
    );

    await addConsoleFileAndOpenEnterInfo();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Matter Name' })).toHaveValue('AI matter name'));

    expectConsoleMultipartPrefill(requests, `${BFF}/api/workspace/matters/pre-fill`, headers);
  });

  it('control, project (Console): one multipart pre-fill POST with the file, no Content-Type header', async () => {
    const requests: IRecordedRequest[] = [];
    const headers: unknown[] = [];
    const authFetch = throwingAuthenticatedFetch(async (url: string, init?: RequestInit) => {
      requests.push({ method: init?.method ?? 'GET', url, body: init?.body });
      if (url.endsWith('/pre-fill')) headers.push(init?.headers);
      return url.endsWith('/pre-fill') ? ok({ projectName: 'AI project name' }) : ok({}, 204);
    });
    renderWithProviders(
      <CreateProjectWizard
        open
        onClose={jest.fn()}
        dataService={makeDataService()}
        authenticatedFetch={authFetch as unknown as typeof fetch}
        bffBaseUrl={BFF}
      />
    );

    await addConsoleFileAndOpenEnterInfo();
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Project Name' })).toHaveValue('AI project name'));

    expectConsoleMultipartPrefill(requests, `${BFF}/api/workspace/projects/pre-fill`, headers);
  });
});
