/**
 * WorkspaceNotices — what the person has to know about the open tabs as a whole, above the tab strip.
 *
 *   - The tabs are not saved: one draft or all tabs together are too large, there are too many, the sign-in has ended, or the
 *     server refused them for another reason. Nothing in the editor changes.
 *   - A tab was not opened, because every open tab has unsaved work.
 *   - The saved tabs of this chat could not be loaded just now.
 *   - The conversation was deleted, and whether the text of its unsaved drafts is kept in this browser.
 *
 * A message about one tab's content belongs in that tab (`ContentStateMessage`).
 */

import * as React from 'react';
import { Dismiss16Regular } from '@fluentui/react-icons';
import { Button, MessageBar, MessageBarActions, MessageBarBody, MessageBarTitle } from '@fluentui/react-components';
import type { TabSaveProblem } from './sessionTabSaver';

const SAVE_PROBLEMS: Readonly<Record<TabSaveProblem, { title: string; text: string }>> = {
  'draft-too-large': {
    title: 'Your open tabs are not saved',
    text: 'An unsaved draft is too large to keep with them. It is still in the editor. Save it as a document to keep it.',
  },
  'tabs-too-large': {
    title: 'Your open tabs are not saved',
    text: 'Together they are too large to keep. Everything is still open here. Save drafts as documents, or close tabs you do not need.',
  },
  'too-many-tabs': {
    title: 'Your open tabs are not saved',
    text: 'There are too many of them. Everything is still open here. Save drafts as documents, and close tabs you do not need.',
  },
  'sign-in': {
    title: 'Your open tabs are not saved',
    text: 'Your sign-in has expired. Refresh the page and sign in again.',
  },
  refused: {
    title: 'Your open tabs are not saved',
    text: 'They could not be saved as they are. Everything is still open here. Save drafts as documents to keep them.',
  },
};

/** What became of the unsaved drafts of a deleted conversation: their text is in this browser, or could not be written there. */
export type DeletedChatDrafts = 'kept' | 'not-kept';

const DELETED_CHAT_TEXT: Readonly<Record<DeletedChatDrafts, string>> = {
  kept: 'The text of your unsaved drafts is kept in this browser. Save a draft as a document to keep it for good.',
  'not-kept': 'The text of your unsaved drafts could not be kept in this browser. Save the drafts that are open here as documents.',
};

export interface WorkspaceNoticesProps {
  deletedChatDrafts: DeletedChatDrafts | null;
  onDeletedChatRead: () => void;
  saveProblem: TabSaveProblem | null;
  isTabLoadFailed: boolean;
  isTabRefused: boolean;
  onTabRefusedRead: () => void;
  onLoadTabsAgain: () => void;
}

export function WorkspaceNotices({
  deletedChatDrafts,
  onDeletedChatRead,
  saveProblem,
  isTabLoadFailed,
  isTabRefused,
  onTabRefusedRead,
  onLoadTabsAgain,
}: WorkspaceNoticesProps): React.JSX.Element | null {
  if (!deletedChatDrafts && !saveProblem && !isTabLoadFailed && !isTabRefused) return null;
  return (
    <div data-testid="workspace-notices">
      {deletedChatDrafts ? (
        <MessageBar intent={deletedChatDrafts === 'kept' ? 'info' : 'warning'} layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>The conversation was deleted</MessageBarTitle>
            {DELETED_CHAT_TEXT[deletedChatDrafts]}
          </MessageBarBody>
          <MessageBarActions
            containerAction={
              <Button appearance="transparent" aria-label="Dismiss" icon={<Dismiss16Regular />} onClick={onDeletedChatRead} />
            }
          />
        </MessageBar>
      ) : null}
      {saveProblem ? (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>{SAVE_PROBLEMS[saveProblem].title}</MessageBarTitle>
            {SAVE_PROBLEMS[saveProblem].text}
          </MessageBarBody>
        </MessageBar>
      ) : null}
      {isTabRefused ? (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>The new tab was not opened</MessageBarTitle>
            All your open tabs have unsaved work. Save or close one of them, then open it again.
          </MessageBarBody>
          <MessageBarActions
            containerAction={
              <Button appearance="transparent" aria-label="Dismiss" icon={<Dismiss16Regular />} onClick={onTabRefusedRead} />
            }
          />
        </MessageBar>
      ) : null}
      {isTabLoadFailed ? (
        <MessageBar intent="warning" layout="multiline">
          <MessageBarBody>
            <MessageBarTitle>The saved tabs of this chat could not be loaded just now</MessageBarTitle>
            Tabs you open meanwhile are saved once they are loaded.
          </MessageBarBody>
          <MessageBarActions>
            <Button size="small" onClick={onLoadTabsAgain}>
              Try again
            </Button>
          </MessageBarActions>
        </MessageBar>
      ) : null}
    </div>
  );
}
