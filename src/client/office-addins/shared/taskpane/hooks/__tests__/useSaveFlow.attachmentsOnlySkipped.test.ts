/**
 * Task 145 (follow-up): an attachments-only save reports an attachment it could not carry in its outcome. Its per-attachment
 * reads must not ask the provider (SaveView) to show the same attachment in its own "not saved" banner as well — it was shown
 * twice. The reads pass `reportSkipped: false`.
 */
import React from 'react';
import { webcrypto } from 'crypto';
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

const attachment = (id: string, name: string, attachmentType: 'file' | 'cloud'): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 20_000,
  isInline: false,
  attachmentType,
});

const reader: EmailContentReader = {
  getBody: jest.fn().mockResolvedValue('<p>Hi</p>'),
  getAttachmentContent: jest.fn(async () => ({ content: 'Zm9v', format: 'base64' as const })),
};

const context = (attachments: AttachmentInfo[]): SaveFlowContext => ({
  hostType: 'outlook',
  itemId: 'AAMk-item-145',
  internetMessageId: '<CAF0-145-only@mail.example.com>',
  itemName: 'Exhibits',
  senderEmail: 'sender@example.com',
  attachments,
});

const json = (status: number, body: unknown) => ({
  ok: status < 400,
  status,
  text: async () => JSON.stringify(body),
  json: async () => body,
});

function renderSaveFlow(capture: CaptureEmailContent) {
  const wrapper = ({ children }: { children: React.ReactNode }) =>
    React.createElement(EmailContentCaptureContext.Provider, { value: capture }, children);
  return renderHook(
    () => useSaveFlow({ getAccessToken: jest.fn().mockResolvedValue('t'), apiBaseUrl: 'https://bff' }),
    { wrapper }
  );
}

beforeEach(() => {
  jest.clearAllMocks();
  sessionStorage.clear();
  mockFetch.mockReset();
  mockFetch.mockResolvedValue(json(200, { success: true }));
});

describe('saveAttachmentsOnly — a skipped attachment is reported once (task 145 follow-up)', () => {
  it('every per-attachment read opts out of the provider banner, and the one it could not carry is in the outcome', async () => {
    const real = jest.fn<Promise<EmailContentCapture>, Parameters<CaptureEmailContent>>((atts, selected) =>
      captureEmailContent(reader, atts, selected)
    );
    const hook = renderSaveFlow(real);
    const attachments = [attachment('a-1', 'Exhibit.pdf', 'file'), attachment('c-1', 'Plan.docx', 'cloud')];
    act(() => hook.result.current.setSelectedAttachmentIds(new Set(['a-1', 'c-1'])));

    await act(async () => {
      await hook.result.current.saveAttachmentsOnly(context(attachments));
    });

    expect(real).toHaveBeenCalledTimes(2);
    for (const call of real.mock.calls) expect(call[2]).toEqual({ reportSkipped: false });
    const failed = hook.result.current.attachmentsOnlyOutcome?.failed ?? [];
    expect(failed.map(f => f.name)).toEqual(['Plan.docx']);
  });
});
