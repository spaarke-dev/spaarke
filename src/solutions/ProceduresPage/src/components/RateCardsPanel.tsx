/**
 * The rates of a Rate card Procedure (#4465): per version, newest first, its rate cards with name, status and dates, and the buttons to
 * import a workbook into a version, publish a Draft card's rates and delete a Draft card. Only what `GET /procedures/{id}` returned is shown,
 * and which buttons show is decided by `canImportRates` / `rateCardControls` (`procedureActions.ts`). When some rates are left out because the
 * caller may not read them, a note says so; rates that could not be read are said so (`ratesUnavailableText`), with no per-version list.
 */

import * as React from 'react';
import { Button, Text, makeStyles, tokens } from '@fluentui/react-components';
import { StatusBadge } from '@spaarke/ui-components';
import { VersionStatusBadge } from './Notices';
import type { ProcedureVersionView, ProcedureView, RateCardView } from '../services/procedureApi';
import {
  RATES_PARTLY_HIDDEN,
  canImportRates,
  emptyRatesText,
  rateCardControls,
  rateCardName,
  ratesUnavailableText,
  windowText,
  type DraftingState,
  type PageAccess,
} from '../services/procedureActions';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  version: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS },
  row: {
    display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalXXS, borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  name: { flexGrow: 1, minWidth: 0, overflowWrap: 'anywhere' },
  muted: { color: tokens.colorNeutralForeground3 },
});

export interface RateCardsPanelProps {
  view: ProcedureView;
  access: PageAccess;
  /** Each version's drafting state, as the versions grid is given it. */
  drafting: Record<string, DraftingState>;
  busy: boolean;
  onImport: (version: ProcedureVersionView) => void;
  onPublish: (card: RateCardView) => void;
  onDelete: (card: RateCardView) => void;
}

export const RateCardsPanel: React.FC<RateCardsPanelProps> = ({ view, access, drafting, busy, onImport, onPublish, onDelete }) => {
  const s = useStyles();
  const unavailable = ratesUnavailableText(view);
  const versions = unavailable ? [] : [...view.versions].sort((a, b) => b.versionNumber - a.versionNumber);

  return (
    <section className={s.root} data-testid="rate-cards">
      <Text as="h2" size={400} weight="semibold">
        Rates
      </Text>
      {unavailable && (
        <Text className={s.muted} data-testid="rates-unavailable">
          {unavailable}
        </Text>
      )}
      {!unavailable && view.rateCardsHidden === true && (
        <Text className={s.muted} data-testid="rates-partly-hidden">
          {RATES_PARTLY_HIDDEN}
        </Text>
      )}
      {versions.map(v => {
        const cards = v.rateCards ?? [];
        return (
          <div key={v.id} className={s.version} data-testid={`rates-version-${v.id}`}>
            <div className={s.row}>
              <Text weight="semibold">Version {v.versionNumber}</Text>
              <span className={s.name}>
                <VersionStatusBadge status={v.status} />
              </span>
              {canImportRates(access, view, v, drafting[v.id] ?? 'none') && (
                <Button size="small" disabled={busy} onClick={() => onImport(v)} data-testid={`import-rates-${v.id}`}>
                  Import rates
                </Button>
              )}
            </div>
            {cards.length === 0 && <Text className={s.muted}>{emptyRatesText(view)}</Text>}
            {cards.map(card => {
              const c = rateCardControls(access, view, v, card);
              return (
                <div key={card.id} className={s.row} data-testid={`rate-card-${card.id}`}>
                  <Text className={s.name}>{rateCardName(card)}</Text>
                  <StatusBadge label={card.status} tone={card.status === 'Published' ? 'success' : 'neutral'} />
                  <Text className={s.muted}>{windowText(card)}</Text>
                  {c.publish && (
                    <Button size="small" appearance="primary" disabled={busy} onClick={() => onPublish(card)} aria-label={`Publish rates: ${rateCardName(card)}`} data-testid={`publish-rates-${card.id}`}>
                      Publish rates
                    </Button>
                  )}
                  {c.remove && (
                    <Button size="small" disabled={busy} onClick={() => onDelete(card)} aria-label={`Delete draft: ${rateCardName(card)}`} data-testid={`delete-rates-${card.id}`}>
                      Delete draft
                    </Button>
                  )}
                </div>
              );
            })}
          </div>
        );
      })}
    </section>
  );
};
