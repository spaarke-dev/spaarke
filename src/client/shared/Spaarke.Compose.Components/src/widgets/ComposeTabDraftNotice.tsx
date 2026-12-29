/**
 * ComposeTabDraftNotice — says that the tab has more unsaved text than the editor shows, and opens it.
 *
 * A tab that is opened with an uploaded file or another draft shows that; unsaved text the person wrote in the tab before stays
 * in the browser (`composeIdentity.ts`) and is one click away here. Changing over keeps what is in the editor as well.
 */

import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarActions,
  MessageBarBody,
  MessageBarTitle,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { BROWSED_FILE_SEED, isTextOfFile, type ComposeTabDraft } from './composeIdentity';

const useStyles = makeStyles({
  draft: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalXXS,
  },
});

export interface ComposeTabDraftNoticeProps {
  /** Unsaved texts of the tab that are not in the editor. */
  drafts: ComposeTabDraft[];
  /** The text in the editor, when the tab was opened with something else or the text came from a file. */
  openedDraft: ComposeTabDraft | null;
  /** The tab has something else of its own to go back to. */
  canGoBack: boolean;
  /** {@link openedDraft} was saved as a document. */
  isOpenedDraftSaved: boolean;
  /** Why the text that was asked for is not shown. */
  problem: string | null;
  isDisabled: boolean;
  onOpen: (draft: ComposeTabDraft) => void;
  onGoBack: () => void;
}

/** What is in the editor could not be kept in the browser, so it stays there. */
export const DRAFT_NOT_KEPT_MESSAGE = 'What is open here cannot be kept in this browser. Save it as a document first.';

function openedText(draft: ComposeTabDraft, isSaved: boolean): string {
  if (isSaved) return 'It is saved as a document.';
  return ['Save it as a document to keep it.', formattingOf(draft)].filter(Boolean).join(' ');
}

function formattingOf({ seed }: ComposeTabDraft): string | null {
  if (!isTextOfFile(seed)) return null;
  const sentence = "It does not keep the file's original formatting.";
  return seed === BROWSED_FILE_SEED ? `${sentence} You can open the file again in a new Compose tab.` : sentence;
}

function detailsOf(draft: ComposeTabDraft): string {
  const changedAt = new Date(draft.savedAt);
  const details = [
    draft.fileName,
    Number.isNaN(changedAt.getTime()) ? null : `last changed ${changedAt.toLocaleString()}`,
  ].filter(Boolean);
  return [details.join(', '), formattingOf(draft)].filter(Boolean).join('. ');
}

export function ComposeTabDraftNotice({
  drafts,
  openedDraft,
  canGoBack,
  isOpenedDraftSaved,
  problem,
  isDisabled,
  onOpen,
  onGoBack,
}: ComposeTabDraftNoticeProps): React.JSX.Element | null {
  const styles = useStyles();
  const id = React.useId();
  const isAboutText = openedDraft !== null || drafts.length > 0;
  if (!isAboutText && !problem) return null;
  return (
    <MessageBar
      intent={problem ? 'warning' : 'info'}
      layout="multiline"
      data-testid="compose-tab-draft-notice"
      aria-live="polite"
    >
      <MessageBarBody>
        {isAboutText ? (
          <MessageBarTitle>
            {openedDraft ? 'This is earlier text of this tab' : 'This tab has earlier unsaved text'}
          </MessageBarTitle>
        ) : null}
        {problem ? problem : openedDraft ? openedText(openedDraft, isOpenedDraftSaved) : null}
        {openedDraft && drafts.length > 0 ? ' The tab has more unsaved text:' : null}
        {drafts.map(draft => (
          <div key={draft.logicalId} className={styles.draft}>
            <span id={`${id}-${draft.logicalId}`}>{detailsOf(draft)}</span>
            <Button
              size="small"
              disabled={isDisabled}
              aria-describedby={`${id}-${draft.logicalId}`}
              onClick={() => onOpen(draft)}
            >
              Open it
            </Button>
          </div>
        ))}
      </MessageBarBody>
      {canGoBack ? (
        <MessageBarActions>
          <Button size="small" disabled={isDisabled} onClick={onGoBack}>
            Go back
          </Button>
        </MessageBarActions>
      ) : null}
    </MessageBar>
  );
}
