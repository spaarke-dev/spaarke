/**
 * The summary card (FR-09, summary mode; spaarkeai-mcp-bff-api-r3 task 013): the record-type icon, number and title in a header, a
 * FactSet-style list of the other fields the caller may read (Description, Type, Practice Area, Assigned To), Open in Spaarke, and the hint
 * for changing a field. It mirrors an Adaptive Card's layout in Fluent v9; it is NOT an Adaptive Card (FR-09b).
 *
 * The card reads its values by calling the app-only `spaarke_get_record_card` ONCE per record through the shared widget transport (the widget
 * has no network origin, no token and no Xrm). The layout is the shared `RecordCardShell` (ADR-012; it imports only React and Fluent, so the
 * bundle gains no Xrm or Dataverse module, which `widgetSurface.test.ts` checks in the built page).
 *
 * What is drawn is exactly what the tool returned (NFR-07): a field that is not in the result (secured against the caller) has no row at all.
 * A field that IS in the result with no value is a readable, blank field and says "Not set", so a user can tell Copilot to fill it. Every colour
 * is a Fluent semantic token (ADR-021), so the card follows the host's light, dark and high-contrast themes.
 */
import * as React from 'react';
import {
  Button,
  MessageBar,
  MessageBarBody,
  Skeleton,
  SkeletonItem,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { BriefcaseRegular, ClipboardTaskRegular, OpenRegular } from '@fluentui/react-icons';
import { CardIcon } from '@spaarke/ui-components/components/RecordCardShell/CardIcon';
import { RecordCardShell } from '@spaarke/ui-components/components/RecordCardShell/RecordCardShell';
import { useMcpHost } from '../../../shared/mcp/mcpHostContext';
import { useWidgetMcpTransport } from '../../../shared/mcp/widgetMcpTransport';
import {
  CARD_TOOL,
  MESSAGES,
  parseCardResult,
  type CardFailure,
  type CardField,
  type CardOutcome,
  type OpeningRecord,
  type RecordCard,
  type RecordType,
} from './cardData';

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
  facts: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    margin: 0,
  },
  fact: {
    display: 'flex',
    flexWrap: 'wrap',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalXXS,
  },
  label: {
    flex: '0 0 120px',
    margin: 0,
    color: tokens.colorNeutralForeground3,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase300,
  },
  value: {
    flex: '1 1 200px',
    minWidth: 0,
    margin: 0,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase300,
    lineHeight: tokens.lineHeightBase300,
    // A description is free text with its own line breaks and long words.
    whiteSpace: 'pre-wrap',
    overflowWrap: 'anywhere',
  },
  blank: {
    color: tokens.colorNeutralForeground3,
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
  loading: {
    display: 'flex',
    flexDirection: 'column',
    gap: tokens.spacingVerticalS,
    padding: tokens.spacingHorizontalL,
  },
});

/** How long one tool call may wait for the host before the widget gives up on an answer (the tool answers within 30 s, FR-14). */
export const CALL_TIMEOUT_MS = 45_000;

/** FR-09: the hint under the card. */
export const EDIT_HINT = "To change a field, tell Copilot, for example 'update the title to …'";
export const OPEN_LABEL = 'Open in Spaarke';
export const LINK_NOT_OPENED = 'Your host did not open that link. Open the record from the Spaarke Console.';
export const NOT_SET = 'Not set';
/** A lookup the tool sent with an id but no name (the formatted value was missing): not blank, so not "Not set". */
export const NO_NAME = '(no name)';
export const SHORTENED = '(shortened)';

/** The words the header uses for each record type (and the card's accessible name). */
export const TYPE_LABEL: Record<RecordType, string> = { matter: 'Matter', project: 'Project' };

/** The record-type icon: the Console's own pair (a briefcase for a matter, a task clipboard for a project). */
export function RecordTypeIcon({ recordType }: { recordType: RecordType }) {
  return <CardIcon>{recordType === 'matter' ? <BriefcaseRegular /> : <ClipboardTaskRegular />}</CardIcon>;
}

function FactRow({ field }: { field: CardField }) {
  const styles = useStyles();
  return (
    <div className={styles.fact}>
      <dt className={styles.label}>{field.label}</dt>
      <dd className={styles.value}>
        {field.value === null ? <span className={styles.blank}>{field.id === null ? NOT_SET : NO_NAME}</span> : field.value}
        {field.value !== null && field.truncated ? <span className={styles.blank}> {SHORTENED}</span> : null}
      </dd>
    </div>
  );
}

/** The loaded card. Exported for task 044, whose confirm mode shows the same header over the changed fields. */
export function SummaryCardView({ card }: { card: RecordCard }) {
  const styles = useStyles();
  const { openLink } = useMcpHost();
  const [linkFailed, setLinkFailed] = React.useState(false);

  const number = card.fields.find(f => f.key === 'number')?.value ?? null;
  const title = card.fields.find(f => f.key === 'title')?.value ?? null;
  // The number and title are the header; every other field the tool returned is a fact row, in the tool's order.
  const facts = card.fields.filter(f => f.key !== 'number' && f.key !== 'title');
  const link = card.consoleLink;

  const open = React.useCallback(async () => {
    if (!link) return;
    let opened = false;
    try {
      opened = await openLink(link);
    } catch {
      opened = false;
    }
    setLinkFailed(!opened);
  }, [link, openLink]);

  return (
    <div role="list">
      <RecordCardShell
        icon={<RecordTypeIcon recordType={card.recordType} />}
        ariaLabel={`${TYPE_LABEL[card.recordType]} card`}
        primaryContent={
          <div className={styles.headerText}>
            {number ? <span className={styles.number}>{number}</span> : null}
            <h2 className={styles.title}>{title ?? TYPE_LABEL[card.recordType]}</h2>
          </div>
        }
        secondaryContent={
          <div className={styles.body}>
            {facts.length > 0 ? (
              <dl className={styles.facts}>
                {facts.map(field => (
                  <FactRow key={field.key} field={field} />
                ))}
              </dl>
            ) : null}
            {link ? (
              <div className={styles.actions}>
                <Button appearance="primary" icon={<OpenRegular />} onClick={open}>
                  {OPEN_LABEL}
                </Button>
              </div>
            ) : null}
            {linkFailed ? (
              <Text className={styles.hint} role="status">
                {LINK_NOT_OPENED}
              </Text>
            ) : null}
            <Text className={styles.hint}>{EDIT_HINT}</Text>
          </div>
        }
      />
    </div>
  );
}

/** One line saying why there is no card; an ambiguous match is information (Copilot is asking which record), everything else an error. */
export function FailureBar({ failure }: { failure: CardFailure }) {
  const ambiguous = failure.kind === 'ambiguous';
  return (
    <MessageBar intent={ambiguous ? 'info' : 'error'} role={ambiguous ? 'status' : 'alert'}>
      <MessageBarBody>{failure.message}</MessageBarBody>
    </MessageBar>
  );
}

type View = { kind: 'loading' } | { kind: 'done'; outcome: CardOutcome };

/** Reads the card once per record and draws it, a skeleton while it loads, or one line saying why there is no card. */
export function SummaryCard({ record, callTimeoutMs = CALL_TIMEOUT_MS }: { record: OpeningRecord; callTimeoutMs?: number }) {
  const styles = useStyles();
  const transport = useWidgetMcpTransport({ timeoutMs: callTimeoutMs });
  const [view, setView] = React.useState<View>({ kind: 'loading' });
  const { recordType, recordId, mode } = record;

  React.useEffect(() => {
    let current = true;
    const asked: OpeningRecord = { recordType, recordId, mode };
    setView({ kind: 'loading' });
    transport
      .callTool(CARD_TOOL, { recordType, recordId })
      .then(result => parseCardResult(result, asked))
      .catch((): CardOutcome => ({ status: 'failed', kind: 'error', message: MESSAGES.malformed }))
      .then(outcome => {
        if (current) setView({ kind: 'done', outcome });
      });
    return () => {
      current = false;
    };
  }, [transport, recordType, recordId, mode]);

  if (view.kind === 'loading') {
    return (
      <div className={styles.loading} role="status" aria-busy="true" aria-label="Loading the record card">
        <Skeleton aria-hidden="true">
          <SkeletonItem size={24} />
          <SkeletonItem size={16} />
          <SkeletonItem size={16} />
        </Skeleton>
      </div>
    );
  }
  if (view.outcome.status === 'failed') {
    return <FailureBar failure={view.outcome} />;
  }
  return <SummaryCardView card={view.outcome.card} />;
}
