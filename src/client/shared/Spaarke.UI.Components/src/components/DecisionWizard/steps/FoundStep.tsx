/**
 * FoundStep - the first step (its stepper label is "What was found"): the finding as the heading (the rule's short name,
 * else the Signal's title, else the subject; owner decision D-227), a meta line (the subject when it adds something, the
 * timing, the core record), the rule's sentence (literal), the evidence behind it, how it was determined, and the other
 * open items on the same core record in the same lane. The step has no "What was found" heading: the finding is the heading.
 *
 * D-23: the sentence stays literal and carries no witness value; the values are EVIDENCE LINES (FR-48). A closed item shows the
 * Decision Record's fact snapshot - the facts as they stood when the record was written - NOT today's data. A fact that is
 * missing renders as Missing, never as zero (H-5; `EvidenceLine` owns that). "The matter" is the item's CORE record, whatever
 * its type (D-34); a Not filed item (D-35) has no core and shows no other items. The subject's name is a link that opens the
 * record in a modal above the wizard when the host provides `openRecord` and the subject has an id (D-182); the wizard keeps
 * its place and its typed values. Otherwise it is plain text.
 *
 * Two optional seams for a host that cannot hold every line or open a record in a modal (the MCP widget): `evidenceLinks` gives an evidence
 * line that names a record (`ref` = `{table}:{guid}`, as the evaluator writes it) an "Open in Spaarke" link through `openRecord`, and
 * `item.evidenceTruncation` says "Showing N of M" under the lines. A line the server withheld never links. Absent: neither, as before.
 * Owner 2026-12-11: a line that names a DOCUMENT (`sprk_document:{guid}`, e.g. the intake approval's redline and submitted document) links
 * whenever the host can open a record, with or without `evidenceLinks`, so the reviewer can open what they approve in one click; every
 * other line keeps the seam's rule.
 */

import * as React from 'react';
import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Badge,
  Body1,
  Button,
  Caption1,
  Link,
  MessageBar,
  MessageBarBody,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';
import { cleanGuid } from '../../../utils/guid';
import { EvidenceLine } from '../../ConsoleKit/EvidenceLine';
import { composeIssueLine } from '../../Worklist/composeIssueLine';
import { coreNumberToShow } from '../decisionDisplay';
import { useDecisionItem } from '../decisionItemContext';
import { refusedEditLabel } from '../refusedEditLabels';
import type { DecisionEvidenceRef } from '../decisionWizardTypes';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalL },
  header: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  meta: { color: tokens.colorNeutralForeground3 },
  sentence: {
    margin: 0,
    paddingLeft: tokens.spacingHorizontalM,
    borderLeft: `${tokens.strokeWidthThick} solid ${tokens.colorNeutralStroke1}`,
    color: tokens.colorNeutralForeground1,
  },
  section: { display: 'flex', flexDirection: 'column', rowGap: tokens.spacingVerticalXS },
  clause: { display: 'flex', flexDirection: 'column', paddingBlock: tokens.spacingVerticalXS },
  formal: { fontFamily: tokens.fontFamilyMonospace, color: tokens.colorNeutralForeground3 },
  otherList: { margin: 0, paddingLeft: tokens.spacingHorizontalXL },
  lineLink: { alignSelf: 'flex-start' },
  // The edits left to make by hand (intake approval item, task 015b): a count, a short list, and the cap note.
  byHand: {
    display: 'flex',
    flexDirection: 'column',
    rowGap: tokens.spacingVerticalXS,
    padding: tokens.spacingVerticalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  byHandList: { margin: 0, paddingLeft: tokens.spacingHorizontalXL },
  // The claim prerequisite (task 025): a prompt, one button and the answer.
  claim: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'flex-start',
    rowGap: tokens.spacingVerticalS,
    padding: tokens.spacingVerticalM,
    borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
});

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const LOGICAL_NAME = /^[a-z][a-z0-9_]*$/;

/**
 * The record an evidence line names: its `ref` is `{table}:{guid}` (`SignalEvaluator`). Anything else (a snapshot, a ref that is not
 * that shape) names no record, so it gets no link: the type is never guessed.
 */
function evidenceTarget(ref: string): { entity: string; id: string } | null {
  const at = ref.indexOf(':');
  if (at <= 0) return null;
  const entity = ref.slice(0, at).trim().toLowerCase();
  const id = cleanGuid(ref.slice(at + 1));
  return LOGICAL_NAME.test(entity) && GUID.test(id) ? { entity, id } : null;
}

/**
 * The record tables whose evidence lines link without the `evidenceLinks` seam (owner 2026-12-11): a document opens its own form, and so
 * does the run's clause table (`sprk_analysis`). Both only when the line carries its label (see {@link evidenceLinkTarget}).
 */
const ALWAYS_LINKED_ENTITIES: ReadonlySet<string> = new Set(['sprk_document', 'sprk_analysis']);

/**
 * The record an evidence line links to: none for a withheld line or with no host to open it; a document or clause table always, but only
 * when the line has a label (a line whose label was cleared, for a secure-family difference, renders unlinked: no label, no link); else only
 * under the seam.
 */
function evidenceLinkTarget(
  e: DecisionEvidenceRef,
  canOpen: boolean,
  evidenceLinks: boolean | undefined
): { entity: string; id: string } | null {
  if (!canOpen || e.withheld) return null;
  const target = evidenceTarget(e.ref);
  if (!target) return null;
  if (evidenceLinks) return target;
  return ALWAYS_LINKED_ENTITIES.has(target.entity) && !!e.text?.trim() ? target : null;
}

/** A predicate path the evaluator cites on an evidence line (`all[0]`, `any[2]`, `all[0].path`, `when`): internal, never shown as it is. */
const PREDICATE_PATH = /^(?:(?:all|any|none)\[\d+\](?:\.[\w[\]]+)*|when)$/i;

/**
 * What an evidence line says it tested, in words. The server cites the clause by its path (`all[N]`); the rule's description
 * has the same clause in words under that id, so the line shows that. A path the description does not hold reads as a
 * generic "a condition of this rule" (never the path itself); any other text is already words and is shown as it is.
 */
function clauseInWords(clause: string | undefined, described: ReadonlyMap<string, string>): string | undefined {
  const id = clause?.trim();
  if (!id) return undefined;
  const words = described.get(id)?.trim();
  if (words) return words;
  return PREDICATE_PATH.test(id) ? 'a condition of this rule' : id;
}

/**
 * A witness line that names a row (`ref` = `{table}:{guid}`) and is not withheld, but whose display text is empty (a communication
 * with no subject): the row exists, so the line must not read "Missing". Says what is blank, by the kind of record. A line with no
 * row ref, a Missing tier, or withheld text is not a witness with a blank title and keeps what it was.
 */
function blankTitleOf(kind: string): string {
  const k = kind
    .trim()
    .toLowerCase()
    .replace(/^sprk_/, '');
  if (k === 'communication') return '(no subject)';
  if (k === 'budgetrevision') return '(no name)';
  return '(no title)';
}

function witnessText(e: DecisionEvidenceRef): string | null {
  if (e.text?.trim() || e.withheld) return e.text;
  return e.tier !== 'Missing' && !e.subject && evidenceTarget(e.ref) ? blankTitleOf(e.kind) : e.text;
}

export const FoundStep: React.FC = () => {
  const { item, plan, resolution, closedIds, today, openRecord, evidenceLinks, claim } = useDecisionItem();
  // Task 015b: the edits left to make by hand (an intake approval item); none, nothing shows.
  const refusedEdits = plan.refusedEdits && plan.refusedEdits.count > 0 ? plan.refusedEdits : null;
  // Items closed in this session (recorded here, or resolved by Also resolve) are no longer open.
  const otherOpen = item.otherOpenItems.filter(o => !closedIds.has(o.signalId));
  const styles = useStyles();
  const line = composeIssueLine(item.row, today);
  const closed = resolution != null;
  const evidence = resolution?.factSnapshot ?? item.evidence;
  // The note is about the item's own lines: a closed item shows its stored snapshot, which the host does not bound.
  const truncation = !resolution?.factSnapshot ? (item.evidenceTruncation ?? null) : null;
  const clauses = plan.ruleDescription?.clauses ?? [];
  const clauseWords = new Map(clauses.map(c => [c.clauseId, c.text] as const));
  const coreName = item.core?.name?.trim() || null;
  const coreNumber = coreNumberToShow(item.core);
  const numberSuffix = coreNumber ? ` (${coreNumber})` : '';
  const coreLabel = item.core?.typeLabel?.trim() || 'record';
  const coreType = item.core?.recordType.trim() || '';
  const coreId = item.core?.recordId.trim() || '';
  // D-182: the subject is a link only when the host can open it and the subject has an entity and an id.
  const canOpenSubject = openRecord != null && coreName != null && coreType !== '' && coreId !== '';
  // A host that refuses to open the record says so, once, until an open succeeds (a click that does nothing reads as a dead link).
  const [openFailed, setOpenFailed] = React.useState(false);
  const itemId = item.row.signalId;
  React.useEffect(() => setOpenFailed(false), [itemId]);
  const open = (entity: string, id: string) => {
    if (!openRecord) return;
    const failed = (err: unknown) => {
      console.warn('[DecisionWizard] openRecord failed', err);
      setOpenFailed(true);
    };
    // The record opens in a platform modal above the wizard (or wherever the host sends it); a failure to open changes nothing but the note.
    try {
      void Promise.resolve(openRecord(entity, id)).then(() => setOpenFailed(false), failed);
    } catch (err) {
      // The wizard keeps its place.
      // eslint-disable-next-line no-restricted-syntax -- opening the record is a convenience link; the wizard keeps its step and values, and the failure is logged and shown
      failed(err);
    }
  };
  const openSubject = () => open(coreType, coreId);
  // The subject's name goes in the meta line only when it adds something: not when it is the finding, nor the core record's name.
  const subjectName = line.headline !== line.finding && line.headline !== coreName ? line.headline : null;
  const metaParts: React.ReactNode[] = [
    ...[subjectName, line.timing.text].filter(Boolean),
    coreName ? (
      canOpenSubject ? (
        <React.Fragment key="subject">
          {coreLabel}: <Link onClick={openSubject}>{coreName}</Link>
          {numberSuffix}
        </React.Fragment>
      ) : (
        `${coreLabel}: ${coreName}${numberSuffix}`
      )
    ) : (
      'Not filed on a record'
    ),
  ];

  return (
    <div className={styles.root} data-testid="step-found">
      <div className={styles.header}>
        <Text as="h2" size={500} weight="semibold" data-testid="found-finding">
          {line.finding}
        </Text>
        <Caption1 className={styles.meta} data-testid="found-meta">
          {metaParts.map((part, i) => (
            <React.Fragment key={i}>
              {i > 0 ? ' · ' : null}
              {part}
            </React.Fragment>
          ))}
        </Caption1>
      </div>

      {claim && !closed ? (
        <div className={styles.claim} data-testid="claim-prerequisite">
          {claim.satisfied ? (
            <Caption1 className={styles.meta} data-testid="claim-held">
              Claimed by you
            </Caption1>
          ) : claim.claimedByOther ? (
            <Body1 data-testid="claim-other">
              {claim.claimedByName ? `Claimed by ${claim.claimedByName}.` : 'Claimed by someone else.'}
            </Body1>
          ) : (
            <>
              <Body1>
                {claim.canClaim
                  ? 'Claim this item before you decide it.'
                  : claim.callerCanClaim
                    ? 'Claim this item in Spaarke before you decide it.'
                    : "Someone in the request's legal team must claim this item before it is decided."}
              </Body1>
              {claim.canClaim ? (
                <Button
                  appearance="primary"
                  disabled={claim.running}
                  icon={claim.running ? <Spinner size="tiny" /> : undefined}
                  onClick={claim.run}
                  data-testid="claim-button"
                >
                  Claim
                </Button>
              ) : null}
            </>
          )}
          {claim.failure ? (
            <MessageBar intent="error" role="status" data-testid="claim-failure">
              <MessageBarBody>{claim.failure}</MessageBarBody>
            </MessageBar>
          ) : null}
        </div>
      ) : null}

      {refusedEdits && !closed ? (
        <div className={styles.byHand} data-testid="by-hand">
          <Text weight="semibold" data-testid="by-hand-heading">
            Changes to make by hand ({refusedEdits.count})
          </Text>
          <Caption1 className={styles.meta}>
            These changes could not be placed in the document, so the copy you approve does not contain them.
          </Caption1>
          <ul className={styles.byHandList}>
            {refusedEdits.edits.map((edit, i) => (
              <li key={`${edit.index}-${edit.code}-${i}`} data-testid="by-hand-edit">
                {/* The edit's plan index is deliberately not shown: it is not the clause table's row number (1..N). */}
                <Body1>
                  {/* Task 021c-3: a run with several subject documents names the document; one subject shows exactly as before. */}
                  {typeof edit.subject === 'number' ? `Document ${edit.subject + 1}: ` : null}
                  {edit.topicId ? edit.topicId : 'Topic not named'}
                  {' - '}
                  {refusedEditLabel(edit.code)}
                </Body1>
              </li>
            ))}
          </ul>
          {refusedEdits.shown < refusedEdits.count ? (
            <Caption1 className={styles.meta} data-testid="by-hand-capped" role="status">
              Showing {refusedEdits.shown} of {refusedEdits.count}. The clause table filed with the outputs lists every
              one.
            </Caption1>
          ) : null}
        </div>
      ) : null}

      {plan.refusedEditsNote && !refusedEdits && !closed ? (
        <Caption1 className={styles.meta} data-testid="by-hand-not-listed">
          {plan.refusedEditsNote}
        </Caption1>
      ) : null}

      {item.sentence ? (
        <blockquote className={styles.sentence} data-testid="rule-sentence">
          <Body1>{item.sentence}</Body1>
        </blockquote>
      ) : null}

      <div className={styles.section} data-testid="evidence">
        <Text weight="semibold">Evidence</Text>
        {closed && resolution.factSnapshot ? (
          <Caption1 className={styles.meta} data-testid="snapshot-note">
            The facts as they stood when this was recorded, not today&apos;s data.
          </Caption1>
        ) : null}
        {evidence.length === 0 ? (
          // Nothing shown is not "nothing recorded" when the host could not bring the lines (the note below says so).
          truncation ? null : (
            <Caption1 className={styles.meta}>No evidence was recorded for this item.</Caption1>
          )
        ) : (
          evidence.map((e, i) => {
            // A withheld line is on a record the reader may not see: it never links.
            const target = evidenceLinkTarget(e, openRecord != null, evidenceLinks);
            return (
              <EvidenceLine
                key={`${e.kind}-${e.ref}-${i}`}
                tier={e.tier}
                text={witnessText(e)}
                subject={e.subject}
                withheld={e.withheld}
                source={e.source}
                // A witness line's date is the date of the record it names (the email, the invoice), not when the item was
                // evaluated: it reads "dated", and a line with no value to date shows no date.
                asOf={witnessText(e)?.trim() || e.withheld ? e.asOf : undefined}
                asOfLabel="dated"
                clause={clauseInWords(e.clause, clauseWords)}
                actions={
                  target ? (
                    <Link
                      className={styles.lineLink}
                      aria-label={e.text ? `Open in Spaarke: ${e.text}` : undefined}
                      onClick={() => open(target.entity, target.id)}
                    >
                      Open in Spaarke
                    </Link>
                  ) : undefined
                }
              />
            );
          })
        )}
        {openFailed ? (
          <Caption1 className={styles.meta} data-testid="open-record-failed" role="status">
            Could not open the record in Spaarke.
          </Caption1>
        ) : null}
        {truncation ? (
          <Caption1 className={styles.meta} data-testid="evidence-truncated" role="status">
            {truncation.total != null && truncation.total > evidence.length
              ? `Showing ${evidence.length} of ${truncation.total} evidence lines.`
              : evidence.length === 0
                ? 'The evidence for this item is too large to show here.'
                : `Showing the first ${evidence.length} evidence lines; more are not shown.`}
            {truncation.openAll ? (
              <>
                {' '}
                <Link onClick={truncation.openAll}>Open in Spaarke</Link>
              </>
            ) : null}
          </Caption1>
        ) : null}
      </div>

      {clauses.length > 0 ? (
        <Accordion collapsible data-testid="how-determined">
          <AccordionItem value="how">
            <AccordionHeader>How this was determined</AccordionHeader>
            <AccordionPanel>
              {clauses.map(c => (
                <div key={c.clauseId} className={styles.clause}>
                  <Body1>{c.text}</Body1>
                  {c.formal ? <Caption1 className={styles.formal}>{c.formal}</Caption1> : null}
                </div>
              ))}
            </AccordionPanel>
          </AccordionItem>
        </Accordion>
      ) : null}

      {!closed && item.core && otherOpen.length > 0 ? (
        <div className={styles.section} data-testid="other-open-items">
          <Text weight="semibold">
            Other open {plan.lane} items{coreName ? ` on ${coreName}` : ''}{' '}
            <Badge appearance="tint" color="informative" size="small">
              {otherOpen.length}
            </Badge>
          </Text>
          <ul className={styles.otherList}>
            {otherOpen.map(o => {
              const l = composeIssueLine(o, today);
              return (
                <li key={o.signalId}>
                  <Body1>{l.headline}</Body1>
                  <Caption1 className={styles.meta}>
                    {' '}
                    {[l.ruleShortName, l.timing.text].filter(Boolean).join(' · ')}
                  </Caption1>
                </li>
              );
            })}
          </ul>
        </div>
      ) : null}
    </div>
  );
};
