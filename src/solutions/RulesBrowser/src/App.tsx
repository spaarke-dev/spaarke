/**
 * Rules browser page shell (spaarke-rules-engine-r1 task 606, FR-39): a read-only browser of the applied docketing rules release.
 *
 *   filters (left)  |  rule list (middle, lazy scroll)  |  rule view (right)
 *
 * No router (ADR-026): the open rule is state. Access is decided by the server (SystemAdmin plus the docketing administrator marker): the
 * page does not guess. A 403 on the list is the "you need docketing administrator access" state, not an error. Every call is a GET.
 */

import * as React from 'react';
import { Text, makeStyles, tokens } from '@fluentui/react-components';
import { FilterPanel } from './components/FilterPanel';
import { RuleDetail } from './components/RuleDetail';
import { RuleList } from './components/RuleList';
import { StateMessage } from './components/StateMessage';
import { useDebouncedValue, useRuleList } from './components/useRuleList';
import { NO_ACCESS_BODY, NO_ACCESS_TITLE, failureMessage, isNoAccess } from './services/model';
import type { RuleFilters, RulesBrowserApi } from './services/rulesBrowserApi';

/** How long the search box waits after the last key before the list searches. */
export const SEARCH_DEBOUNCE_MS = 300;

const NONE_APPLIED = 'rules.release.none_applied';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
    overflow: 'hidden',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
  },
  header: {
    display: 'flex',
    alignItems: 'baseline',
    gap: tokens.spacingHorizontalM,
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    borderBottom: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  release: { color: tokens.colorNeutralForeground2 },
  body: {
    flexGrow: 1,
    minHeight: 0,
    display: 'grid',
    gridTemplateColumns: 'minmax(200px, 250px) minmax(280px, 380px) minmax(0, 1fr)',
  },
  detail: { minWidth: 0, minHeight: 0, overflowY: 'auto' },
  placeholder: { padding: tokens.spacingHorizontalXXL, color: tokens.colorNeutralForeground2 },
  listFailure: { gridColumn: '2 / 4', minHeight: 0 },
});

export interface AppProps {
  api: RulesBrowserApi;
}

export const App: React.FC<AppProps> = ({ api }) => {
  const s = useStyles();
  const [picked, setPicked] = React.useState<RuleFilters>({});
  const [searchText, setSearchText] = React.useState('');
  const q = useDebouncedValue(searchText.trim(), SEARCH_DEBOUNCE_MS);
  const [open, setOpen] = React.useState<{ ruleKey: string; version: number } | null>(null);

  const filters = React.useMemo<RuleFilters>(() => ({ ...picked, q: q === '' ? undefined : q }), [picked, q]);
  const list = useRuleList(api, filters);

  const clear = React.useCallback((): void => {
    setPicked({});
    setSearchText('');
  }, []);

  if (list.failure && isNoAccess(list.failure)) {
    return <StateMessage testId="rulesbrowser-no-access" title={NO_ACCESS_TITLE} body={NO_ACCESS_BODY} actionLabel="Check again" onAction={list.reload} />;
  }
  if (list.failure?.errorCode === NONE_APPLIED) {
    return <StateMessage testId="rulesbrowser-none-applied" title="No rules to browse" body={failureMessage(list.failure)} actionLabel="Check again" onAction={list.reload} />;
  }

  const releaseLabel = list.versionLabel ?? list.releaseId;

  return (
    <div className={s.root} data-testid="rulesbrowser-root">
      <header className={s.header}>
        <Text as="h1" size={500} weight="semibold">
          Rules browser
        </Text>
        {releaseLabel && (
          <Text className={s.release} data-testid="rulesbrowser-release">
            {`Applied release ${releaseLabel}`}
          </Text>
        )}
      </header>
      <div className={s.body}>
        <FilterPanel
          facets={list.facets}
          filters={filters}
          searchText={searchText}
          onSearchText={setSearchText}
          onFilter={setPicked}
          onClear={clear}
        />
        {list.failure ? (
          <div className={s.listFailure}>
            <StateMessage
              testId="rulesbrowser-list-failed"
              title="The rules can't be shown"
              body={failureMessage(list.failure)}
              actionLabel="Try again"
              onAction={list.reload}
            />
          </div>
        ) : (
          <>
            <RuleList
              items={list.items}
              total={list.total}
              selected={open}
              onSelect={rule => setOpen({ ruleKey: rule.ruleKey, version: rule.version })}
              loading={list.loading}
              loadingMore={list.loadingMore}
              hasMore={list.hasMore}
              loadMore={list.loadMore}
              moreFailure={list.moreFailure}
              retryMore={list.retryMore}
            />
            <div className={s.detail}>
              {open && list.releaseId ? (
                <RuleDetail api={api} releaseId={list.releaseId} ruleKey={open.ruleKey} version={open.version} />
              ) : (
                <Text className={s.placeholder} data-testid="rulesbrowser-placeholder">
                  Pick a rule to read it in plain English, with its sources and the Tasks it created.
                </Text>
              )}
            </div>
          </>
        )}
      </div>
    </div>
  );
};
