import { createIpAdminReads, FILING_TYPE_QUERY, recordSearchQuery, MAX_HITS, type WebApiLike } from '../services/ipAdminReads';
import { ID_CON, RIGHT_ID } from './testKit';

const FV = '@OData.Community.Display.V1.FormattedValue';

describe('the filing-type read', () => {
  const row = {
    sprk_ipfilingtype_refid: ID_CON.toUpperCase(),
    sprk_code: 'US-PAT-CON',
    sprk_name: 'Continuation',
    sprk_iptype: 659490000,
    [`sprk_iptype${FV}`]: 'Patent',
    sprk_officecodes: 'US',
    sprk_parentrule: 1,
    [`sprk_parentrule${FV}`]: 'Required',
    sprk_numbersuffix: 'C',
    sprk_firmnameoverride: null,
    sprk_ishidden: true,
    sprk_firmsuffixoverride: 'X',
  };

  it('reads every active row including hidden ones, as the caller, and shapes it', async () => {
    const retrieve = jest.fn().mockResolvedValue({ entities: [row] });
    const reads = createIpAdminReads(() => ({ retrieveMultipleRecords: retrieve }));
    const result = await reads.filingTypes();

    expect(retrieve).toHaveBeenCalledWith('sprk_ipfilingtype_ref', FILING_TYPE_QUERY);
    expect(FILING_TYPE_QUERY).toContain('statecode eq 0');
    expect(FILING_TYPE_QUERY).not.toContain('sprk_ishidden eq'); // hidden rows are listed: the administrator unhides them here
    expect(result).toEqual({
      ok: true,
      complete: true,
      value: [{ id: ID_CON, code: 'US-PAT-CON', name: 'Continuation', firmName: null, hidden: true, suffix: 'C', firmSuffix: 'X', ipType: 'Patent', offices: 'US', parentRule: 'Required' }],
    });
  });

  it('a next link means the list is not complete; a row with no code fails the read; no Xrm is a failure', async () => {
    const more = createIpAdminReads(() => ({ retrieveMultipleRecords: async () => ({ entities: [row], nextLink: 'next' }) }));
    expect(await more.filingTypes()).toMatchObject({ ok: true, complete: false });

    const broken = createIpAdminReads(() => ({ retrieveMultipleRecords: async () => ({ entities: [{ ...row, sprk_code: null }] }) }));
    expect(await broken.filingTypes()).toEqual({ ok: false });

    expect(await createIpAdminReads(() => undefined).filingTypes()).toEqual({ ok: false });
    expect(await createIpAdminReads(() => ({ retrieveMultipleRecords: async () => { throw new Error('x'); } })).filingTypes()).toEqual({ ok: false });
  });
});

describe('the record search', () => {
  it('doubles a quote and encodes the term, and asks only the number and alias columns', () => {
    const q = recordSearchQuery('right', "O'Brien & Co/1");
    expect(q).toContain("contains(sprk_referencenumber,'O''Brien%20%26%20Co%2F1')");
    expect(q).toContain("contains(sprk_referencenumberalias,'O''Brien%20%26%20Co%2F1')");
    expect(q).toContain('sprk_iprightid');
    expect(q).toContain(`$top=${MAX_HITS}`);
    expect(recordSearchQuery('family', 'FAM')).toContain('sprk_ipfamilyid');
  });

  it('searches the right or family table; shorter than two characters is no call', async () => {
    const retrieve = jest.fn().mockResolvedValue({ entities: [{ sprk_iprightid: RIGHT_ID, sprk_name: 'T', sprk_referencenumber: 'N-1', sprk_referencenumberalias: 'O-1' }, { sprk_name: 'no id' }] });
    const reads = createIpAdminReads(() => ({ retrieveMultipleRecords: retrieve }));

    expect(await reads.findRecords('right', 'N-')).toEqual({ ok: true, complete: true, value: [{ id: RIGHT_ID, kind: 'right', referenceNumber: 'N-1', alias: 'O-1', title: 'T' }] });
    expect(retrieve.mock.calls[0][0]).toBe('sprk_ipright');
    await reads.findRecords('family', 'FA');
    expect(retrieve.mock.calls[1][0]).toBe('sprk_ipfamily');
    expect(await reads.findRecords('right', 'N')).toEqual({ ok: false });
    expect(retrieve).toHaveBeenCalledTimes(2);
  });
});

describe('read only', () => {
  it('the adapter has no write method', () => {
    const reads = createIpAdminReads(() => ({}) as WebApiLike);
    expect(Object.keys(reads).sort()).toEqual(['filingTypes', 'findRecords']);
  });
});
