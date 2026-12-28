/**
 * The Procedure and version dialogs' bodies (ebilling-r1 task 196), kept free of React for the tests. The server validates every member
 * (`ProcedureService.CreateAsync` / `UpdateAsync` / `ChangeDatesAsync`); these only turn what the admin typed into the request shape.
 */

import type {
  ProcedureCreateRequest,
  ProcedureUpdateRequest,
  ProcedureView,
  VersionDates,
  VersionDatesChange,
} from './procedureApi';

/** What the Procedure dialog holds. Ids are lower-case GUIDs or null. */
export interface ProcedureFormValues {
  name: string;
  firmFacingName: string;
  type: string;
  appliesTo: string;
  firmId: string | null;
  issuedById: string | null;
  externalContactId: string | null;
  internalContactId: string | null;
  notes: string;
}

export const EMPTY_PROCEDURE_FORM: ProcedureFormValues = {
  name: '',
  firmFacingName: '',
  type: 'Guideline',
  appliesTo: 'AllRecords',
  firmId: null,
  issuedById: null,
  externalContactId: null,
  internalContactId: null,
  notes: '',
};

export function formFromView(view: ProcedureView): ProcedureFormValues {
  return {
    name: view.name,
    firmFacingName: view.firmFacingName ?? '',
    type: view.type,
    appliesTo: view.appliesTo,
    firmId: view.firmId,
    issuedById: view.issuedById,
    externalContactId: view.externalContactId,
    internalContactId: view.internalContactId,
    notes: view.notes ?? '',
  };
}

const blankToNull = (s: string): string | null => (s.trim().length ? s.trim() : null);

export function buildCreateRequest(form: ProcedureFormValues): ProcedureCreateRequest {
  return {
    name: blankToNull(form.name),
    firmFacingName: blankToNull(form.firmFacingName),
    type: form.type || null,
    appliesTo: form.appliesTo || null,
    firmId: form.firmId,
    issuedById: form.issuedById,
    externalContactId: form.externalContactId,
    internalContactId: form.internalContactId,
    notes: blankToNull(form.notes),
  };
}

const same = (a: string | null | undefined, b: string | null | undefined) => (a ?? '').toLowerCase() === (b ?? '').toLowerCase();

/**
 * The PATCH body: only what changed (a null member is left as it is). Removing the firm is `clearFirm`; notes cleared to blank send `""`
 * (the server clears the column). Issued by and the contacts cannot be cleared through this route (a null leaves them), so a cleared
 * picker sends nothing for them. Returns null when nothing changed.
 */
export function buildUpdateRequest(original: ProcedureView, form: ProcedureFormValues): ProcedureUpdateRequest | null {
  const changed = (a: string, b: string | null) => (a.trim() === (b ?? '').trim() ? null : a.trim());
  const request: ProcedureUpdateRequest = {
    name: changed(form.name, original.name),
    firmFacingName: changed(form.firmFacingName, original.firmFacingName),
    type: form.type !== original.type ? form.type : null,
    appliesTo: form.appliesTo !== original.appliesTo ? form.appliesTo : null,
    firmId: form.firmId && !same(form.firmId, original.firmId) ? form.firmId : null,
    clearFirm: !form.firmId && !!original.firmId,
    issuedById: form.issuedById && !same(form.issuedById, original.issuedById) ? form.issuedById : null,
    externalContactId: form.externalContactId && !same(form.externalContactId, original.externalContactId) ? form.externalContactId : null,
    internalContactId: form.internalContactId && !same(form.internalContactId, original.internalContactId) ? form.internalContactId : null,
    notes: form.notes.trim() === (original.notes ?? '').trim() ? null : form.notes.trim(),
  };
  const any = Object.entries(request).some(([k, v]) => (k === 'clearFirm' ? v === true : v !== null));
  return any ? request : null;
}

/** The scope fields (I-P4) the update changes, in words, for a 409 `procedure.scope_locked`. */
export function scopeFieldsChanged(request: ProcedureUpdateRequest): string[] {
  const out: string[] = [];
  if (request.appliesTo !== null) out.push('Applies to');
  if (request.firmId !== null || request.clearFirm) out.push('Firm');
  return out;
}

export const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;

export interface DatesFormValues {
  effectiveFrom: string;
  effectiveTo: string;
  /** Change dates only: make the version open-ended. */
  clearEffectiveTo: boolean;
}

/** A date field is valid when blank or `yyyy-MM-dd`. */
export const validDate = (s: string): boolean => s === '' || ISO_DATE.test(s);

export function buildNewVersionDates(form: DatesFormValues): VersionDates {
  return { effectiveFrom: form.effectiveFrom || null, effectiveTo: form.effectiveTo || null };
}

/** The PATCH body for a date change: a blank date is left as it is; `clearEffectiveTo` removes the end date. */
export function buildDatesChange(form: DatesFormValues): VersionDatesChange {
  return {
    effectiveFrom: form.effectiveFrom || null,
    effectiveTo: form.clearEffectiveTo ? null : form.effectiveTo || null,
    clearEffectiveTo: form.clearEffectiveTo,
  };
}

/** The window the change asks for, from the version's current dates (used to name an overlapping version after a 409). */
export function requestedWindow(current: { effectiveFrom: string | null; effectiveTo: string | null }, change: VersionDatesChange): VersionDates {
  return {
    effectiveFrom: change.effectiveFrom ?? current.effectiveFrom,
    effectiveTo: change.clearEffectiveTo ? null : (change.effectiveTo ?? current.effectiveTo),
  };
}
