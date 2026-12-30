/**
 * The rule view of the rules browser (task 606, FR-39): one rule version in controlled English, with its sources, its assurance tier and the
 * Tasks each version created.
 *
 * The English text is the server's renderer output (`RuleExplainer`), shown as plain text with its line breaks and never interpreted as
 * markup. The assurance tier is the server's label, always "draft - not counsel-verified" in R1, shown as a warning badge: nothing on this
 * page is ever presented as verified.
 */

import * as React from 'react';
import { Badge, Link, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import type { ApiFailure } from '../../../_ebilling-shared/apiFailure';
import {
  NO_ACCESS_BODY,
  NO_ACCESS_TITLE,
  effectiveText,
  failureMessage,
  ipTypeLabel,
  isNoAccess,
  joinLabels,
  jurisdictionLabel,
  ruleTypeLabel,
  stageLabel,
} from '../services/model';
import { ABORTED_STATUS, type RuleDetail as RuleDetailModel, type RuleSource, type RulesBrowserApi } from '../services/rulesBrowserApi';
import { StateMessage } from './StateMessage';
import { VersionCounts } from './VersionCounts';

const useStyles = makeStyles({
  root: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalL, padding: tokens.spacingHorizontalL, minWidth: 0 },
  header: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS },
  badges: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalS, alignItems: 'center' },
  facts: {
    display: 'grid',
    gridTemplateColumns: 'max-content minmax(0, 1fr)',
    columnGap: tokens.spacingHorizontalL,
    rowGap: tokens.spacingVerticalXS,
    margin: 0,
  },
  term: { color: tokens.colorNeutralForeground2 },
  value: { margin: 0, overflowWrap: 'anywhere' },
  section: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  english: {
    margin: 0,
    padding: tokens.spacingHorizontalM,
    whiteSpace: 'pre-wrap',
    overflowWrap: 'anywhere',
    fontFamily: tokens.fontFamilyMonospace,
    fontSize: tokens.fontSizeBase200,
    lineHeight: tokens.lineHeightBase200,
    color: tokens.colorNeutralForeground1,
    backgroundColor: tokens.colorNeutralBackground3,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    borderRadius: tokens.borderRadiusMedium,
  },
  sources: { margin: 0, paddingLeft: tokens.spacingHorizontalL, display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalS },
  quote: { color: tokens.colorNeutralForeground2, fontStyle: 'italic', overflowWrap: 'anywhere' },
  note: { color: tokens.colorNeutralForeground2 },
});

/** A source link is shown as a link only when it is an http(s) address. */
const isWebUrl = (url: string): boolean => /^https?:\/\//i.test(url);

const SourceItem: React.FC<{ source: RuleSource }> = ({ source }) => {
  const s = useStyles();
  const cite = [source.authorityCode, source.edition, source.locator].filter(part => part !== null && part !== '').join(', ');
  return (
    <li data-testid="rulesbrowser-source">
      <Text weight="semibold">{cite}</Text>
      {source.quote && (
        <div>
          <Text className={s.quote}>{`"${source.quote}"`}</Text>
        </div>
      )}
      {source.url &&
        (isWebUrl(source.url) ? (
          <div>
            <Link href={source.url} target="_blank" rel="noreferrer noopener">
              {source.url}
            </Link>
          </div>
        ) : (
          <div>
            <Text size={200}>{source.url}</Text>
          </div>
        ))}
    </li>
  );
};

const Fact: React.FC<{ term: string; value: string }> = ({ term, value }) => {
  const s = useStyles();
  return (
    <>
      <dt className={s.term}>{term}</dt>
      <dd className={s.value}>{value}</dd>
    </>
  );
};

export interface RuleDetailProps {
  api: RulesBrowserApi;
  releaseId: string;
  ruleKey: string;
  version: number;
}

type State = { kind: 'loading' } | { kind: 'failed'; failure: ApiFailure } | { kind: 'ready'; rule: RuleDetailModel };

export const RuleDetail: React.FC<RuleDetailProps> = ({ api, releaseId, ruleKey, version }) => {
  const s = useStyles();
  const [state, setState] = React.useState<State>({ kind: 'loading' });
  const [attempt, setAttempt] = React.useState(0);

  React.useEffect(() => {
    const ctrl = new AbortController();
    setState({ kind: 'loading' });
    void api.getRule(releaseId, ruleKey, version, ctrl.signal).then(result => {
      if (ctrl.signal.aborted) return;
      if (result.ok) setState({ kind: 'ready', rule: result.value });
      else if (result.failure.status !== ABORTED_STATUS) setState({ kind: 'failed', failure: result.failure });
    });
    return () => ctrl.abort();
  }, [api, releaseId, ruleKey, version, attempt]);

  if (state.kind === 'loading') {
    return (
      <div className={s.root} data-testid="rulesbrowser-detail-loading">
        <Spinner size="small" label="Loading rule..." />
      </div>
    );
  }
  if (state.kind === 'failed') {
    return isNoAccess(state.failure) ? (
      <StateMessage testId="rulesbrowser-detail-no-access" title={NO_ACCESS_TITLE} body={NO_ACCESS_BODY} />
    ) : (
      <StateMessage
        testId="rulesbrowser-detail-failed"
        title="This rule can't be shown"
        body={failureMessage(state.failure)}
        actionLabel="Try again"
        onAction={() => setAttempt(a => a + 1)}
      />
    );
  }

  const rule = state.rule;
  const releaseLabel = rule.versionLabel ?? rule.releaseId;
  return (
    <article className={s.root} data-testid="rulesbrowser-detail" aria-label={rule.title || rule.ruleKey}>
      <header className={s.header}>
        <Text as="h2" size={500} weight="semibold">
          {rule.title || rule.ruleKey}
        </Text>
        <div className={s.badges}>
          <Badge appearance="tint" color="warning" data-testid="rulesbrowser-assurance">
            {rule.assuranceLabel}
          </Badge>
          <Badge appearance="outline">{ruleTypeLabel(rule.ruleType)}</Badge>
        </div>
      </header>

      <dl className={s.facts} data-testid="rulesbrowser-facts">
        <Fact term="Rule" value={`${rule.ruleKey}, version ${rule.version}`} />
        <Fact term="Jurisdiction" value={joinLabels(rule.jurisdictions, jurisdictionLabel) || 'Not stated'} />
        <Fact term="IP type" value={joinLabels(rule.ipTypes, ipTypeLabel) || 'Not stated'} />
        {rule.stage && <Fact term="Stage" value={stageLabel(rule.stage)} />}
        <Fact term="Rule family" value={rule.triggers.join(', ') || 'Not stated'} />
        <Fact term="In force" value={effectiveText(rule.effectiveFrom, rule.effectiveTo)} />
        <Fact term="Release" value={releaseLabel} />
      </dl>

      <section className={s.section} aria-label="The rule in plain English">
        <Text weight="semibold" as="h3">
          The rule in plain English
        </Text>
        <pre className={s.english} data-testid="rulesbrowser-english">
          {rule.explanation}
        </pre>
      </section>

      <section className={s.section} aria-label="Sources">
        <Text weight="semibold" as="h3">
          Sources
        </Text>
        {rule.sources.length === 0 ? (
          <Text className={s.note} data-testid="rulesbrowser-no-sources">
            This rule cites no sources.
          </Text>
        ) : (
          <ul className={s.sources} data-testid="rulesbrowser-sources">
            {rule.sources.map((source, i) => (
              <SourceItem key={`${source.authorityCode}:${source.locator}:${i}`} source={source} />
            ))}
          </ul>
        )}
      </section>

      <VersionCounts api={api} ruleKey={rule.ruleKey} version={rule.version} releaseId={rule.releaseId} releaseLabel={releaseLabel} />
    </article>
  );
};
