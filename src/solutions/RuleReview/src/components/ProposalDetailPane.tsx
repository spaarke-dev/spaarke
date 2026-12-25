/**
 * The detail of one drafted rule (ebilling-r1 task 077, FR-28): the proposed rule on the left, the clause it came from on the right
 * (the verbatim quote and its location), the edit controls, and Accept / Reject.
 *
 * The pane never decides anything itself: Accept and Reject call back to the page, which sends the version of the rule this pane
 * DISPLAYED (`proposal.rowVersion`) so the server refuses a decision on content the admin was not shown (076 re-check K3).
 * A form is keyed by the rule and its version, so a reload replaces it with the stored values.
 */

import * as React from 'react';
import {
  Button,
  Dropdown,
  Field,
  Input,
  Option,
  Text,
  Textarea,
  makeStyles,
  mergeClasses,
  tokens,
} from '@fluentui/react-components';
import { thinScrollbarStyle } from '@spaarke/ui-components';
import { ParamEditor } from './ParamEditor';
import { ProposalStateBadge } from './Notices';
import type { ProposalView, RuleEdit } from '../services/ruleSetApi';
import { MAX_FIRM_DESCRIPTION, type FirmRefusal } from '../services/firmDescription';
import { computeRuleForm, firmFieldReducer, initialFirmField, shownRefusals } from '../services/ruleForm';
import {
  CONSEQUENCES,
  CONSEQUENCE_LABELS,
  ruleTypeDef,
  ruleTypeLabel,
  toParamValues,
  type ParamValues,
} from '../services/ruleTypes';

const useStyles = makeStyles({
  pane: {
    display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM, height: '100%', overflowY: 'auto',
    padding: tokens.spacingHorizontalL, boxSizing: 'border-box', ...thinScrollbarStyle,
  },
  empty: {
    display: 'flex', alignItems: 'center', justifyContent: 'center', height: '100%', color: tokens.colorNeutralForeground3,
    padding: tokens.spacingHorizontalXXL, textAlign: 'center',
  },
  header: { display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: tokens.spacingHorizontalS },
  title: { flexGrow: 1, minWidth: 0 },
  columns: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalL, alignItems: 'stretch' },
  card: {
    flex: '1 1 280px', minWidth: 0, display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalM, borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`, backgroundColor: tokens.colorNeutralBackground1,
  },
  clauseCard: { backgroundColor: tokens.colorNeutralBackground2 },
  reasonCard: {
    display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXS, padding: tokens.spacingHorizontalM,
    borderRadius: tokens.borderRadiusMedium, border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`,
    backgroundColor: tokens.colorNeutralBackground2,
  },
  reasonText: { whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' },
  cardTitle: { color: tokens.colorNeutralForeground2 },
  quote: {
    margin: 0, padding: tokens.spacingHorizontalM, borderLeft: `${tokens.spacingHorizontalXS} solid ${tokens.colorBrandStroke1}`,
    backgroundColor: tokens.colorNeutralBackground1, whiteSpace: 'pre-wrap', overflowWrap: 'anywhere',
  },
  muted: { color: tokens.colorNeutralForeground3 },
  warn: { color: tokens.colorStatusWarningForeground1 },
  pre: {
    margin: 0, padding: tokens.spacingHorizontalS, backgroundColor: tokens.colorNeutralBackground3, borderRadius: tokens.borderRadiusSmall,
    fontFamily: tokens.fontFamilyMonospace, fontSize: tokens.fontSizeBase200, overflowX: 'auto',
  },
  list: { margin: 0, paddingLeft: tokens.spacingHorizontalL },
  count: { color: tokens.colorNeutralForeground3 },
  countOver: { color: tokens.colorPaletteRedForeground1 },
  notice: { color: tokens.colorNeutralForeground2, display: 'block' },
  actions: { display: 'flex', flexWrap: 'wrap', gap: tokens.spacingHorizontalS, alignItems: 'center' },
  spacer: { flexGrow: 1 },
});

export interface ProposalDetailPaneProps {
  proposal: ProposalView | null;
  /** The server's `canEditRule` for the open rule set (ISS-076): false hides the edit controls and shows the rule only. */
  canEdit: boolean;
  /** The server's `canDecideRule` for the open rule set (ISS-076): false hides Accept and Reject. */
  canDecide: boolean;
  /** False for a retired rule set, and for a Procedure's with no Draft version (the server refuses changes to both). */
  editable: boolean;
  /** The rules are a Procedure's and it is known to have no Draft version: says where to change them (#4571). */
  noDraftVersion?: boolean;
  busy: boolean;
  /** The rule set's name: the firm description may not contain it (the server refuses a text that does). */
  ruleSetName?: string | null;
  /** The server's refusals of this rule's firm description from the last failed save, accept or publish (422). */
  firmRefusals?: readonly FirmRefusal[];
  onAccept: (proposal: ProposalView) => void;
  onReject: (proposal: ProposalView) => void;
  onSave: (proposal: ProposalView, edit: RuleEdit) => Promise<void>;
}

export const ProposalDetailPane: React.FC<ProposalDetailPaneProps> = ({ proposal, ...rest }) => {
  const s = useStyles();
  if (!proposal) {
    return (
      <div className={s.empty} data-testid="detail-empty">
        <Text>Select a rule to see it beside the clause it came from.</Text>
      </div>
    );
  }

  // Keyed by the rule and the version it was read at: a reload (after a conflict, a save or a decision) resets the form.
  return <RuleForm key={`${proposal.policyId}:${proposal.versionId}:${proposal.rowVersion ?? 'none'}`} proposal={proposal} {...rest} />;
};

interface FormProps extends Omit<ProposalDetailPaneProps, 'proposal'> {
  proposal: ProposalView;
}

const RuleForm: React.FC<FormProps> = ({
  proposal, canEdit, canDecide, editable, noDraftVersion, busy, ruleSetName, firmRefusals, onAccept, onReject, onSave,
}) => {
  const s = useStyles();
  const def = ruleTypeDef(proposal.ruleType);
  const mayEdit = canEdit && editable;
  const mayDecide = canDecide && editable;

  const [params, setParams] = React.useState<ParamValues>(() => (def ? toParamValues(def, proposal.ruleBody) : {}));
  const [consequence, setConsequence] = React.useState<string>(proposal.consequence ?? '');
  const [headline, setHeadline] = React.useState(proposal.shortHeadline ?? '');
  const [template, setTemplate] = React.useState(proposal.messageTemplate ?? '');
  const [quote, setQuote] = React.useState(proposal.clauseQuote ?? '');
  const [location, setLocation] = React.useState(proposal.clauseLocation ?? '');
  const [firmField, dispatchFirm] = React.useReducer(firmFieldReducer, proposal.firmDescription, initialFirmField);
  const [errors, setErrors] = React.useState<Record<string, string>>({});

  // What the form would send, and whether it may be saved (services/ruleForm.ts, tested there).
  const form = computeRuleForm(
    proposal,
    def,
    { params, consequence, headline, template, quote, location, firmText: firmField.text },
    { ruleSetName, shownRefusals: shownRefusals(firmRefusals, firmField), busy }
  );
  const { built, edit, blanked, dirty, clauseEdited, firm } = form;

  const reset = (): void => {
    setParams(def ? toParamValues(def, proposal.ruleBody) : {});
    setConsequence(proposal.consequence ?? '');
    setHeadline(proposal.shortHeadline ?? '');
    setTemplate(proposal.messageTemplate ?? '');
    setQuote(proposal.clauseQuote ?? '');
    setLocation(proposal.clauseLocation ?? '');
    dispatchFirm({ type: 'reset', stored: proposal.firmDescription, refusals: firmRefusals });
    setErrors({});
  };

  const save = async (): Promise<void> => {
    if (firm.blocked) return;
    if ((built && !built.ok) || Object.keys(blanked).length > 0) {
      setErrors({ ...(built && !built.ok ? built.errors : {}), ...blanked });
      return;
    }

    setErrors({});
    await onSave(proposal, edit);
  };

  const decidable = mayDecide && !proposal.inForce && !dirty;
  const decideHint = proposal.inForce
    ? mayEdit
      ? 'This version is in force. Edit it to draft a new version.'
      : 'This version is in force.'
    : dirty
      ? 'Save or discard your edits before deciding.'
      : null;

  return (
    <div className={s.pane} data-testid="detail-pane">
      <div className={s.header}>
        <div className={s.title}>
          <Text weight="semibold" size={400} block>
            {proposal.name}
          </Text>
          <Text size={200} className={s.muted}>
            {proposal.policyCode} · {ruleTypeLabel(proposal.ruleType)} · v{proposal.versionNumber}
          </Text>
        </div>
        <ProposalStateBadge proposal={proposal} />
      </div>

      {proposal.state === 'Rejected' && (
        <section className={s.reasonCard} aria-label="Rejection reason" data-testid="rejection-reason">
          <Text weight="semibold" block>
            Rejected: reason
          </Text>
          <Text block className={s.reasonText}>
            {proposal.rejectionReason ?? 'No reason was recorded.'}
          </Text>
        </section>
      )}

      {proposal.validationErrors.length > 0 && (
        <div data-testid="detail-validation">
          <Text className={s.warn} weight="semibold" block>
            This rule would be refused as it stands:
          </Text>
          <ul className={s.list}>
            {proposal.validationErrors.map(e => (
              <li key={e}>{e}</li>
            ))}
          </ul>
        </div>
      )}

      <div className={s.columns}>
        <section className={s.card} aria-label="Proposed rule" data-testid="detail-rule">
          <Text weight="semibold" className={s.cardTitle}>
            Proposed rule
          </Text>
          {proposal.descriptionText ? (
            <Text data-testid="detail-description">{proposal.descriptionText}</Text>
          ) : (
            <Text className={s.muted}>{proposal.descriptionRefusal ?? 'No plain-language description is available for this rule.'}</Text>
          )}

          <Field label="Consequence" hint="What happens when an invoice breaks this rule.">
            <Dropdown
              value={consequence ? (CONSEQUENCE_LABELS[consequence] ?? consequence) : ''}
              selectedOptions={consequence ? [consequence] : []}
              disabled={!mayEdit}
              onOptionSelect={(_, d) => setConsequence(d.optionValue ?? '')}
              data-testid="edit-consequence"
            >
              {CONSEQUENCES.map(c => (
                <Option key={c} value={c}>
                  {CONSEQUENCE_LABELS[c]}
                </Option>
              ))}
            </Dropdown>
          </Field>

          {def ? (
            <ParamEditor
              def={def}
              values={params}
              errors={errors}
              disabled={!mayEdit}
              onChange={(key, value) => setParams(prev => ({ ...prev, [key]: value }))}
            />
          ) : (
            <Field label="Parameters" hint="This rule type is not known to the page, so its parameters are shown as stored.">
              <pre className={s.pre}>{JSON.stringify(proposal.ruleBody, null, 2)}</pre>
            </Field>
          )}

          <Field label="Headline" validationMessage={errors.headline} validationState={errors.headline ? 'error' : 'none'}>
            <Input value={headline} disabled={!mayEdit} onChange={(_, d) => setHeadline(d.value)} data-testid="edit-headline" />
          </Field>
          <Field
            label="Message shown with a finding"
            validationMessage={errors.template}
            validationState={errors.template ? 'error' : 'none'}
            hint="Placeholders such as {{rule.maxHoursPerDay}} are filled in from the parameters.">
            <Textarea
              resize="vertical"
              value={template}
              disabled={!mayEdit}
              onChange={(_, d) => setTemplate(d.value)}
              data-testid="edit-template"
            />
          </Field>

          <Field
            label="Firm description"
            validationState={firm.messages.length > 0 ? 'error' : 'none'}
            validationMessage={
              firm.messages.length > 0 ? (
                <span data-testid="firm-description-error">
                  {firm.messages.map(m => (
                    <span key={m} className={s.notice}>
                      {m}
                    </span>
                  ))}
                </span>
              ) : undefined
            }
            hint={
              firm.isDuplicate ? undefined : (
                <span className={mergeClasses(s.count, firm.over && s.countOver)} data-testid="firm-description-count">
                  {firm.count ?? 0} / {MAX_FIRM_DESCRIPTION}
                </span>
              )
            }
          >
            <Textarea
              resize="vertical"
              rows={3}
              value={firmField.text}
              disabled={!mayEdit}
              readOnly={firm.isDuplicate}
              onChange={(_, d) => dispatchFirm({ type: 'edit', text: d.value, refusals: firmRefusals })}
              data-testid="edit-firm-description"
            />
          </Field>
          {mayEdit && firm.carryWarning && (
            <Text size={200} className={mergeClasses(s.warn, s.notice)} data-testid="firm-description-carry-warning">
              This text no longer passes the checks. Saving creates a new draft without it.
            </Text>
          )}
          {firm.isDuplicate ? (
            <>
              <Text size={200} className={s.muted} data-testid="firm-description-duplicate">
                A Duplicate rule has no firm description: firms always see the standard duplicate wording.
                {firm.removable && ' The text stored on this rule is not used. Remove it.'}
              </Text>
              {firm.removable && mayEdit && (
                <div className={s.actions}>
                  <Button
                    size="small"
                    disabled={busy || firm.removing}
                    onClick={() => dispatchFirm({ type: 'edit', text: '', refusals: firmRefusals })}
                    data-testid="firm-description-remove"
                  >
                    Remove
                  </Button>
                  {firm.removing && (
                    <Text size={200} className={s.muted} data-testid="firm-description-removing">
                      The text is removed when you save.
                    </Text>
                  )}
                </div>
              )}
            </>
          ) : (
            <Text size={200} className={s.notice} data-testid="firm-description-notice">
              Firms see this text when this rule rejects their invoice. Do not name the rule set or the rule, and do not put internal notes here.
              The check for names does not catch letters from other alphabets that look the same, so read the text through before you save.
            </Text>
          )}
        </section>

        <section className={mergeClasses(s.card, s.clauseCard)} aria-label="Quoted clause" data-testid="detail-clause">
          <Text weight="semibold" className={s.cardTitle}>
            Quoted clause
          </Text>
          {mayEdit ? (
            <>
              <Field label="Quote" hint="The verbatim text of the guideline." validationMessage={errors.quote} validationState={errors.quote ? 'error' : 'none'}>
                <Textarea resize="vertical" rows={6} value={quote} onChange={(_, d) => setQuote(d.value)} data-testid="edit-quote" />
              </Field>
              <Field label="Location" hint="Section or page." validationMessage={errors.location} validationState={errors.location ? 'error' : 'none'}>
                <Input value={location} onChange={(_, d) => setLocation(d.value)} data-testid="edit-location" />
              </Field>
              {clauseEdited && (
                <Text size={200} className={s.warn}>
                  Changing the clause sends the rule back for review. Firms may be shown this text once the rule set is published.
                </Text>
              )}
            </>
          ) : (
            <>
              {proposal.clauseQuote ? (
                <blockquote className={s.quote} data-testid="clause-quote">
                  {proposal.clauseQuote}
                </blockquote>
              ) : (
                <Text className={s.muted}>No clause was quoted for this rule.</Text>
              )}
              {proposal.clauseLocation && (
                <Text size={200} className={s.muted} data-testid="clause-location">
                  {proposal.clauseLocation}
                </Text>
              )}
            </>
          )}
        </section>
      </div>

      {(mayEdit || mayDecide) && (
        <div className={s.actions} data-testid="detail-actions">
          {mayEdit && (
            <>
              <Button appearance="primary" disabled={form.saveDisabled} onClick={() => void save()} data-testid="save-edit">
                Save changes
              </Button>
              <Button disabled={busy || !dirty} onClick={reset} data-testid="reset-edit">
                Discard changes
              </Button>
            </>
          )}
          <span className={s.spacer} />
          {mayDecide && (
            <>
              <Button
                appearance="secondary"
                disabled={busy || !decidable || proposal.state === 'Rejected'}
                onClick={() => onReject(proposal)}
                data-testid="reject"
              >
                Reject
              </Button>
              <Button
                appearance="primary"
                disabled={busy || !decidable || proposal.state === 'Accepted'}
                onClick={() => onAccept(proposal)}
                data-testid="accept"
              >
                Accept
              </Button>
            </>
          )}
        </div>
      )}
      {mayDecide && decideHint && (
        <Text size={200} className={s.muted}>
          {decideHint}
        </Text>
      )}
      {(canEdit || canDecide) && noDraftVersion && (
        <Text size={200} className={s.muted} data-testid="detail-no-draft">
          This Procedure has no Draft version, so its rules cannot be changed here. Add a version in the Procedures page, then reload.
        </Text>
      )}
      {!canEdit && !canDecide && (
        <Text size={200} className={s.muted} data-testid="detail-readonly">
          Read only: you do not have the rights to change or decide this rule.
        </Text>
      )}
    </div>
  );
};
