/**
 * Renumber (spaarke-ip-module-r1 task 044, FR-15, FR-27): correct the reference number of one IP family or right. The administrator finds the
 * record by its number (or an earlier number), types the new number and confirms in a modal that shows the old number becoming an alias.
 * `POST /api/ip/admin/{families|rights}/{id}/renumber` then writes the new number, keeps the old one in the alias and is audited by Dataverse
 * under the administrator's own name; a number another record holds is refused with `ip_number_collision` and nothing changes.
 *
 * The confirmation is a `ConfirmModal` (ADR-050: Cancel on the left, the action on the right). The page never changes a number by itself:
 * a renumber happens only after Confirm.
 */

import * as React from 'react';
import {
  Button,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Radio,
  RadioGroup,
  Spinner,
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
import { ConfirmModal } from '@spaarke/ui-components';
import { aliasList, type IpAdminApi, type RenumberKind } from '../services/ipAdminApi';
import { MIN_TERM, type IpAdminReads, type RecordHit } from '../services/ipAdminReads';
import { failureText } from './failureText';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, padding: tokens.spacingHorizontalL, maxWidth: '900px' },
  muted: { color: tokens.colorNeutralForeground3 },
  searchRow: { display: 'flex', alignItems: 'flex-end', gap: tokens.spacingHorizontalM },
  grow: { flexGrow: 1 },
  card: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
    backgroundColor: tokens.colorNeutralBackground2,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  number: { fontFamily: tokens.fontFamilyMonospace, fontWeight: tokens.fontWeightSemibold },
  numbers: { display: 'flex', alignItems: 'center', gap: tokens.spacingHorizontalM },
});

const NOUN: Record<RenumberKind, string> = { family: 'family', right: 'right' };

export interface RenumberPanelProps {
  api: IpAdminApi;
  reads: IpAdminReads;
}

export const RenumberPanel: React.FC<RenumberPanelProps> = ({ api, reads }) => {
  const s = useStyles();
  const [kind, setKind] = React.useState<RenumberKind>('right');
  const [term, setTerm] = React.useState('');
  const [searching, setSearching] = React.useState(false);
  const [hits, setHits] = React.useState<RecordHit[] | null>(null);
  const [moreHits, setMoreHits] = React.useState(false);
  const [searchFailed, setSearchFailed] = React.useState(false);
  const [selected, setSelected] = React.useState<RecordHit | null>(null);
  const [newNumber, setNewNumber] = React.useState('');
  const [confirming, setConfirming] = React.useState(false);
  const [busy, setBusy] = React.useState(false);
  const [message, setMessage] = React.useState<{ intent: 'success' | 'error'; text: string } | null>(null);

  const reset = (nextKind: RenumberKind) => {
    setKind(nextKind);
    setHits(null);
    setSelected(null);
    setNewNumber('');
    setMessage(null);
    setSearchFailed(false);
  };

  const search = async () => {
    setSearching(true);
    setSearchFailed(false);
    setMessage(null);
    setSelected(null);
    const result = await reads.findRecords(kind, term);
    setSearching(false);
    if (!result.ok) {
      setHits(null);
      setSearchFailed(true);
      return;
    }
    setHits(result.value);
    setMoreHits(!result.complete);
  };

  const trimmed = newNumber.trim();
  const unchanged = selected !== null && trimmed === selected.referenceNumber;

  const confirm = async () => {
    if (!selected) return;
    setBusy(true);
    const result = await api.renumber(selected.kind, selected.id, trimmed);
    setBusy(false);
    setConfirming(false);
    if (!result.ok) {
      setMessage({ intent: 'error', text: failureText(result.failure, 'renumber this record') });
      return;
    }
    const old = selected.referenceNumber;
    const updated: RecordHit = { ...selected, referenceNumber: result.value.referenceNumber, alias: result.value.alias };
    setSelected(updated);
    setHits(current => (current ?? []).map(h => (h.id === updated.id ? updated : h)));
    setNewNumber('');
    setMessage({
      intent: 'success',
      text:
        old === result.value.referenceNumber
          ? `The ${NOUN[selected.kind]} already had the number ${result.value.referenceNumber}. Nothing changed.`
          : `Renumbered. The ${NOUN[selected.kind]} is now ${result.value.referenceNumber}, and ${old} is kept as an alias.`,
    });
  };

  return (
    <div className={s.root} data-testid="renumber-panel">
      <Text className={s.muted}>
        Correct the reference number of one family or right. The old number is kept as an alias, so it still finds the record, and the change is
        recorded in the audit history under your name. Rights keep their own numbers when their family is renumbered.
      </Text>
      <Field label="What to renumber">
        <RadioGroup value={kind} onChange={(_, d) => reset(d.value as RenumberKind)} layout="horizontal">
          <Radio value="right" label="An IP right" />
          <Radio value="family" label="An IP family" />
        </RadioGroup>
      </Field>
      <div className={s.searchRow}>
        <Field className={s.grow} label="Find by reference number or an earlier number" hint={`At least ${MIN_TERM} characters.`}>
          <Input
            value={term}
            onChange={(_, d) => setTerm(d.value)}
            onKeyDown={e => {
              if (e.key === 'Enter' && term.trim().length >= MIN_TERM && !searching) void search();
            }}
            data-testid="renumber-search"
          />
        </Field>
        <Button appearance="primary" onClick={() => void search()} disabled={term.trim().length < MIN_TERM || searching} data-testid="renumber-search-button">
          Search
        </Button>
      </div>
      {searching && <Spinner size="tiny" label="Searching…" />}
      {searchFailed && (
        <MessageBar intent="error" data-testid="renumber-search-failed">
          <MessageBarBody>The search failed. Check that you can read these records, then try again.</MessageBarBody>
        </MessageBar>
      )}
      {hits && hits.length === 0 && <Text className={s.muted}>No {NOUN[kind]} has that number. A record you cannot read is not listed.</Text>}
      {hits && hits.length > 0 && (
        <>
          <Table aria-label="Matching records" size="small" data-testid="renumber-hits">
            <TableHeader>
              <TableRow>
                <TableHeaderCell>Reference number</TableHeaderCell>
                <TableHeaderCell>Earlier numbers</TableHeaderCell>
                <TableHeaderCell>Title</TableHeaderCell>
                <TableHeaderCell />
              </TableRow>
            </TableHeader>
            <TableBody>
              {hits.map(hit => (
                <TableRow key={hit.id}>
                  <TableCell>
                    <Text className={s.number}>{hit.referenceNumber}</Text>
                  </TableCell>
                  <TableCell>{aliasList(hit.alias).join(', ')}</TableCell>
                  <TableCell>{hit.title ?? ''}</TableCell>
                  <TableCell>
                    <Button
                      size="small"
                      aria-label={`Renumber ${hit.referenceNumber}`}
                      onClick={() => {
                        setSelected(hit);
                        setNewNumber('');
                        setMessage(null);
                      }}
                    >
                      Renumber…
                    </Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
          {moreHits && <Text className={s.muted}>More records match. Type more of the number to narrow the list.</Text>}
        </>
      )}
      {selected && (
        <div className={s.card} data-testid="renumber-card">
          <div className={s.numbers}>
            <Text>Current number</Text>
            <Text className={s.number} data-testid="renumber-current">
              {selected.referenceNumber}
            </Text>
          </div>
          <Text className={s.muted} data-testid="renumber-aliases">
            Earlier numbers kept: {aliasList(selected.alias).length > 0 ? aliasList(selected.alias).join(', ') : 'none'}
          </Text>
          <Field label="New number" hint="Letters, digits and separators; it must not be used by another record of the same kind.">
            <Input value={newNumber} onChange={(_, d) => setNewNumber(d.value)} disabled={busy} data-testid="renumber-new" />
          </Field>
          <div>
            <Button appearance="primary" disabled={trimmed.length === 0 || unchanged || busy} onClick={() => setConfirming(true)} data-testid="renumber-start">
              Renumber…
            </Button>
          </div>
        </div>
      )}
      {message && (
        <MessageBar intent={message.intent} data-testid={`renumber-${message.intent}`}>
          <MessageBarBody>{message.text}</MessageBarBody>
        </MessageBar>
      )}
      {selected && (
        <ConfirmModal
          open={confirming}
          onClose={() => {
            if (!busy) setConfirming(false);
          }}
          onConfirm={() => void confirm()}
          title={`Renumber this ${NOUN[selected.kind]}?`}
          confirmLabel={busy ? 'Renumbering…' : 'Renumber'}
          busy={busy}
          message={
            <span data-testid="renumber-confirm">
              <span>Old number: </span>
              <strong data-testid="renumber-confirm-old">{selected.referenceNumber}</strong>
              <br />
              <span>New number: </span>
              <strong data-testid="renumber-confirm-new">{trimmed}</strong>
              <br />
              <span>The old number is kept as an alias, and the change is recorded in the audit history.</span>
            </span>
          }
        />
      )}
    </div>
  );
};
