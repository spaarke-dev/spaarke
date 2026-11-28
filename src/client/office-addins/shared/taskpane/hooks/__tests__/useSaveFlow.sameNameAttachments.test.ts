/**
 * Task 145: two DIFFERENT attachments of one name in one email (two `image001.png`).
 *
 * - An email save names the ticked attachments by identity (`email.selectedAttachments`: the id its `attachments` entry
 *   carries): ticking only the second sends only the second's id. `selectedAttachmentFileNames` is still sent as before.
 * - An ADD to a saved `.eml` carries no attachment bytes, so a ticked attachment whose name appears more than once is named
 *   by a content hash (SHA-256 of the bytes Outlook returns) — only for those: an attachment whose name appears once is
 *   never read, and one the user did not tick is never read. An attachment that cannot be read is reported and left out;
 *   the others still go.
 * - The add's idempotency key tells the first of two same-name attachments from the second.
 * - The attachments-only retry counter is per attachment id, not per name.
 */
import React from 'react';
import { createHash, webcrypto } from 'crypto';
import { renderHook, act } from '@testing-library/react';
import { useSaveFlow, selectAddAttachments, type SaveFlowContext } from '../useSaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../emailContentCaptureContext';
import {
  captureEmailContent,
  EmailCaptureError,
  type EmailContentCapture,
  type EmailContentReader,
} from '../../services/emailContentCapture';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('../../services/SseClient', () => ({
  createSseConnection: jest.fn(() => ({ close: jest.fn() })),
}));

const mockFetch = jest.fn();
global.fetch = mockFetch;

// jsdom has no Web Crypto digest: use Node's, so the hash in the request is the real SHA-256.
Object.defineProperty(global.crypto, 'subtle', { configurable: true, value: webcrypto.subtle });

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const MATTER_ID = '22222222-2222-2222-2222-222222222222';

const sha256Of = (text: string) => createHash('sha256').update(Buffer.from(text)).digest('hex');
const b64 = (text: string) => Buffer.from(text).toString('base64');

const att = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'image/png',
  size: 20_000,
  isInline: false,
  attachmentType: 'file',
});

/** Two different `image001.png` and one other file. */
const ATTACHMENTS = [att('att-1', 'image001.png'), att('att-2', 'image001.png'), att('att-3', 'Contract.pdf')];
const BYTES: Record<string, string> = {
  'att-1': 'first picture bytes',
  'att-2': 'second picture bytes',
  'att-3': 'contract',
};

function reader(unreadable: string[] = []): EmailContentReader & { getAttachmentContent: jest.Mock } {
  return {
    getBody: jest.fn().mockResolvedValue('<p>Hello</p>'),
    getAttachmentContent: jest.fn(async (id: string) => {
      if (unreadable.includes(id)) throw { code: 'CONTENT_RETRIEVAL_FAILED', message: 'no access' };
      return { content: b64(BYTES[id] ?? ''), format: 'base64' as const };
    }),
  };
}

/** The REAL capture over a fake reader, recording each call. */
function captureOver(r: EmailContentReader) {
  return jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
    captureEmailContent(r, atts, selected)
  );
}

const json = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  text: async () => JSON.stringify(body),
  json: async () => body,
});

const saveCalls = () => mockFetch.mock.calls.filter(([url]) => String(url).includes('/api/office/save'));
const sentBody = (index = 0) => JSON.parse(String((saveCalls()[index]![1] as RequestInit).body));
const sentKey = (index = 0) =>
  (saveCalls()[index]![1] as RequestInit & { headers: Record<string, string> }).headers['X-Idempotency-Key'];

function renderSaveFlow(capture: CaptureEmailContent | undefined) {
  const wrapper = ({ children }: { children: React.ReactNode }) =>
    React.createElement(EmailContentCaptureContext.Provider, { value: capture }, children);
  return renderHook(
    () =>
      useSaveFlow({
        getAccessToken: jest.fn().mockResolvedValue('t'),
        apiBaseUrl: 'https://bff',
        pollingIntervalMs: 60_000,
      }),
    { wrapper }
  );
}

const emailContext = (): SaveFlowContext => ({
  hostType: 'outlook',
  itemId: 'AAMk-item-145',
  internetMessageId: '<CAF0-145@mail.example.com>',
  itemName: 'Pictures',
  senderEmail: 'sender@example.com',
  attachments: ATTACHMENTS,
  saveTarget: { mode: 'create' },
});

const addContext = (ids: string[]): SaveFlowContext => ({
  ...emailContext(),
  saveTarget: {
    mode: 'addAttachments',
    savedDocumentId: EML_ID,
    record: { entityType: 'Matter', id: MATTER_ID, name: 'Gamma Merger' },
    attachmentFileNames: ids.map(id => ATTACHMENTS.find(a => a.id === id)!.name),
    attachmentIds: ids,
  },
});

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  mockFetch.mockResolvedValue(
    json(200, { success: true, duplicate: true, artifact: { type: 'Document', id: EML_ID } })
  );
});

describe('email save: ticking same-name attachments independently (task 145, D3)', () => {
  it('only the SECOND image001.png ticked: email.selectedAttachments names only the second id; the names list is as before', async () => {
    const hook = renderSaveFlow(captureOver(reader()));
    act(() => hook.result.current.setSelectedAttachmentIds(new Set(['att-2'])));

    await act(async () => {
      await hook.result.current.startSave(emailContext());
    });

    const email = sentBody().email;
    expect(email.selectedAttachments).toEqual([{ attachmentId: 'att-2', fileName: 'image001.png' }]);
    expect(email.selectedAttachmentFileNames).toEqual(['image001.png']);
    // Both pictures are in the request (the .eml is the complete email), each under its own id.
    expect(email.attachments.map((a: { attachmentId: string }) => a.attachmentId)).toEqual(['att-1', 'att-2', 'att-3']);
  });

  it('both ticked: both ids are named; none ticked: an empty selection (an empty list means none)', async () => {
    const both = renderSaveFlow(captureOver(reader()));
    act(() => both.result.current.setSelectedAttachmentIds(new Set(['att-1', 'att-2'])));
    await act(async () => {
      await both.result.current.startSave(emailContext());
    });
    expect(sentBody(0).email.selectedAttachments).toEqual([
      { attachmentId: 'att-1', fileName: 'image001.png' },
      { attachmentId: 'att-2', fileName: 'image001.png' },
    ]);

    const none = renderSaveFlow(captureOver(reader()));
    await act(async () => {
      await none.result.current.startSave(emailContext());
    });
    expect(sentBody(1).email.selectedAttachments).toEqual([]);
    expect(sentBody(1).email.selectedAttachmentFileNames).toEqual([]);
  });

  it('negative: with no reader the request names no attachments by identity (the names alone, as before)', async () => {
    const hook = renderSaveFlow(undefined);
    act(() => hook.result.current.setSelectedAttachmentIds(new Set(['att-3'])));
    await act(async () => {
      await hook.result.current.startSave(emailContext());
    });
    expect(sentBody().email).not.toHaveProperty('selectedAttachments');
    expect(sentBody().email.selectedAttachmentFileNames).toEqual(['Contract.pdf']);
  });
});

describe('add to a saved email: the content hash (task 145, D3)', () => {
  it('a ticked attachment whose name appears twice carries the SHA-256 of ITS bytes; a name that appears once is never read', async () => {
    const r = reader();
    const hook = renderSaveFlow(captureOver(r));

    await act(async () => {
      await hook.result.current.startSave(addContext(['att-2', 'att-3']));
    });

    const email = sentBody().email;
    expect(email.selectedAttachments).toEqual([
      { fileName: 'image001.png', contentSha256: sha256Of(BYTES['att-2']!) },
      { fileName: 'Contract.pdf' },
    ]);
    expect(email.selectedAttachments[0].contentSha256).toMatch(/^[0-9a-f]{64}$/);
    expect(email.selectedAttachmentFileNames).toEqual(['image001.png', 'Contract.pdf']);
    // Only the ticked, repeated one was read: not the first picture (not ticked) and not Contract.pdf (its name is unique).
    expect(r.getAttachmentContent.mock.calls.map(c => c[0])).toEqual(['att-2']);
    expect(email).not.toHaveProperty('attachments');
  });

  it('adding the first and then the second image001.png are different operations: different idempotency keys', async () => {
    const hook = renderSaveFlow(captureOver(reader()));
    await act(async () => {
      await hook.result.current.startSave(addContext(['att-1']));
    });
    await act(async () => {
      await hook.result.current.startSave(addContext(['att-2']));
    });
    expect(sentBody(0).email.selectedAttachments[0].contentSha256).toBe(sha256Of(BYTES['att-1']!));
    expect(sentBody(1).email.selectedAttachments[0].contentSha256).toBe(sha256Of(BYTES['att-2']!));
    expect(sentKey(0)).not.toBe(sentKey(1));
  });

  it('an add of a unique name has the same key as before task 145 would give: the same add twice is one key', async () => {
    const hook = renderSaveFlow(captureOver(reader()));
    await act(async () => {
      await hook.result.current.startSave(addContext(['att-3']));
    });
    await act(async () => {
      await hook.result.current.startSave(addContext(['att-3']));
    });
    expect(sentKey(0)).toBe(sentKey(1));
  });

  it('one that Outlook cannot read is reported and left out; the other still goes', async () => {
    const hook = renderSaveFlow(captureOver(reader(['att-1'])));

    await act(async () => {
      await hook.result.current.startSave(addContext(['att-1', 'att-3']));
    });

    expect(saveCalls()).toHaveLength(1);
    expect(sentBody().email.selectedAttachments).toEqual([{ fileName: 'Contract.pdf' }]);
    expect(sentBody().email.selectedAttachmentFileNames).toEqual(['Contract.pdf']);
    expect(hook.result.current.attachmentsOnlyOutcome).toEqual({
      saved: [],
      failed: [{ name: 'image001.png', message: expect.stringContaining('Outlook could not read "image001.png"') }],
      alongsideAdd: true,
    });
  });

  it('every one unreadable: nothing is sent and the save ends in an error that says so', async () => {
    const hook = renderSaveFlow(captureOver(reader(['att-1'])));

    await act(async () => {
      await hook.result.current.startSave(addContext(['att-1']));
    });

    expect(saveCalls()).toHaveLength(0);
    expect(hook.result.current.flowState).toBe('error');
    expect(hook.result.current.error?.message).toContain('Outlook could not read "image001.png"');
  });
});

describe('selectAddAttachments (task 145)', () => {
  it('does not read an attachment that is not ticked, nor one whose name appears once', async () => {
    const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>();
    const result = await selectAddAttachments(
      { attachmentFileNames: ['Contract.pdf'], attachmentIds: ['att-3'] },
      ATTACHMENTS,
      capture
    );
    expect(capture).not.toHaveBeenCalled();
    expect(result).toEqual({ selected: [{ fileName: 'Contract.pdf' }], keptNames: ['Contract.pdf'], unreadable: [] });
  });

  it('negative: without attachment ids it sends names only (as before) and reads nothing', async () => {
    const capture = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>();
    const result = await selectAddAttachments({ attachmentFileNames: ['image001.png'] }, ATTACHMENTS, capture);
    expect(capture).not.toHaveBeenCalled();
    expect(result.selected).toEqual([{ fileName: 'image001.png' }]);
  });

  it('a repeated name that cannot be hashed because there is no reader is reported, never guessed', async () => {
    const result = await selectAddAttachments(
      { attachmentFileNames: ['image001.png'], attachmentIds: ['att-2'] },
      ATTACHMENTS,
      undefined
    );
    expect(result.selected).toEqual([]);
    expect(result.unreadable).toHaveLength(1);
  });

  it('an error other than "attachment unreadable" is not swallowed', async () => {
    const capture: CaptureEmailContent = async () => {
      throw new EmailCaptureError("Couldn't read this email's text, so nothing was saved.", {
        kind: 'body-unreadable',
      });
    };
    await expect(
      selectAddAttachments({ attachmentFileNames: ['image001.png'], attachmentIds: ['att-2'] }, ATTACHMENTS, capture)
    ).rejects.toThrow("Couldn't read this email's text");
  });
});

describe('attachments-only save: the failure counter is per attachment (task 145, D6)', () => {
  const attachmentKeys = () => saveCalls().map((_c, i) => sentKey(i));

  it("one same-name attachment failing does not change the other's first-attempt key", async () => {
    // Run X: the first picture's save fails, the second's succeeds. Run Y: both succeed.
    const run = async (firstFails: boolean) => {
      mockFetch.mockReset();
      let call = 0;
      mockFetch.mockImplementation(async () => {
        call += 1;
        return call === 1 && firstFails ? json(500, { title: 'boom' }) : json(200, { success: true });
      });
      const hook = renderSaveFlow(captureOver(reader()));
      act(() => hook.result.current.setSelectedAttachmentIds(new Set(['att-1', 'att-2'])));
      await act(async () => {
        await hook.result.current.saveAttachmentsOnly(emailContext());
      });
      return attachmentKeys();
    };

    const failing = await run(true);
    const succeeding = await run(false);

    expect(failing).toHaveLength(2);
    expect(succeeding).toHaveLength(2);
    // The first attempt of the second picture is the same operation either way.
    expect(failing[1]).toBe(succeeding[1]);
  });

  it('a retry of the failed one is a new attempt (a new key), still per attachment', async () => {
    mockFetch.mockImplementation(async () => json(500, { title: 'boom' }));
    const hook = renderSaveFlow(captureOver(reader()));
    act(() => hook.result.current.setSelectedAttachmentIds(new Set(['att-1'])));
    await act(async () => {
      await hook.result.current.saveAttachmentsOnly(emailContext());
    });
    await act(async () => {
      await hook.result.current.saveAttachmentsOnly(emailContext());
    });
    expect(sentKey(0)).not.toBe(sentKey(1));
  });
});
