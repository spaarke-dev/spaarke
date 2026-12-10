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
  ipFormProblem,
  parentLookupOffice,
  parentStepApplies,
  readIpLaunchSeed,
  requiresExistingFamily,
  resolveIpType,
  toCreateInput,
  type IIpRightFormState,
} from '../ipRightRules';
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
