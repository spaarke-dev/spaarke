/** The Edit tab: choose the layer (person, or the matter layer when the page was opened on a matter) and edit it. */

import * as React from 'react';
import { Radio, RadioGroup, makeStyles, tokens } from '@fluentui/react-components';
import type { EditableKind, LayerBody, ProfileView } from '../services/profileApi';
import { LayerEditor } from './LayerEditor';

const useStyles = makeStyles({ root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM } });

export interface EditPanelProps {
  view: ProfileView;
  matterId: string | undefined;
  busy: boolean;
  onSave: (kind: EditableKind, body: LayerBody, baseVersion: number) => void;
  /** The layer being edited changed (the radio): the page clears a shown refusal, which was about the other layer. */
  onKindChange?: () => void;
}

export const EditPanel: React.FC<EditPanelProps> = ({ view, matterId, busy, onSave, onKindChange }) => {
  const s = useStyles();
  const [kind, setKind] = React.useState<EditableKind>('person');
  const info = view.editable.find(e => e.layer === kind);
  const layer = view.layers.find(l => l.layer === kind);
  // The server's flag decides; a layer with no answer is read-only.
  const editable = info?.editable ?? layer?.editable ?? false;

  return (
    <div className={s.root}>
      {matterId && (
        <RadioGroup layout="horizontal" value={kind} onChange={(_, d) => {
            setKind(d.value as EditableKind);
            onKindChange?.();
          }} aria-label="Layer to edit">
          <Radio value="person" label="My person layer" />
          <Radio value="matter" label="This matter's layer" />
        </RadioGroup>
      )}
      <LayerEditor
        key={kind}
        kind={kind}
        layer={layer}
        editable={editable}
        busy={busy}
        baseVersion={layer?.versionNumber ?? info?.activeVersionNumber ?? 0}
        onSave={onSave}
      />
    </div>
  );
};
