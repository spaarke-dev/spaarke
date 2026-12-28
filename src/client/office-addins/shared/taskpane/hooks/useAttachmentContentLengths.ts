import { useEffect, useMemo, useState } from 'react';
import type { AttachmentInfo } from '@shared/adapters/types';
import type { EmailContentReader } from '../services/emailContentCapture';
import {
  attachmentsToMeasure,
  decodedBase64Length,
  type SavedAttachmentFile,
} from '../services/savedEmailAttachments';

/**
 * useAttachmentContentLengths — task 157 fix round 1 (D-R3): the decoded content length of the email's attachments that
 * a server-listed saved file could match, so the "already saved" skip compares like with like.
 *
 * Outlook's `AttachmentDetails.size` is the Exchange attachment size (with property overhead), not the stored decoded
 * length (`sprk_filesize`), so the same file never compared equal. This reads the content with the read the save itself
 * uses (`EmailContentReader.getAttachmentContent`, i.e. `OutlookAdapter.getAttachmentContent`) ONLY for the attachments
 * {@link attachmentsToMeasure} names (a name match with sized entries), and returns their decoded byte lengths by id.
 * An attachment whose read fails, or whose content is not base64, gets no entry: the name rule decides it, as before.
 *
 * Component justification (CLAUDE.md §11): Existing — the content read exists for the save (`emailContentCapture`), the
 * size comparison in `classifySavedAttachments`. Extension — this feeds the existing comparison a measured length; the
 * classifier itself stays synchronous. Cost of doing nothing — every same-name, same-file attachment reads as a different
 * file and is saved again (a duplicate document).
 */
export function useAttachmentContentLengths(
  attachments: readonly AttachmentInfo[] | undefined,
  savedFiles: readonly SavedAttachmentFile[] | undefined,
  readAttachmentContent: EmailContentReader['getAttachmentContent'] | undefined
): ReadonlyMap<string, number> {
  const targets = useMemo(
    () => (readAttachmentContent ? attachmentsToMeasure(attachments ?? [], savedFiles) : []),
    [attachments, savedFiles, readAttachmentContent]
  );
  const targetKey = targets.map(attachment => attachment.id).join('\n');
  const [lengths, setLengths] = useState<ReadonlyMap<string, number>>(() => new Map());

  useEffect(() => {
    if (!readAttachmentContent || targets.length === 0) {
      setLengths(previous => (previous.size === 0 ? previous : new Map()));
      return undefined;
    }
    let cancelled = false;
    void (async () => {
      const measured = new Map<string, number>();
      for (const attachment of targets) {
        try {
          const { content, format } = await readAttachmentContent(attachment.id);
          if (format !== undefined && format !== 'base64') continue;
          const length = decodedBase64Length(content);
          if (length !== undefined) measured.set(attachment.id, length);
        } catch {
          // Not measured: the name rule decides this attachment.
        }
      }
      if (!cancelled) setLengths(measured);
    })();
    return () => {
      cancelled = true;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `targets` is keyed by its ids (a new array of the same ids reads nothing again)
  }, [targetKey, readAttachmentContent]);

  return lengths;
}
