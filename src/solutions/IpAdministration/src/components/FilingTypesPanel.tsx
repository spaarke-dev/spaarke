/**
 * Filing types (spaarke-ip-module-r1 task 044, FR-04, FR-27). A list of Spaarke's filing types in which a firm can change three things: its own
 * name for the filing type, whether it is hidden from the pickers, and its own number suffix. Every other column (code, offices, parent rule,
 * Spaarke's name and suffix) is shown as text, with no control, and the BFF refuses a change to any of them (`ip_reference_row_protected`).
 *
 * One row saves on its own: Save sends only the firm columns that changed, through `PATCH /api/ip/admin/filing-types/{id}`. A blank name or
 * suffix clears the override. The list is read through `Xrm.WebApi` as the administrator (`ipAdminReads.ts`) and re-shown from what was saved.
 */

import * as React from 'react';
import {
  Button,
  Input,
  MessageBar,
  MessageBarBody,
  Spinner,
  Switch,
  Table,
  TableBody,
  TableCell,
  TableHeader,
  TableHeaderCell,
  TableRow,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import type { FilingTypeChange, IpAdminApi } from '../services/ipAdminApi';
import type { FilingTypeRow, IpAdminReads } from '../services/ipAdminReads';
import { failureText } from './failureText';

export const MAX_FIRM_NAME = 200;
export const MAX_FIRM_SUFFIX = 10;

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalL },
  toolbar: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM },
  filter: { minWidth: '240px' },
  muted: { color: tokens.colorNeutralForeground3 },
  input: { width: '100%', minWidth: '140px' },
  code: { fontFamily: tokens.fontFamilyMonospace },
});

interface Draft {
  firmName: string;
  firmSuffix: string;
  hidden: boolean;
}

const draftOf = (row: FilingTypeRow): Draft => ({ firmName: row.firmName ?? '', firmSuffix: row.firmSuffix ?? '', hidden: row.hidden });

/** What changed between a row and its draft, as the change to send; null when nothing did. Exported for the tests. */
export function changeOf(row: FilingTypeRow, draft: Draft): FilingTypeChange | null {
  const change: FilingTypeChange = {};
  const name = draft.firmName.trim();
  const suffix = draft.firmSuffix.trim();
  if (name !== (row.firmName ?? '')) change.firmName = name.length === 0 ? null : name;
  if (suffix !== (row.firmSuffix ?? '')) change.firmSuffix = suffix.length === 0 ? null : suffix;
  if (draft.hidden !== row.hidden) change.hidden = draft.hidden;
  return Object.keys(change).length === 0 ? null : change;
}

/** The reason a draft cannot be saved, or null. The BFF checks the same limits and has the last word. Exported for the tests. */
export function draftProblem(draft: Draft): string | null {
  if (draft.firmName.trim().length > MAX_FIRM_NAME) return `The name can be at most ${MAX_FIRM_NAME} characters.`;
  const suffix = draft.firmSuffix.trim();
  if (suffix.length > MAX_FIRM_SUFFIX) return `The suffix can be at most ${MAX_FIRM_SUFFIX} characters.`;
  if (!/^[A-Za-z0-9]*$/.test(suffix)) return 'The suffix can use letters and digits only.';
  return null;
}

export interface FilingTypesPanelProps {
  api: IpAdminApi;
  reads: IpAdminReads;
}

export const FilingTypesPanel: React.FC<FilingTypesPanelProps> = ({ api, reads }) => {
  const s = useStyles();
  const [rows, setRows] = React.useState<FilingTypeRow[] | null>(null);
  const [loadFailed, setLoadFailed] = React.useState(false);
  const [complete, setComplete] = React.useState(true);
  const [drafts, setDrafts] = React.useState<Record<string, Draft>>({});
  const [busyId, setBusyId] = React.useState<string | null>(null);
  const [message, setMessage] = React.useState<{ intent: 'success' | 'error'; text: string; rowId?: string } | null>(null);
  const [filter, setFilter] = React.useState('');

  const load = React.useCallback(async () => {
    setLoadFailed(false);
    const result = await reads.filingTypes();
    if (!result.ok) {
      setLoadFailed(true);
      return;
    }
    setRows(result.value);
    setComplete(result.complete);
  }, [reads]);

  React.useEffect(() => {
    void load();
  }, [load]);

  const save = async (row: FilingTypeRow) => {
    const draft = drafts[row.id] ?? draftOf(row);
    const change = changeOf(row, draft);
    if (!change || draftProblem(draft)) return;
    setBusyId(row.id);
    setMessage(null);
    const result = await api.changeFilingType(row.id, change);
    setBusyId(null);
    if (!result.ok) {
      setMessage({ intent: 'error', text: `${row.code}: ${failureText(result.failure, 'change this filing type')}`, rowId: row.id });
      return;
    }
    // Show what was saved: the row takes the draft's values, and the draft is dropped.
    setRows(current =>
      (current ?? []).map(r =>
        r.id === row.id
          ? {
              ...r,
              firmName: change.firmName === undefined ? r.firmName : change.firmName,
              firmSuffix: change.firmSuffix === undefined ? r.firmSuffix : change.firmSuffix,
              hidden: change.hidden === undefined ? r.hidden : change.hidden,
            }
          : r
      )
    );
    setDrafts(({ [row.id]: _saved, ...rest }) => rest);
    setMessage({ intent: 'success', text: `${row.code} saved.`, rowId: row.id });
  };

  if (loadFailed) {
    return (
      <div className={s.root} data-testid="filing-types-load-failed">
        <MessageBar intent="error">
          <MessageBarBody>The filing types could not be read. Check that you can read them in this environment, then retry.</MessageBarBody>
        </MessageBar>
        <div>
          <Button onClick={() => void load()}>Retry</Button>
        </div>
      </div>
    );
  }
  if (!rows) return <Spinner size="small" label="Loading filing types…" data-testid="filing-types-loading" />;

  const needle = filter.trim().toLowerCase();
  const shown = needle
    ? rows.filter(r => [r.code, r.name, r.firmName ?? '', r.ipType, r.offices].some(v => v.toLowerCase().includes(needle)))
    : rows;

  return (
    <div className={s.root} data-testid="filing-types-panel">
      <Text className={s.muted}>
        Spaarke provides the filing types. You can give one your own name, hide it from the pickers, or change the letter it adds to a reference
        number. Everything else is fixed.
      </Text>
      <div className={s.toolbar}>
        <Input className={s.filter} placeholder="Filter by code, name or office" value={filter} onChange={(_, d) => setFilter(d.value)} aria-label="Filter filing types" />
      </div>
      {message && (
        <MessageBar intent={message.intent} data-testid={`filing-types-${message.intent}`}>
          <MessageBarBody>{message.text}</MessageBarBody>
        </MessageBar>
      )}
      {!complete && (
        <MessageBar intent="warning">
          <MessageBarBody>Only part of the list was returned.</MessageBarBody>
        </MessageBar>
      )}
      <Table aria-label="Filing types" size="small" data-testid="filing-types-table">
        <TableHeader>
          <TableRow>
            <TableHeaderCell>Code</TableHeaderCell>
            <TableHeaderCell>Spaarke name</TableHeaderCell>
            <TableHeaderCell>IP type</TableHeaderCell>
            <TableHeaderCell>Offices</TableHeaderCell>
            <TableHeaderCell>Parent rule</TableHeaderCell>
            <TableHeaderCell>Suffix</TableHeaderCell>
            <TableHeaderCell>Your name</TableHeaderCell>
            <TableHeaderCell>Your suffix</TableHeaderCell>
            <TableHeaderCell>Hidden</TableHeaderCell>
            <TableHeaderCell />
          </TableRow>
        </TableHeader>
        <TableBody>
          {shown.map(row => {
            const draft = drafts[row.id] ?? draftOf(row);
            const problem = draftProblem(draft);
            const dirty = changeOf(row, draft) !== null;
            const setDraft = (patch: Partial<Draft>) => setDrafts(d => ({ ...d, [row.id]: { ...draft, ...patch } }));
            const label = (what: string) => `${what} for ${row.code}`;
            return (
              <TableRow key={row.id} data-testid={`filing-type-${row.code}`}>
                <TableCell>
                  <Text className={s.code}>{row.code}</Text>
                </TableCell>
                <TableCell>{row.name}</TableCell>
                <TableCell>{row.ipType}</TableCell>
                <TableCell>{row.offices}</TableCell>
                <TableCell>{row.parentRule}</TableCell>
                <TableCell>{row.suffix ?? ''}</TableCell>
                <TableCell>
                  <Input
                    className={s.input}
                    value={draft.firmName}
                    placeholder={row.name}
                    aria-label={label('Your name')}
                    onChange={(_, d) => setDraft({ firmName: d.value })}
                    disabled={busyId === row.id}
                  />
                </TableCell>
                <TableCell>
                  <Input
                    className={s.input}
                    value={draft.firmSuffix}
                    placeholder={row.suffix ?? ''}
                    aria-label={label('Your suffix')}
                    onChange={(_, d) => setDraft({ firmSuffix: d.value })}
                    disabled={busyId === row.id}
                  />
                </TableCell>
                <TableCell>
                  <Switch checked={draft.hidden} aria-label={label('Hidden')} onChange={(_, d) => setDraft({ hidden: d.checked })} disabled={busyId === row.id} />
                </TableCell>
                <TableCell>
                  <Button
                    size="small"
                    appearance="primary"
                    aria-label={label('Save')}
                    disabled={!dirty || problem !== null || busyId === row.id}
                    onClick={() => void save(row)}
                    title={problem ?? undefined}
                  >
                    {busyId === row.id ? 'Saving…' : 'Save'}
                  </Button>
                </TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
      {shown.length === 0 && <Text className={s.muted}>No filing type matches.</Text>}
    </div>
  );
};
