/**
 * Task 157 fix round 1 (D-R3): `useAttachmentContentLengths` reads the content of exactly the attachments a sized saved
 * file could match (with the save's own content read) and returns their decoded byte lengths; a failed read, or content
 * that is not base64, leaves that attachment unmeasured (the name rule decides it).
 */
import { renderHook, waitFor } from '@testing-library/react';
import { useAttachmentContentLengths } from '../useAttachmentContentLengths';
import type { AttachmentInfo } from '@shared/adapters/types';

const file = (id: string, name: string, extra: Partial<AttachmentInfo> = {}): AttachmentInfo => ({
  id,
  name,
  contentType: 'application/pdf',
  size: 999_999,
  isInline: false,
  ...extra,
});

const FILES = [
  { name: 'A.pdf', size: 3 },
  { name: 'B.pdf', size: 3 },
  { name: 'Note', size: 3 },
];

describe('useAttachmentContentLengths', () => {
  it('reads only name-matched attachments and returns their decoded lengths', async () => {
    const read = jest.fn(async (id: string) =>
      id === 'a' ? { content: 'QUJD', format: 'base64' as const } : { content: 'QQ==' }
    );
    const attachments = [file('a', 'A.pdf'), file('b', 'B.pdf'), file('x', 'Unlisted.pdf')];
    const { result } = renderHook(() => useAttachmentContentLengths(attachments, FILES, read));

    await waitFor(() => expect(result.current.size).toBe(2));
    expect(result.current.get('a')).toBe(3);
    expect(result.current.get('b')).toBe(1);
    expect(read.mock.calls.map(([id]) => id).sort()).toEqual(['a', 'b']);
  });

  it('a read that fails, or content that is not base64, is not measured', async () => {
    const read = jest.fn(async (id: string) => {
      if (id === 'a') throw new Error('CONTENT_RETRIEVAL_FAILED');
      if (id === 'b') return { content: 'From: x', format: 'eml' as const };
      return { content: 'QUJD' };
    });
    const attachments = [file('a', 'A.pdf'), file('b', 'B.pdf'), file('c', 'B.pdf')];
    const { result } = renderHook(() => useAttachmentContentLengths(attachments, FILES, read));

    await waitFor(() => expect(result.current.size).toBe(1));
    expect(result.current.get('c')).toBe(3);
    expect(result.current.has('a')).toBe(false);
    expect(result.current.has('b')).toBe(false);
  });

  it('must not fire: no reader, no saved files, or no name match → nothing is read', async () => {
    const read = jest.fn(async () => ({ content: 'QUJD' }));
    renderHook(() => useAttachmentContentLengths([file('a', 'A.pdf')], FILES, undefined));
    renderHook(() => useAttachmentContentLengths([file('a', 'A.pdf')], undefined, read));
    renderHook(() => useAttachmentContentLengths([file('x', 'Unlisted.pdf')], FILES, read));
    renderHook(() => useAttachmentContentLengths([file('i', 'Note', { attachmentType: 'item' })], FILES, read));
    await new Promise(resolve => setTimeout(resolve, 0));
    expect(read).not.toHaveBeenCalled();
  });
});
