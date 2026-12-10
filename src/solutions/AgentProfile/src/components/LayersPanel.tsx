/** Each layer in force, with its diff against the firm layer. The firm and role layers are read-only. */

import * as React from 'react';
import { Accordion, AccordionHeader, AccordionItem, AccordionPanel, Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import type { FirmDiff, LayerView } from '../services/profileApi';
import { CHANGE_LABELS, GATE_EFFECT_LABELS, label } from '../services/profileModel';
import { PositionsTable, positionKey } from './PositionsTable';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  panel: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  badges: { display: 'inline-flex', gap: tokens.spacingHorizontalXS, marginLeft: tokens.spacingHorizontalS },
  facts: {
    display: 'grid',
    gridTemplateColumns: 'max-content 1fr',
    columnGap: tokens.spacingHorizontalL,
    rowGap: tokens.spacingVerticalXS,
    margin: 0,
  },
  term: { color: tokens.colorNeutralForeground3 },
  def: { margin: 0, overflowWrap: 'anywhere' },
});

const list = (items: string[] | undefined): string => (items && items.length > 0 ? items.join(', ') : 'Not stated');

/** The authority settings of a layer against the firm's. */
const DiffFacts: React.FC<{ diff: FirmDiff }> = ({ diff }) => {
  const s = useStyles();
  const sets = (name: string, removed: string[], ignored: string[]) => (
    <>
      <dt className={s.term}>{name}</dt>
      <dd className={s.def}>
        {removed.length === 0 && ignored.length === 0
          ? 'No change from the firm'
          : [
              removed.length > 0 ? `Narrows away: ${removed.join(', ')}.` : '',
              ignored.length > 0 ? `Ignored (the firm does not allow): ${ignored.join(', ')}.` : '',
            ]
              .filter(Boolean)
              .join(' ')}
      </dd>
    </>
  );
  return (
    <dl className={s.facts} aria-label="Settings against the firm">
      <dt className={s.term}>Gate floor</dt>
      <dd className={s.def}>
        {diff.layerGateFloor ?? 'Not stated'} (firm: {diff.firmGateFloor || 'not stated'}): {GATE_EFFECT_LABELS[diff.gateFloorEffect] ?? diff.gateFloorEffect}
      </dd>
      {sets('Tools', diff.tools.removedFromFirm, diff.tools.notInFirmIgnored)}
      {sets('Model tiers', diff.modelTiers.removedFromFirm, diff.modelTiers.notInFirmIgnored)}
      <dt className={s.term}>Default model tier</dt>
      <dd className={s.def}>
        {diff.layerDefaultModelTier ?? 'Not stated'} (firm: {diff.firmDefaultModelTier || 'not stated'})
      </dd>
    </dl>
  );
};

export const LayersPanel: React.FC<{ layers: LayerView[] }> = ({ layers }) => {
  const s = useStyles();
  return (
    <section className={s.root} aria-labelledby="layers-heading">
      <Text as="h2" size={500} weight="semibold" id="layers-heading">
        Layers
      </Text>
      <Text>Each layer in force, from the firm down. Lower layers can only tighten what the firm sets.</Text>
      <Accordion multiple collapsible defaultOpenItems={layers.map(l => l.layer)}>
        {layers.map(l => {
          const notes: Record<string, string> | undefined = l.diffFromFirm
            ? Object.fromEntries((l.diffFromFirm.positions ?? []).map(p => [positionKey(p.topicId, p.onBehalfOf), CHANGE_LABELS[p.change] ?? p.change]))
            : undefined;
          return (
            <AccordionItem key={l.layer} value={l.layer}>
              <AccordionHeader>
                {label(l.layer)} layer
                <span className={s.badges}>
                  <Badge appearance="outline">Version {l.versionNumber}</Badge>
                  <Badge appearance="tint" color={l.editable ? 'success' : 'informative'}>
                    {l.editable ? 'Editable' : 'Read-only'}
                  </Badge>
                </span>
              </AccordionHeader>
              <AccordionPanel>
                <div className={s.panel}>
                  {l.diffFromFirm ? (
                    <DiffFacts diff={l.diffFromFirm} />
                  ) : (
                    <dl className={s.facts} aria-label="Firm settings">
                      <dt className={s.term}>Gate floor</dt>
                      <dd className={s.def}>{l.body.gateFloor ?? 'Not stated'}</dd>
                      <dt className={s.term}>Tools</dt>
                      <dd className={s.def}>{list(l.body.allowedTools)}</dd>
                      <dt className={s.term}>Model tiers</dt>
                      <dd className={s.def}>{list(l.body.allowedModelTiers)}</dd>
                      <dt className={s.term}>Default model tier</dt>
                      <dd className={s.def}>{l.body.defaultModelTier ?? 'Not stated'}</dd>
                    </dl>
                  )}
                  <PositionsTable positions={l.body.positions} caption={`${label(l.layer)} layer positions`} notes={notes} />
                </div>
              </AccordionPanel>
            </AccordionItem>
          );
        })}
      </Accordion>
    </section>
  );
};
