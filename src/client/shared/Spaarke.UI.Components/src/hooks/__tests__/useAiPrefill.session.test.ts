/**
 * useAiPrefill with a wizard session (#4272): what the real-wizard tests
 * (`CreateRecordWizard.prefillRemount.test.tsx`) cannot reach — a run abandoned by unmounting while it is in flight,
 * an edit made while the request is pending, a file that arrives after mount or mid-run, and a 200 answer with no values.
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the session contract of the shared hook.
 */
import { act, renderHook, waitFor } from '@testing-library/react';

import { useAiPrefill, createAiPrefillSession, type IAiPrefillSession } from '../useAiPrefill';
import type { IUploadedFile } from '../../components/FileUpload/fileUploadTypes';

const FILE: IUploadedFile = {
  id: 'file-1',
  name: 'brief.pdf',
  sizeBytes: 1,
  fileType: 'pdf',
  file: new File(['x'], 'brief.pdf'),
};

const answer = {
  ok: true,
  status: 200,
  json: async () => ({ name: 'AI name', summary: 'AI summary' }),
} as unknown as Response;

const never = () => new Promise<Response>(() => undefined);

function mount(session: IAiPrefillSession, fetch: jest.Mock, onApply: jest.Mock, files: IUploadedFile[] = [FILE]) {
  return renderHook(
    (props: { files: IUploadedFile[] }) =>
      useAiPrefill({
        endpoint: '/pre-fill',
        uploadedFiles: props.files,
        authenticatedFetch: fetch,
        bffBaseUrl: 'https://bff.example.test',
        fieldExtractor: data => ({
          textFields: { name: data.name as string, summary: data.summary as string },
          lookupFields: {},
        }),
        lookupResolvers: {},
        onApply,
        session,
      }),
    { initialProps: { files } }
  );
}

describe('useAiPrefill — wizard session', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('a run abandoned by unmounting runs again on the next mount, and then not again', async () => {
    const session = createAiPrefillSession();
    const fetch = jest.fn().mockImplementationOnce(never).mockResolvedValue(answer);
    const onApply = jest.fn();

    mount(session, fetch, onApply).unmount();
    const second = mount(session, fetch, onApply);
    await waitFor(() => expect(second.result.current.status).toBe('success'));
    second.unmount();
    mount(session, fetch, onApply);

    expect(fetch).toHaveBeenCalledTimes(2);
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('a field edited while the request is pending is not applied', async () => {
    const session = createAiPrefillSession();
    let respond: (r: Response) => void = () => undefined;
    const fetch = jest.fn(() => new Promise<Response>(resolve => (respond = resolve)));
    const onApply = jest.fn();
    const hook = mount(session, fetch, onApply);

    session.editedFields.add('name');
    await act(async () => respond(answer));

    await waitFor(() => expect(hook.result.current.status).toBe('success'));
    expect(onApply).toHaveBeenCalledWith({ summary: 'AI summary' }, ['summary']);
    expect(hook.result.current.prefilledFields).toEqual(['summary']);
  });

  it('a 200 answer with no values (how the BFF reports an AI failure) runs again on the next mount', async () => {
    const session = createAiPrefillSession();
    const empty = { ok: true, status: 200, json: async () => ({ name: null, summary: null }) } as unknown as Response;
    const fetch = jest.fn().mockResolvedValueOnce(empty).mockResolvedValue(answer);
    const onApply = jest.fn();

    const first = mount(session, fetch, onApply);
    await waitFor(() => expect(first.result.current.status).toBe('success'));
    first.unmount();
    const second = mount(session, fetch, onApply);

    await waitFor(() => expect(second.result.current.prefilledFields).toEqual(['name', 'summary']));
    expect(fetch).toHaveBeenCalledTimes(2);
  });

  it('a file that arrives while a run is in flight starts the run over with both files', async () => {
    const fetch = jest.fn().mockImplementationOnce(never).mockResolvedValue(answer);
    const onApply = jest.fn();
    const hook = mount(createAiPrefillSession(), fetch, onApply);

    hook.rerender({ files: [FILE, { ...FILE, id: 'file-2', name: 'late.pdf' }] });

    await waitFor(() => expect(hook.result.current.status).toBe('success'));
    expect(fetch).toHaveBeenCalledTimes(2);
    expect((fetch.mock.calls[1][1].body as FormData).getAll('files')).toHaveLength(2);
    expect(onApply).toHaveBeenCalledTimes(1);
  });

  it('a file that arrives after mount still runs the pre-fill', async () => {
    const fetch = jest.fn().mockResolvedValue(answer);
    const onApply = jest.fn();
    const hook = mount(createAiPrefillSession(), fetch, onApply, []);
    expect(fetch).not.toHaveBeenCalled();

    hook.rerender({ files: [FILE] });

    await waitFor(() => expect(onApply).toHaveBeenCalledTimes(1));
  });
});
