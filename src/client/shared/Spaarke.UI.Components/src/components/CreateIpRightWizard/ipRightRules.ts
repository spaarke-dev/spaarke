/**
 * ipRightRules.ts — the pure decisions of the IP create wizard (spaarke-ip-module-r1 task 042; FR-25, FR-28).
 *
 * What the wizard asks and what it hides follows the answers before it, in this order:
 *
 *   type (preset by context) -> office -> filing type (only those valid for type + office)
 *     -> family (new or existing) -> parent (only the family's rights the filing type allows)
 *     -> stage, title, application number -> optional matter
 *
 * The parent comes AFTER the family although FR-25 lists it before: the BFF's `allowed-parents` lookup is the rights of ONE
 * family (a parent is always in the right's own family), so the family has to be known first. A filing type whose rule is
 * `required` therefore cannot start a new family (a new family has no right to be the parent of anything); the wizard says
 * so and keeps "Existing family" selected.
 *
 * Nothing here reads or writes anything; the BFF decides what is valid (the lookups only narrow the pickers). A rule worth
 * repeating: this module never decides that a combination is valid, only that the form is complete enough to ask.
 */
import type { ILookupItem } from '../../types/LookupTypes';
import { cleanGuid } from '../../utils/guid';
import {
  IP_TYPE_OPTIONS,
  type IIpFilingTypeOption,
  type IIpRightCreateInput,
  type IIpOffice,
  type IIpParentOption,
  type IIpStageOption,
} from './ipRightService';

/** The family choice. */
export type IpFamilyMode = 'new' | 'existing';

/** Everything the wizard's one form step collects. */
export interface IIpRightFormState {
  /** `null` until chosen (or preset by the launch context). */
  ipType: number | null;
  officeCode: string;
  filingTypeCode: string;
  familyMode: IpFamilyMode;
  family: ILookupItem | null;
  parentId: string;
  stageId: string;
  name: string;
  applicationNumber: string;
  matter: ILookupItem | null;
}

/** What a launch can tell the wizard (the launch envelope; see {@link readIpLaunchSeed}). */
export interface IIpLaunchSeed {
  ipType?: number;
  family?: ILookupItem;
  parentId?: string;
  matter?: ILookupItem;
}

export const EMPTY_IP_RIGHT_FORM: IIpRightFormState = {
  ipType: null,
  officeCode: '',
  filingTypeCode: '',
  familyMode: 'new',
  family: null,
  parentId: '',
  stageId: '',
  name: '',
  applicationNumber: '',
  matter: null,
};

/** The form a launch seed starts from: a launch with a family starts on "Existing family". */
export function initialIpRightForm(seed?: IIpLaunchSeed): IIpRightFormState {
  return {
    ...EMPTY_IP_RIGHT_FORM,
    ipType: seed?.ipType ?? null,
    familyMode: seed?.family ? 'existing' : 'new',
    family: seed?.family ?? null,
    parentId: seed?.parentId ?? '',
    matter: seed?.matter ?? null,
  };
}

/** An IP type from a launch parameter: the choice value (`659490000`) or the word (`patent`); anything else is none. */
export function resolveIpType(raw: unknown): number | undefined {
  if (typeof raw === 'number') return IP_TYPE_OPTIONS.find(t => t.value === raw)?.value;
  if (typeof raw !== 'string') return undefined;
  const value = raw.trim();
  const byValue = IP_TYPE_OPTIONS.find(t => String(t.value) === value);
  if (byValue) return byValue.value;
  return IP_TYPE_OPTIONS.find(t => t.word.toLowerCase() === value.toLowerCase())?.value;
}

const BARE_GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

/**
 * What the launch data says: `ipType`, `familyId` + `familyName`, `parentId`, `matterId` + `matterName`. The data is untrusted
 * text (a URL, a ribbon script): an id that is not a GUID is dropped, never passed on, and nothing here is a security decision
 * (the BFF checks every id as the caller).
 */
export function readIpLaunchSeed(params: Record<string, string | undefined>): IIpLaunchSeed {
  const seed: IIpLaunchSeed = {};
  const ipType = resolveIpType(params['ipType']);
  if (ipType !== undefined) seed.ipType = ipType;

  const familyId = cleanGuid(params['familyId']);
  if (BARE_GUID.test(familyId)) seed.family = { id: familyId, name: params['familyName'] ?? '' };

  const parentId = cleanGuid(params['parentId']);
  if (seed.family && BARE_GUID.test(parentId)) seed.parentId = parentId;

  const matterId = cleanGuid(params['matterId']);
  if (BARE_GUID.test(matterId)) seed.matter = { id: matterId, name: params['matterName'] ?? '' };
  return seed;
}

/** `true` when the filing type needs a parent the family already holds (so a new family is not possible). */
export function requiresExistingFamily(filingType: IIpFilingTypeOption | undefined): boolean {
  return filingType?.parentRule === 'required';
}

/** The parent field applies: the filing type takes a parent, and an existing family says where to look. */
export function parentStepApplies(filingType: IIpFilingTypeOption | undefined, form: IIpRightFormState): boolean {
  return !!filingType && filingType.parentRule !== 'none' && form.familyMode === 'existing' && !!form.family?.id;
}

/**
 * The office code the parent lookup is asked with: only when the rule says the parent shares the office (the BFF requires it
 * for a filing type valid at several offices, and takes it otherwise).
 */
export function parentLookupOffice(filingType: IIpFilingTypeOption, officeCode: string): string | undefined {
  return filingType.parentSameOffice ? officeCode : undefined;
}

/**
 * What a change of one answer clears. Answers further down depend on it, so a changed type or office never leaves a filing type
 * or a parent that was valid for the old answer.
 */
export function clearAfterTypeChange(form: IIpRightFormState, ipType: number | null): IIpRightFormState {
  if (form.ipType === ipType) return form;
  return {
    ...form,
    ipType,
    officeCode: '',
    filingTypeCode: '',
    parentId: '',
    stageId: '',
    // A family of another IP type is not a family for this one.
    family: null,
    familyMode: 'new',
  };
}

export function clearAfterOfficeChange(form: IIpRightFormState, officeCode: string): IIpRightFormState {
  if (form.officeCode === officeCode) return form;
  return { ...form, officeCode, filingTypeCode: '', parentId: '' };
}

export function clearAfterFilingTypeChange(
  form: IIpRightFormState,
  filingTypeCode: string,
  filingType: IIpFilingTypeOption | undefined
): IIpRightFormState {
  if (form.filingTypeCode === filingTypeCode) return form;
  return {
    ...form,
    filingTypeCode,
    parentId: '',
    // A filing type that needs a parent cannot start a new family.
    familyMode: requiresExistingFamily(filingType) ? 'existing' : form.familyMode,
  };
}

export function clearAfterFamilyChange(
  form: IIpRightFormState,
  familyMode: IpFamilyMode,
  family: ILookupItem | null
): IIpRightFormState {
  const sameFamily = form.familyMode === familyMode && (form.family?.id ?? '') === (family?.id ?? '');
  if (sameFamily) return form;
  return { ...form, familyMode, family: familyMode === 'new' ? null : family, parentId: '' };
}

/** Why the form cannot be saved yet, in the user's words; `null` when it can. */
export function ipFormProblem(
  form: IIpRightFormState,
  filingType: IIpFilingTypeOption | undefined,
  parents: readonly IIpParentOption[],
  stages: readonly IIpStageOption[]
): string | null {
  if (form.ipType === null) return 'Choose the type of right.';
  if (!form.officeCode) return 'Choose the office.';
  if (!filingType) return 'Choose the filing type.';
  if (form.familyMode === 'existing' && !form.family?.id) return 'Choose the family, or start a new one.';
  if (requiresExistingFamily(filingType) && form.familyMode !== 'existing') {
    return 'This filing type needs a parent right, so it must be added to an existing family.';
  }
  if (parentStepApplies(filingType, form)) {
    if (filingType.parentRule === 'required' && !form.parentId) return 'Choose the parent right.';
    if (form.parentId && !parents.some(p => p.id === form.parentId)) return 'Choose the parent right again.';
  }
  if (!form.stageId || !stages.some(s => s.id === form.stageId)) return 'Choose the stage.';
  if (!form.name.trim()) return 'Enter the title.';
  return null;
}

/**
 * The create input from a complete form. Throws when a part the form must hold is missing: the wizard never gets here with an
 * incomplete form ({@link ipFormProblem} gates Next), so a throw is a defect, never a validation message.
 */
export function toCreateInput(
  form: IIpRightFormState,
  offices: readonly IIpOffice[],
  filingTypes: readonly IIpFilingTypeOption[]
): IIpRightCreateInput {
  const office = offices.find(o => o.code === form.officeCode);
  const filingType = filingTypes.find(f => f.code === form.filingTypeCode);
  if (form.ipType === null || !office || !filingType) throw new Error('The IP right form is incomplete.');
  return {
    ipType: form.ipType,
    name: form.name,
    officeId: office.id,
    filingTypeId: filingType.id,
    stageId: form.stageId,
    // A new family sends none: the BFF makes the one-member family in the same call.
    familyId: form.familyMode === 'existing' ? (form.family?.id ?? '') : '',
    parentId: parentStepApplies(filingType, form) ? form.parentId : '',
    matterId: form.matter?.id ?? '',
    applicationNumber: form.applicationNumber,
  };
}
