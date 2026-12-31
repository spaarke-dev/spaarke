/**
 * DocketTimelineWidgetView - the docket timeline of a right or a family (spaarke-rules-engine-r1 task 601, FR-12, FR-20, FR-27, FR-37).
 *
 * Shows, from the timeline route (task 420), the right's recorded Actions and Tasks and - when "Show projected items" is on - the items
 * the rules would create, as one vertical timeline in date order, then the possible next steps and the notes about the projection. A
 * family view is the members' timelines merged in date order, each row naming its member. An engine Task opens the provenance side
 * panel (task 419 through `RuleProvenancePanel`).
 *
 * Projected items are never docketed deadlines: each is drawn with a dashed outline AND labelled "Projected" in text (not by colour
 * alone), an estimated one also says "Estimated", and one dated before the as-of date says only "Check: may be overdue". The model
 * (`DocketTimelineWidgetModel.ts`) holds those rules.
 *
 * The Tasks a person left out when recording an Action are a group of their own under the entries, never among the coming Tasks and in no
 * count. Why one was left out is read only when the reader opens it, is plain text, and is kept only while it is open.
 *
 * Access is the server's: every read is as the caller. A right or family the caller may not read is "not available" (never partial
 * data), and the family route's 503 before an IP family source exists is "not available yet" (never an empty timeline). Nothing here
 * counts records the caller cannot see.
 *
 * ADR-021: tokens only. ADR-012: data through the injected `RulesReadService`. React 19, NOT PCF-safe.
 */
import * as React from 'react';
import {
  Badge,
  Button,
  MessageBar,
  MessageBarBody,
  Spinner,
  Switch,
  Text,
  makeStyles,
  mergeClasses,
  shorthands,
  tokens,
} from '@fluentui/react-components';
import {
  FAMILY_UNAVAILABLE_CODE,
  RULE_ASSURANCE_NOT_VERIFIED,
  RULE_LEFT_OUT_TEXT,
  RuleProvenancePanel,
  thinScrollbarStyle,
  type RuleFamilyTimeline,
  type RuleLeftOutReason,
  type RuleRightTimeline,
  type RulesReadFailure,
  type RulesReadService,
} from '@spaarke/ui-components';
import {
  ESTIMATED_LABEL,
  MAY_BE_OVERDUE_LABEL,
  PROJECTED_LABEL,
  buildLeftOut,
  buildNextSteps,
  buildNotes,
  buildRows,
  type LeftOutRow,
  type TimelineRow,
  type TimelineTarget,
} from './DocketTimelineWidgetModel';

export interface DocketTimelineWidgetViewProps {
  target: TimelineTarget;
  service: RulesReadService;
  className?: string;
}

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'row', width: '100%', height: '100%', minWidth: 0, minHeight: 0 },
  main: {
    flex: '1 1 auto',
    minWidth: 0,
    overflowY: 'auto',
    boxSizing: 'border-box',
    paddingTop: tokens.spacingVerticalM,
    paddingBottom: tokens.spacingVerticalM,
    paddingLeft: tokens.spacingHorizontalL,
    paddingRight: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    ...thinScrollbarStyle,
  },
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    columnGap: tokens.spacingHorizontalM,
    flexWrap: 'wrap',
  },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalS,
  },
  item: {
    position: 'relative',
    paddingLeft: tokens.spacingHorizontalXXL,
    // The vertical rail of the timeline.
    '::before': {
      content: '""',
      position: 'absolute',
      left: tokens.spacingHorizontalS,
      top: 0,
      bottom: `calc(-1 * ${tokens.spacingVerticalS})`,
      borderLeftWidth: tokens.strokeWidthThick,
      borderLeftStyle: 'solid',
      borderLeftColor: tokens.colorNeutralStroke2,
    },
  },
  dot: {
    position: 'absolute',
    left: `calc(${tokens.spacingHorizontalS} - 5px)`,
    top: tokens.spacingVerticalM,
    width: '12px',
    height: '12px',
    borderRadius: tokens.borderRadiusCircular,
    backgroundColor: tokens.colorBrandBackground,
  },
  dotProjected: {
    backgroundColor: tokens.colorNeutralBackground1,
    border: `${tokens.strokeWidthThick} dashed ${tokens.colorNeutralStroke1}`,
    boxSizing: 'border-box',
  },
  card: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXXS,
    paddingTop: tokens.spacingVerticalS,
    paddingBottom: tokens.spacingVerticalS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground1,
    boxShadow: tokens.shadow2,
  },
  cardProjected: {
    ...shorthands.borderStyle('dashed'),
    ...shorthands.borderColor(tokens.colorNeutralStroke1),
    backgroundColor: tokens.colorNeutralBackground2,
    boxShadow: 'none',
  },
  cardTop: { display: 'flex', alignItems: 'center', columnGap: tokens.spacingHorizontalS, flexWrap: 'wrap' },
  date: { fontWeight: tokens.fontWeightSemibold, fontVariantNumeric: 'tabular-nums' },
  meta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  explain: { alignSelf: 'flex-start' },
  reason: { whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  plainList: {
    margin: 0,
    paddingLeft: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXXS,
  },
});

type LoadState =
  | { kind: 'loading' }
  | { kind: 'right'; value: RuleRightTimeline }
  | { kind: 'family'; value: RuleFamilyTimeline }
  | { kind: 'failed'; failure: RulesReadFailure };

/** The empty sentence: only ever shown after a successful read. */
export const EMPTY_TIMELINE_MESSAGE = 'No Actions or Tasks are recorded yet.';
export const SHOW_PROJECTED_LABEL = 'Show projected items';

const Row: React.FC<{ row: TimelineRow; onExplain: (row: TimelineRow) => void }> = ({ row, onExplain }) => {
  const styles = useStyles();
  const { entry } = row;
  return (
    <li className={styles.item} data-testid="docket-timeline-row" data-projected={row.projected ? 'true' : 'false'}>
      <span className={mergeClasses(styles.dot, row.projected && styles.dotProjected)} aria-hidden="true" />
      <div className={mergeClasses(styles.card, row.projected && styles.cardProjected)}>
        <div className={styles.cardTop}>
          <Text className={styles.date}>{entry.date ?? 'No date'}</Text>
          <Text weight="semibold">{row.title}</Text>
          {row.projected ? (
            <Badge appearance="outline" color="informative" shape="rounded">
              {PROJECTED_LABEL}
            </Badge>
          ) : (
            <Badge appearance="tint" color="brand" shape="rounded">
              {row.statusLabel}
            </Badge>
          )}
          {row.estimated ? (
            <Badge appearance="outline" color="subtle" shape="rounded">
              {ESTIMATED_LABEL}
            </Badge>
          ) : null}
          {row.mayBeOverdue ? <Text className={styles.meta}>{MAY_BE_OVERDUE_LABEL}</Text> : null}
          {row.ruleMade ? (
            // FR-12: the assurance tier is shown wherever a rule's outcome appears. R1 has no verified tier.
            <Badge appearance="tint" color="warning" shape="rounded" data-testid="docket-timeline-draft">
              {RULE_ASSURANCE_NOT_VERIFIED}
            </Badge>
          ) : null}
        </div>
        {entry.correction ? (
          // The words say it: no colour or icon carries it alone.
          <Text data-testid="docket-timeline-correction">{entry.correction.message}</Text>
        ) : null}
        {row.createdWhen ? (
          <Text className={styles.meta} data-testid="docket-timeline-created-when">
            {row.createdWhen}
          </Text>
        ) : null}
        <Text className={styles.meta}>
          {[
            row.memberNumber !== null ? `Member ${row.memberNumber}` : null,
            row.kindLabel,
            entry.typeCode && entry.typeCode !== row.title ? entry.typeCode : null,
            entry.finalDueDate ? `Final date ${entry.finalDueDate}` : null,
            entry.completedDate ? `Completed ${entry.completedDate}` : null,
            // FR-37: a projected item has no Task to open, so its provenance (the rule that would create it) is shown inline.
            row.projectedRule
              ? `Rule ${row.projectedRule.ruleKey}${row.projectedRule.version !== null ? ` v${row.projectedRule.version}` : ''}${
                  row.projectedRule.contentHash ? ` (${row.projectedRule.contentHash.slice(0, 19)}…)` : ''
                }`
              : null,
          ]
            .filter(Boolean)
            .join(' · ')}
        </Text>
        {row.canExplain ? (
          <Button className={styles.explain} appearance="transparent" size="small" onClick={() => onExplain(row)}>
            Where did this come from?
          </Button>
        ) : null}
      </div>
    </li>
  );
};

/** The words for an answer about a reason. */
function reasonText(answer: RuleLeftOutReason | null): string {
  if (answer === null) return RULE_LEFT_OUT_TEXT.reading;
  if (answer.state === 'shown') return RULE_LEFT_OUT_TEXT.reason(answer.reason);
  return answer.state === 'none' ? RULE_LEFT_OUT_TEXT.noReason : RULE_LEFT_OUT_TEXT.cannotBeShown;
}

const LeftOutTask: React.FC<{ row: LeftOutRow; service: RulesReadService }> = ({ row, service }) => {
  const styles = useStyles();
  const [open, setOpen] = React.useState(false);
  const [answer, setAnswer] = React.useState<RuleLeftOutReason | null>(null);
  // Counts the clicks: an answer that arrives after the row was closed, or opened again, is not kept.
  const asked = React.useRef(0);

  const toggle = (): void => {
    const now = ++asked.current;
    setAnswer(null);
    setOpen(!open);
    if (open) return;
    void service.getLeftOutReason(row.task).then(result => {
      if (asked.current === now) setAnswer(result);
    });
  };
  const label = open ? RULE_LEFT_OUT_TEXT.hideReason : RULE_LEFT_OUT_TEXT.showReason;

  return (
    <li className={styles.card} data-testid="docket-timeline-left-out-task">
      <div className={styles.cardTop}>
        <Text className={styles.date}>{row.date}</Text>
        <Text weight="semibold">{row.title}</Text>
      </div>
      <Text>{row.line}</Text>
      {row.memberLabel ? <Text className={styles.meta}>{row.memberLabel}</Text> : null}
      {row.hasReason ? (
        <Button
          className={styles.explain}
          appearance="transparent"
          size="small"
          aria-expanded={open}
          aria-label={`${label}: ${row.title}, ${row.date}`}
          onClick={toggle}
        >
          {label}
        </Button>
      ) : (
        <Text className={styles.meta}>{RULE_LEFT_OUT_TEXT.noReason}</Text>
      )}
      {open ? (
        <Text role="status" className={styles.reason} data-testid="docket-timeline-left-out-reason">
          {reasonText(answer)}
        </Text>
      ) : null}
    </li>
  );
};

export const DocketTimelineWidgetView: React.FC<DocketTimelineWidgetViewProps> = ({ target, service, className }) => {
  const styles = useStyles();
  const [includeProjected, setIncludeProjected] = React.useState(true);
  const [state, setState] = React.useState<LoadState>({ kind: 'loading' });
  const [reload, setReload] = React.useState(0);
  const [explaining, setExplaining] = React.useState<TimelineRow | null>(null);

  React.useEffect(() => {
    let current = true;
    setState({ kind: 'loading' }); // Takes the whole view away, with every reason a reader has open.
    const read =
      target.kind === 'right'
        ? service
            .getRightTimeline(target.id, includeProjected)
            .then(r => (r.ok ? ({ kind: 'right', value: r.value } as const) : r))
        : service
            .getFamilyTimeline(target.id, includeProjected)
            .then(r => (r.ok ? ({ kind: 'family', value: r.value } as const) : r));
    void read.then(result => {
      if (!current) return;
      setState('ok' in result ? { kind: 'failed', failure: result } : result);
    });
    return () => {
      current = false;
    };
  }, [service, target.kind, target.id, includeProjected, reload]);

  // A different right or family closes the panel.
  React.useEffect(() => setExplaining(null), [target.kind, target.id]);

  const view = React.useMemo(() => {
    if (state.kind === 'right') {
      const { value } = state;
      const projections = [{ rightId: value.rightId, projection: value.projection }];
      return {
        rows: buildRows(value.entries, { asOf: value.asOf, includeProjected: value.includeProjected }),
        leftOut: buildLeftOut([{ rightId: value.rightId, leftOut: value.leftOutByPerson }]),
        nextSteps: buildNextSteps(projections),
        notes: buildNotes(value.diagnostics, projections),
        asOf: value.asOf,
      };
    }
    if (state.kind === 'family') {
      const { value } = state;
      const order = value.members.map(m => m.rightId);
      const projections = value.members.map(m => ({ rightId: m.rightId, projection: m.projection }));
      return {
        rows: buildRows(value.entries, {
          asOf: value.asOf,
          includeProjected: value.includeProjected,
          memberOrder: order,
        }),
        leftOut: buildLeftOut(
          value.members.map(m => ({ rightId: m.rightId, leftOut: m.leftOutByPerson })),
          order
        ),
        nextSteps: buildNextSteps(projections, order),
        notes: buildNotes(value.diagnostics, projections, order),
        asOf: value.asOf,
      };
    }
    return null;
  }, [state]);

  const failure = state.kind === 'failed' ? state.failure : null;
  const familyNotYet = failure !== null && target.kind === 'family' && failure.errorCode === FAMILY_UNAVAILABLE_CODE;
  const notAvailable = failure !== null && (failure.status === 403 || failure.status === 404);

  return (
    <div className={mergeClasses(styles.root, className)} data-testid="docket-timeline">
      <div className={styles.main}>
        <div className={styles.header}>
          <div>
            <Text as="h2" size={500} weight="semibold">
              {target.kind === 'family' ? 'Family timeline' : 'Timeline'}
            </Text>
            {view ? (
              <Text as="p" className={styles.meta}>
                As of {view.asOf}
              </Text>
            ) : null}
          </div>
          <Switch
            label={SHOW_PROJECTED_LABEL}
            checked={includeProjected}
            onChange={(_, data) => setIncludeProjected(data.checked)}
          />
        </div>

        {state.kind === 'loading' ? <Spinner size="small" label="Reading the timeline..." /> : null}

        {failure ? (
          <MessageBar intent={familyNotYet || notAvailable ? 'info' : 'error'} data-testid="docket-timeline-failure">
            <MessageBarBody>{failure.message}</MessageBarBody>
            {!familyNotYet && !notAvailable ? (
              <Button size="small" onClick={() => setReload(n => n + 1)}>
                Try again
              </Button>
            ) : null}
          </MessageBar>
        ) : null}

        {view ? (
          <>
            {view.rows.length === 0 ? (
              <Text data-testid="docket-timeline-empty">{EMPTY_TIMELINE_MESSAGE}</Text>
            ) : (
              <ol className={styles.list} aria-label="Timeline">
                {view.rows.map(row => (
                  <Row key={row.key} row={row} onExplain={setExplaining} />
                ))}
              </ol>
            )}

            {view.leftOut.length > 0 ? (
              <section
                className={styles.section}
                aria-label={RULE_LEFT_OUT_TEXT.heading}
                data-testid="docket-timeline-left-out"
              >
                <Text as="h3" weight="semibold">
                  {RULE_LEFT_OUT_TEXT.heading}
                </Text>
                <ul className={styles.list}>
                  {view.leftOut.map(row => (
                    <LeftOutTask key={row.key} row={row} service={service} />
                  ))}
                </ul>
              </section>
            ) : null}

            {view.nextSteps.length > 0 ? (
              <section className={styles.section} aria-label="Possible next steps">
                <Text weight="semibold">Possible next steps</Text>
                <ul className={styles.plainList} data-testid="docket-timeline-next-steps">
                  {view.nextSteps.map(step => (
                    <li key={step.key}>
                      <Text size={200}>
                        {step.memberLabel ? `${step.memberLabel}: ` : ''}
                        {step.text}
                        {step.ruleKey ? ` (rule ${step.ruleKey})` : ''}
                      </Text>
                    </li>
                  ))}
                </ul>
              </section>
            ) : null}

            {view.notes.length > 0 ? (
              <section className={styles.section} aria-label="Notes about projected items">
                <Text weight="semibold">Notes</Text>
                <ul className={styles.plainList} data-testid="docket-timeline-notes">
                  {view.notes.map(note => (
                    <li key={note.key}>
                      <Text size={200}>
                        {note.memberLabel ? `${note.memberLabel}: ` : ''}
                        <strong>{note.title}.</strong> {note.message}
                      </Text>
                    </li>
                  ))}
                </ul>
              </section>
            ) : null}
          </>
        ) : null}
      </div>

      <RuleProvenancePanel
        taskId={explaining?.entry.eventId ?? null}
        taskName={explaining?.title ?? null}
        service={service}
        onClose={() => setExplaining(null)}
      />
    </div>
  );
};
