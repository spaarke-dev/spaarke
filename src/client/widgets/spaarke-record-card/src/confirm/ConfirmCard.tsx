/**
 * The confirm card (FR-11, confirm mode; spaarkeai-mcp-bff-api-r3 task 044): what `spaarke_update_record` staged, for the user to tick, pick,
 * answer and Save. It draws the same header and shell as the summary card (013), then ONLY the proposed changes, each as old -> new with its
 * source (typed or file) and an include tick; nothing is a text input and no other field is shown (FR-11a).
 *
 * The rules (all in `proposal.ts`, drawn here):
 *  - a lookup with several candidates is a RadioGroup with nothing selected; a lookup with none says "No match" and cannot be ticked (FR-11b);
 *  - when a file is attached, "Save this file to the matter's documents?" (project: "...the project's documents?") is a Yes/No RadioGroup with
 *    no answer selected (owner Q6, FR-11c);
 *  - Save stays disabled, with the reason attached through aria-describedby, until every ticked lookup has exactly one value, the file question
 *    is answered, and the file job has finished; it is `disabledFocusable`, so a keyboard user reaches it and hears why (NFR-09);
 *  - the file job's progress is a polite live region; a job that ends without proposals is one line and the typed changes stay saveable (FR-11d);
 *  - Save calls `spaarke_save_record_changes` once per press (a fresh idempotency key per user action, re-sent unchanged when the host did not
 *    answer); `record.changed` says "The record changed; ask again." and keeps Save disabled; on success the card hands the result to its
 *    parent, which switches to summary mode (App.tsx). Cancel deletes the proposal. Open in Spaarke opens the record.
 * Copilot never writes by itself: nothing is saved until the user presses Save (owner Q1). Fluent v9 semantic tokens only (ADR-021).
 */
import * as React from 'react';
import {
  Badge,
  Button,
  Checkbox,
  Field,
  MessageBar,
  MessageBarBody,
  Radio,
  RadioGroup,
  Skeleton,
  SkeletonItem,
  Spinner,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { ArrowRightRegular, DismissRegular, OpenRegular } from '@fluentui/react-icons';
import { RecordCardShell } from '@spaarke/ui-components/components/RecordCardShell/RecordCardShell';
import { useMcpHost } from '../../../shared/mcp/mcpHostContext';
import { useWidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import type { RecordCard, RecordType } from '../card/cardData';
import { CALL_TIMEOUT_MS, NOT_SET, OPEN_LABEL, RecordTypeIcon, TYPE_LABEL } from '../card/SummaryCard';
import {
  EMPTY_SELECTION,
  buildSaveArguments,
  isTicked,
  isUntickable,
  lookupState,
  newIdempotencyKey,
  pickedCandidate,
  saveBlockers,
  signatureOf,
  type PrefillStage,
  type Proposal,
  type ProposalChange,
  type SaveBlocker,
  type Selection,
} from './proposal';
import { CONFIRM_MESSAGES, discardProposal, readConsoleLink, recordName, saveContext, saveProposal, type DiscardOutcome } from './proposalTools';
import { useProposal, type PollOptions, type PrefillEnd } from './useProposal';

const useStyles = makeStyles({
  body: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    flex: '1 1 0',
    minWidth: 0,
  },
  headerText: {
    display: 'flex',
    flexDirection: 'column',
    minWidth: 0,
  },
  number: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    overflowWrap: 'anywhere',
  },
  title: {
    margin: 0,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
    fontWeight: tokens.fontWeightSemibold,
    overflowWrap: 'anywhere',
  },
  rows: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalM,
    margin: 0,
    padding: 0,
    listStyleType: 'none',
  },
  row: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalXS,
  },
  rowHead: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
  },
  values: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'baseline',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
    // Under the checkbox's own label, not under its box.
    paddingLeft: tokens.spacingHorizontalXXL,
  },
  oldValue: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    whiteSpace: 'pre-wrap',
    overflowWrap: 'anywhere',
    textDecorationLine: 'line-through',
  },
  newValue: {
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    fontWeight: tokens.fontWeightSemibold,
    whiteSpace: 'pre-wrap',
    overflowWrap: 'anywhere',
  },
  muted: {
    color: tokens.colorNeutralForeground3,
    textDecorationLine: 'none',
    fontWeight: tokens.fontWeightRegular,
  },
  arrow: {
    color: tokens.colorNeutralForeground3,
    alignSelf: 'center',
  },
  picker: {
    paddingLeft: tokens.spacingHorizontalXXL,
  },
  files: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    overflowWrap: 'anywhere',
  },
  actions: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  hint: {
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
  },
  progress: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
  },
  loading: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
  },
  status: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
  },
  srOnly: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    margin: '-1px',
    padding: '0',
    overflow: 'hidden',
    clipPath: 'inset(50%)',
    whiteSpace: 'nowrap',
  },
});

export const NO_MATCH = 'No match found';
export const CHOOSE_ONE = 'Choose one below';
export const SAVE_LABEL = 'Save';
export const CANCEL_LABEL = 'Cancel';
export const SAVING_LABEL = 'Saving…';
export const NOTHING_SAVED_HINT = 'Nothing is saved until you press Save.';
/** A lookup the server did not resolve to any candidate list: never saveable, the widget does not guess a row. */
export const UNRESOLVED_LINE = 'Spaarke could not match this value; ask Copilot again.';
export const SOURCE_LABEL = { typed: 'Typed', file: 'From file' } as const;

/** The owner's question (Q6), per record type: the matter's or the project's documents. */
export function fileQuestion(recordType: RecordType, fileCount: number): string {
  const owner = recordType === 'matter' ? "matter's" : "project's";
  return `Save ${fileCount > 1 ? 'these files' : 'this file'} to the ${owner} documents?`;
}

/** Why the disabled Save is disabled, as the sentence its aria-describedby points at. */
export const BLOCKER_TEXT: Readonly<Record<SaveBlocker, string>> = {
  reading: 'Waiting for Spaarke to finish reading the file.',
  pick: 'Pick one match for each ticked lookup, or untick it.',
  'file-question': 'Answer whether to save the file.',
  nothing: 'Tick at least one change.',
  unmatched: 'No match was found, so nothing can be saved. Cancel, then ask again with the full name.',
};

/** The reason the stale card cannot be saved. */
export const STALE_HINT = 'The record changed. Cancel, then ask Copilot again.';

/** One line per file job that ended without proposals; the typed changes stay saveable. */
export const END_MESSAGES: Readonly<Record<PrefillEnd, string>> = {
  nothing_found: 'No changes were found in the file. The changes shown can still be saved.',
  not_configured: 'Reading files is not set up for your organization. The changes shown can still be saved.',
  failed: 'The file could not be read. The changes shown can still be saved.',
  timed_out: 'Reading the file is taking too long, so nothing from it is shown. The changes shown can still be saved.',
};

const READING_TEXT: Readonly<Record<PrefillStage, string>> = {
  queued: 'Reading your file…',
  reading: 'Reading your file…',
  extracting: 'Finding changes in your file…',
  done: 'Done',
  nothing_found: 'Done',
  not_configured: 'Done',
  failed: 'Done',
};

/** What the card hands its parent once Save succeeded (the parent switches to summary mode). */
export interface SavedChanges {
  recordType: RecordType;
  recordId: string;
  /** The summary card the tool returned; `null` when it sent none the widget can read (the parent reads the card itself). */
  card: RecordCard | null;
  /** One user-facing line per file that was NOT saved (the changes themselves were); shown as sent. */
  warnings: string[];
  /** Information only (e.g. indexing is delayed); shown as sent, never a sign that anything was not saved. */
  notices: string[];
  /** The Save sent no fields (a file-only Save): the success line says the file was saved. */
  fileOnly: boolean;
}

export interface ConfirmCardProps {
  draftId: string;
  callTimeoutMs?: number;
  polling?: PollOptions;
  onSaved: (saved: SavedChanges) => void;
}

interface RowProps {
  change: ProposalChange;
  selection: Selection;
  locked: boolean;
  onTick: (field: string, checked: boolean) => void;
  onPick: (field: string, id: string) => void;
}

function ChangeRow({ change, selection, locked, onTick, onPick }: RowProps) {
  const styles = useStyles();
  const state = lookupState(change);
  const ticked = isTicked(change, selection);
  const picked = pickedCandidate(change, selection);

  let proposed: React.ReactNode;
  if (state === 'no-match') {
    proposed = <span className={styles.muted}>{NO_MATCH}</span>;
  } else if (state === 'unresolved') {
    proposed = change.proposed ?? <span className={styles.muted}>{NOT_SET}</span>;
  } else if (state === 'several') {
    proposed = picked ? picked.label : <span className={styles.muted}>{CHOOSE_ONE}</span>;
  } else if (state === 'one') {
    proposed = picked?.label ?? NOT_SET;
  } else {
    proposed = change.proposed ?? <span className={styles.muted}>{NOT_SET}</span>;
  }

  return (
    <li className={styles.row}>
      <div className={styles.rowHead}>
        <Checkbox
          checked={ticked}
          disabled={locked || isUntickable(change)}
          label={change.label}
          onChange={(_, data) => onTick(change.field, data.checked === true)}
        />
        <Badge appearance="outline" color={change.source === 'file' ? 'informative' : 'brand'} size="small">
          {SOURCE_LABEL[change.source]}
        </Badge>
      </div>
      <div className={styles.values}>
        <span className={styles.oldValue}>
          <span className={styles.srOnly}>{`${change.label}, current value: `}</span>
          {change.current ?? <span className={styles.muted}>{NOT_SET}</span>}
        </span>
        <ArrowRightRegular className={styles.arrow} aria-hidden="true" />
        <span className={styles.newValue}>
          <span className={styles.srOnly}>{`${change.label}, new value: `}</span>
          {proposed}
        </span>
      </div>
      {state === 'unresolved' ? (
        <Text className={mergeClasses(styles.hint, styles.picker)} role="status">
          {UNRESOLVED_LINE}
        </Text>
      ) : null}
      {state === 'several' && change.candidates ? (
        <div className={styles.picker}>
          <RadioGroup
            aria-label={`Choose ${change.label}`}
            value={picked?.id ?? ''}
            disabled={locked || !ticked}
            onChange={(_, data) => onPick(change.field, data.value)}
          >
            {change.candidates.map(c => (
              <Radio key={c.id} value={c.id} label={c.label} />
            ))}
          </RadioGroup>
        </div>
      ) : null}
    </li>
  );
}

function FileProgress({ stage }: { stage: PrefillStage }) {
  const styles = useStyles();
  return (
    <div className={styles.progress} role="status" aria-live="polite">
      <Spinner size="tiny" aria-hidden="true" />
      <Text>{READING_TEXT[stage]}</Text>
    </div>
  );
}

/** How Cancel ended, and whether a Save may be outstanding. */
interface CancelEnd {
  outcome: DiscardOutcome;
  maybeSaved: boolean;
  uncertain: boolean;
}

/** The one line for a Cancel: shown on the card and told to the model. */
function cancelLine(end: CancelEnd): { intent: 'info' | 'warning' | 'success'; text: string; checkRecord: boolean } {
  // A Save that went through (or may have) is never reported as "Nothing was saved".
  if (end.outcome === 'already-saved') return { intent: 'success', text: CONFIRM_MESSAGES.cancelAlreadySaved, checkRecord: true };
  // The server itself said the outcome of the earlier Save is unknown: a discard does not settle that, whatever it answers.
  if (end.outcome === 'maybe-saved' || end.uncertain || (end.outcome !== 'discarded' && end.maybeSaved))
    return { intent: 'warning', text: CONFIRM_MESSAGES.cancelMaybeSaved, checkRecord: true };
  if (end.outcome === 'unconfirmed') return { intent: 'warning', text: CONFIRM_MESSAGES.cancelUnconfirmed, checkRecord: false };
  return { intent: 'info', text: CONFIRM_MESSAGES.cancelled, checkRecord: false };
}

export function ConfirmCard({ draftId, callTimeoutMs = CALL_TIMEOUT_MS, polling, onSaved }: ConfirmCardProps) {
  const styles = useStyles();
  const transport = useWidgetMcpTransport({ timeoutMs: callTimeoutMs });
  const { openLink, updateModelContext } = useMcpHost();
  const view = useProposal(draftId, transport, polling);

  const [selection, setSelection] = React.useState<Selection>(EMPTY_SELECTION);
  const [phase, setPhase] = React.useState<'open' | 'saving' | 'cancelling' | 'cancelled'>('open');
  const [stale, setStale] = React.useState(false);
  // The server said the outcome of an earlier Save is not known: Save stays off until the user has opened the record to check.
  const [uncertain, setUncertain] = React.useState(false);
  // The server said the proposal is gone, or was already saved with other choices: nothing more can be saved from this card (fix round 2).
  const [closed, setClosed] = React.useState<'gone' | 'already-saved' | null>(null);
  const [notice, setNotice] = React.useState<{ intent: 'error' | 'warning'; text: string } | null>(null);
  // How Cancel ended: the proposal was deleted, was already gone, or no answer came. `maybeSaved` = a Save with an unknown outcome is outstanding.
  const [cancelEnd, setCancelEnd] = React.useState<CancelEnd | null>(null);
  const [linkFailed, setLinkFailed] = React.useState(false);
  const hintId = React.useId();

  // One user action at a time (a state update is not seen by a second press in the same tick), and nothing set after unmount.
  const busy = React.useRef(false);
  const opening = React.useRef(false);
  const mounted = React.useRef(true);
  React.useEffect(
    () => () => {
      mounted.current = false;
    },
    []
  );
  // The key of a Save whose outcome is unknown: a retry of the SAME payload re-sends it, anything else gets a new one.
  const attempt = React.useRef<{ signature: string; key: string } | null>(null);

  const proposal: Proposal | null = view.kind === 'ready' ? view.proposal : null;

  const tick = React.useCallback((field: string, checked: boolean) => {
    setSelection(s => ({ ...s, ticked: { ...s.ticked, [field]: checked } }));
  }, []);
  const pick = React.useCallback((field: string, id: string) => {
    setSelection(s => ({ ...s, picks: { ...s.picks, [field]: id } }));
  }, []);

  const save = async () => {
    if (!proposal || busy.current || stale || uncertain || closed !== null || phase !== 'open') return;
    const probe = buildSaveArguments(proposal, selection, '');
    if (!probe) return;
    const signature = signatureOf(probe);
    const earlierAttempt = attempt.current;
    const current = earlierAttempt?.signature === signature ? earlierAttempt : { signature, key: newIdempotencyKey() };
    attempt.current = current;

    busy.current = true;
    setPhase('saving');
    setNotice(null);
    const outcome = await saveProposal(transport, { ...probe, idempotencyKey: current.key }, proposal);
    busy.current = false;
    void updateModelContext?.(saveContext(outcome, proposal, probe, earlierAttempt !== null));
    if (!mounted.current) return;

    if (outcome.status === 'saved') {
      attempt.current = null;
      onSaved({
        recordType: proposal.recordType,
        recordId: proposal.recordId,
        card: outcome.card,
        warnings: outcome.warnings,
        notices: outcome.notices,
        fileOnly: outcome.fileOnly,
      });
      return;
    }
    if (outcome.status === 'maybe-saved') {
      // The server cannot say whether the earlier Save wrote: keep the key (Cancel then says so too) and turn Save off.
      setUncertain(true);
      setNotice({ intent: 'warning', text: CONFIRM_MESSAGES.saveMaybeSaved });
      setPhase('open');
      return;
    }
    if (outcome.status === 'already-saved') {
      // A Save of this proposal went through earlier; this press changed nothing. Lock Save and point at the record (Open is always offered).
      attempt.current = null;
      setClosed('already-saved');
      setNotice({ intent: 'warning', text: CONFIRM_MESSAGES.saveAlreadySaved });
      setPhase('open');
      return;
    }
    if (outcome.status === 'gone') {
      // The proposal no longer exists. An earlier unanswered Save (its key was held) may be why: Cancel then still says so.
      attempt.current = earlierAttempt;
      setClosed('gone');
      setNotice({ intent: 'error', text: CONFIRM_MESSAGES.notFound });
      setPhase('open');
      return;
    }
    if (outcome.status === 'unknown') {
      // Outcome unknown: keep the key so the next press is a retry of this same save, not a second one.
      setNotice({
        intent: 'warning',
        text: outcome.inProgress ? CONFIRM_MESSAGES.saveInProgress : CONFIRM_MESSAGES.saveUnknown,
      });
    } else {
      // A refusal does not settle an earlier Save that got no answer: keep it, so Cancel still says that it may have gone through.
      attempt.current = earlierAttempt;
      if (outcome.status === 'changed') {
        setStale(true);
        setNotice({ intent: 'error', text: CONFIRM_MESSAGES.changed });
      } else {
        setNotice({ intent: 'error', text: outcome.message });
      }
    }
    setPhase('open');
  };

  const cancel = async () => {
    if (busy.current || phase === 'cancelled') return;
    busy.current = true;
    setPhase('cancelling');
    // A Save whose outcome is unknown (its key is still held) may have written: Cancel must not claim "Nothing was saved" then.
    const maybeSaved = attempt.current !== null;
    const outcome = await discardProposal(transport, draftId, newIdempotencyKey());
    busy.current = false;
    const end = { outcome, maybeSaved, uncertain };
    void updateModelContext?.(`The user pressed Cancel on the Spaarke card${proposal ? ` for ${recordName(proposal)}` : ''}. ${cancelLine(end).text}`);
    if (!mounted.current) return;
    setCancelEnd(end);
    setPhase('cancelled');
  };

  const open = async () => {
    if (!proposal || opening.current) return;
    opening.current = true;
    let opened = false;
    try {
      const link = await readConsoleLink(transport, proposal);
      opened = link ? await openLink(link) : false;
    } catch {
      opened = false;
    }
    opening.current = false;
    if (mounted.current) setLinkFailed(!opened);
  };

  if (phase === 'cancelled') {
    // One bar, never two: the discard either was confirmed (or the proposal was already gone and no Save is in doubt) or it was not.
    const line = cancelLine(cancelEnd ?? { outcome: 'discarded', maybeSaved: false, uncertain: false });
    return (
      <div className={styles.status}>
        <MessageBar intent={line.intent} role="status">
          <MessageBarBody>{line.text}</MessageBarBody>
        </MessageBar>
        {line.checkRecord ? (
          <div className={styles.actions}>
            <Button appearance="subtle" icon={<OpenRegular />} onClick={() => void open()}>
              {OPEN_LABEL}
            </Button>
          </div>
        ) : null}
        {linkFailed ? (
          <Text className={styles.hint} role="status">
            {CONFIRM_MESSAGES.linkNotOpened}
          </Text>
        ) : null}
      </div>
    );
  }

  if (view.kind === 'loading') {
    return (
      <div className={styles.loading} role="status" aria-busy="true" aria-label="Loading the proposed changes">
        <Skeleton aria-hidden="true">
          <SkeletonItem size={24} />
          <SkeletonItem size={16} />
          <SkeletonItem size={16} />
        </Skeleton>
      </div>
    );
  }
  if (view.kind === 'failed' || !proposal) {
    return (
      <div className={styles.status}>
        <MessageBar intent="error" role="alert">
          <MessageBarBody>{view.kind === 'failed' ? view.message : CONFIRM_MESSAGES.malformed}</MessageBarBody>
        </MessageBar>
      </div>
    );
  }

  const blockers = saveBlockers(proposal, selection);
  const saving = phase === 'saving';
  const cancelling = phase === 'cancelling';
  const locked = saving || cancelling || stale || uncertain || closed !== null;
  const saveDisabled = locked || blockers.length > 0;
  const hintText = stale
    ? STALE_HINT
    : uncertain
      ? CONFIRM_MESSAGES.saveMaybeSavedHint
      : closed === 'already-saved'
        ? CONFIRM_MESSAGES.saveAlreadySavedHint
        : closed === 'gone'
          ? CONFIRM_MESSAGES.saveGoneHint
          : blockers.length > 0 && !saving && !cancelling
        ? blockers.map(b => BLOCKER_TEXT[b]).join(' ')
        : null;
  const typeWord = TYPE_LABEL[proposal.recordType];
  const hasFile = proposal.files.length > 0;
  const question = fileQuestion(proposal.recordType, proposal.files.length);

  return (
    <div role="list">
      <RecordCardShell
        icon={<RecordTypeIcon recordType={proposal.recordType} />}
        ariaLabel={`${typeWord} changes to confirm`}
        primaryContent={
          <div className={styles.headerText}>
            {proposal.recordNumber ? <span className={styles.number}>{proposal.recordNumber}</span> : null}
            <h2 className={styles.title}>{proposal.recordTitle ?? `Proposed changes to this ${typeWord.toLowerCase()}`}</h2>
            {proposal.recordTitle ? <span className={styles.number}>Proposed changes</span> : null}
          </div>
        }
        secondaryContent={
          <div className={styles.body}>
            {proposal.changes.length > 0 ? (
              <ul className={styles.rows} aria-label="Proposed changes">
                {proposal.changes.map(change => (
                  <ChangeRow key={change.field} change={change} selection={selection} locked={locked} onTick={tick} onPick={pick} />
                ))}
              </ul>
            ) : view.reading ? null : (
              <Text className={styles.hint}>There are no changes to review.</Text>
            )}

            {view.reading && proposal.stage ? <FileProgress stage={proposal.stage} /> : null}
            {view.ended ? (
              <MessageBar intent={view.ended === 'nothing_found' ? 'info' : 'warning'} role="status" aria-live="polite">
                <MessageBarBody>{END_MESSAGES[view.ended]}</MessageBarBody>
              </MessageBar>
            ) : null}

            {hasFile ? (
              <>
                <Text className={styles.files}>{`Attached: ${proposal.files.map(f => f.name).join(', ')}`}</Text>
                <Field label={question}>
                  <RadioGroup
                    layout="horizontal"
                    disabled={locked}
                    value={selection.saveFile === null ? '' : selection.saveFile ? 'yes' : 'no'}
                    onChange={(_, data) => setSelection(s => ({ ...s, saveFile: data.value === 'yes' }))}
                  >
                    <Radio value="yes" label="Yes" />
                    <Radio value="no" label="No" />
                  </RadioGroup>
                </Field>
              </>
            ) : null}

            {notice ? (
              <MessageBar intent={notice.intent} role="alert">
                <MessageBarBody>{notice.text}</MessageBarBody>
              </MessageBar>
            ) : null}

            <div className={styles.actions}>
              <Button
                appearance="primary"
                disabledFocusable={saveDisabled}
                aria-describedby={saveDisabled && hintText ? hintId : undefined}
                aria-busy={saving || undefined}
                icon={saving ? <Spinner size="tiny" aria-hidden="true" /> : undefined}
                onClick={() => void save()}
              >
                {saving ? SAVING_LABEL : SAVE_LABEL}
              </Button>
              <Button
                appearance="secondary"
                icon={<DismissRegular />}
                disabledFocusable={saving || cancelling}
                onClick={() => void cancel()}
              >
                {CANCEL_LABEL}
              </Button>
              <Button appearance="subtle" icon={<OpenRegular />} onClick={() => void open()}>
                {OPEN_LABEL}
              </Button>
            </div>
            {saveDisabled && hintText ? (
              <Text id={hintId} className={styles.hint}>
                {hintText}
              </Text>
            ) : null}
            {linkFailed ? (
              <Text className={styles.hint} role="status">
                {CONFIRM_MESSAGES.linkNotOpened}
              </Text>
            ) : null}
            <Text className={styles.hint}>{NOTHING_SAVED_HINT}</Text>
          </div>
        }
      />
    </div>
  );
}
