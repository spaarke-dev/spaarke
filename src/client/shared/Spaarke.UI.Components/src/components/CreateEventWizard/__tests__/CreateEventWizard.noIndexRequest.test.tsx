/**
 * CreateEventWizard — Finish makes no index request for the attached files (bff-performance-r1, FR-02).
 *
 * The server queues the RAG indexing job when a file is attached to its document, and a final failure reaches the uploader
 * as a notification. So the wizard's own `onFinish` (the generic shell is a stub that hands over its config; the event
 * create and upload services are doubles) uploads and files the documents, asks for no indexing, and the success screen
 * carries no per-file indexing warning.
 */
import * as React from 'react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { ICreateRecordWizardConfig, IFinishContext } from '../../CreateRecordWizard';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateEventWizard } from '../CreateEventWizard';

const mockShell: { config?: ICreateRecordWizardConfig } = {};
jest.mock('../../CreateRecordWizard', () => ({
  CreateRecordWizard: (props: { config: ICreateRecordWizardConfig }) => {
    mockShell.config = props.config;
    return null;
  },
}));

/** Every call to the removed `indexUploadedFiles` (a sentinel on the double: the wizard must never call it). */
const mockIndexCalls: unknown[][] = [];
const mockCalls: string[] = [];

jest.mock('../eventService', () => ({
  EventService: jest.fn().mockImplementation(() => ({
    createEvent: jest.fn().mockResolvedValue({
      success: true,
      eventId: '0b5c1a2e-0000-4000-8000-000000000e01',
      eventName: 'Hearing',
      warnings: [],
    }),
  })),
}));

jest.mock('../../../services/EntityCreationService', () => ({
  EntityCreationService: jest.fn().mockImplementation(() => ({
    // One chain per file (bff-performance-r1 FR-03, task 033): upload, document and attach behind one call.
    uploadAndCreateDocuments: jest.fn().mockImplementation(async (_target: unknown, files: unknown[]) => {
      mockCalls.push('upload-and-document-records');
      return {
        upload: { uploadedFiles: files.map((_, i) => ({ id: `f${i}`, name: `f${i}.pdf` })), errors: [] },
        documents: {
          warnings: [],
          createdDocumentIds: ['doc-1', 'doc-2'],
          documentIdByClientFileId: { u1: 'doc-1', u2: 'doc-2' },
        },
        documentProfile: Promise.resolve(),
      };
    }),
    indexUploadedFiles: jest.fn().mockImplementation(async (...args: unknown[]) => {
      mockIndexCalls.push(args);
      return [];
    }),
  })),
}));

const context = {
  uploadedFiles: [
    { id: 'u1', name: 'a.pdf' },
    { id: 'u2', name: 'b.pdf' },
  ] as unknown as IUploadedFile[],
  speContainerId: '',
  selectedActions: [],
  followOn: {},
  association: null,
  selectedExistingRecord: null,
} as unknown as IFinishContext;

describe('CreateEventWizard — Finish asks for no indexing (bff-performance-r1 FR-02)', () => {
  let consoleSpies: jest.SpyInstance[];

  beforeEach(() => {
    mockShell.config = undefined;
    mockIndexCalls.length = 0;
    mockCalls.length = 0;
    consoleSpies = (['info', 'error', 'warn'] as const).map(m => jest.spyOn(console, m).mockImplementation(() => {}));
  });

  afterEach(() => consoleSpies.forEach(s => s.mockRestore()));

  it('uploads and files two documents, makes no index request, and shows no indexing warning', async () => {
    renderWithProviders(
      <CreateEventWizard
        open
        onClose={jest.fn()}
        dataService={{} as IDataService}
        authenticatedFetch={jest.fn() as never}
        bffBaseUrl="https://bff.example.test"
        initialFormValues={{ eventName: 'Hearing' }}
      />
    );

    const success = await mockShell.config!.onFinish(context);

    expect(mockCalls).toEqual(['upload-and-document-records']);
    expect(mockIndexCalls).toHaveLength(0);
    // The result is the plain success screen, not the "with warnings" one.
    expect(success.title).toBe('Event created!');
  });
});
