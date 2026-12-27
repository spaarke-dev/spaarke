/**
 * The rule list of the rules browser (task 606): one row per rule version, loaded progressively as the person scrolls (ADR-051).
 *
 * No pager and no "load more" button: a sentinel at the bottom of the scroll container is watched by an IntersectionObserver (200px ahead)
 * and asks for the next page while there is one. The scroller carries the canonical thin scrollbar (`thinScrollbarStyle`).
 */

import * as React from 'react';
import { Badge, Button, Spinner, Text, makeStyles, mergeClasses, tokens } from '@fluentui/react-components';
import { thinScrollbarStyle } from '@spaarke/ui-components';
import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';
import { failureMessage, ipTypeLabel, joinLabels, jurisdictionLabel, ruleTypeLabel, stageLabel } from '../services/model';
import type { RuleSummary } from '../services/rulesBrowserApi';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', minWidth: 0, minHeight: 0, borderRight: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}` },
  scroller: { flexGrow: 1, minHeight: 0, overflowY: 'auto', ...thinScrollbarStyle },
  row: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXXS,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalM}`,
    cursor: 'pointer',
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
    ':focus-visible': { outline: `${tokens.strokeWidthThick} solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  },
  selected: { backgroundColor: tokens.colorNeutralBackground1Selected, ':hover': { backgroundColor: tokens.colorNeutralBackground1Selected } },
  meta: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: tokens.spacingHorizontalS, color: tokens.colorNeutralForeground2 },
  center: { display: 'flex', flexDirection: 'column', alignItems: 'center', gap: tokens.spacingVerticalS, padding: tokens.spacingVerticalM, textAlign: 'center' },
  footer: {
    padding: `${tokens.spacingVerticalXS} ${tokens.spacingHorizontalM}`,
    borderTop: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    color: tokens.colorNeutralForeground2,
  },
  sentinel: { height: '1px' },
  empty: { padding: tokens.spacingHorizontalXL, color: tokens.colorNeutralForeground2 },
});

export interface RuleListProps {
  items: readonly RuleSummary[];
  total: number;
  selected: { ruleKey: string; version: number } | null;
  onSelect: (rule: RuleSummary) => void;
  /** The first page is loading. */
  loading: boolean;
  loadingMore: boolean;
  hasMore: boolean;
  loadMore: () => void;
  /** A later page failed: the rules loaded so far stay, with this message and a way to ask again. */
  moreFailure: ApiFailure | null;
  retryMore: () => void;
}

export const RuleList: React.FC<RuleListProps> = ({ items, total, selected, onSelect, loading, loadingMore, hasMore, loadMore, moreFailure, retryMore }) => {
  const s = useStyles();
  const scrollerRef = React.useRef<HTMLDivElement | null>(null);
  const sentinelRef = React.useRef<HTMLDivElement | null>(null);

  // ADR-051: the next page loads when the bottom sentinel comes within 200px of the viewport.
  React.useEffect(() => {
    const sentinel = sentinelRef.current;
    if (!sentinel || !hasMore || typeof IntersectionObserver === 'undefined') return undefined;
    const observer = new IntersectionObserver(
      entries => {
        if (entries[0]?.isIntersecting) loadMore();
      },
      { root: scrollerRef.current, rootMargin: '200px', threshold: 0 }
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
  }, [hasMore, loadMore, items.length]);

  return (
    <section className={s.root} aria-label="Rules" data-testid="rulesbrowser-list">
      <div className={s.scroller} ref={scrollerRef} role="listbox" aria-label="Rules in the release" aria-busy={loading}>
        {!loading && items.length === 0 && (
          <Text className={s.empty} data-testid="rulesbrowser-empty">
            No rules match these filters.
          </Text>
        )}
        {items.map(rule => {
          const isSelected = selected?.ruleKey === rule.ruleKey && selected.version === rule.version;
          return (
            <div
              key={`${rule.ruleKey}:${rule.version}`}
              className={mergeClasses(s.row, isSelected && s.selected)}
              role="option"
              aria-selected={isSelected}
              tabIndex={0}
              data-testid="rulesbrowser-row"
              onClick={() => onSelect(rule)}
              onKeyDown={e => {
                if (e.key === 'Enter' || e.key === ' ') {
                  e.preventDefault();
                  onSelect(rule);
                }
              }}
            >
              <Text weight="semibold">{rule.title || rule.ruleKey}</Text>
              <div className={s.meta}>
                <Text size={200}>{`${rule.ruleKey} v${rule.version}`}</Text>
                <Badge appearance="outline" size="small">
                  {ruleTypeLabel(rule.ruleType)}
                </Badge>
              </div>
              <Text size={200} className={s.meta}>
                {[
                  joinLabels(rule.jurisdictions, jurisdictionLabel),
                  joinLabels(rule.ipTypes, ipTypeLabel),
                  rule.stage ? stageLabel(rule.stage) : '',
                  rule.triggers.join(', '),
                ]
                  .filter(part => part !== '')
                  .join(' · ')}
              </Text>
            </div>
          );
        })}
        {(loading || loadingMore) && (
          <div className={s.center}>
            <Spinner size="small" label={loading ? 'Loading rules...' : 'Loading more rules...'} />
          </div>
        )}
        {moreFailure && (
          <div className={s.center} data-testid="rulesbrowser-more-failed">
            <Text>{`More rules could not be loaded. ${failureMessage(moreFailure)}`}</Text>
            <Button size="small" appearance="primary" onClick={retryMore}>
              Try again
            </Button>
          </div>
        )}
        <div ref={sentinelRef} data-testid="rulesbrowser-sentinel" aria-hidden="true" className={s.sentinel} />
      </div>
      <Text size={200} className={s.footer} data-testid="rulesbrowser-count">
        {`${items.length.toLocaleString('en-US')} of ${total.toLocaleString('en-US')} rules`}
      </Text>
    </section>
  );
};
