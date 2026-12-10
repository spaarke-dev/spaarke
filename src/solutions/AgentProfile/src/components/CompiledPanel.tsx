/** The compiled profile: what is in force for the caller after the ratchet, with where each position comes from. */

import * as React from 'react';
import { Badge, Text, makeStyles, tokens } from '@fluentui/react-components';
import type { CompiledProfile, LayerKind } from '../services/profileApi';
import { label } from '../services/profileModel';
import { PositionsTable } from './PositionsTable';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  facts: {
    display: 'grid',
    gridTemplateColumns: 'max-content 1fr',
    columnGap: tokens.spacingHorizontalL,
    rowGap: tokens.spacingVerticalXS,
    margin: 0,
  },
  term: { color: tokens.colorNeutralForeground3 },
  def: { margin: 0, overflowWrap: 'anywhere' },
  badges: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalXS },
  hash: { fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200 },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
});

const list = (items: string[]): string => (items.length > 0 ? items.join(', ') : 'None');

export const CompiledPanel: React.FC<{ compiled: CompiledProfile }> = ({ compiled }) => {
  const s = useStyles();
  return (
    <section className={s.root} aria-labelledby="compiled-heading">
      <Text as="h2" size={500} weight="semibold" id="compiled-heading">
        Compiled profile
      </Text>
      <Text>What is in force for you after the firm rules are applied.</Text>
      <dl className={s.facts}>
        <dt className={s.term}>Layers in force</dt>
        <dd className={s.def}>
          <span className={s.badges}>
            {compiled.layers.map(l => (
              <Badge key={l} appearance="filled" color="brand">
                {label(l as LayerKind)}
              </Badge>
            ))}
          </span>
        </dd>
        <dt className={s.term}>Gate floor</dt>
        <dd className={s.def}>{compiled.gateFloor}</dd>
        <dt className={s.term}>Default model tier</dt>
        <dd className={s.def}>{compiled.defaultModelTier}</dd>
        <dt className={s.term}>Allowed model tiers</dt>
        <dd className={s.def}>{list(compiled.allowedModelTiers)}</dd>
        <dt className={s.term}>Allowed tools</dt>
        <dd className={s.def}>{list(compiled.allowedTools)}</dd>
        <dt className={s.term}>Version</dt>
        <dd className={`${s.def} ${s.hash}`}>{compiled.versionHash}</dd>
      </dl>

      <Text as="h3" size={400} weight="semibold">
        Positions in force
      </Text>
      <PositionsTable positions={compiled.positions} caption="Positions in force" showSource />

      {compiled.overrides.length > 0 && (
        <>
          <Text as="h3" size={400} weight="semibold">
            Firm positions replaced by a lower layer
          </Text>
          <ul className={s.list} aria-label="Replaced firm positions">
            {compiled.overrides.map(o => (
              <li key={`${o.topicId}|${o.onBehalfOf}|${o.layer}`}>
                {o.topicId} ({o.onBehalfOf}): the {label(o.layer)} layer replaced the {label(o.replacedLayer)} position
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
};
