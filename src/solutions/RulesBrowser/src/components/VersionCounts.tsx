/**
 * The per-version Task counts of one rule (task 606, FR-39): from the by-version report (task 419), narrowed to the rule's key. One row per
 * (version, release) that created Tasks, with how many were created and how many are still open. The version the person is reading is
 * marked. The counts are the caller's own (a Task the caller may not read is in no count), which the footnote says.
 */

import * as React from 'react';
import { Badge, Spinner, Table, TableBody, TableCell, TableCellLayout, TableHeader, TableHeaderCell, TableRow, Text, makeStyles, tokens } from '@fluentui/react-components';
import { isNoAccess, failureMessage, NO_ACCESS_BODY } from '../services/model';
import { ABORTED_STATUS, type RuleVersionCount, type RulesBrowserApi } from '../services/rulesBrowserApi';
import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  note: { color: tokens.colorNeutralForeground2 },
  badge: { marginLeft: tokens.spacingHorizontalXS },
  current: { fontWeight: tokens.fontWeightSemibold },
});

export interface VersionCountsProps {
  api: RulesBrowserApi;
  ruleKey: string;
  /** The version being read, and the release it was read from: that row is marked, and a version with no row says it created no Tasks. */
  version: number;
  releaseId: string;
  /** The release's label, shown for the release being read. */
  releaseLabel: string;
}

type State = { kind: 'loading' } | { kind: 'failed'; failure: ApiFailure } | { kind: 'ready'; rows: RuleVersionCount[] };

export const VersionCounts: React.FC<VersionCountsProps> = ({ api, ruleKey, version, releaseId, releaseLabel }) => {
  const s = useStyles();
  const [state, setState] = React.useState<State>({ kind: 'loading' });

  React.useEffect(() => {
    const ctrl = new AbortController();
    setState({ kind: 'loading' });
    void api.getVersionCounts(ruleKey, ctrl.signal).then(result => {
      if (ctrl.signal.aborted) return;
      if (result.ok) setState({ kind: 'ready', rows: result.value });
      else if (result.failure.status !== ABORTED_STATUS) setState({ kind: 'failed', failure: result.failure });
    });
    return () => ctrl.abort();
  }, [api, ruleKey]);

  let body: React.ReactNode;
  if (state.kind === 'loading') {
    body = <Spinner size="tiny" label="Loading Task counts..." />;
  } else if (state.kind === 'failed') {
    body = (
      <Text className={s.note} data-testid="rulesbrowser-counts-failed">
        {isNoAccess(state.failure) ? NO_ACCESS_BODY : failureMessage(state.failure)}
      </Text>
    );
  } else {
    const rows = state.rows.filter(r => r.ruleKey === ruleKey);
    const isCurrent = (r: RuleVersionCount): boolean => r.ruleVersion === version && r.releaseId === releaseId;
    const mine = rows.find(isCurrent);
    body = (
      <>
        <Text data-testid="rulesbrowser-counts-summary">
          {mine
            ? `This version created ${mine.created.toLocaleString('en-US')} ${mine.created === 1 ? 'Task' : 'Tasks'}; ${mine.open.toLocaleString('en-US')} ${mine.open === 1 ? 'is' : 'are'} still open.`
            : 'This version has not created any Tasks.'}
        </Text>
        {rows.length > 0 && (
          <Table size="small" aria-label="Tasks created by each version of this rule" data-testid="rulesbrowser-counts-table">
            <TableHeader>
              <TableRow>
                <TableHeaderCell>Version</TableHeaderCell>
                <TableHeaderCell>Release</TableHeaderCell>
                <TableHeaderCell>Tasks created</TableHeaderCell>
                <TableHeaderCell>Open Tasks</TableHeaderCell>
              </TableRow>
            </TableHeader>
            <TableBody>
              {rows.map(r => (
                <TableRow key={`${r.ruleVersion}:${r.releaseId}`} data-testid="rulesbrowser-counts-row" aria-current={isCurrent(r) ? 'true' : undefined}>
                  <TableCell>
                    <TableCellLayout className={isCurrent(r) ? s.current : undefined}>
                      {`v${r.ruleVersion}`}
                      {isCurrent(r) && (
                        <Badge appearance="tint" size="small" color="informative" className={s.badge}>
                          This version
                        </Badge>
                      )}
                    </TableCellLayout>
                  </TableCell>
                  <TableCell>{r.releaseId === releaseId ? releaseLabel : r.releaseId}</TableCell>
                  <TableCell data-testid="rulesbrowser-counts-created">{r.created.toLocaleString('en-US')}</TableCell>
                  <TableCell data-testid="rulesbrowser-counts-open">{r.open.toLocaleString('en-US')}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        )}
        <Text size={200} className={s.note}>
          Counts include only the Tasks you can read.
        </Text>
      </>
    );
  }

  return (
    <section className={s.root} aria-label="Tasks created" data-testid="rulesbrowser-counts">
      <Text weight="semibold" as="h3">
        Tasks created
      </Text>
      {body}
    </section>
  );
};
