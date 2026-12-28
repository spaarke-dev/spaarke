/**
 * Assignment and visibility of a rule set (ebilling-r1 task 077, FR-28, D-66): the rule set applies to the client default or to one
 * firm, and its "visible to firms" flag decides whether firms see the quoted clauses of its published rules.
 *
 * A Procedure's rule set is display only here (#4531): billing goes by the Procedure's own "Applies to", so that is what is shown, and the
 * server refuses both calls for it (`ruleset.procedure_owned`). Not known whether it is one: nothing to change is offered either.
 *
 * Both are single calls to the BFF (`PUT .../assignment`, `PUT .../visibility`); the server validates the firm and refuses a retired set.
 */

import * as React from 'react';
import { Button, Dropdown, Field, Option, Switch, Text, makeStyles, tokens } from '@fluentui/react-components';
import { DataverseLookupField, type ILookupItem } from '@spaarke/ui-components';
import type { RuleSetScope, RuleSetSummary } from '../services/ruleSetApi';
import type { FirmLookup } from '../services/firmLookup';
import { describeProcedureScope, type ProcedureOf } from '../services/procedureLinks';

const useStyles = makeStyles({
  root: {
    display: 'flex', flexWrap: 'wrap', alignItems: 'flex-end', gap: tokens.spacingHorizontalL,
    padding: tokens.spacingHorizontalM, borderRadius: tokens.borderRadiusMedium,
    border: `${tokens.strokeWidthThin} solid ${tokens.colorNeutralStroke2}`, backgroundColor: tokens.colorNeutralBackground1,
  },
  field: { minWidth: '220px' },
  lookup: { minWidth: '280px' },
  visibility: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXXS },
  muted: { color: tokens.colorNeutralForeground3 },
});

/** A firm is a `sprk_organization` (see `services/firmLookup.ts`). */
const FIRM_TABLE = 'sprk_organization';

const SCOPE_LABEL: Record<RuleSetScope, string> = { ClientDefault: 'Client default', Firm: 'A firm' };

export interface AssignmentPanelProps {
  ruleSet: RuleSetSummary;
  /** The Procedure the rule set belongs to. */
  procedure: ProcedureOf;
  firmNames: Record<string, string>;
  /** The assigned firm's name, when known. */
  firmName: string | null;
  firmLookup: FirmLookup;
  /** The server's `canAssign` for this rule set (ISS-076): false disables the assignment and hides Save assignment. */
  canAssign: boolean;
  /** The server's `canSetVisibility` for this rule set (ISS-076): false disables the "visible to firms" switch. */
  canSetVisibility: boolean;
  busy: boolean;
  onAssign: (scope: RuleSetScope, firmId: string | null) => void;
  onVisibility: (visible: boolean) => void;
}

export const AssignmentPanel: React.FC<AssignmentPanelProps> = ({
  ruleSet, procedure, firmNames, firmName, firmLookup, canAssign, canSetVisibility, busy, onAssign, onVisibility,
}) => {
  const s = useStyles();
  const currentScope: RuleSetScope | null = ruleSet.scope === 'Firm' ? 'Firm' : ruleSet.scope === 'ClientDefault' ? 'ClientDefault' : null;
  const [scope, setScope] = React.useState<RuleSetScope>(currentScope ?? 'ClientDefault');
  const [firm, setFirm] = React.useState<ILookupItem | null>(
    ruleSet.firmId ? { id: ruleSet.firmId, name: firmName ?? ruleSet.firmId } : null
  );

  // A reload (after an assignment, or another admin's change) puts the stored assignment back in the controls.
  React.useEffect(() => {
    setScope(currentScope ?? 'ClientDefault');
    setFirm(ruleSet.firmId ? { id: ruleSet.firmId, name: firmName ?? ruleSet.firmId } : null);
  }, [currentScope, ruleSet.firmId, firmName]);

  const retired = ruleSet.status === 'Retired';
  const disabled = !canAssign || retired || busy;
  const ownAssignment = procedure === null;
  const visibilityDisabled = !ownAssignment || !canSetVisibility || retired || busy;
  const changed = scope !== currentScope || (scope === 'Firm' && firm?.id !== ruleSet.firmId);
  const assignEnabled = !disabled && changed && (scope === 'ClientDefault' || firm !== null);

  return (
    <div className={s.root} data-testid="assignment-panel">
      {!ownAssignment && (
        <div className={s.visibility} data-testid="procedure-scope">
          <Text weight="semibold">Applies to</Text>
          {procedure === 'unknown' ? (
            <Text>Could not be read. Reload the rule set to try again.</Text>
          ) : (
            <>
              <Text>{describeProcedureScope(procedure, firmNames)}</Text>
              <Text size={200} className={s.muted}>
                {procedure.name ? `Set on the Procedure "${procedure.name}". ` : ''}Change it in the Procedures page.
              </Text>
            </>
          )}
        </div>
      )}

      {ownAssignment && (
        <Field label="Applies to" className={s.field}>
          <Dropdown
            value={SCOPE_LABEL[scope]}
            selectedOptions={[scope]}
            disabled={disabled}
            onOptionSelect={(_, d) => setScope((d.optionValue as RuleSetScope) ?? 'ClientDefault')}
            data-testid="assign-scope"
          >
            <Option value="ClientDefault">{SCOPE_LABEL.ClientDefault}</Option>
            <Option value="Firm">{SCOPE_LABEL.Firm}</Option>
          </Dropdown>
        </Field>
      )}

      {ownAssignment && scope === 'Firm' && (
        <div className={s.lookup} data-testid="assign-firm">
          {/* D-219 Q5: a firm (sprk_organization) is chosen in the Dataverse side pane; with no host navigation service the inline search stays. */}
          <DataverseLookupField
            label="Firm"
            required
            entityType={FIRM_TABLE}
            placeholder="Search firms (two letters or more)"
            value={firm}
            onChange={setFirm}
            navigationService={firmLookup.navigationService}
            onSearch={q => firmLookup.search(q)}
            minSearchLength={2}
          />
        </div>
      )}

      {ownAssignment && canAssign && !retired && (
        <Button appearance="primary" disabled={!assignEnabled} onClick={() => onAssign(scope, scope === 'Firm' ? (firm?.id ?? null) : null)} data-testid="assign-save">
          Save assignment
        </Button>
      )}

      <div className={s.visibility}>
        <Switch
          label="Visible to firms"
          checked={ruleSet.visibleToFirms}
          disabled={visibilityDisabled}
          onChange={(_, d) => onVisibility(d.checked)}
          data-testid="visibility-switch"
        />
        <Text size={200} className={s.muted}>
          {ruleSet.visibleToFirms
            ? 'Firms see the quoted clause text of the published rules.'
            : 'Firms see the rule name and reason only, never the clause text.'}
        </Text>
      </div>
    </div>
  );
};
