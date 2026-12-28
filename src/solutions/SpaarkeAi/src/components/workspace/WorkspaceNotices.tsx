/**
 * WorkspaceNotices — what the person has to know about the open tabs as a whole, above the tab strip.
 *
 *   - The tabs are not saved, because one draft or all tabs together are too large, or there are too many. Nothing in the editor
 *     changes.
 *   - A tab was not opened, because every open tab has unsaved work.
 *   - The saved tabs of this chat could not be loaded just now.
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
};

export interface WorkspaceNoticesProps {
  saveProblem: TabSaveProblem | null;
  isTabLoadFailed: boolean;
  isTabRefused: boolean;
  onTabRefusedRead: () => void;
  onLoadTabsAgain: () => void;
}

export function WorkspaceNotices({
  saveProblem,
  isTabLoadFailed,
  isTabRefused,
  onTabRefusedRead,
  onLoadTabsAgain,
}: WorkspaceNoticesProps): React.JSX.Element | null {
  if (!saveProblem && !isTabLoadFailed && !isTabRefused) return null;
  return (
    <div data-testid="workspace-notices">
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
