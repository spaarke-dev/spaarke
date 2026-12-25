/**
 * AttachmentDraftSection.tsx - the attach menu and file list of a `useAttachmentDraft` composer.
 *
 * Renders nothing when the host wired no attach handler, and only the menu options it did wire. A refused file and a
 * failed upload show as one role="alert" under the list.
 */
import * as React from 'react';
import { Button, Menu, MenuItem, MenuList, MenuPopover, MenuTrigger } from '@fluentui/react-components';
import { Attach20Regular } from '@fluentui/react-icons';
import { AttachmentList } from './AttachmentList';
import type { IAttachmentDraft } from '../useAttachmentDraft';

export interface IAttachmentDraftSectionProps {
  draft: IAttachmentDraft;
  /** No file can be added or removed (a send is running, or the composer is read-only). */
  disabled: boolean;
}

export const AttachmentDraftSection: React.FC<IAttachmentDraftSectionProps> = ({ draft, disabled }) => {
  const { canAttachLocal, canAttachDocument, pipeline } = draft;
  if (!canAttachLocal && !canAttachDocument) return null;
  return (
    <>
      {canAttachLocal && (
        <input
          ref={pipeline.fileInputRef}
          type="file"
          multiple
          hidden
          onChange={pipeline.handleFilesPicked}
          aria-label="Choose files from your computer"
        />
      )}
      <AttachmentList
        items={draft.items}
        onRemove={pipeline.removeAttachment}
        onToggleSelected={() => undefined}
        resolvingIds={pipeline.resolvingIds}
        notAttachedIds={draft.notAttachedIds}
        hideIncludeToggles
        defaultExpanded
        readOnly={disabled}
        errorMessage={[pipeline.uploadError, ...pipeline.pickErrors].filter(Boolean).join(' ') || undefined}
        headerAction={
          <Menu positioning="above-start">
            <MenuTrigger disableButtonEnhancement>
              <Button
                ref={draft.attachButtonRef}
                appearance="subtle"
                size="small"
                icon={<Attach20Regular />}
                disabled={disabled}
              >
                Attach
              </Button>
            </MenuTrigger>
            <MenuPopover>
              <MenuList>
                {canAttachLocal && <MenuItem onClick={pipeline.openFilePicker}>From this computer</MenuItem>}
                {canAttachDocument && <MenuItem onClick={draft.pickDocument}>Spaarke document</MenuItem>}
              </MenuList>
            </MenuPopover>
          </Menu>
        }
      />
    </>
  );
};

AttachmentDraftSection.displayName = 'AttachmentDraftSection';
