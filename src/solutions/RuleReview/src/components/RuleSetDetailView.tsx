/**
 * One rule set under review (ebilling-r1 task 077, FR-28): its rules in a grid beside the selected rule and the clause it was drafted
 * from; Accept / Reject / Edit per rule, Publish, assignment and "visible to firms". Drafting is started from a Procedure Version, not here (116).
 *
 * Which write controls show is the server's answer (ISS-076): the rule set read carries the caller's write flags (`permissions`), one per
 * write route family; a control shows only when its flag is true, and none shows before the first read, after a failed read, or
 * after a billing-admin 403 (`writeControls`, `effectivePermissions`). The write routes still decide.
 *
 * Every state change is a BFF call and is followed by a reload of the rule set, so what the admin sees is what the server stored. A
 * decision names the version of the rule that was displayed; when it is refused because the rule changed, the page reloads, says what
 * changed and decides nothing (`decideProposal`, 076 re-check K3).
 */

import * as React from 'react';
import {
  Accordion,
  AccordionHeader,
  AccordionItem,
  AccordionPanel,
  Button,
  Spinner,
  Text,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { ArrowLeftRegular, ArrowClockwiseRegular } from '@fluentui/react-icons';
import { PanelSplitter, useTwoPanelLayout } from '@spaarke/ui-components';
import { AssignmentPanel } from './AssignmentPanel';
import { hasNoDraftVersion, isProcedureSet, type ProcedureLinks, type ProcedureOf } from '../services/procedureLinks';
import { NoticeBar, RuleSetStatusBadge, failureNotice, type Notice } from './Notices';
import { ProposalDetailPane } from './ProposalDetailPane';
import { ProposalsGrid } from './ProposalsGrid';
import { PublishModal } from './PublishModal';
import { RejectModal } from './RejectModal';
import { useFirmNames } from './useFirmNames';
import { NO_REFUSALS, firmDescriptionRefusals, refusalsAfterSelect, type RefusalState } from '../services/firmDescription';
import type { FirmLookup } from '../services/firmLookup';
import {
  countProposals,
  decideProposal,
  saveEdit,
} from '../services/reviewActions';
import {
  effectivePermissions,
  publishButtonShown,
  writeControls,
  type ApiFailure,
  type NotConvertedClause,
  type PageAccess,
  type ProposalView,
  type RuleEdit,
  type RuleSetApi,
  type RuleSetDetail,
  type RuleSetPermissions,
  type RuleSetScope,
} from '../services/ruleSetApi';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexDirection: 'column', height: '100%', boxSizing: 'border-box', gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalL, backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
  },
  header: { display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: tokens.spacingHorizontalS },
  title: { flexGrow: 1, minWidth: 0 },
  muted: { color: tokens.colorNeutralForeground3 },
  workspace: {
    display: 'flex', flexGrow: 1, minHeight: '320px', overflow: 'hidden',
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`, borderRadius: tokens.borderRadiusMedium,
  },
  primary: { minWidth: 0, overflow: 'hidden', display: 'flex', flexDirection: 'column' },
  detail: { minWidth: 0, overflow: 'hidden', backgroundColor: tokens.colorNeutralBackground2 },
  notConverted: { flexShrink: 0, maxHeight: '30%', overflow: 'auto' },
  clause: { margin: 0, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' },
  centered: { display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%' },
});

export interface RuleSetDetailViewProps {
  api: RuleSetApi;
  firmLookup: FirmLookup;
  procedureLinks: ProcedureLinks;
  ruleSetId: string;
  /** The page's access: after a billing-admin 403 (`readOnly`) every write control is hidden, whatever the flags say. */
  access: PageAccess;
  onBack: () => void;
  /** Every failure is reported up, so a 403 turns the page read-only and a disabled eBilling flag shows its notice. */
  onFailure: (failure: ApiFailure) => void;
  /** The list is out of date (a rule set was published, assigned ...). */
  onListChanged: () => void;
  /** The open rule set's write flags as last read, or null while they are not known (loading, a failed read): the page's banner. */
  onPermissions?: (permissions: RuleSetPermissions | null) => void;
  /** Test seam: the rule set as already read, so a render without effects (server rendering) shows the loaded view. The page never sets it. */
  initialDetail?: RuleSetDetail;
  /** Test seam, with `initialDetail`: its Procedure as already read. */
  initialProcedure?: ProcedureOf;
}

export const RuleSetDetailView: React.FC<RuleSetDetailViewProps> = ({
  api, firmLookup, procedureLinks, ruleSetId, access, onBack, onFailure, onListChanged, onPermissions, initialDetail, initialProcedure = 'unknown',
}) => {
  const s = useStyles();
  const layout = useTwoPanelLayout({ defaultDetailWidth: 640, minPrimaryWidth: 360, minDetailWidth: 420, storageKey: 'ebilling-rulereview-panels' });

  const [detail, setDetail] = React.useState<RuleSetDetail | null>(initialDetail ?? null);
  const [procedure, setProcedure] = React.useState<ProcedureOf>(initialProcedure);
  const [loading, setLoading] = React.useState(initialDetail === undefined);
  // The last read of the rule set failed: what is shown is from before, so its flags are not trusted and no write is offered.
  const [readFailed, setReadFailed] = React.useState(false);
  const [selected, setSelected] = React.useState<string | null>(initialDetail?.proposals[0]?.policyId ?? null);
  const [notice, setNotice] = React.useState<Notice | null>(null);
  const [busy, setBusy] = React.useState(false);
  const [publishOpen, setPublishOpen] = React.useState(false);
  const [publishNotice, setPublishNotice] = React.useState<Notice | null>(null);
  const [rejecting, setRejecting] = React.useState<ProposalView | null>(null);
  // The server's refusals of a rule's firm description (422), by rule: shown under the field until the admin edits it or tries again.
  const [refusals, setRefusals] = React.useState<RefusalState>(NO_REFUSALS);
  const mounted = React.useRef(true);
  const firmNames = useFirmNames(firmLookup, [
    detail?.ruleSet.firmId ?? null,
    procedure !== 'unknown' ? (procedure?.firmId ?? null) : null,
  ]);

  React.useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  const fail = React.useCallback(
    (failure: ApiFailure, title?: string, policyId?: string, from: RefusalState['from'] = 'other'): void => {
      onFailure(failure);
      setNotice(failureNotice(failure, title));
      setRefusals({ from, byRule: firmDescriptionRefusals(failure, policyId) });
    },
    [onFailure]
  );

  const apply = React.useCallback((next: RuleSetDetail): void => {
    setDetail(next);
    setSelected(prev => (prev && next.proposals.some(p => p.policyId === prev) ? prev : (next.proposals[0]?.policyId ?? null)));
  }, []);

  const load = React.useCallback(async (): Promise<void> => {
    setLoading(true);
    // Shown together, so the rule set's older scope is never shown first for a Procedure's set (#4531).
    const [result, owner] = await Promise.all([api.get(ruleSetId), procedureLinks.of(ruleSetId)]);
    if (!mounted.current) return;
    setLoading(false);
    setReadFailed(!result.ok);
    setProcedure(owner);
    if (result.ok) apply(result.value);
    else fail(result.failure, 'The rule set could not be loaded');
  }, [api, procedureLinks, ruleSetId, apply, fail]);

  React.useEffect(() => {
    setDetail(null);
    setNotice(null);
    void load();
  }, [load]);

  const permissions = effectivePermissions(detail, readFailed);
  React.useEffect(() => {
    onPermissions?.(permissions);
  }, [onPermissions, permissions]);
  const controls = writeControls(access, permissions);

  const counts = detail ? countProposals(detail) : null;
  const proposal = detail?.proposals.find(p => p.policyId === selected) ?? null;
  const retired = detail?.ruleSet.status === 'Retired';
  const noDraftVersion = hasNoDraftVersion(procedure);
  const procedureSet = isProcedureSet(procedure);

  // ── Accept / Reject ────────────────────────────────────────────────────────
  const decide = async (shown: ProposalView, accept: boolean, reason = ''): Promise<void> => {
    setBusy(true);
    setNotice(null);
    setRefusals(NO_REFUSALS);
    const outcome = await decideProposal(api, ruleSetId, shown, accept, reason);
    if (!mounted.current) return;
    setBusy(false);
    setRejecting(null);
    const verb = accept ? 'accepted' : 'rejected';
    if (outcome.kind === 'decided') {
      if (outcome.detail) apply(outcome.detail);
      else void load();
      setNotice({ intent: 'success', text: `${shown.name} was ${verb}.` });
    } else if (outcome.kind === 'stale') {
      apply(outcome.detail);
      setNotice({
        intent: 'warning',
        title: `Nothing was ${verb}: the rule changed after you opened it`,
        text:
          outcome.changes.length > 0
            ? 'It has been reloaded. Review the change, then decide again:'
            : 'It has been reloaded. Review it again, then decide.',
        changes: outcome.changes,
      });
    } else {
      fail(outcome.failure, `The rule was not ${verb}`, shown.policyId);
    }
  };

  // ── Edit ───────────────────────────────────────────────────────────────────
  const save = async (shown: ProposalView, edit: RuleEdit): Promise<void> => {
    setBusy(true);
    setNotice(null);
    setRefusals(NO_REFUSALS);
    const outcome = await saveEdit(api, ruleSetId, shown.policyId, edit);
    if (!mounted.current) return;
    setBusy(false);
    if (outcome.kind === 'saved') {
      if (outcome.detail) apply(outcome.detail);
      else void load();
      setNotice({
        intent: 'success',
        text: outcome.createdNewVersion
          ? 'Saved as a new version: the published version is unchanged. Accept the new version, then publish.'
          : 'Saved. The rule is back in review until you accept it.',
      });
    } else if (outcome.kind === 'stale') {
      apply(outcome.detail);
      setNotice({
        intent: 'warning',
        title: 'Your changes were not saved: the rule changed while you were editing',
        text: 'It has been reloaded. Make your change again if it is still needed.',
      });
    } else {
      fail(outcome.failure, 'The rule was not saved', shown.policyId, 'edit');
    }
  };

  // ── Publish ────────────────────────────────────────────────────────────────
  const publish = async (effectiveDate: string): Promise<void> => {
    setBusy(true);
    setPublishNotice(null);
    setRefusals(NO_REFUSALS);
    const result = await api.publish(ruleSetId, effectiveDate);
    if (!mounted.current) return;
    setBusy(false);
    if (result.ok) {
      setPublishOpen(false);
      onListChanged();
      setNotice({
        intent: 'success',
        title: 'Rule set published',
        text: `${result.value.published.length} rule(s) in force from ${result.value.effectiveDate}. ${result.value.clauseVisibilityNotice}`,
      });
      await load();
    } else {
      onFailure(result.failure);
      setRefusals({ from: 'other', byRule: firmDescriptionRefusals(result.failure) });
      setPublishNotice(failureNotice(result.failure, 'Nothing was published'));
    }
  };

  // ── Assignment and visibility ──────────────────────────────────────────────
  const assign = async (scope: RuleSetScope, firmId: string | null): Promise<void> => {
    setBusy(true);
    const result = await api.assign(ruleSetId, scope, firmId);
    if (!mounted.current) return;
    setBusy(false);
    if (result.ok) {
      setDetail(prev => (prev ? { ...prev, ruleSet: result.value } : prev));
      onListChanged();
      setNotice({ intent: 'success', text: 'Assignment saved.' });
    } else {
      fail(result.failure, 'The assignment was not saved');
    }
  };

  const setVisibility = async (visible: boolean): Promise<void> => {
    setBusy(true);
    const result = await api.setVisibility(ruleSetId, visible);
    if (!mounted.current) return;
    setBusy(false);
    if (result.ok) {
      setDetail(prev => (prev ? { ...prev, ruleSet: result.value } : prev));
      onListChanged();
      setNotice({
        intent: 'success',
        text: result.value.visibleToFirms ? 'Firms can now see the clause quotes of this rule set.' : 'Firms will not see clause quotes from this rule set.',
      });
    } else {
      fail(result.failure, 'Visibility was not changed');
    }
  };

  if (loading && !detail) {
    return (
      <div className={mergeClasses(s.root, s.centered)} data-testid="detail-loading">
        <Spinner label="Loading rule set" />
      </div>
    );
  }

  if (!detail) {
    return (
      <div className={s.root}>
        <div className={s.header}>
          <Button icon={<ArrowLeftRegular />} appearance="subtle" onClick={onBack}>
            Rule sets
          </Button>
        </div>
        {notice && <NoticeBar notice={notice} />}
        <Button onClick={() => void load()} icon={<ArrowClockwiseRegular />}>
          Try again
        </Button>
      </div>
    );
  }

  const summary = detail.ruleSet;
  const notConverted = detail.notConverted;
  const notConvertedList: NotConvertedClause[] = Array.isArray(notConverted) ? notConverted : [];

  return (
    <div className={s.root} data-testid="ruleset-detail">
      <div className={s.header}>
        <Button icon={<ArrowLeftRegular />} appearance="subtle" onClick={onBack} data-testid="back-to-list">
          Rule sets
        </Button>
        <div className={s.title}>
          <Text as="h1" size={500} weight="semibold" block>
            {summary.name}
          </Text>
          <Text size={200} className={s.muted} data-testid="detail-counts">
            {counts ? `${counts.total} rule(s): ${counts.proposed} proposed, ${counts.accepted} accepted, ${counts.rejected} rejected` : ''}
          </Text>
        </div>
        <RuleSetStatusBadge status={summary.status} />
        <Button icon={<ArrowClockwiseRegular />} appearance="subtle" disabled={loading || busy} onClick={() => void load()} aria-label="Reload the rule set" />
        {publishButtonShown(controls, retired) && !procedureSet && (
          <Button
            appearance="primary"
            disabled={busy || (counts?.toPublish ?? 0) === 0}
            onClick={() => {
              setPublishNotice(null);
              setPublishOpen(true);
            }}
            data-testid="publish"
          >
            Publish
          </Button>
        )}
      </div>

      {notice && <NoticeBar notice={notice} onDismiss={() => setNotice(null)} />}

      {publishButtonShown(controls, retired) && procedureSet && !noDraftVersion && (
        <Text size={200} className={s.muted} data-testid="publish-in-procedures">
          These rules take effect when the Procedure&apos;s Draft version is published in the Procedures page.
        </Text>
      )}

      <AssignmentPanel
        ruleSet={summary}
        procedure={procedure}
        firmNames={firmNames}
        firmName={summary.firmId ? (firmNames[summary.firmId.toLowerCase()] ?? null) : null}
        firmLookup={firmLookup}
        canAssign={controls.canAssign}
        canSetVisibility={controls.canSetVisibility}
        busy={busy}
        onAssign={(scope, firmId) => void assign(scope, firmId)}
        onVisibility={visible => void setVisibility(visible)}
      />

      <div className={s.workspace} ref={layout.containerRef as React.RefObject<HTMLDivElement>}>
        <div className={s.primary} style={{ width: layout.primaryWidth }}>
          <ProposalsGrid
            proposals={detail.proposals}
            selectedPolicyId={selected}
            onSelect={id => {
              setRefusals(refusalsAfterSelect);
              setSelected(id);
            }}
            emptyMessage={notConverted === null ? 'No rules yet.' : 'The document produced no rules.'}
          />
        </div>
        <PanelSplitter
          onMouseDown={layout.splitterHandlers.onMouseDown}
          onKeyDown={layout.splitterHandlers.onKeyDown}
          onDoubleClick={layout.splitterHandlers.onDoubleClick}
          isDragging={layout.isDragging}
          currentRatio={layout.currentRatio}
        />
        <div className={s.detail} style={{ width: layout.detailWidth }}>
          <ProposalDetailPane
            proposal={proposal}
            canEdit={controls.canEditRule}
            canDecide={controls.canDecideRule}
            editable={!retired && !noDraftVersion}
            noDraftVersion={noDraftVersion && !retired}
            busy={busy || loading}
            ruleSetName={summary.name}
            firmRefusals={proposal ? refusals.byRule[proposal.policyId] : undefined}
            onAccept={p => void decide(p, true)}
            onReject={p => setRejecting(p)}
            onSave={save}
          />
        </div>
      </div>

      {notConverted !== null && (
        <Accordion collapsible className={s.notConverted} data-testid="not-converted">
          <AccordionItem value="nc">
            <AccordionHeader>Not converted to rules ({notConvertedList.length || (typeof notConverted === 'string' ? 1 : 0)})</AccordionHeader>
            <AccordionPanel>
              {typeof notConverted === 'string' ? (
                <Text>{notConverted}</Text>
              ) : notConvertedList.length === 0 ? (
                <Text className={s.muted}>Every clause the drafting could use became a rule.</Text>
              ) : (
                notConvertedList.map((c, i) => (
                  <div key={`${c.location ?? ''}-${i}`}>
                    {c.text && <p className={s.clause}>{c.text}</p>}
                    <Text size={200} className={s.muted}>
                      {c.location ? `${c.location} - ` : ''}
                      {c.reason}
                    </Text>
                  </div>
                ))
              )}
            </AccordionPanel>
          </AccordionItem>
        </Accordion>
      )}

      {counts && (
        <PublishModal
          open={publishOpen}
          ruleSetName={summary.name}
          visibleToFirms={summary.visibleToFirms}
          counts={counts}
          busy={busy}
          notice={publishNotice}
          onClose={() => !busy && setPublishOpen(false)}
          onPublish={date => void publish(date)}
        />
      )}

      <RejectModal
        open={rejecting !== null}
        ruleName={rejecting?.name ?? 'The rule'}
        busy={busy}
        onClose={() => !busy && setRejecting(null)}
        onReject={reason => rejecting && void decide(rejecting, false, reason)}
      />
    </div>
  );
};
