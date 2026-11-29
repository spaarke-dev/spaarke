/**
 * Task 145 (follow-ups): the add to a saved `.eml` and an attached Outlook item, and where a skipped attachment is reported.
 *
 * - Two attached items named "Meeting" are one name in the stored email (`Meeting.eml`): a ticked one is hashed, and
 *   `selectedAttachmentFileNames` and `selectedAttachments.fileName` agree on the stored name the capture returned.
 * - The hashing read does not ask the provider to show its own "not saved" banner (`reportSkipped: false`): the one it
 *   cannot read is reported once, in the outcome banner.
 */
import React from 'react';
import { createHash, webcrypto } from 'crypto';
import { renderHook, act } from '@testing-library/react';
import { useSaveFlow, type SaveFlowContext } from '../useSaveFlow';
import { EmailContentCaptureContext, type CaptureEmailContent } from '../emailContentCaptureContext';
import {
  captureEmailContent,
  type EmailContentCapture,
  type EmailContentReader,
} from '../../services/emailContentCapture';
import type { AttachmentInfo } from '@shared/adapters/types';

jest.mock('../../services/SseClient', () => ({
  createSseConnection: jest.fn(() => ({ close: jest.fn() })),
}));

const mockFetch = jest.fn();
global.fetch = mockFetch;
Object.defineProperty(global.crypto, 'subtle', { configurable: true, value: webcrypto.subtle });

const EML_ID = '6fb8c3fa-13c3-f111-a05c-0022482913fc';
const MATTER_ID = '22222222-2222-2222-2222-222222222222';

const item = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/octet-stream',
  size: 20_000,
  isInline: false,
  attachmentType: 'item',
});
const cloud = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/octet-stream',
  size: 20_000,
  isInline: false,
  attachmentType: 'cloud',
});

const MESSAGE_TEXT: Record<string, string> = { 'i-1': 'Subject: first meeting', 'i-2': 'Subject: second meeting' };
const reader: EmailContentReader = {
  getBody: jest.fn().mockResolvedValue('<p>Hi</p>'),
  getAttachmentContent: jest.fn(async (id: string) => ({ content: MESSAGE_TEXT[id] ?? '', format: 'eml' as const })),
};

const json = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  text: async () => JSON.stringify(body),
  json: async () => body,
});
const saveCalls = () => mockFetch.mock.calls.filter(([url]) => String(url).includes('/api/office/save'));
const sentBody = (index = 0) => JSON.parse(String((saveCalls()[index]![1] as RequestInit).body));

function renderSaveFlow(capture: CaptureEmailContent) {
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

const addContext = (attachments: AttachmentInfo[], names: string[], ids: string[]): SaveFlowContext => ({
  hostType: 'outlook',
  itemId: 'AAMk-item-145',
  internetMessageId: '<CAF0-145-items@mail.example.com>',
  itemName: 'Meetings',
  senderEmail: 'sender@example.com',
  attachments,
  saveTarget: {
    mode: 'addAttachments',
    savedDocumentId: EML_ID,
    record: { entityType: 'Matter', id: MATTER_ID, name: 'Gamma Merger' },
    attachmentFileNames: names,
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

describe('add: two attached items of one name (task 145 follow-up)', () => {
  it('the ticked one is hashed under its stored name, the same in both lists', async () => {
    const real = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
      captureEmailContent(reader, atts, selected)
    );
    const hook = renderSaveFlow(real);
    const attachments = [item('i-1', 'Meeting'), item('i-2', 'Meeting')];

    await act(async () => {
      // The pane sends the stored name of an item with nothing saved under it: {name}.eml.
      await hook.result.current.startSave(addContext(attachments, ['Meeting.eml'], ['i-2']));
    });

    const email = sentBody().email;
    expect(email.selectedAttachments).toEqual([
      {
        fileName: 'Meeting.eml',
        contentSha256: createHash('sha256').update(Buffer.from(MESSAGE_TEXT['i-2']!)).digest('hex'),
      },
    ]);
    expect(email.selectedAttachmentFileNames).toEqual(['Meeting.eml']);
  });

  it('the hashing read asks the provider NOT to show its own skipped banner', async () => {
    const real = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
      captureEmailContent(reader, atts, selected)
    );
    const hook = renderSaveFlow(real);

    await act(async () => {
      await hook.result.current.startSave(
        addContext([item('i-1', 'Meeting'), item('i-2', 'Meeting')], ['Meeting.eml'], ['i-2'])
      );
    });

    // Call 0 is the body-only read; call 1 is the hashing read of the ticked item.
    expect(real.mock.calls[0]).toHaveLength(2);
    expect(real.mock.calls[1]![2]).toEqual({ reportSkipped: false });
  });

  it('one that cannot be carried (a cloud link) is reported once, in the outcome — and the add still names only the others', async () => {
    const real = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
      captureEmailContent(reader, atts, selected)
    );
    const hook = renderSaveFlow(real);
    const attachments = [cloud('c-1', 'Plan.docx'), cloud('c-2', 'Plan.docx'), item('i-1', 'Solo')];

    await act(async () => {
      await hook.result.current.startSave(addContext(attachments, ['Plan.docx', 'Solo.eml'], ['c-1', 'i-1']));
    });

    expect(sentBody().email.selectedAttachments).toEqual([{ fileName: 'Solo.eml' }]);
    expect(hook.result.current.attachmentsOnlyOutcome?.failed).toHaveLength(1);
    expect(hook.result.current.attachmentsOnlyOutcome?.failed[0]?.message).toContain('Plan.docx');
    // Every hashing read opted out of the provider's banner, so the cloud link is shown only by the outcome.
    const hashingReads = real.mock.calls.filter(call => (call[0] as unknown[]).length === 1);
    expect(hashingReads.length).toBeGreaterThan(0);
    for (const call of hashingReads) expect(call[2]).toEqual({ reportSkipped: false });
  });
});
