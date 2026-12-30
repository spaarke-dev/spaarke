/**
 * CreateProjectStep — the AI pre-fill reaches the BFF only through the injected seam
 * (spaarkeai-mcp-bff-api-r3 task 027, FR-16 / ADR-012).
 *
 * The step used to fall back to the browser's global `fetch` when the host passed no
 * `authenticatedFetch`, sending the uploaded files to a relative pre-fill URL with no
 * token. Pinned:
 *   - with no authenticatedFetch and a file present, no global fetch call is made (the
 *     pre-fill simply does not run);
 *   - with an authenticatedFetch, the pre-fill goes through it (and never through the
 *     global fetch).
 */
import * as React from 'react';
import { waitFor } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { IDataService } from '../../../types/serviceInterfaces';
import type { IUploadedFile } from '../../FileUpload/fileUploadTypes';
import { CreateProjectStep } from '../CreateProjectStep';

const dataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn(),
  retrieveMultipleRecords: jest.fn(async () => ({ entities: [] })),
  updateRecord: jest.fn(),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

const BFF = 'https://bff.example.test';

function uploadedFile(): IUploadedFile {
  const file = new File(['%PDF-1.4'], 'engagement.pdf', { type: 'application/pdf' });
  return { id: 'f1', file, name: file.name, sizeBytes: file.size, fileType: 'pdf' } as IUploadedFile;
}

function renderStep(authenticatedFetch?: typeof fetch) {
  renderWithProviders(
    <CreateProjectStep
      dataService={dataService}
      onValidChange={jest.fn()}
      onFormValues={jest.fn()}
      uploadedFiles={[uploadedFile()]}
      authenticatedFetch={authenticatedFetch}
      bffBaseUrl={BFF}
    />
  );
}

describe('CreateProjectStep — no global fetch for the AI pre-fill (task 027)', () => {
  let globalFetch: jest.Mock;
  const originalFetch = globalThis.fetch;

  beforeEach(() => {
    globalFetch = jest.fn(async () => ({ ok: false, status: 401, json: async () => ({}) }) as unknown as Response);
    globalThis.fetch = globalFetch as unknown as typeof fetch;
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => {
    globalThis.fetch = originalFetch;
    jest.restoreAllMocks();
  });

  it('makes no global fetch call when the host passes no authenticatedFetch', async () => {
    renderStep(undefined);

    // Let any pre-fill effect and its async run settle before asserting the absence.
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(globalFetch).not.toHaveBeenCalled();
  });

  it('sends the pre-fill through the injected authenticatedFetch, never the global fetch', async () => {
    const authFetch = jest.fn(async () => ({ ok: false, status: 503, json: async () => ({}) }) as unknown as Response);
    renderStep(authFetch as unknown as typeof fetch);

    await waitFor(() => expect(authFetch).toHaveBeenCalledTimes(1));
    expect((authFetch.mock.calls[0] as unknown[])[0]).toBe(`${BFF}/api/workspace/projects/pre-fill`);
    expect(globalFetch).not.toHaveBeenCalled();
  });
});
