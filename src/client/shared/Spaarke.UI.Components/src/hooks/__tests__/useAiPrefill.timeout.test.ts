/**
 * How long `useAiPrefill` waits (mcp-r3, #4961): a host that holds the files may take up to 90 s to answer; an upload still ends at 60 s.
 *
 * Classification (ADR-038 §7): MAINTAIN — the host's wait and this timeout must stay in that order, or the form ends empty while the host
 * still has the values.
 */
import { act, renderHook } from '@testing-library/react';

import { useAiPrefill } from '../useAiPrefill';
import type { IUploadedFile } from '../../components/FileUpload/fileUploadTypes';
import { MAX_POLL_WAIT_MS, UNANSWERED_GRACE_MS } from '../../../../../widgets/shared/mcp/boundedPoll';

const UPLOAD: IUploadedFile = {
  id: 'file-1',
  name: 'brief.pdf',
  sizeBytes: 1,
  fileType: 'pdf',
  file: new File(['x'], 'brief.pdf'),
};
const HOST_WAIT_MS = MAX_POLL_WAIT_MS + UNANSWERED_GRACE_MS;

/** Answers after `ms`, and rejects when the hook aborts first, like fetch. */
function mount(ms: number, files: { uploaded?: IUploadedFile[]; host?: Array<{ hostFileId: string; name: string }> }) {
  const onApply = jest.fn();
  const fetch = jest.fn(
    (_url: string, init?: RequestInit) =>
      new Promise<Response>((resolve, reject) => {
        const answer = { ok: true, status: 200, json: async () => ({ name: 'AI name' }) } as unknown as Response;
        setTimeout(() => resolve(answer), ms);
        init?.signal?.addEventListener('abort', () => reject(new Error('aborted')));
      })
  );
  const hook = renderHook(() =>
    useAiPrefill({
      endpoint: '/pre-fill',
      uploadedFiles: files.uploaded ?? [],
      hostStagedFiles: files.host as never,
      authenticatedFetch: fetch,
      bffBaseUrl: 'https://bff.example.test',
      fieldExtractor: data => ({ textFields: { name: data.name as string }, lookupFields: {} }),
      lookupResolvers: {},
      onApply,
    })
  );
  return { hook, onApply };
}

describe('useAiPrefill — timeout', () => {
  beforeEach(() => {
    jest.useFakeTimers();
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => {
    jest.useRealTimers();
    jest.restoreAllMocks();
  });

  it('files the host holds: an answer at the end of the host wait is still applied', async () => {
    const { hook, onApply } = mount(HOST_WAIT_MS, { host: [{ hostFileId: 'f1', name: 'brief.pdf' }] });
    await act(async () => jest.advanceTimersByTimeAsync(HOST_WAIT_MS));
    expect(onApply).toHaveBeenCalledWith({ name: 'AI name' }, ['name']);
    expect(hook.result.current.status).toBe('success');
  });

  it('uploaded files: the run ends at 60 seconds', async () => {
    const { hook, onApply } = mount(HOST_WAIT_MS, { uploaded: [UPLOAD] });
    await act(async () => jest.advanceTimersByTimeAsync(60_000));
    expect(hook.result.current.status).toBe('error');
    expect(onApply).not.toHaveBeenCalled();
  });
});
