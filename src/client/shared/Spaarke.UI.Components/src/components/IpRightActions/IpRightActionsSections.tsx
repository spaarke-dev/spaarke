/**
 * IpRightActionsSections.tsx — the three sections of the "Right actions" dialog: Change stage, Set dates, Change key fields.
 *
 * Presentational only: each section shows the right's current values and edits a form the dialog owns. The dialog builds the
 * route body from the form (`ipRightActionsService.ts`) and sends it; nothing here reads or writes.
 *
 * Fluent v9 semantic tokens only (ADR-021); native `Select` and `Input type="date"` for keyboard and screen-reader support.
 */
import * as React from 'react';
import {
  Button,
  Checkbox,
  Field,
  Input,
  MessageBar,
  MessageBarBody,
  Select,
  Spinner,
  Text,
  makeStyles,
  tokens,
} from '@fluentui/react-components';

import { IP_LIFECYCLE, isActiveIpLifecycle, type IpFilingDateSource } from '../CreateIpRightWizard/ipRightService';
import {
  describeIpParent,
  type IIpFilingTypeOption,
  type IIpOffice,
  type IIpParentOption,
} from '../CreateIpRightWizard/ipRightService';
import { IpPctFilingDate } from '../CreateIpRightWizard/IpPctFilingDate';
import { NO_INTERNATIONAL_DATE_HINT } from '../CreateIpRightWizard/ipRightRules';
import {
  IP_ENTITY_SIZE_OPTIONS,
  IP_KIND_OF_MARK_OPTIONS,
  IP_LIFECYCLE_LABELS,
  IP_MARK_FORM_OPTIONS,
  type IIpClosedReasonChoice,
  type IIpDatesForm,
  type IIpKeyFieldsForm,
  type IIpRightCurrent,
  type IIpStageChoice,
  type IIpStageForm,
  type IpBaseDateColumn,
  type IpFilingDateWithType,
} from './ipRightActionsService';

const useStyles = makeStyles({
  section: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalM },
  row: { display: 'grid', gridTemplateColumns: '1fr 1fr', gap: tokens.spacingHorizontalM },
  dateRow: { display: 'flex', alignItems: 'flex-end', gap: tokens.spacingHorizontalS },
  dateField: { flex: '1 1 auto' },
  hint: { color: tokens.colorNeutralForeground3 },
  loading: {
    display: 'flex',
    alignItems: 'center',
    gap: tokens.spacingHorizontalS,
    color: tokens.colorNeutralForeground3,
  },
});

/** A list the dialog loads: its items, whether it is loading, and why it failed. */
export interface IIpList<T> {
  items: readonly T[];
  loading: boolean;
  error: string | null;
}

function lifecycleLabel(value: number | null | undefined): string {
  return value === null || value === undefined ? '' : (IP_LIFECYCLE_LABELS[value] ?? '');
}

function orNone(value: string): string {
  return value ? value : 'none';
}

// ---------------------------------------------------------------------------
// Change stage
// ---------------------------------------------------------------------------

export interface IStageSectionProps {
  current: IIpRightCurrent;
  stages: IIpList<IIpStageChoice>;
  reasons: IIpList<IIpClosedReasonChoice>;
  form: IIpStageForm;
  onChange: (form: IIpStageForm) => void;
  disabled: boolean;
}

export const StageSection: React.FC<IStageSectionProps> = ({ current, stages, reasons, form, onChange, disabled }) => {
  const styles = useStyles();
  const target = stages.items.find(s => s.id === form.stageId);
  const closing = target?.lifecycle === IP_LIFECYCLE.Closed;
  const reason = reasons.items.find(r => r.id === form.closedReasonId);
  const leavingPlanned =
    current.lifecycle === IP_LIFECYCLE.Planned &&
    target !== undefined &&
    target.lifecycle !== IP_LIFECYCLE.Planned &&
    !closing;
  // Closed for another reason than a lapse: whether renewals follow depends on a decision this dialog does not read.
  const reopening =
    current.lifecycle === IP_LIFECYCLE.Closed && target !== undefined && isActiveIpLifecycle(target.lifecycle);
  const currentText = [current.stage.name || 'none', lifecycleLabel(current.lifecycle)].filter(Boolean).join(' · ');

  return (
    <div className={styles.section}>
      <Text className={styles.hint}>
        Current stage: {currentText}
        {current.closedReason.name ? ` (closed: ${current.closedReason.name})` : ''}
      </Text>
      {stages.error && (
        <MessageBar intent="error">
          <MessageBarBody>{stages.error}</MessageBarBody>
        </MessageBar>
      )}
      <Field label="Stage" required>
        <Select
          value={form.stageId}
          disabled={disabled || stages.loading}
          onChange={(_, data) => onChange({ stageId: data.value, closedReasonId: '' })}
        >
          <option value="">Choose a stage</option>
          {stages.items.map(s => (
            <option key={s.id} value={s.id}>
              {s.name} ({lifecycleLabel(s.lifecycle)})
            </option>
          ))}
        </Select>
      </Field>
      {closing && (
        <Field
          label="Closed reason"
          required
          hint={
            reason?.nonRoutine
              ? 'This reason is not routine: the close is recorded in the Decision Record when it is saved.'
              : undefined
          }
        >
          <Select
            value={form.closedReasonId}
            disabled={disabled || reasons.loading}
            onChange={(_, data) => onChange({ ...form, closedReasonId: data.value })}
          >
            <option value="">Choose a reason</option>
            {reasons.items.map(r => (
              <option key={r.id} value={r.id}>
                {r.name}
              </option>
            ))}
          </Select>
        </Field>
      )}
      {reasons.error && closing && (
        <MessageBar intent="error">
          <MessageBarBody>{reasons.error}</MessageBarBody>
        </MessageBar>
      )}
      {leavingPlanned && (
        <Text className={styles.hint}>
          Leaving Planned needs the base date the filing type names (filing date or national-phase entry date) already
          on the right. Set it under Set dates first.
        </Text>
      )}
      {reopening && (
        <Text className={styles.hint}>
          If the last renewal period was abandoned, no renewals are planned until that decision is changed.
        </Text>
      )}
    </div>
  );
};

// ---------------------------------------------------------------------------
// Set dates
// ---------------------------------------------------------------------------

/** The filing date of a right on a PCT phase route is the international filing date. */
function filingDateLabel(source: IpFilingDateSource | null): string {
  return source === 'pct' ? 'International filing date' : 'Filing date';
}

/** Why it is not known which filing types take their date from the parent. */
const DateTypesError: React.FC<{ error: string | null }> = ({ error }) =>
  error ? (
    <MessageBar intent="error">
      <MessageBarBody>{error}</MessageBarBody>
    </MessageBar>
  ) : null;

export interface IDatesSectionProps {
  current: IIpRightCurrent;
  form: IIpDatesForm;
  onChange: (form: IIpDatesForm) => void;
  /** The unchanged dates to send again. */
  again: readonly IpBaseDateColumn[];
  onAgainChange: (again: readonly IpBaseDateColumn[]) => void;
  problem: string | null;
  disabled: boolean;
  /** Where the right's filing type takes the filing date from; `null` when it is the right's own. */
  source: IpFilingDateSource | null;
  dateTypesError: string | null;
  /**
   * The date recorded on the right's PCT application or European patent, when the person can read it: it is then shown, not edited.
   * When the right holds another date or none, a ticked box says that saving makes it the right's filing date.
   */
  parentFilingDate: string | null;
}

export const DatesSection: React.FC<IDatesSectionProps> = ({
  current,
  form,
  onChange,
  again,
  onAgainChange,
  problem,
  disabled,
  source,
  dateTypesError,
  parentFilingDate,
}) => {
  const styles = useStyles();
  const labels: Record<IpBaseDateColumn, string> = {
    sprk_filingdate: filingDateLabel(source),
    sprk_nationalphaseentrydate: 'National-phase entry date',
  };
  const was: IIpDatesForm = {
    sprk_filingdate: current.filingDate,
    sprk_nationalphaseentrydate: current.nationalPhaseEntryDate,
  };
  /** The right holds another date than its PCT application or European patent, or none. */
  const differs = parentFilingDate !== null && was.sprk_filingdate !== parentFilingDate;
  /** The box is the form's value: the parent's date while ticked, the stored one (so nothing is sent) while not. */
  const saveParentDate = form.sprk_filingdate === parentFilingDate;
  /** Offered for a date that is set and unchanged: a changed one is sent anyway. */
  const setAgain = (column: IpBaseDateColumn) =>
    form[column] !== '' &&
    form[column] === was[column] && (
      <Checkbox
        label={`Set the ${labels[column].toLowerCase()} again without changing it`}
        checked={again.includes(column)}
        disabled={disabled}
        onChange={(_, data) =>
          onAgainChange(data.checked === true ? [...again, column] : again.filter(other => other !== column))
        }
      />
    );
  return (
    <div className={styles.section}>
      <DateTypesError error={dateTypesError} />
      {parentFilingDate && source && (
        <IpPctFilingDate
          label={labels.sprk_filingdate}
          source={source}
          date={parentFilingDate}
          currently={differs ? orNone(was.sprk_filingdate) : undefined}
        />
      )}
      {parentFilingDate && source && differs && (
        <>
          <Checkbox
            label="Save this as the filing date of this right"
            checked={saveParentDate}
            disabled={disabled}
            onChange={(_, data) =>
              onChange({ ...form, sprk_filingdate: data.checked === true ? parentFilingDate : was.sprk_filingdate })
            }
          />
          {!saveParentDate && (
            <Text className={styles.hint}>
              {was.sprk_filingdate
                ? `The filing date stays ${was.sprk_filingdate}.`
                : 'This right stays without a filing date.'}
            </Text>
          )}
        </>
      )}
      {parentFilingDate && !differs && setAgain('sprk_filingdate')}
      {(Object.keys(labels) as IpBaseDateColumn[])
        .filter(column => !(parentFilingDate && column === 'sprk_filingdate'))
        .map(column => (
          <React.Fragment key={column}>
            <div className={styles.dateRow}>
              <Field className={styles.dateField} label={labels[column]} hint={`Currently: ${orNone(was[column])}`}>
                <Input
                  type="date"
                  min="1753-01-01"
                  value={form[column]}
                  disabled={disabled}
                  onChange={(_, data) => onChange({ ...form, [column]: data.value })}
                />
              </Field>
              <Button
                appearance="secondary"
                disabled={disabled || form[column] === ''}
                aria-label={`Clear the ${labels[column].toLowerCase()}`}
                onClick={() => onChange({ ...form, [column]: '' })}
              >
                Clear
              </Button>
            </div>
            {setAgain(column)}
          </React.Fragment>
        ))}
      {problem && <Text className={styles.hint}>{problem}</Text>}
      <Text className={styles.hint}>
        Clearing the date the filing type needs while the right is in an active stage is refused.
      </Text>
    </div>
  );
};

// ---------------------------------------------------------------------------
// Change key fields
// ---------------------------------------------------------------------------

export interface IKeyFieldsSectionProps {
  current: IIpRightCurrent;
  offices: IIpList<IIpOffice>;
  filingTypes: IIpList<IIpFilingTypeOption>;
  parents: IIpList<IIpParentOption>;
  form: IIpKeyFieldsForm;
  onChange: (form: IIpKeyFieldsForm) => void;
  problem: string | null;
  disabled: boolean;
  dateTypesError: string | null;
  /** What the change does to the filing date, and the date entered for the new filing type (`null` = no filing date yet). */
  filingDateNeed: IpFilingDateWithType;
  filingDate: string | null;
  onFilingDateChange: (value: string | null) => void;
}

function ChoiceSelect({
  label,
  value,
  options,
  disabled,
  onChange,
}: {
  label: string;
  value: string;
  options: ReadonlyArray<{ value: number; label: string }>;
  disabled: boolean;
  onChange: (value: string) => void;
}) {
  return (
    <Field label={label}>
      <Select value={value} disabled={disabled} onChange={(_, data) => onChange(data.value)}>
        <option value="">None</option>
        {options.map(o => (
          <option key={o.value} value={String(o.value)}>
            {o.label}
          </option>
        ))}
      </Select>
    </Field>
  );
}

export const KeyFieldsSection: React.FC<IKeyFieldsSectionProps> = ({
  current,
  offices,
  filingTypes,
  parents,
  form,
  onChange,
  problem,
  disabled,
  dateTypesError,
  filingDateNeed,
  filingDate,
  onFilingDateChange,
}) => {
  const styles = useStyles();
  const set = (field: keyof IIpKeyFieldsForm, value: string) => onChange({ ...form, [field]: value });

  // The right's own office, filing type and parent stay choosable even when a list leaves them out, so the form never shows
  // a value its picker cannot hold.
  const officeOptions = [...offices.items];
  if (current.office.id && !officeOptions.some(o => o.id === current.office.id)) {
    officeOptions.unshift({ id: current.office.id, code: current.office.name || 'Current office' });
  }
  const filingTypeOptions = [...filingTypes.items];
  if (
    form.sprk_officeid === current.office.id &&
    current.filingType.id &&
    !filingTypeOptions.some(f => f.id === current.filingType.id)
  ) {
    filingTypeOptions.unshift({
      id: current.filingType.id,
      code: '',
      name: current.filingType.name || 'Current filing type',
      parentRule: 'optional',
      parentSameOffice: false,
    });
  }
  const filingType = filingTypes.items.find(f => f.id === form.sprk_filingtypeid);
  const parentOptions = parents.items.filter(p => p.id !== current.id);
  const showCurrentParent = current.parent.id && !parentOptions.some(p => p.id === current.parent.id);

  return (
    <div className={styles.section}>
      {offices.error && (
        <MessageBar intent="error">
          <MessageBarBody>{offices.error}</MessageBarBody>
        </MessageBar>
      )}
      <div className={styles.row}>
        <Field label="Office" required hint={`Currently: ${orNone(current.office.name)}`}>
          <Select
            value={form.sprk_officeid}
            disabled={disabled || offices.loading}
            onChange={(_, data) =>
              onChange({
                ...form,
                sprk_officeid: data.value,
                // A filing type is valid per office: back at the right's own office its filing type returns; elsewhere one is chosen again.
                sprk_filingtypeid: data.value === current.office.id ? current.filingType.id : '',
              })
            }
          >
            <option value="">Choose an office</option>
            {officeOptions.map(o => (
              <option key={o.id} value={o.id}>
                {o.name ? `${o.code} · ${o.name}` : o.code}
              </option>
            ))}
          </Select>
        </Field>
        <Field label="Filing type" required hint={`Currently: ${orNone(current.filingType.name)}`}>
          <Select
            value={form.sprk_filingtypeid}
            disabled={disabled || !form.sprk_officeid || filingTypes.loading}
            onChange={(_, data) => {
              const next = filingTypes.items.find(f => f.id === data.value);
              onChange({
                ...form,
                sprk_filingtypeid: data.value,
                // A filing type that takes no parent clears it.
                sprk_parentrightid: next?.parentRule === 'none' ? '' : form.sprk_parentrightid,
              });
            }}
          >
            <option value="">Choose a filing type</option>
            {filingTypeOptions.map(f => (
              <option key={f.id} value={f.id}>
                {f.name}
              </option>
            ))}
          </Select>
        </Field>
      </div>
      {filingTypes.error && (
        <MessageBar intent="error">
          <MessageBarBody>{filingTypes.error}</MessageBarBody>
        </MessageBar>
      )}
      <Field label="Parent right" hint={`Currently: ${orNone(current.parent.name)}`}>
        <Select
          value={form.sprk_parentrightid}
          disabled={disabled || parents.loading || filingType?.parentRule === 'none'}
          onChange={(_, data) => set('sprk_parentrightid', data.value)}
        >
          <option value="">{filingType?.parentRule === 'required' ? 'Choose a parent' : 'No parent'}</option>
          {showCurrentParent && <option value={current.parent.id}>{current.parent.name || 'Current parent'}</option>}
          {parentOptions.map(p => (
            <option key={p.id} value={p.id}>
              {describeIpParent(p)}
            </option>
          ))}
        </Select>
      </Field>
      {parents.loading && (
        <div className={styles.loading}>
          <Spinner size="tiny" />
          <span>Loading the rights the filing type allows as parent…</span>
        </div>
      )}
      {parents.error && (
        <MessageBar intent="error">
          <MessageBarBody>{parents.error}</MessageBarBody>
        </MessageBar>
      )}
      <DateTypesError error={dateTypesError} />
      {filingDateNeed.kind === 'fromParent' && (
        <IpPctFilingDate
          label={filingDateLabel(filingDateNeed.source)}
          source={filingDateNeed.source}
          date={filingDateNeed.date}
          currently={current.filingDate === filingDateNeed.date ? undefined : orNone(current.filingDate)}
        />
      )}
      {filingDateNeed.kind === 'ask' && (
        <div className={styles.dateRow}>
          <Field
            className={styles.dateField}
            label={filingDateLabel(filingDateNeed.source)}
            required={filingDate !== null}
            hint={`For the new filing type. Currently: ${current.filingDate}`}
          >
            <Input
              type="date"
              min="1753-01-01"
              value={filingDate ?? ''}
              disabled={disabled || filingDate === null}
              onChange={(_, data) => onFilingDateChange(data.value)}
            />
          </Field>
          {filingDateNeed.noneYet && (
            <Checkbox
              label="No filing date yet"
              checked={filingDate === null}
              disabled={disabled}
              onChange={(_, data) => onFilingDateChange(data.checked ? null : '')}
            />
          )}
        </div>
      )}
      {filingDateNeed.kind === 'ask' && filingDateNeed.source && !filingDate && (
        <Text className={styles.hint}>{NO_INTERNATIONAL_DATE_HINT}</Text>
      )}
      <div className={styles.row}>
        <Field label="Application number">
          <Input
            value={form.sprk_applicationnumber}
            maxLength={100}
            disabled={disabled}
            onChange={(_, data) => set('sprk_applicationnumber', data.value)}
          />
        </Field>
        <Field label="International number">
          <Input
            value={form.sprk_internationalnumber}
            maxLength={100}
            disabled={disabled}
            onChange={(_, data) => set('sprk_internationalnumber', data.value)}
          />
        </Field>
      </div>
      <div className={styles.row}>
        <ChoiceSelect
          label="Entity size"
          value={form.sprk_entitysize}
          options={IP_ENTITY_SIZE_OPTIONS}
          disabled={disabled}
          onChange={v => set('sprk_entitysize', v)}
        />
        <ChoiceSelect
          label="Mark form"
          value={form.sprk_markform}
          options={IP_MARK_FORM_OPTIONS}
          disabled={disabled}
          onChange={v => set('sprk_markform', v)}
        />
      </div>
      <div className={styles.row}>
        <ChoiceSelect
          label="Kind of mark"
          value={form.sprk_kindofmark}
          options={IP_KIND_OF_MARK_OPTIONS}
          disabled={disabled}
          onChange={v => set('sprk_kindofmark', v)}
        />
        <Field label="Register">
          <Input
            value={form.sprk_register}
            maxLength={50}
            disabled={disabled}
            onChange={(_, data) => set('sprk_register', data.value)}
          />
        </Field>
      </div>
      {problem && <Text className={styles.hint}>{problem}</Text>}
      <Text className={styles.hint}>
        Only the fields you change are sent. The IP type and the family are not changed here.
      </Text>
    </div>
  );
};
