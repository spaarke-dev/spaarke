/**
 * Create or edit a Procedure (ebilling-r1 task 196, design note 3.1 / 3.2). A `FormModal` (ADR-050: a light-edit form). Create sends
 * `POST /api/finance/procedures`; edit sends `PATCH /api/finance/procedures/{id}` with only what changed (`procedureForm.ts`). A 400 keeps
 * the dialog open and shows the server's field errors next to their fields. The firm and contact pickers are read-only `Xrm.WebApi`
 * lookups (`lookups.ts`).
 */

import * as React from 'react';
import { Dropdown, Field, Input, Option, Text, Textarea, makeStyles, tokens } from '@fluentui/react-components';
import { DataverseLookupField, FormModal, type ILookupItem } from '@spaarke/ui-components';
import { NoticeBar } from './Notices';
import { APPLIES_TO, APPLIES_TO_LABEL, PROCEDURE_TYPES, TYPE_LABEL, type FieldError } from '../services/procedureApi';
import { dialogRetryAction, fieldMessage, fieldsAnsweredBy, standingErrors, type Notice } from '../services/procedureActions';
import { CONTACT_TABLE, FIRM_TABLE, type Lookups } from '../services/lookups';
import type { ProcedureFormValues } from '../services/procedureForm';

const useStyles = makeStyles({
  error: { color: tokens.colorStatusDangerForeground1, fontSize: tokens.fontSizeBase200 },
  lookup: { display: 'flex', flexDirection: 'column', gap: tokens.spacingVerticalXXS },
});

export interface ProcedureFormModalProps {
  open: boolean;
  mode: 'create' | 'edit';
  initial: ProcedureFormValues;
  /** Names of the ids in `initial`, by lower-case id (firm and contacts). */
  initialNames: Record<string, string>;
  lookups: Lookups;
  busy: boolean;
  fieldErrors: FieldError[];
  notice: Notice | null;
  /** Retry the submit (shown only when the notice offers it). */
  onRetry?: () => void;
  onClose: () => void;
  onSubmit: (values: ProcedureFormValues) => void;
}

const item = (id: string | null, names: Record<string, string>): ILookupItem | null =>
  id ? { id, name: names[id.toLowerCase()] ?? id } : null;

export const ProcedureFormModal: React.FC<ProcedureFormModalProps> = ({
  open, mode, initial, initialNames, lookups, busy, fieldErrors, notice, onRetry, onClose, onSubmit,
}) => {
  const s = useStyles();
  const [values, setValues] = React.useState<ProcedureFormValues>(initial);
  const [firm, setFirm] = React.useState<ILookupItem | null>(null);
  const [issuedBy, setIssuedBy] = React.useState<ILookupItem | null>(null);
  const [external, setExternal] = React.useState<ILookupItem | null>(null);
  const [internal, setInternal] = React.useState<ILookupItem | null>(null);

  React.useEffect(() => {
    if (!open) return;
    setValues(initial);
    setFirm(item(initial.firmId, initialNames));
    setIssuedBy(item(initial.issuedById, initialNames));
    setExternal(item(initial.externalContactId, initialNames));
    setInternal(item(initial.internalContactId, initialNames));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  // The fields changed since `fieldErrors` arrived (each answer is a new array): their messages are about a value that is gone (#4532).
  const [edits, setEdits] = React.useState<{ answer: FieldError[]; fields: string[] }>({ answer: fieldErrors, fields: [] });
  const edited = edits.answer === fieldErrors ? edits.fields : [];
  const touch = (...fields: string[]) =>
    setEdits(prev => ({ answer: fieldErrors, fields: [...(prev.answer === fieldErrors ? prev.fields : []), ...fields] }));

  const set = <K extends keyof ProcedureFormValues>(key: K, value: ProcedureFormValues[K]) => {
    setValues(prev => ({ ...prev, [key]: value }));
    touch(...fieldsAnsweredBy(key));
  };
  const pick = (field: string, setItem: (value: ILookupItem | null) => void) => (value: ILookupItem | null) => {
    setItem(value);
    touch(field);
  };
  // With the host's navigation service the box is a button that opens the lookup pane, so it does not promise typing.
  const hint = (what: 'firm' | 'contact') => (lookups.navigationService ? `Choose a ${what}` : `Search ${what}s (two letters or more)`);
  const err = (field: string) => fieldMessage(standingErrors(fieldErrors, edited), field);
  const lookupError = (field: string) => {
    const m = err(field);
    return m ? <Text className={s.error} role="alert">{m}</Text> : null;
  };

  const nameMissing = values.name.trim().length === 0;
  const submit = () => {
    if (nameMissing) return;
    onSubmit({
      ...values,
      firmId: firm?.id.toLowerCase() ?? null,
      issuedById: issuedBy?.id.toLowerCase() ?? null,
      externalContactId: external?.id.toLowerCase() ?? null,
      internalContactId: internal?.id.toLowerCase() ?? null,
    });
  };

  return (
    <FormModal
      open={open}
      onClose={busy ? () => undefined : onClose}
      onSubmit={submit}
      title={mode === 'create' ? 'New Procedure' : 'Edit Procedure'}
      submitLabel={mode === 'create' ? 'Create' : 'Save'}
      submitDisabled={nameMissing}
      busy={busy}
    >
      <Field label="Name" required validationState={err('name') ? 'error' : 'none'} validationMessage={err('name')}>
        <Input value={values.name} onChange={(_, d) => set('name', d.value)} data-testid="procedure-name" />
      </Field>
      <Field label="Firm-facing name" validationState={err('firmFacingName') ? 'error' : 'none'} validationMessage={err('firmFacingName')}>
        <Input value={values.firmFacingName} onChange={(_, d) => set('firmFacingName', d.value)} />
      </Field>
      <Field label="Type" required validationState={err('type') ? 'error' : 'none'} validationMessage={err('type')}>
        <Dropdown
          value={TYPE_LABEL[values.type] ?? values.type}
          selectedOptions={[values.type]}
          onOptionSelect={(_, d) => d.optionValue && set('type', d.optionValue)}
        >
          {PROCEDURE_TYPES.map(t => (
            <Option key={t} value={t}>
              {TYPE_LABEL[t]}
            </Option>
          ))}
        </Dropdown>
      </Field>
      <Field label="Applies to" required validationState={err('appliesTo') ? 'error' : 'none'} validationMessage={err('appliesTo')}>
        <Dropdown
          value={APPLIES_TO_LABEL[values.appliesTo] ?? values.appliesTo}
          selectedOptions={[values.appliesTo]}
          onOptionSelect={(_, d) => d.optionValue && set('appliesTo', d.optionValue)}
        >
          {APPLIES_TO.map(a => (
            <Option key={a} value={a}>
              {APPLIES_TO_LABEL[a]}
            </Option>
          ))}
        </Dropdown>
      </Field>
      <div className={s.lookup}>
        <DataverseLookupField
          label="Firm"
          entityType={FIRM_TABLE}
          placeholder={hint('firm')}
          value={firm}
          onChange={pick('firmId', setFirm)}
          navigationService={lookups.navigationService}
          onSearch={q => lookups.searchFirms(q)}
          minSearchLength={2}
        />
        {lookupError('firmId')}
      </div>
      <div className={s.lookup}>
        <DataverseLookupField
          label="Issued by"
          entityType={FIRM_TABLE}
          placeholder={hint('firm')}
          value={issuedBy}
          onChange={pick('issuedById', setIssuedBy)}
          navigationService={lookups.navigationService}
          onSearch={q => lookups.searchFirms(q)}
          minSearchLength={2}
        />
        {lookupError('issuedById')}
      </div>
      <div className={s.lookup}>
        <DataverseLookupField
          label="External contact"
          entityType={CONTACT_TABLE}
          placeholder={hint('contact')}
          value={external}
          onChange={pick('externalContactId', setExternal)}
          navigationService={lookups.navigationService}
          onSearch={q => lookups.searchContacts(q)}
          minSearchLength={2}
        />
        {lookupError('externalContactId')}
      </div>
      <div className={s.lookup}>
        <DataverseLookupField
          label="Internal contact"
          entityType={CONTACT_TABLE}
          placeholder={hint('contact')}
          value={internal}
          onChange={pick('internalContactId', setInternal)}
          navigationService={lookups.navigationService}
          onSearch={q => lookups.searchContacts(q)}
          minSearchLength={2}
        />
        {lookupError('internalContactId')}
      </div>
      <Field label="Notes" validationState={err('notes') ? 'error' : 'none'} validationMessage={err('notes')}>
        <Textarea value={values.notes} onChange={(_, d) => set('notes', d.value)} resize="vertical" />
      </Field>
      {notice && <NoticeBar notice={notice} onRetry={dialogRetryAction(notice, busy ? undefined : onRetry, submit)} hideFieldErrors />}
    </FormModal>
  );
};
