/**
 * SummarizeFilesDialog — the Assistant hand-off files are fetched only through the injected `authenticatedFetch`
 * (spaarkeai-mcp-bff-api-r3 task 028; the task 027 review found the `authenticatedFetch ?? fetch` fallback).
 *
 * With no injected fetch the session files are not requested at all — never through the global fetch, unauthenticated.
 * With one, they are requested through it (control: the leg still runs).
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the wizard's no-unauthenticated-request contract (FR-16).
 */
import * as React from 'react';
import { render, waitFor } from '@testing-library/react';

jest.mock('../../Wizard/WizardShell', () => ({
  WizardShell: React.forwardRef((_props: unknown, _ref: unknown) => <div data-testid="shell" />),
}));

import { SummarizeFilesDialog } from '../SummarizeFilesDialog';

const BFF = 'https://bff.example.test';
const refs = { sessionId: 'session-028', fileIds: ['file-1'], fileNames: ['brief.pdf'] };
const blobResponse = { ok: true, status: 200, blob: async () => new Blob(['x'], { type: 'application/pdf' }) } as unknown as Response;

describe('SummarizeFilesDialog — hand-off files only through the injected fetch (task 028)', () => {
  const realFetch = global.fetch;
  let globalFetch: jest.Mock;

  beforeEach(() => {
    globalFetch = jest.fn(async () => blobResponse);
    (global as unknown as { fetch: unknown }).fetch = globalFetch;
  });

  afterEach(() => {
    (global as unknown as { fetch: unknown }).fetch = realFetch;
  });

  it('no injected fetch: the session files are not requested, and the global fetch is never called', async () => {
    render(<SummarizeFilesDialog open onClose={jest.fn()} embedded bffBaseUrl={BFF} initialFileRefs={refs} />);

    // Let any effect that would fetch run.
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(globalFetch).not.toHaveBeenCalled();
  });

  it('with an injected fetch: the session file is requested through it (control)', async () => {
    const authenticatedFetch = jest.fn(async () => blobResponse);

    render(
      <SummarizeFilesDialog
        open
        onClose={jest.fn()}
        embedded
        authenticatedFetch={authenticatedFetch as never}
        bffBaseUrl={BFF}
        initialFileRefs={refs}
      />
    );

    await waitFor(() =>
      expect(authenticatedFetch).toHaveBeenCalledWith(`${BFF}/api/ai/chat/sessions/session-028/documents/file-1/content`)
    );
    expect(globalFetch).not.toHaveBeenCalled();
  });
});
