/**
 * Task 145: the capture names the ticked attachments by IDENTITY too (`selectedAttachments`: the id and file name each
 * `attachments` entry carries), so two attachments of one name are ticked independently — and the add's content hash is the
 * SHA-256 of the decoded bytes.
 */
import { createHash, webcrypto } from 'crypto';
import { captureEmailContent, sha256HexOfBase64, type EmailContentReader } from '../emailContentCapture';
import type { AttachmentInfo } from '@shared/adapters/types';

const att = (id: string, name: string): AttachmentInfo => ({
  id,
  name,
  contentType: 'image/png',
  size: 3,
  isInline: false,
  attachmentType: 'file',
});

const reader = (): EmailContentReader => ({
  getBody: jest.fn().mockResolvedValue('<p>Hi</p>'),
  getAttachmentContent: jest.fn(async (id: string) => ({
    content: id === 'a1' ? 'YWJj' : 'eHl6', // "abc" / "xyz"
    format: 'base64' as const,
  })),
});

describe('captureEmailContent — same-name attachments (task 145)', () => {
  it('only the SECOND of two same-name attachments ticked: the selection names its id, not the first', async () => {
    const result = await captureEmailContent(
      reader(),
      [att('a1', 'image001.png'), att('a2', 'image001.png')],
      new Set(['a2'])
    );
    expect(result.selectedAttachments).toEqual([{ attachmentId: 'a2', fileName: 'image001.png' }]);
    // Both travel in the .eml; the names list is as before (the name once).
    expect(result.attachments.map(a => a.attachmentId)).toEqual(['a1', 'a2']);
    expect(result.selectedAttachmentFileNames).toEqual(['image001.png']);
  });

  it('both ticked: two entries, one per attachment id; none ticked: an empty list; no attachments: undefined', async () => {
    const both = await captureEmailContent(
      reader(),
      [att('a1', 'image001.png'), att('a2', 'image001.png')],
      new Set(['a1', 'a2'])
    );
    expect(both.selectedAttachments).toEqual([
      { attachmentId: 'a1', fileName: 'image001.png' },
      { attachmentId: 'a2', fileName: 'image001.png' },
    ]);
    const none = await captureEmailContent(reader(), [att('a1', 'image001.png')], new Set());
    expect(none.selectedAttachments).toEqual([]);
    const empty = await captureEmailContent(reader(), [], new Set());
    expect(empty.selectedAttachments).toBeUndefined();
  });
});

describe('sha256HexOfBase64 (task 145)', () => {
  beforeAll(() => {
    Object.defineProperty(global.crypto, 'subtle', { configurable: true, value: webcrypto.subtle });
  });

  it('is the lower-case hex SHA-256 of the decoded bytes', async () => {
    expect(await sha256HexOfBase64('YWJj')).toBe(createHash('sha256').update(Buffer.from('abc')).digest('hex'));
    expect(await sha256HexOfBase64('YWJj')).toMatch(/^[0-9a-f]{64}$/);
  });
});
