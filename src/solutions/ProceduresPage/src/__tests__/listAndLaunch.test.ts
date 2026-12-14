/**
 * The list read (owner choice A1, uac-r2 condition 1), the launch hint (uac-r2 condition 5) and the Rule Review launch (DEF-069 envelope).
 */

// The shared decoder at its source (as RuleReview's launch test): the library barrel is not built for this harness.
import { parseDataParams } from '../../../../client/shared/Spaarke.UI.Components/src/utils/parseDataParams';
import { parseProcedureLaunch } from '../services/launch';
import { ruleReviewPageInput } from '../services/navigation';
import { DEFAULT_FILTERS, VERSIONS_NAV, buildListQuery, readProcedureList } from '../services/procedureList';
import { PROC_ID, RULESET_ID } from './testKit';

const FIRM = '55555555-5555-5555-5555-555555555555';

describe('the Procedure list read', () => {
  it('one read of sprk_procedure with its versions expanded; Active by default; type and firm filters', () => {
    expect(buildListQuery(DEFAULT_FILTERS)).toContain('$filter=sprk_status eq 100000000&');
    const q = buildListQuery({ status: 'Retired', type: 'RateCard', firmId: FIRM.toUpperCase() });
    expect(q).toContain(`$filter=sprk_status eq 100000001 and sprk_proceduretype eq 100000001 and _sprk_firm_value eq ${FIRM}&`);
    expect(q).toContain(`$expand=${VERSIONS_NAV}(`);
  });

  it('must-not-fire: a firm id that is not a GUID never reaches the filter', () => {
    expect(buildListQuery({ ...DEFAULT_FILTERS, firmId: "x' or 1 eq 1" })).not.toContain('_sprk_firm_value eq');
  });

  it('shows only what the read returned, with the latest version, and reads nothing else', async () => {
    const retrieveMultipleRecords = jest.fn().mockResolvedValue({
      entities: [{
        sprk_procedureid: PROC_ID.toUpperCase(),
        sprk_name: 'Acme',
        sprk_proceduretype: 100000001,
        sprk_appliesto: 100000001,
        _sprk_firm_value: FIRM,
        '_sprk_firm_value@OData.Community.Display.V1.FormattedValue': 'Acme LLP',
        sprk_status: 100000000,
        [VERSIONS_NAV]: [
          { sprk_versionnumber: 1, sprk_status: 100000002, sprk_effectivefrom: '2026-01-01', sprk_effectiveto: '2026-07-01' },
          { sprk_versionnumber: 2, sprk_status: 100000001, sprk_effectivefrom: '2026-07-01', sprk_effectiveto: null },
        ],
      }],
    });
    const result = await readProcedureList({ retrieveMultipleRecords }, DEFAULT_FILTERS);
    expect(retrieveMultipleRecords).toHaveBeenCalledTimes(1);
    expect(retrieveMultipleRecords.mock.calls[0][0]).toBe('sprk_procedure');
    expect(result).toEqual({
      ok: true,
      value: {
        truncated: false,
        rows: [{
          id: PROC_ID, name: 'Acme', type: 'RateCard', appliesTo: 'Firm', firmId: FIRM, firmName: 'Acme LLP', status: 'Active',
          latestVersion: { versionNumber: 2, status: 'Active', effectiveFrom: '2026-07-01', effectiveTo: null },
        }],
      },
    });
  });

  it('a failed read is a failure with its message, never an empty list', async () => {
    const result = await readProcedureList({ retrieveMultipleRecords: jest.fn().mockRejectedValue(new Error('Principal user is missing prvReadsprk_procedure')) }, DEFAULT_FILTERS);
    expect(result).toEqual({ ok: false, message: 'Principal user is missing prvReadsprk_procedure' });
  });
});

describe('the launch hint', () => {
  const launch = (search: string) => parseProcedureLaunch(parseDataParams(search));

  it('opens the Procedure from the Xrm data envelope, the query, or id + typename', () => {
    expect(launch(`?data=${encodeURIComponent(`procedureId=${PROC_ID}`)}`)).toBe(PROC_ID);
    expect(launch(`?procedureId=%7B${PROC_ID.toUpperCase()}%7D`)).toBe(PROC_ID);
    expect(launch(`?id=${PROC_ID}&typename=sprk_procedure`)).toBe(PROC_ID);
  });

  it('a bad, missing or foreign id opens the list (never an error)', () => {
    expect(launch('?procedureId=not-a-guid')).toBeUndefined();
    expect(launch('')).toBeUndefined();
    expect(launch(`?id=${PROC_ID}&typename=sprk_ruleset`)).toBeUndefined();
  });
});

describe('Open rules', () => {
  it('opens sprk_rulereviewpage with ruleSetId in the data envelope (DEF-069)', () => {
    expect(ruleReviewPageInput(`{${RULESET_ID.toUpperCase()}}`)).toEqual({
      pageType: 'webresource', webresourceName: 'sprk_rulereviewpage', data: `ruleSetId=${RULESET_ID}`,
    });
  });
});
