/**
 * ipRightRules.test.ts - spaarke-ip-module-r1 task 042 (FR-25, FR-28).
 *
 * The pure decisions of the IP create wizard: what a changed answer clears, when a parent is asked for, when the form can be
 * saved, what a launch may preset, and the create input the form becomes.
 *
 * ADR-038 class: MAINTAIN - these are the dependent-list rules the wizard's pickers follow.
 */
import {
  EMPTY_IP_RIGHT_FORM,
  clearAfterFamilyChange,
  clearAfterFilingTypeChange,
  clearAfterOfficeChange,
  clearAfterTypeChange,
  initialIpRightForm,
  ipBaseDateNeed,
  ipBaseDateProblem,
  ipFormProblem,
  ipInternationalDateNeed,
  ipInternationalDateProblem,
  isDateOnly,
  parentLookupOffice,
  parentStepApplies,
  readIpLaunchSeed,
  requiresExistingFamily,
  resolveIpType,
  toCreateInput,
  type IIpRightFormState,
} from '../ipRightRules';
import { IP_BASE_DATE_COLUMNS } from '../ipRightService';
import type { IIpFilingTypeOption, IIpOffice, IIpParentOption, IIpStageOption } from '../ipRightService';

const PATENT = 659490000;
const TRADEMARK = 659490003;
const G = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

const office: IIpOffice = { id: G(1), code: 'US', name: 'United States' };
const noParent: IIpFilingTypeOption = { id: G(10), code: 'UTILITY', name: 'Utility', parentRule: 'none', parentSameOffice: false };
const optionalParent: IIpFilingTypeOption = { id: G(11), code: 'CON', name: 'Continuation', parentRule: 'optional', parentSameOffice: true };
const requiredParent: IIpFilingTypeOption = { id: G(12), code: 'DIV', name: 'Divisional', parentRule: 'required', parentSameOffice: true };
const stage: IIpStageOption = { id: G(20), code: 'DRAFT', name: 'Draft', lifecycle: 659490000, order: 10 };
const parent: IIpParentOption = { id: G(30), referenceNumber: 'P-0001' };

const complete = (over: Partial<IIpRightFormState> = {}): IIpRightFormState => ({
  ...EMPTY_IP_RIGHT_FORM,
  ipType: PATENT,
  officeCode: 'US',
  filingTypeCode: 'UTILITY',
  stageId: stage.id,
  name: 'A title',
  ...over,
});

describe('what a changed answer clears', () => {
  test('a changed type clears office, filing type, parent, stage and the family of the old type', () => {
    const form = complete({ familyMode: 'existing', family: { id: G(5), name: 'F' }, parentId: parent.id });
    const next = clearAfterTypeChange(form, TRADEMARK);
    expect(next).toMatchObject({ ipType: TRADEMARK, officeCode: '', filingTypeCode: '', parentId: '', stageId: '', family: null, familyMode: 'new' });
    expect(next.name).toBe('A title');
  });

  test('the same type changes nothing (the same object comes back)', () => {
    const form = complete();
    expect(clearAfterTypeChange(form, PATENT)).toBe(form);
  });

  test('a changed office clears the filing type and the parent, and keeps the family', () => {
    const form = complete({ familyMode: 'existing', family: { id: G(5), name: 'F' }, parentId: parent.id });
    const next = clearAfterOfficeChange(form, 'EP');
    expect(next).toMatchObject({ officeCode: 'EP', filingTypeCode: '', parentId: '' });
    expect(next.family?.id).toBe(G(5));
    expect(clearAfterOfficeChange(form, 'US')).toBe(form);
  });

  test('a changed filing type clears the parent; one that needs a parent forces "existing family"', () => {
    const form = complete({ parentId: parent.id });
    expect(clearAfterFilingTypeChange(form, 'CON', optionalParent)).toMatchObject({ filingTypeCode: 'CON', parentId: '', familyMode: 'new' });
    expect(clearAfterFilingTypeChange(form, 'DIV', requiredParent)).toMatchObject({ filingTypeCode: 'DIV', parentId: '', familyMode: 'existing' });
  });

  test('a changed family clears the parent; "new family" drops the chosen one', () => {
    const form = complete({ familyMode: 'existing', family: { id: G(5), name: 'F' }, parentId: parent.id });
    expect(clearAfterFamilyChange(form, 'existing', { id: G(6), name: 'G' })).toMatchObject({ parentId: '', family: { id: G(6) } });
    expect(clearAfterFamilyChange(form, 'new', form.family)).toMatchObject({ familyMode: 'new', family: null, parentId: '' });
    expect(clearAfterFamilyChange(form, 'existing', form.family)).toBe(form);
  });
});

describe('the parent field', () => {
  test('is asked for only when the filing type takes a parent AND an existing family says where to look', () => {
    const existing = complete({ familyMode: 'existing', family: { id: G(5), name: 'F' } });
    expect(parentStepApplies(optionalParent, existing)).toBe(true);
    expect(parentStepApplies(requiredParent, existing)).toBe(true);
    expect(parentStepApplies(noParent, existing)).toBe(false);
    expect(parentStepApplies(optionalParent, complete())).toBe(false);
    expect(parentStepApplies(optionalParent, complete({ familyMode: 'existing', family: null }))).toBe(false);
    expect(parentStepApplies(undefined, existing)).toBe(false);
  });

  test('the office is sent to the parent lookup only when the rule says the parent shares it', () => {
    expect(parentLookupOffice(requiredParent, 'US')).toBe('US');
    expect(parentLookupOffice({ ...requiredParent, parentSameOffice: false }, 'US')).toBeUndefined();
  });

  test('only a "required" rule needs an existing family', () => {
    expect(requiresExistingFamily(requiredParent)).toBe(true);
    expect(requiresExistingFamily(optionalParent)).toBe(false);
    expect(requiresExistingFamily(undefined)).toBe(false);
  });
});

describe('ipFormProblem', () => {
  test('a complete form with no parent step has no problem (a right works with and without a matter, FR-28)', () => {
    expect(ipFormProblem(complete(), noParent, [], [stage])).toBeNull();
    expect(ipFormProblem(complete({ matter: { id: G(7), name: 'M' } }), noParent, [], [stage])).toBeNull();
  });

  test.each([
    ['no type', complete({ ipType: null }), noParent, 'Choose the type of right.'],
    ['no office', complete({ officeCode: '' }), noParent, 'Choose the office.'],
    ['no filing type', complete(), undefined, 'Choose the filing type.'],
    ['existing family not chosen', complete({ familyMode: 'existing', family: null }), noParent, 'Choose the family, or start a new one.'],
    ['no stage', complete({ stageId: '' }), noParent, 'Choose the stage.'],
    ['no title', complete({ name: '   ' }), noParent, 'Enter the title.'],
  ])('%s', (_label, form, filingType, message) => {
    expect(ipFormProblem(form, filingType, [], [stage])).toBe(message);
  });

  test('a filing type that needs a parent cannot start a new family, and needs the parent chosen from the family', () => {
    expect(ipFormProblem(complete({ filingTypeCode: 'DIV' }), requiredParent, [], [stage])).toMatch(/existing family/);
    const existing = complete({ filingTypeCode: 'DIV', familyMode: 'existing', family: { id: G(5), name: 'F' } });
    expect(ipFormProblem(existing, requiredParent, [parent], [stage])).toBe('Choose the parent right.');
    expect(ipFormProblem({ ...existing, parentId: parent.id }, requiredParent, [parent], [stage])).toBeNull();
  });

  test('an optional parent may be left empty, but one that is not in the list is refused', () => {
    const existing = complete({ filingTypeCode: 'CON', familyMode: 'existing', family: { id: G(5), name: 'F' } });
    expect(ipFormProblem(existing, optionalParent, [parent], [stage])).toBeNull();
    expect(ipFormProblem({ ...existing, parentId: G(99) }, optionalParent, [parent], [stage])).toBe('Choose the parent right again.');
  });
});

describe('launch data', () => {
  test('the type is read as the choice value or the word, and anything else is none', () => {
    expect(resolveIpType('659490000')).toBe(PATENT);
    expect(resolveIpType('Trademark')).toBe(TRADEMARK);
    expect(resolveIpType(659490003)).toBe(TRADEMARK);
    expect(resolveIpType('999')).toBeUndefined();
    expect(resolveIpType(undefined)).toBeUndefined();
  });

  test('a seed keeps well-formed ids (normalised) and drops the rest; a parent needs a family', () => {
    const seed = readIpLaunchSeed({
      ipType: 'patent',
      familyId: `{${G(5).toUpperCase()}}`,
      familyName: 'Family',
      parentId: G(30),
      matterId: G(7),
      matterName: 'Matter',
    });
    expect(seed).toEqual({
      ipType: PATENT,
      family: { id: G(5), name: 'Family' },
      parentId: G(30),
      matter: { id: G(7), name: 'Matter' },
    });
    expect(readIpLaunchSeed({ familyId: 'not-a-guid', parentId: G(30), matterId: "x'; drop" })).toEqual({});
    expect(readIpLaunchSeed({ parentId: G(30) })).toEqual({});
  });

  test('a launch with a family starts on "existing family"; one without starts on "new"', () => {
    expect(initialIpRightForm({ family: { id: G(5), name: 'F' } })).toMatchObject({ familyMode: 'existing' });
    expect(initialIpRightForm()).toMatchObject({ familyMode: 'new', ipType: null });
  });
});

describe('toCreateInput', () => {
  const offices = [office];
  const filingTypes = [noParent, optionalParent, requiredParent];

  test('a new family sends no family id (the BFF makes the one-member family); no matter sends none', () => {
    const input = toCreateInput(complete(), offices, filingTypes);
    expect(input).toEqual({
      ipType: PATENT,
      name: 'A title',
      officeId: office.id,
      filingTypeId: noParent.id,
      stageId: stage.id,
      familyId: '',
      parentId: '',
      matterId: '',
      applicationNumber: '',
    });
  });

  test('an existing family, a parent and a matter are sent; a parent the filing type does not take is not', () => {
    const form = complete({
      filingTypeCode: 'CON',
      familyMode: 'existing',
      family: { id: G(5), name: 'F' },
      parentId: parent.id,
      matter: { id: G(7), name: 'M' },
    });
    expect(toCreateInput(form, offices, filingTypes)).toMatchObject({ familyId: G(5), parentId: parent.id, matterId: G(7) });
    // The same form with a filing type that takes no parent drops a stale parent id.
    expect(toCreateInput({ ...form, filingTypeCode: 'UTILITY' }, offices, filingTypes).parentId).toBe('');
  });

  test('an incomplete form throws (the wizard never gets here: ipFormProblem gates Finish)', () => {
    expect(() => toCreateInput(complete({ officeCode: 'ZZ' }), offices, filingTypes)).toThrow();
    expect(() => toCreateInput(complete({ ipType: null }), offices, filingTypes)).toThrow();
  });
});

describe('the base date of an active create (owner decision 2026-12-20)', () => {
  const pending: IIpStageOption = { id: G(21), code: 'FILED', name: 'Filed', lifecycle: 659490001, order: 20 };
  const closed: IIpStageOption = { id: G(22), code: 'CLOSED', name: 'Closed', lifecycle: 659490003, order: 90 };
  const read = (code: string | null, over: Partial<{ loading: boolean; error: string | null }> = {}) => ({
    loading: false,
    error: null,
    code,
    ...over,
  });

  test('an active stage and a dated code needs that ONE date; Planned, no stage, no filing type and NONE need none', () => {
    expect(ipBaseDateNeed(pending, noParent, read('ASSET.FILING.RECORDED'))).toEqual({ kind: 'needed', date: IP_BASE_DATE_COLUMNS.filing });
    expect(ipBaseDateNeed(pending, noParent, read('ASSET.NATIONAL_PHASE_ENTRY.RECORDED'))).toEqual({
      kind: 'needed',
      date: IP_BASE_DATE_COLUMNS.nationalPhaseEntry,
    });
    expect(ipBaseDateNeed(stage, noParent, read('ASSET.FILING.RECORDED'))).toEqual({ kind: 'none' });
    expect(ipBaseDateNeed(closed, noParent, read('ASSET.FILING.RECORDED'))).toEqual({ kind: 'none' });
    expect(ipBaseDateNeed(undefined, noParent, read('ASSET.FILING.RECORDED'))).toEqual({ kind: 'none' });
    expect(ipBaseDateNeed(pending, undefined, read('ASSET.FILING.RECORDED'))).toEqual({ kind: 'none' });
    expect(ipBaseDateNeed(pending, noParent, read('NONE'))).toEqual({ kind: 'none' });
  });

  test('an active stage whose code is not known yet cannot be completed, and says why (never a guess)', () => {
    expect(ipBaseDateNeed(pending, noParent, read(null, { loading: true })).kind).toBe('pending');
    expect(ipBaseDateNeed(pending, noParent, read(null, { error: 'could not read' }))).toEqual({ kind: 'pending', reason: 'could not read' });
    // A Planned stage never reads the code: a failed read there is not a reason to block.
    expect(ipBaseDateNeed(stage, noParent, read(null, { error: 'could not read' }))).toEqual({ kind: 'none' });
  });

  test('the date is required: the form is incomplete until it is a real yyyy-MM-dd date', () => {
    const need = ipBaseDateNeed(pending, noParent, read('ASSET.FILING.RECORDED'));
    const form = complete({ stageId: pending.id });
    expect(ipFormProblem(form, noParent, [], [stage, pending], need)).toBe('Enter the filing date.');
    expect(ipFormProblem({ ...form, baseDate: '2026-02-30' }, noParent, [], [stage, pending], need)).toBe('Enter the filing date.');
    expect(ipFormProblem({ ...form, baseDate: '2026-02-28' }, noParent, [], [stage, pending], need)).toBeNull();
    const npe = ipBaseDateNeed(pending, noParent, read('ASSET.NATIONAL_PHASE_ENTRY.RECORDED'));
    expect(ipFormProblem(form, noParent, [], [stage, pending], npe)).toBe('Enter the national phase entry date.');
    expect(ipFormProblem(form, noParent, [], [stage, pending], { kind: 'pending', reason: 'Checking.' })).toBe('Checking.');
    // No date asked for: an empty one is fine.
    expect(ipFormProblem(form, noParent, [], [stage, pending])).toBeNull();
  });

  test("a date before 1753-01-01 is refused in the server's words; the boundary day is accepted", () => {
    const need = ipBaseDateNeed(pending, noParent, read('ASSET.FILING.RECORDED'));
    const form = complete({ stageId: pending.id });
    expect(ipFormProblem({ ...form, baseDate: '1752-12-31' }, noParent, [], [stage, pending], need)).toBe(
      "'sprk_filingdate' must be on or after 1753-01-01."
    );
    expect(ipFormProblem({ ...form, baseDate: '1753-01-01' }, noParent, [], [stage, pending], need)).toBeNull();
    const npe = ipBaseDateNeed(pending, noParent, read('ASSET.NATIONAL_PHASE_ENTRY.RECORDED'));
    expect(ipFormProblem({ ...form, baseDate: '1752-12-31' }, noParent, [], [stage, pending], npe)).toBe(
      "'sprk_nationalphaseentrydate' must be on or after 1753-01-01."
    );
    expect(ipBaseDateProblem('1753-01-01', IP_BASE_DATE_COLUMNS.filing)).toBeNull();
    expect(ipBaseDateProblem('', IP_BASE_DATE_COLUMNS.filing)).toBe('Enter the filing date.');
  });

  test('isDateOnly accepts only a real calendar date', () => {
    expect(isDateOnly('2026-12-20')).toBe(true);
    expect(isDateOnly('2028-02-29')).toBe(true);
    for (const bad of ['', '2026-2-3', '2026-13-01', '2027-02-29', '20/12/2026', '2026-12-20T00:00:00Z']) expect(isDateOnly(bad)).toBe(false);
  });

  test('toCreateInput carries the date under its column only when the form asked for it', () => {
    const form = complete({ stageId: pending.id, baseDate: '2026-03-04' });
    const filing = toCreateInput(form, [office], [noParent], { kind: 'needed', date: IP_BASE_DATE_COLUMNS.filing });
    expect(filing.baseDate).toEqual({ column: 'sprk_filingdate', value: '2026-03-04' });
    const npe = toCreateInput(form, [office], [noParent], { kind: 'needed', date: IP_BASE_DATE_COLUMNS.nationalPhaseEntry });
    expect(npe.baseDate).toEqual({ column: 'sprk_nationalphaseentrydate', value: '2026-03-04' });
    // Planned / NONE: a date typed earlier is not sent.
    expect(toCreateInput(form, [office], [noParent], { kind: 'none' })).not.toHaveProperty('baseDate');
    expect(toCreateInput(form, [office], [noParent])).not.toHaveProperty('baseDate');
  });

  test('a changed filing type clears the date (the other filing type may need the other date)', () => {
    const form = complete({ baseDate: '2026-03-04', filingTypeCode: 'UTILITY' });
    expect(clearAfterFilingTypeChange(form, 'CON', optionalParent).baseDate).toBe('');
  });
});

describe('the international filing date of a right on a PCT phase route', () => {
  const read = (over: Partial<Parameters<typeof ipInternationalDateNeed>[1]> = {}) => ({
    loading: false,
    error: null,
    code: 'ASSET.NATIONAL_PHASE_ENTRY.RECORDED',
    source: 'pct' as const,
    ...over,
  });
  const noPct = { loading: false, date: null };
  const entry = { kind: 'needed', date: IP_BASE_DATE_COLUMNS.nationalPhaseEntry } as const;
  const ask = { kind: 'ask', source: 'pct', required: false } as const;

  test('shown when the PCT application gives it, asked for otherwise, and nothing on any other route', () => {
    expect(ipInternationalDateNeed(requiredParent, read(), { loading: false, date: '2024-05-06' })).toEqual({ kind: 'fromParent', source: 'pct', date: '2024-05-06' });
    expect(ipInternationalDateNeed(requiredParent, read(), noPct)).toEqual(ask);
    expect(ipInternationalDateNeed(requiredParent, read({ source: null }), { loading: false, date: '2024-05-06' })).toEqual({ kind: 'none' });
    expect(ipInternationalDateNeed(requiredParent, read({ source: undefined, error: 'could not read' }), noPct)).toEqual({ kind: 'none' });
    expect(ipInternationalDateNeed(undefined, read(), noPct)).toEqual({ kind: 'none' });
    expect(ipInternationalDateNeed(requiredParent, read({ loading: true }), noPct).kind).toBe('pending');
    expect(ipInternationalDateNeed(requiredParent, read(), { loading: true, date: null }).kind).toBe('pending');
  });

  test('it is one field: a phase type whose code names the filing date does not ask for it twice', () => {
    const pending: IIpStageOption = { ...stage, id: G(21), lifecycle: 659490001 };
    expect(ipBaseDateNeed(pending, requiredParent, read({ code: 'ASSET.FILING.RECORDED' }))).toEqual({ kind: 'none' });
    expect(ipBaseDateNeed(pending, requiredParent, read())).toEqual(entry);
  });

  test('optional; the entry day itself is refused before sending, and only that day', () => {
    const form = complete({ baseDate: '2026-03-04' });
    const problem = (internationalFilingDate: string, need = ask as Parameters<typeof ipFormProblem>[5]) =>
      ipFormProblem({ ...form, internationalFilingDate }, noParent, [], [stage], entry, need);
    expect(problem('')).toBeNull();
    expect(problem('2024-05-06')).toBeNull();
    expect(problem('2026-03-04')).toBe('This is the entry date. Enter the filing date of the PCT application.');
    // A later day is the server's to refuse, in its own words.
    expect(problem('2026-03-05')).toBeNull();
    expect(problem('1752-12-31')).toBe("'sprk_filingdate' must be on or after 1753-01-01.");
    expect(problem('', { kind: 'pending', reason: 'Checking.' })).toBe('Checking.');
    // A date typed earlier does not block a form that no longer asks for one.
    expect(problem('2026-03-04', { kind: 'fromParent', source: 'pct', date: '2024-05-06' })).toBeNull();
    // No entry date is asked for (Planned): nothing to compare with.
    expect(ipInternationalDateProblem({ ...form, internationalFilingDate: '2026-03-04' }, { kind: 'none' })).toBeNull();
  });

  test('only a date that was asked for and entered becomes part of the create', () => {
    const form = complete({ baseDate: '2026-03-04', internationalFilingDate: '2024-05-06' });
    expect(toCreateInput(form, [office], [noParent], entry, ask)).toMatchObject({
      baseDate: { column: 'sprk_nationalphaseentrydate', value: '2026-03-04' },
      internationalFilingDate: '2024-05-06',
    });
    expect(toCreateInput({ ...form, internationalFilingDate: '' }, [office], [noParent], entry, ask)).not.toHaveProperty('internationalFilingDate');
    expect(toCreateInput(form, [office], [noParent], entry, { kind: 'fromParent', source: 'pct', date: '2024-05-06' })).not.toHaveProperty('internationalFilingDate');
    expect(toCreateInput(form, [office], [noParent], entry)).not.toHaveProperty('internationalFilingDate');
    expect(clearAfterFilingTypeChange(form, 'CON', optionalParent).internationalFilingDate).toBe('');
  });
});

describe('the filing date of a validation or a unitary patent', () => {
  const pending: IIpStageOption = { ...stage, id: G(21), lifecycle: 659490001 };
  const read = (code = 'ASSET.FILING.RECORDED') => ({ loading: false, error: null, code, source: 'european' as const });
  const nothing = { loading: false, date: null };
  const none = { kind: 'none' } as const;
  const form = complete({ stageId: pending.id });
  const need = (at: IIpStageOption, code?: string) => ipInternationalDateNeed(requiredParent, read(code), nothing, at);

  test('the European patent gives it: shown, and neither asked for nor sent', () => {
    const shown = ipInternationalDateNeed(requiredParent, read(), { loading: false, date: '2019-03-04' }, pending);
    expect(shown).toEqual({ kind: 'fromParent', source: 'european', date: '2019-03-04' });
    expect(ipBaseDateNeed(pending, requiredParent, read())).toEqual(none);
    expect(ipFormProblem(form, noParent, [], [pending], none, shown)).toBeNull();
    const input = toCreateInput({ ...form, internationalFilingDate: '2020-01-01' }, [office], [noParent], none, shown);
    expect(input).not.toHaveProperty('internationalFilingDate');
    expect(input).not.toHaveProperty('baseDate');
  });

  test('none recorded: required in an active stage whose Action runs from it, else optional', () => {
    expect(need(pending)).toEqual({ kind: 'ask', source: 'european', required: true });
    expect(need(stage)).toEqual({ kind: 'ask', source: 'european', required: false });
    expect(need(pending, 'NONE')).toEqual({ kind: 'ask', source: 'european', required: false });
    expect(ipFormProblem(form, noParent, [], [pending], none, need(pending))).toBe('Enter the filing date.');
    expect(ipFormProblem(form, noParent, [], [stage, pending], none, need(pending, 'NONE'))).toBeNull();
  });

  test('a date a person entered is sent; no entry day is compared with it', () => {
    const entered = { ...form, baseDate: '2026-03-04', internationalFilingDate: '2026-03-04' };
    expect(ipFormProblem(entered, noParent, [], [pending], none, need(pending))).toBeNull();
    expect(toCreateInput(entered, [office], [noParent], none, need(pending))).toMatchObject({
      internationalFilingDate: '2026-03-04',
    });
    expect(ipFormProblem({ ...entered, internationalFilingDate: '1752-12-31' }, noParent, [], [pending], none, need(pending))).toBe(
      "'sprk_filingdate' must be on or after 1753-01-01."
    );
  });

  test('while the European patent is read, the form says so', () => {
    expect(ipInternationalDateNeed(requiredParent, read(), { loading: true, date: null }, pending)).toEqual({
      kind: 'pending',
      reason: 'Checking the filing date of the European patent.',
    });
  });

  test('a right whose date is its own still asks for the ordinary filing date', () => {
    const own = { ...read(), source: null };
    expect(ipBaseDateNeed(pending, noParent, own)).toEqual({ kind: 'needed', date: IP_BASE_DATE_COLUMNS.filing });
    expect(ipInternationalDateNeed(noParent, own, nothing, pending)).toEqual(none);
  });
});
