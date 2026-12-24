/**
 * Edits one layer the caller owns (person, or a matter's layer with Write). The editor builds a layer body from what the user typed and
 * sends it with the version it was made on (`baseVersion`); it checks nothing about the content. Schema, ratchet and conflict decisions are the
 * server's, and its refusal is shown by the page. A layer the caller cannot edit renders no controls at all.
 */

import * as React from 'react';
import { Button, Checkbox, Field, Input, Select, Switch, Text, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import { AddRegular, DeleteRegular } from '@fluentui/react-icons';
import type { EditableKind, LayerBody, LayerView } from '../services/profileApi';
import { GATE_TIERS, MODEL_TIERS, SIDES, label, sideLabel } from '../services/profileModel';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  row: {
    display: 'grid',
    gridTemplateColumns: 'minmax(140px, 1fr) minmax(120px, 160px) minmax(200px, 3fr) auto',
    gap: tokens.spacingHorizontalS,
    alignItems: 'start',
  },
  settings: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  inline: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalM },
  actions: { display: 'flex', gap: tokens.spacingHorizontalS, alignItems: 'center' },
  hint: { color: tokens.colorNeutralForeground3 },
});

interface DraftPosition {
  id: number;
  topicId: string;
  onBehalfOf: string;
  text: string;
}

interface Draft {
  positions: DraftPosition[];
  gateFloor: string;
  defaultModelTier: string;
  narrowTiers: boolean;
  tiers: string[];
  narrowTools: boolean;
  toolsText: string;
}

let nextId = 1;

function toDraft(body: LayerBody | undefined): Draft {
  return {
    positions: (body?.positions ?? []).map(p => ({ id: nextId++, topicId: p.topicId, onBehalfOf: p.onBehalfOf, text: p.text })),
    gateFloor: body?.gateFloor ?? '',
    defaultModelTier: body?.defaultModelTier ?? '',
    narrowTiers: body?.allowedModelTiers !== undefined,
    tiers: body?.allowedModelTiers ?? [],
    narrowTools: body?.allowedTools !== undefined,
    toolsText: (body?.allowedTools ?? []).join('\n'),
  };
}

/** The body the draft stands for. A setting the user left "not stated" is omitted, so it is inherited from above. */
export function toBody(kind: EditableKind, draft: Draft): LayerBody {
  const body: LayerBody = {
    layer: kind,
    positions: draft.positions.map(p => ({ topicId: p.topicId.trim(), onBehalfOf: p.onBehalfOf, text: p.text, locked: false, source: kind })),
  };
  if (draft.gateFloor) body.gateFloor = draft.gateFloor;
  if (draft.defaultModelTier) body.defaultModelTier = draft.defaultModelTier;
  if (draft.narrowTiers) body.allowedModelTiers = MODEL_TIERS.filter(t => draft.tiers.includes(t));
  if (draft.narrowTools) {
    body.allowedTools = draft.toolsText
      .split(/\r?\n/)
      .map(t => t.trim())
      .filter(t => t.length > 0);
  }
  return body;
}

export interface LayerEditorProps {
  kind: EditableKind;
  /** The layer in force, or undefined when it has never been written. */
  layer: LayerView | undefined;
  /** True when the caller may write this layer (the server's flag). */
  editable: boolean;
  busy: boolean;
  /** The version number the edit starts from: the version in force, or 0 when the layer has none yet. */
  baseVersion: number;
  onSave: (kind: EditableKind, body: LayerBody, baseVersion: number) => void;
}

export const LayerEditor: React.FC<LayerEditorProps> = ({ kind, layer, editable, busy, baseVersion, onSave }) => {
  const s = useStyles();
  // The draft starts over only when the layer's version changes: a refresh that returns the same version keeps what the user typed.
  const version = layer?.versionNumber ?? 0;
  // eslint-disable-next-line react-hooks/exhaustive-deps -- keyed on the version number on purpose (see above)
  const initial = React.useMemo(() => toDraft(layer?.body), [version]);
  const [draft, setDraft] = React.useState<Draft>(initial);
  React.useEffect(() => setDraft(initial), [initial]);

  const dirty = JSON.stringify(toBody(kind, draft)) !== JSON.stringify(toBody(kind, initial));

  if (!editable) {
    return (
      <section className={s.root} aria-label={`${label(kind)} layer`}>
        <Text as="h2" size={500} weight="semibold">
          {label(kind)} layer
        </Text>
        <Text data-testid="read-only-note">
          You can read this layer but not change it. Changing a matter layer needs Write access to the matter.
        </Text>
      </section>
    );
  }

  const set = (patch: Partial<Draft>) => setDraft(d => ({ ...d, ...patch }));
  const setPosition = (id: number, patch: Partial<DraftPosition>) =>
    setDraft(d => ({ ...d, positions: d.positions.map(p => (p.id === id ? { ...p, ...patch } : p)) }));

  return (
    <section className={s.root} aria-labelledby={`edit-${kind}-heading`}>
      <Text as="h2" size={500} weight="semibold" id={`edit-${kind}-heading`}>
        Edit the {label(kind).toLowerCase()} layer
      </Text>
      <Text className={s.hint}>
        {layer ? `Editing from version ${layer.versionNumber}. Saving writes a new version.` : 'This layer has no version yet. Saving writes the first one.'}{' '}
        The server checks every change against the firm layer.
      </Text>

      <div className={s.settings}>
        <Text as="h3" size={400} weight="semibold">
          Positions
        </Text>
        {draft.positions.length === 0 && <Text>No positions yet.</Text>}
        {draft.positions.map((p, i) => (
          <div className={s.row} key={p.id} role="group" aria-label={`Position ${i + 1}`}>
            <Field label="Topic id">
              <Input value={p.topicId} onChange={(_, d) => setPosition(p.id, { topicId: d.value })} aria-label={`Topic id, position ${i + 1}`} />
            </Field>
            <Field label="Side">
              <Select value={p.onBehalfOf} onChange={(_, d) => setPosition(p.id, { onBehalfOf: d.value })} aria-label={`Side, position ${i + 1}`}>
                {SIDES.map(side => (
                  <option key={side} value={side}>
                    {sideLabel(side)}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label="Position">
              <Textarea
                value={p.text}
                resize="vertical"
                onChange={(_, d) => setPosition(p.id, { text: d.value })}
                aria-label={`Position text, position ${i + 1}`}
              />
            </Field>
            <Button
              appearance="subtle"
              icon={<DeleteRegular />}
              aria-label={`Remove position ${i + 1}`}
              onClick={() => set({ positions: draft.positions.filter(x => x.id !== p.id) })}
            />
          </div>
        ))}
        <div>
          <Button
            icon={<AddRegular />}
            onClick={() => set({ positions: [...draft.positions, { id: nextId++, topicId: '', onBehalfOf: SIDES[0], text: '' }] })}
          >
            Add position
          </Button>
        </div>
      </div>

      <div className={s.settings}>
        <Text as="h3" size={400} weight="semibold">
          Settings
        </Text>
        <Text className={s.hint}>A setting left as not stated is taken from the layer above. A layer can only raise the gate floor and only narrow the tool and model lists.</Text>
        <Field label="Gate floor">
          <Select value={draft.gateFloor} onChange={(_, d) => set({ gateFloor: d.value })}>
            <option value="">Not stated</option>
            {GATE_TIERS.map(t => (
              <option key={t} value={t}>
                {t}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Default model tier">
          <Select value={draft.defaultModelTier} onChange={(_, d) => set({ defaultModelTier: d.value })}>
            <option value="">Not stated</option>
            {MODEL_TIERS.map(t => (
              <option key={t} value={t}>
                {t}
              </option>
            ))}
          </Select>
        </Field>
        <Switch
          label="Narrow the allowed model tiers"
          checked={draft.narrowTiers}
          onChange={(_, d) => set({ narrowTiers: d.checked })}
        />
        {draft.narrowTiers && (
          <div className={s.inline} role="group" aria-label="Allowed model tiers">
            {MODEL_TIERS.map(t => (
              <Checkbox
                key={t}
                label={t}
                checked={draft.tiers.includes(t)}
                onChange={(_, d) => set({ tiers: d.checked ? [...draft.tiers, t] : draft.tiers.filter(x => x !== t) })}
              />
            ))}
          </div>
        )}
        <Switch label="Narrow the allowed tools" checked={draft.narrowTools} onChange={(_, d) => set({ narrowTools: d.checked })} />
        {draft.narrowTools && (
          <Field label="Allowed tools (one per line; empty allows none)">
            <Textarea value={draft.toolsText} resize="vertical" onChange={(_, d) => set({ toolsText: d.value })} />
          </Field>
        )}
      </div>

      <div className={s.actions}>
        <Button appearance="primary" disabled={busy || !dirty} onClick={() => onSave(kind, toBody(kind, draft), baseVersion)}>
          Save as new version
        </Button>
        <Button disabled={busy || !dirty} onClick={() => setDraft(initial)}>
          Discard changes
        </Button>
      </div>
    </section>
  );
};
