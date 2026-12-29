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
  IP_BASE_DATE_COLUMNS,
  IP_TYPE_OPTIONS,
  EARLIEST_DATAVERSE_DATE,
  baseDateOfCreatingActionCode,
  isActiveIpLifecycle,
  type IpBaseDate,
  type IpFilingDateSource,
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
  /** The base date the filing type needs in an active stage, `yyyy-MM-dd` (`''` = not entered). */
  baseDate: string;
  /** The filing date of a right that takes it from its parent, when a person enters it, `yyyy-MM-dd` (`''` = not entered). */
  internationalFilingDate: string;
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
  baseDate: '',
  internationalFilingDate: '',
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
    // The date asked for follows the filing type (filing date or national-phase entry date): the old value is not the new one's.
    baseDate: '',
    internationalFilingDate: '',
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

/**
 * Whether the form asks for a base date, from the picked stage, the picked filing type and the filing type's creating Action code
 * (read by the step):
 *   - `none`: no stage or filing type yet, a Planned stage (waits for its move out), or a code that names no date (`NONE`; an
 *     unreadable or unknown code too: the server refuses those with its own message, which the user then sees);
 *   - `pending`: an active stage and a filing type whose code is not known yet (loading, or the read failed): the form cannot be
 *     completed and says why, never a guess;
 *   - `needed`: an active stage and a code that names a date: that ONE field, required.
 *
 * The filing date of a right that takes it from its parent is not this one: {@link ipInternationalDateNeed}.
 */
export type IpBaseDateNeed =
  | { kind: 'none' }
  | { kind: 'pending'; reason: string }
  | { kind: 'needed'; date: IpBaseDate };

/** What the step knows of the filing type's creating Action code and route. */
export interface IIpActionCodeRead {
  loading: boolean;
  error: string | null;
  code: string | null;
  /** Where the filing type's route takes the filing date from; `null` or absent when it is the right's own. */
  source?: IpFilingDateSource | null;
}

export function ipBaseDateNeed(
  stage: IIpStageOption | undefined,
  filingType: IIpFilingTypeOption | undefined,
  read: IIpActionCodeRead
): IpBaseDateNeed {
  if (!stage || !filingType || !isActiveIpLifecycle(stage.lifecycle)) return { kind: 'none' };
  if (read.loading) return { kind: 'pending', reason: 'Checking which date this filing type needs.' };
  if (read.error) return { kind: 'pending', reason: read.error };
  const date = baseDateOfCreatingActionCode(read.code);
  if (!date || (read.source && date === IP_BASE_DATE_COLUMNS.filing)) return { kind: 'none' };
  return { kind: 'needed', date };
}

/**
 * Whether the form shows or asks for the filing date of a right that takes it from its parent, in every stage:
 *   - `none`: the right's date is its own (or the route could not be read: the server decides);
 *   - `pending`: the filing type or the parent is still being read;
 *   - `fromParent`: the chosen parent is the PCT application or European patent, with a filing date the person can read: shown, and
 *     not sent;
 *   - `ask`: anything else, a parent the person can't read included: a field. It is `required` for a validation or unitary patent in
 *     an active stage whose creating Action runs from the filing date; a right on a PCT phase route has its entry date for that.
 */
export type IpInternationalDateNeed =
  | { kind: 'none' }
  | { kind: 'pending'; reason: string }
  | { kind: 'fromParent'; source: IpFilingDateSource; date: string }
  | { kind: 'ask'; source: IpFilingDateSource; required: boolean };

/** Said while the parent's filing date is being read. */
export const CHECKING_PARENT_DATE: Readonly<Record<IpFilingDateSource, string>> = {
  pct: 'Checking the international filing date.',
  european: 'Checking the filing date of the European patent.',
};

/** Shown beside an international filing date that is asked for and not given. */
export const NO_INTERNATIONAL_DATE_HINT =
  "Without this date, deadlines and renewals that depend on it can't be calculated.";

export function ipInternationalDateNeed(
  filingType: IIpFilingTypeOption | undefined,
  read: IIpActionCodeRead,
  parent: { loading: boolean; date: string | null },
  stage?: IIpStageOption
): IpInternationalDateNeed {
  if (!filingType) return { kind: 'none' };
  if (read.loading) return { kind: 'pending', reason: 'Checking which date this filing type needs.' };
  const source = read.source;
  if (!source) return { kind: 'none' };
  if (parent.loading) return { kind: 'pending', reason: CHECKING_PARENT_DATE[source] };
  if (parent.date) return { kind: 'fromParent', source, date: parent.date };
  const required =
    source === 'european' &&
    !!stage &&
    isActiveIpLifecycle(stage.lifecycle) &&
    baseDateOfCreatingActionCode(read.code) === IP_BASE_DATE_COLUMNS.filing;
  return { kind: 'ask', source, required };
}

const DATE_ONLY = /^(\d{4})-(\d{2})-(\d{2})$/;

/** `true` for a real calendar date written `yyyy-MM-dd` (what a date input gives, and what the create accepts). */
export function isDateOnly(value: string): boolean {
  const match = DATE_ONLY.exec(value);
  if (!match) return false;
  const [year, month, day] = [Number(match[1]), Number(match[2]), Number(match[3])];
  const probe = new Date(Date.UTC(year, month - 1, day));
  return probe.getUTCFullYear() === year && probe.getUTCMonth() === month - 1 && probe.getUTCDate() === day;
}

/**
 * Why a base date is not acceptable, in the server's own words where it has them (`IpBaseDateChange`: "'<column>' must be on or after
 * 1753-01-01."); `null` when it is. An empty or malformed value is "Enter the ...".
 */
export function ipBaseDateProblem(value: string, date: IpBaseDate): string | null {
  if (!isDateOnly(value)) return `Enter the ${date.label.toLowerCase()}.`;
  if (value < EARLIEST_DATAVERSE_DATE) return `'${date.column}' must be on or after ${EARLIEST_DATAVERSE_DATE}.`;
  return null;
}

/** Why the filing date entered for such a right can't be sent; `null` when it can, or when it is left empty. */
export function ipInternationalDateProblem(
  form: IIpRightFormState,
  baseDate: IpBaseDateNeed,
  source: IpFilingDateSource = 'pct'
): string | null {
  const value = form.internationalFilingDate;
  if (!value) return null;
  const entered = baseDate.kind === 'needed' && baseDate.date === IP_BASE_DATE_COLUMNS.nationalPhaseEntry;
  if (entered && value === form.baseDate) {
    return 'This is the entry date. Enter the filing date of the PCT application.';
  }
  return ipBaseDateProblem(value, IP_BASE_DATE_COLUMNS[source === 'pct' ? 'internationalFiling' : 'filing']);
}

/** Why the form cannot be saved yet, in the user's words; `null` when it can. */
export function ipFormProblem(
  form: IIpRightFormState,
  filingType: IIpFilingTypeOption | undefined,
  parents: readonly IIpParentOption[],
  stages: readonly IIpStageOption[],
  baseDate: IpBaseDateNeed = { kind: 'none' },
  international: IpInternationalDateNeed = { kind: 'none' }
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
  if (baseDate.kind === 'pending') return baseDate.reason;
  const baseDateProblem = baseDate.kind === 'needed' ? ipBaseDateProblem(form.baseDate, baseDate.date) : null;
  if (baseDateProblem) return baseDateProblem;
  if (international.kind === 'pending') return international.reason;
  if (international.kind !== 'ask') return null;
  if (international.required && !form.internationalFilingDate) {
    return ipBaseDateProblem('', IP_BASE_DATE_COLUMNS.filing);
  }
  return ipInternationalDateProblem(form, baseDate, international.source);
}

/**
 * The create input from a complete form. Throws when a part the form must hold is missing: the wizard never gets here with an
 * incomplete form ({@link ipFormProblem} gates Next), so a throw is a defect, never a validation message.
 */
export function toCreateInput(
  form: IIpRightFormState,
  offices: readonly IIpOffice[],
  filingTypes: readonly IIpFilingTypeOption[],
  baseDate: IpBaseDateNeed = { kind: 'none' },
  international: IpInternationalDateNeed = { kind: 'none' }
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
    // Only a date the form asked for is sent: a Planned stage or a `NONE` code sends none, whatever was typed before.
    ...(baseDate.kind === 'needed' ? { baseDate: { column: baseDate.date.column, value: form.baseDate } } : {}),
    // The parent's recorded date is the server's to set: only a date a person entered is sent.
    ...(international.kind === 'ask' && form.internationalFilingDate
      ? { internationalFilingDate: form.internationalFilingDate }
      : {}),
  };
}
