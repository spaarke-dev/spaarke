/**
 * DocketReviewCardParts - the three parts of a review card (spaarke-rules-engine-r1 task 600, FR-36): where the suggestion came from
 * with the positions its facts were read at, the facts with their grounding, and the Tasks the engine would create: the ones the
 * decision would bring now, which the person chooses from (`DocketTaskChoice`), or without that answer the ones of the stored plan.
 *
 * The card's answer carries positions, not text, so a position is what is highlighted. ADR-021: Fluent v9 and tokens only.
 */
import * as React from 'react';
import {
  Badge,
  Button,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { DocketTaskChoice, RULE_ASSURANCE_NOT_VERIFIED } from '@spaarke/ui-components';
import {
  DATE_PASSED_TEXT,
  PREVIEW_TEXT,
  WITHHELD_VALUE_TEXT,
  channelLabel,
  evidenceLabel,
  factLabels,
  isWithheld,
  planNote,
  plannedTasks,
  positionLabel,
  sourceLabel,
  sourceRecord,
  todayIso,
  type PlannedTask,
  type ReviewCard,
} from './DocketReviewQueueWidgetModel';
import { useName, type ReviewNames } from './DocketReviewQueueWidgetNames';
import type { CardPreview } from './DocketReviewCardPreview';

export const NO_POSITION_TEXT = 'No position in a source.';
export const READING_TEXT = 'Reading...';

const useStyles = makeStyles({
  part: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS, minWidth: 0 },
  list: {
    listStyleType: 'none',
    margin: 0,
    padding: 0,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
  },
  item: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXXS,
    minWidth: 0,
    overflowWrap: 'anywhere',
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingLeft: tokens.spacingHorizontalM,
    paddingRight: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
  },
  line: {
    display: 'flex',
    flexWrap: 'wrap',
    alignItems: 'center',
    columnGap: tokens.spacingHorizontalS,
    rowGap: tokens.spacingVerticalXXS,
  },
  position: {
    alignSelf: 'flex-start',
    paddingLeft: tokens.spacingHorizontalXS,
    paddingRight: tokens.spacingHorizontalXS,
    borderRadius: tokens.borderRadiusSmall,
    backgroundColor: tokens.colorPaletteYellowBackground2,
    color: tokens.colorNeutralForeground1,
    fontSize: tokens.fontSizeBase200,
  },
  meta: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  withheld: { color: tokens.colorNeutralForeground3, fontStyle: 'italic' },
});

export interface CardSourceProps {
  card: ReviewCard;
  openRecord?: (entityName: string, id: string) => void;
}

export const CardSource: React.FC<CardSourceProps> = ({ card, openRecord }) => {
  const styles = useStyles();
  return (
    <section className={styles.part} aria-label="Source">
      <Text as="h3" weight="semibold">
        Source
      </Text>
      <ul className={styles.list}>
        {card.sources.map((source, index) => {
          const record = sourceRecord(source.signalRef);
          const label = `${channelLabel(source.channel)}${source.receivedOn ? ` received ${source.receivedOn}` : ''}`;
          return (
            <li key={`${source.signalRef ?? source.channel}-${index}`} className={styles.item}>
              <div className={styles.line}>
                <Text>{label}</Text>
                {record && openRecord ? (
                  <Button size="small" onClick={() => openRecord(record.entityName, record.id)}>
                    {record.entityName === 'sprk_communication' ? 'Open the email' : 'Open the document'}
                  </Button>
                ) : null}
              </div>
            </li>
          );
        })}
      </ul>
      {card.sourceDocumentId && openRecord ? (
        <div>
          <Button size="small" onClick={() => openRecord('sprk_document', card.sourceDocumentId as string)}>
            Open the source document
          </Button>
        </div>
      ) : null}
      {card.evidence.length > 0 ? (
        <ul className={styles.list} aria-label="Evidence">
          {card.evidence.map((span, index) => (
            <li key={`${span.factName}-${span.sourceRef}-${span.start}-${index}`} className={styles.line}>
              <Text size={200}>{evidenceLabel(span, card.facts)}</Text>
              <mark className={styles.position}>{positionLabel(span)}</mark>
              <Text className={styles.meta}>{sourceLabel(span.sourceRef, card.sources)}</Text>
            </li>
          ))}
        </ul>
      ) : null}
    </section>
  );
};

export const CardFacts: React.FC<{ card: ReviewCard }> = ({ card }) => {
  const styles = useStyles();
  const labels = factLabels(card.facts);
  return (
    <section className={styles.part} aria-label="Facts">
      <Text as="h3" weight="semibold">
        Facts
      </Text>
      {card.facts.length === 0 ? <Text className={styles.meta}>No facts were extracted.</Text> : null}
      <ul className={styles.list}>
        {card.facts.map((fact, index) => (
          <li key={`${fact.name}-${index}`} className={styles.item} data-testid="docket-review-fact">
            <Text className={styles.meta}>{labels[index]}</Text>
            {isWithheld(fact.valueState) ? (
              <Text className={styles.withheld}>{WITHHELD_VALUE_TEXT}</Text>
            ) : (
              <>
                <Text weight="semibold">{fact.value}</Text>
                {fact.grounding ? (
                  <Text className={styles.meta}>
                    {sourceLabel(fact.grounding.sourceRef, card.sources)}, {positionLabel(fact.grounding)}
                  </Text>
                ) : (
                  <Text className={styles.meta}>{NO_POSITION_TEXT}</Text>
                )}
              </>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
};

const PlannedTaskRow: React.FC<{ task: PlannedTask; names: ReviewNames; today: string }> = ({ task, names, today }) => {
  const styles = useStyles();
  const code = task.typeCode;
  const name = useName(code, () => names.type(code as string));
  return (
    <li className={styles.item} data-testid="docket-review-planned-task">
      <div className={styles.line}>
        <Text weight="semibold">{name ?? code ?? 'Task'}</Text>
        <Text>{task.dueDate ? `Due ${task.dueDate}` : 'No due date'}</Text>
        {task.dueDate && task.dueDate < today ? (
          <Badge appearance="tint" color="danger" shape="rounded">
            {DATE_PASSED_TEXT}
          </Badge>
        ) : null}
      </div>
      <Text className={styles.meta}>
        {[
          task.finalDueDate ? `Final date ${task.finalDueDate}` : null,
          task.ruleKey ? `Rule ${task.ruleKey}${task.ruleVersion !== null ? ` v${task.ruleVersion}` : ''}` : null,
        ]
          .filter(Boolean)
          .join(' · ')}
      </Text>
    </li>
  );
};

export interface CardPlanProps {
  card: ReviewCard;
  names: ReviewNames;
  /** What the decision would bring, and the person's choice of it. */
  tasks: CardPreview;
  /** The element that says why the preview is not there: it is being read, or could not be. */
  stateId: string;
  /** What to say of a preview that could not be read; null for nothing. */
  failureText: string | null;
  /** Offers to read again. */
  onRetry?: () => void;
  /** True while the choices can't be changed. */
  disabled: boolean;
  missingAt: readonly string[];
  focusOn: { taskId: string; count: number } | null;
}

export const CardPlan: React.FC<CardPlanProps> = ({
  card,
  names,
  tasks: { preview, upToDate, loading, changed, choices, setChoices },
  stateId,
  failureText,
  onRetry,
  disabled,
  missingAt,
  focusOn,
}) => {
  const styles = useStyles();
  const tasks = React.useMemo(() => plannedTasks(card.plan), [card.plan]);
  const note = planNote(card.plan);
  const today = todayIso();
  const section = React.useRef<HTMLElement>(null);
  return (
    <section ref={section} tabIndex={-1} className={styles.part} aria-label="Deadlines this would create">
      <div className={styles.line}>
        <Text as="h3" weight="semibold">
          Deadlines this would create
        </Text>
        {(preview?.tasks ?? tasks).length > 0 ? (
          <Badge appearance="tint" color="warning" shape="rounded">
            {RULE_ASSURANCE_NOT_VERIFIED}
          </Badge>
        ) : null}
      </div>
      <Text className={styles.meta}>{PREVIEW_TEXT}</Text>
      <div id={stateId} role="status" data-testid="docket-review-preview-state">
        {loading ? <Spinner size="tiny" label={READING_TEXT} /> : null}
        {failureText ? (
          <MessageBar intent="warning">
            <MessageBarBody>{failureText}</MessageBarBody>
          </MessageBar>
        ) : null}
      </div>
      {failureText && onRetry ? (
        <div>
          <Button
            size="small"
            disabledFocusable={disabled}
            onClick={() => {
              // The button goes away with the failure.
              section.current?.focus();
              onRetry();
            }}
          >
            Try again
          </Button>
        </div>
      ) : null}
      {preview ? (
        <DocketTaskChoice
          preview={preview}
          choices={choices}
          onChange={setChoices}
          changed={changed}
          outdated={!upToDate}
          disabled={disabled}
          missingAt={missingAt}
          focusOn={focusOn}
          today={today}
        />
      ) : (
        <>
          {tasks.length > 0 ? (
            <ul className={styles.list}>
              {tasks.map(task => (
                <PlannedTaskRow key={task.key} task={task} names={names} today={today} />
              ))}
            </ul>
          ) : null}
          {note ? <Text>{note}</Text> : null}
        </>
      )}
    </section>
  );
};
