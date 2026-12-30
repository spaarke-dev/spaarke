/**
 * RuleProvenancePanel - "where did this Task come from" as a side panel (spaarke-rules-engine-r1 task 601, FR-27, NFR-13).
 *
 * Reads `GET /api/rules/tasks/{id}/provenance` (task 419) through the injected `RulesReadService` and shows, for an engine Task, every
 * stamp field (rule key, version, release, content hash, engine and calendar versions, source Action, run), the rule version in
 * controlled English, the authorities it cites, and the assurance label. For a Task the engine did not create it shows its origin
 * (`manual`, `system`, ...) and no rule stamp.
 *
 * - A side panel, never a modal (docs/standards/MODAL-DECISION-CRITERIA.md): a Fluent `InlineDrawer` beside the content that opened
 *   it. The timeline stays readable and usable while it is open; nothing is trapped. Being inline, it renders in the host's own
 *   FluentProvider subtree (no portal, so no portal-theme re-wrap is needed).
 * - The assurance label is the server's. Nothing is ever shown as verified: when the server's label does not start with
 *   `RULE_ASSURANCE_NOT_VERIFIED` (or is missing), the panel shows `RULE_ASSURANCE_NOT_VERIFIED` itself.
 * - A Task the caller may not read is the same "not available" sentence as one that does not exist (uac-r2).
 *
 * ADR-012: data comes in through the injected service; no Xrm, no auth. ADR-021: tokens only. Main barrel only: not pcf-safe
 * (InlineDrawer is not on the PCF React 16 verified list).
 */

import * as React from 'react';
import {
  Badge,
  Button,
  DrawerBody,
  DrawerHeader,
  DrawerHeaderTitle,
  InlineDrawer,
  Link,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { Dismiss24Regular } from '@fluentui/react-icons';
import { thinScrollbarStyle } from '../../theme/scrollbar';
import { RULE_ASSURANCE_NOT_VERIFIED } from './rulesReadService';
import type { RuleTaskProvenance, RulesReadFailure, RulesReadService } from './rulesReadService';

export interface RuleProvenancePanelProps {
  /** The Task to explain; the panel is closed when null. */
  taskId: string | null;
  /** The read client (`createRulesReadService`). */
  service: Pick<RulesReadService, 'getTaskProvenance'>;
  /** Called when the person closes the panel. */
  onClose: () => void;
  /** A short name for the Task, shown under the title (the caller's own read of the row). */
  taskName?: string | null;
  className?: string;
}

export const NOT_ENGINE_EXPLANATION = 'This Task was not created by a rule, so it has no rule stamp.';
/** `source: unknown` is an origin this build does not know, or an engine origin with no stamp: it is never said to be "not a rule". */
export const UNKNOWN_ORIGIN_EXPLANATION = 'Where this Task came from is not known, so no rule stamp is shown.';

const useStyles = makeStyles({
  drawer: {
    width: '380px',
    maxWidth: '100%',
    borderLeftWidth: tokens.strokeWidthThin,
    borderLeftStyle: 'solid',
    borderLeftColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground1,
  },
  body: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalM,
    ...thinScrollbarStyle,
  },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  fields: {
    display: 'grid',
    gridTemplateColumns: 'max-content 1fr',
    columnGap: tokens.spacingHorizontalM,
    rowGap: tokens.spacingVerticalXXS,
    margin: 0,
  },
  term: { color: tokens.colorNeutralForeground3, fontSize: tokens.fontSizeBase200 },
  value: { margin: 0, fontSize: tokens.fontSizeBase200, overflowWrap: 'anywhere' },
  mono: { fontFamily: tokens.fontFamilyMonospace },
  explanation: {
    whiteSpace: 'pre-wrap',
    fontSize: tokens.fontSizeBase200,
    color: tokens.colorNeutralForeground1,
    margin: 0,
  },
  sources: {
    margin: 0,
    paddingLeft: tokens.spacingHorizontalL,
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
  },
  quote: { color: tokens.colorNeutralForeground3, fontStyle: 'italic', fontSize: tokens.fontSizeBase200 },
});

type PanelState =
  | { kind: 'loading' }
  | { kind: 'loaded'; value: RuleTaskProvenance }
  | { kind: 'failed'; failure: RulesReadFailure };

/** The label to show: the server's when it is a draft label, otherwise the draft label itself. Never "verified". */
export function assuranceLabelFor(provenance: RuleTaskProvenance): string {
  const label = provenance.assuranceLabel;
  return typeof label === 'string' && label.startsWith(RULE_ASSURANCE_NOT_VERIFIED)
    ? label
    : RULE_ASSURANCE_NOT_VERIFIED;
}

const Field: React.FC<{ term: string; value: React.ReactNode; mono?: boolean }> = ({ term, value, mono }) => {
  const styles = useStyles();
  return (
    <>
      <dt className={styles.term}>{term}</dt>
      <dd className={mergeClasses(styles.value, mono && styles.mono)}>{value}</dd>
    </>
  );
};

const EngineProvenance: React.FC<{ provenance: RuleTaskProvenance }> = ({ provenance }) => {
  const styles = useStyles();
  const stamp = provenance.stamp!;
  return (
    <>
      <Badge appearance="tint" color="warning" shape="rounded" data-testid="rule-provenance-assurance">
        {assuranceLabelFor(provenance)}
      </Badge>
      <section className={styles.section} aria-label="Rule stamp">
        <Text weight="semibold">Rule stamp</Text>
        <dl className={styles.fields} data-testid="rule-provenance-stamp">
          <Field term="Rule key" value={stamp.ruleKey} mono />
          <Field term="Version" value={String(stamp.ruleVersion)} />
          <Field term="Release" value={stamp.releaseId} mono />
          {stamp.contentHash ? <Field term="Content hash" value={stamp.contentHash} mono /> : null}
          {stamp.engineVersion ? <Field term="Engine version" value={stamp.engineVersion} mono /> : null}
          {stamp.calendarVersion ? <Field term="Calendar version" value={stamp.calendarVersion} mono /> : null}
          {stamp.sourceActionId ? <Field term="Source Action" value={stamp.sourceActionId} mono /> : null}
          {stamp.runId ? <Field term="Run" value={stamp.runId} mono /> : null}
          {provenance.effectiveFrom ? (
            <Field
              term="Applies"
              value={
                provenance.effectiveTo
                  ? `${provenance.effectiveFrom} to ${provenance.effectiveTo}`
                  : `from ${provenance.effectiveFrom}`
              }
            />
          ) : null}
        </dl>
      </section>
      <section className={styles.section} aria-label="What the rule says">
        <Text weight="semibold">What the rule says</Text>
        {provenance.explanation ? (
          <p className={styles.explanation} data-testid="rule-provenance-explanation">
            {provenance.explanation}
          </p>
        ) : (
          <Text size={200}>No explanation is available for this rule version.</Text>
        )}
      </section>
      <section className={styles.section} aria-label="Sources">
        <Text weight="semibold">Sources</Text>
        {provenance.sources.length === 0 ? (
          <Text size={200}>This rule version cites no sources.</Text>
        ) : (
          <ul className={styles.sources} data-testid="rule-provenance-sources">
            {provenance.sources.map((source, index) => {
              const title = [source.authorityCode, source.edition, source.locator].filter(Boolean).join(', ');
              return (
                <li key={`${source.authorityCode}-${source.locator}-${index}`}>
                  {source.url && /^https:\/\//i.test(source.url) ? (
                    <Link href={source.url} target="_blank" rel="noopener noreferrer">
                      {title}
                    </Link>
                  ) : (
                    <Text size={200}>{title}</Text>
                  )}
                  {source.quote ? <div className={styles.quote}>{source.quote}</div> : null}
                </li>
              );
            })}
          </ul>
        )}
      </section>
    </>
  );
};

const OtherProvenance: React.FC<{ provenance: RuleTaskProvenance }> = ({ provenance }) => {
  const styles = useStyles();
  return (
    <section className={styles.section} aria-label="Origin">
      <dl className={styles.fields}>
        <Field term="Origin" value={<span data-testid="rule-provenance-origin">{provenance.source}</span>} />
      </dl>
      <Text size={200}>{provenance.source === 'unknown' ? UNKNOWN_ORIGIN_EXPLANATION : NOT_ENGINE_EXPLANATION}</Text>
    </section>
  );
};

export const RuleProvenancePanel: React.FC<RuleProvenancePanelProps> = ({
  taskId,
  service,
  onClose,
  taskName,
  className,
}) => {
  const styles = useStyles();
  const [state, setState] = React.useState<PanelState>({ kind: 'loading' });

  React.useEffect(() => {
    if (taskId === null) return undefined;
    let current = true;
    setState({ kind: 'loading' });
    void service.getTaskProvenance(taskId).then(result => {
      if (!current) return;
      setState(result.ok ? { kind: 'loaded', value: result.value } : { kind: 'failed', failure: result });
    });
    return () => {
      current = false;
    };
  }, [taskId, service]);

  return (
    <InlineDrawer
      open={taskId !== null}
      position="end"
      separator
      className={mergeClasses(styles.drawer, className)}
      // InlineDrawer renders a plain div: the landmark role gives the label effect for screen readers. Not "dialog": it is not a modal.
      role="complementary"
      aria-label="Where this Task came from"
      data-testid="rule-provenance-panel"
    >
      <DrawerHeader>
        <DrawerHeaderTitle
          action={<Button appearance="subtle" aria-label="Close" icon={<Dismiss24Regular />} onClick={onClose} />}
        >
          Where this Task came from
        </DrawerHeaderTitle>
        {taskName ? <Text size={200}>{taskName}</Text> : null}
      </DrawerHeader>
      <DrawerBody className={styles.body}>
        {state.kind === 'loading' ? <Spinner size="small" label="Reading the rule..." /> : null}
        {state.kind === 'failed' ? (
          <MessageBar intent={state.failure.status === 403 || state.failure.status === 404 ? 'info' : 'error'}>
            <MessageBarBody>{state.failure.message}</MessageBarBody>
          </MessageBar>
        ) : null}
        {state.kind === 'loaded' ? (
          state.value.source === 'engine' && state.value.stamp ? (
            <EngineProvenance provenance={state.value} />
          ) : (
            <OtherProvenance provenance={state.value} />
          )
        ) : null}
      </DrawerBody>
    </InlineDrawer>
  );
};
