/**
 * clearPrimaryAndTypeLabel.test.ts — owner UAT 2026-07-31 items 1 + 2.
 *
 * Item 1: a CONFIRMED primary filed via DENORM fields only (all typed lookups null,
 *   so no `entity` logical name) carries the `sprk_regardingrecordtype` label
 *   ("Matter") as `typeLabel` — that is what the confirmed chip shows instead of the
 *   generic "Record".
 * Item 2: removing that confirmed (denorm-only) primary must actually clear it —
 *   `clearPrimaryRegarding` nulls the 5 denorm fields + resets the status, WITHOUT a
 *   typed-lookup fetch (there is no typed lookup to null). Plain `unlinkRegarding`
 *   only nulled a typed lookup, which silently no-oped for a denorm-only primary.
 */
import { _resetNavPropCacheForTests, clearPrimaryRegarding, unlinkRegarding } from '../ConnectionsWriteHandler';
import { derivePrimaryReview, ASSOCIATION_STATUS_RESOLVED_VALUE } from '../provenance';

const GUID = '11111111-1111-1111-1111-111111111111';

// UAC-r2 task 147 r1: a regarding write (clearing the primary moves the communication out of a record) is a re-file
// through the BFF; `webApi.updateRecord` must never carry it. `refile` stands in for the BFF route. r1c (owner round 36):
// that route takes ONLY the filing, so the association status follows ALONE — task 158 part 3c: through the same BFF route
// (`statusChange` stands in for it), never `webApi.updateRecord`.
const webApiUpdate = jest.fn().mockResolvedValue({});
const statusChange = jest.fn();
function ctx(refile: jest.Mock) {
  return {
    webApi: { updateRecord: webApiUpdate },
    hostEntity: 'sprk_communication',
    hostRecordId: GUID,
    refileThroughBff: refile,
    associationStatusThroughBff: statusChange,
  };
}

beforeEach(() => {
  webApiUpdate.mockReset();
  webApiUpdate.mockResolvedValue({});
  statusChange.mockReset();
  statusChange.mockResolvedValue({ documentsLeftBehind: 0 });
});

describe('clearPrimaryRegarding (item 2 — delete a confirmed denorm-only primary)', () => {
  it('clears the denorm fields + status for a denorm-only primary (entity "") with no typed-lookup fetch', async () => {
    const updateRecord = jest.fn().mockResolvedValue({});
    const fetchSpy = jest.fn();
    const res = await clearPrimaryRegarding(ctx(updateRecord), '', fetchSpy as unknown as typeof fetch);

    expect(res.success).toBe(true);
    // Denorm-only primary → no typed lookup to null → no metadata fetch.
    expect(fetchSpy).not.toHaveBeenCalled();

    // The re-file carries the filing ONLY (round 36) …
    const [entity, id, payload] = updateRecord.mock.calls[0];
    expect(entity).toBe('sprk_communication');
    expect(id).toBe(GUID);
    expect(payload).toEqual({
      sprk_regardingrecordid: null,
      sprk_regardingrecordname: null,
      sprk_regardingrecordnumber: null,
      sprk_regardingrecordurl: null,
      'sprk_RegardingRecordType@odata.bind': null,
    });
    // … and the status reset follows ALONE through the BFF (task 158 part 3c), after it; nothing through webApi.
    expect(statusChange).toHaveBeenCalledTimes(1);
    expect(statusChange).toHaveBeenCalledWith('sprk_communication', GUID, null);
    expect(updateRecord.mock.invocationCallOrder[0]).toBeLessThan(statusChange.mock.invocationCallOrder[0]);
    expect(webApiUpdate).not.toHaveBeenCalled();
  });

  it('#5206: when the fields of the message cannot be read, a clear and an unlink say so and write nothing', async () => {
    _resetNavPropCacheForTests();
    const refile = jest.fn().mockResolvedValue({});
    const unread = jest.fn().mockResolvedValue({ ok: false, status: 503 }) as unknown as typeof fetch;
    for (const write of [clearPrimaryRegarding, unlinkRegarding]) {
      const res = await write(ctx(refile), 'sprk_matter', unread);
      expect(res.success).toBe(false);
      expect(res.error).toContain('could not be read');
    }
    expect(refile).not.toHaveBeenCalled();
    expect(statusChange).not.toHaveBeenCalled();
  });

  it('task 158 part 3c: an Undo restores the prior status it is given (Suggested), not null', async () => {
    const res = await clearPrimaryRegarding(
      ctx(jest.fn().mockResolvedValue({})),
      '',
      jest.fn() as unknown as typeof fetch,
      100000003
    );

    expect(res.success).toBe(true);
    expect(statusChange).toHaveBeenCalledWith('sprk_communication', GUID, 100000003);
    expect(webApiUpdate).not.toHaveBeenCalled();
  });

  it('task 158 fix 1 finding 4(a): REFUSES before ANY write when the BFF status change is not wired', async () => {
    const refile = jest.fn().mockResolvedValue({});
    const res = await clearPrimaryRegarding(
      {
        webApi: { updateRecord: webApiUpdate },
        hostEntity: 'sprk_communication',
        hostRecordId: GUID,
        refileThroughBff: refile,
      },
      '',
      jest.fn() as unknown as typeof fetch
    );

    expect(res.success).toBe(false);
    expect(res.error).toContain('not connected to the Spaarke service');
    expect(refile).not.toHaveBeenCalled();
    expect(webApiUpdate).not.toHaveBeenCalled();
  });

  it('a refused re-file writes nothing — not even the status reset', async () => {
    const refile = jest.fn().mockRejectedValue(new Error('The communication does not exist or is not visible.'));
    const res = await clearPrimaryRegarding(ctx(refile), '', jest.fn() as unknown as typeof fetch);

    expect(res.success).toBe(false);
    expect(res.error).toBe('The communication does not exist or is not visible.');
    expect(webApiUpdate).not.toHaveBeenCalled();
    expect(statusChange).not.toHaveBeenCalled();
  });

  it('reports the status reset failing after the filing was cleared', async () => {
    statusChange.mockRejectedValue(new Error('denied'));
    const res = await clearPrimaryRegarding(
      ctx(jest.fn().mockResolvedValue({})),
      '',
      jest.fn() as unknown as typeof fetch
    );

    expect(res.success).toBe(false);
    expect(res.error).toBe('The filing was cleared, but the review status was not reset: denied');
    expect(res.filingClearedStatusNotReset).toBe(true);
  });

  it('REFUSES when the BFF re-file is not wired - nothing goes through webApi (fail closed)', async () => {
    const res = await clearPrimaryRegarding(
      { webApi: { updateRecord: webApiUpdate }, hostEntity: 'sprk_communication', hostRecordId: GUID },
      ''
    );
    expect(res.success).toBe(false);
    expect(webApiUpdate).not.toHaveBeenCalled();
  });

  it('is a no-op success in CREATE mode (no host guid) and never writes', async () => {
    const updateRecord = jest.fn();
    const res = await clearPrimaryRegarding(
      { webApi: { updateRecord }, hostEntity: 'sprk_communication', hostRecordId: '' },
      ''
    );
    expect(res.success).toBe(true);
    expect(updateRecord).not.toHaveBeenCalled();
  });
});

describe('unlink / clear name the host REGARDING lookup (UAC-r2 task 147 r1c, owner round 36)', () => {
  // The communications family's re-file route takes only the filing: a lookup that merely references the same table (a
  // sender contact) is not the association and would be refused.
  const NAV_PROPS = {
    ok: true,
    json: async () => ({
      value: [
        {
          ReferencingAttribute: 'sprk_fromcontact',
          ReferencingEntityNavigationPropertyName: 'sprk_FromContact',
          ReferencedEntity: 'contact',
        },
        {
          ReferencingAttribute: 'sprk_regardingcontact',
          ReferencingEntityNavigationPropertyName: 'sprk_RegardingContact',
          ReferencedEntity: 'contact',
        },
      ],
    }),
  };

  beforeEach(() => _resetNavPropCacheForTests());

  it('unlinkRegarding nulls the regarding lookup, not the first lookup to the same table', async () => {
    const refile = jest.fn().mockResolvedValue({});
    const fetchImpl = jest.fn().mockResolvedValue(NAV_PROPS) as unknown as typeof fetch;

    const res = await unlinkRegarding(ctx(refile), 'contact', fetchImpl);

    expect(res.success).toBe(true);
    expect(refile).toHaveBeenCalledWith('sprk_communication', GUID, { 'sprk_RegardingContact@odata.bind': null });
  });

  it('clearPrimaryRegarding nulls the regarding lookup of the primary, not another lookup to its table', async () => {
    const refile = jest.fn().mockResolvedValue({});
    const fetchImpl = jest.fn().mockResolvedValue(NAV_PROPS) as unknown as typeof fetch;

    await clearPrimaryRegarding(ctx(refile), 'contact', fetchImpl);

    const payload = refile.mock.calls[0][2] as Record<string, unknown>;
    expect(payload).toHaveProperty(['sprk_RegardingContact@odata.bind'], null);
    expect(payload).not.toHaveProperty(['sprk_FromContact@odata.bind']);
  });
});

describe('derivePrimaryReview type label (item 1 — "Matter", not "Record")', () => {
  it('a confirmed denorm-only primary carries recordTypeLabel as typeLabel', () => {
    const model = derivePrimaryReview(null, ASSOCIATION_STATUS_RESOLVED_VALUE, [], {
      recordName: 'Patent Application 19183531 - Elisa Liardo',
      recordNumber: 'PAT-942665',
      recordTypeLabel: 'Matter',
    });
    expect(model.state).toBe('confirmed');
    expect(model.primary?.targetName).toBe('Patent Application 19183531 - Elisa Liardo');
    expect(model.primary?.entity).toBe(''); // denorm-only: no typed entity
    expect(model.primary?.typeLabel).toBe('Matter');
  });
});

describe('candidate display values: provenance tokens are not a source of display values', () => {
  // Provenance shape as stored: the flat candidate carries a GUID targetId and its contributors carry name/number
  // tokens. Candidate names are resolved through the reader's own access, so none of these tokens is read.
  const prov = JSON.stringify({
    version: 1,
    direction: 'Incoming',
    decision: { status: '', autoFiled: false, killSwitchEnabled: false, autoFileThreshold: 0.85 },
    rungsFired: [],
    candidates: [
      {
        field: 'sprk_regardingmatter',
        targetEntity: 'sprk_matter',
        targetId: '86335ce3-4c18-f111-8343-7ced8d1dc988',
        reinforcedConfidence: 0.97,
        deterministicConfidence: 0.97,
        written: false,
        conflict: false,
        contributors: [
          {
            rung: 'RecordNameMatch',
            confidence: 0.97,
            provenance:
              'record-name-match:sprk_matter:where=subject:matched=number:name="Synthetic Matter Name":number="SYN-000001":reason="reference number in subject"',
          },
        ],
      },
      {
        field: 'sprk_regardingperson',
        targetEntity: 'contact',
        targetId: '8e9918a9-9021-f111-88b5-7c1e520aa4df',
        reinforcedConfidence: 0.7,
        deterministicConfidence: 0,
        written: false,
        conflict: false,
        contributors: [
          {
            rung: 'ContactNameMatch',
            confidence: 0.7,
            provenance: 'contact-name-match:where=body:matched=fullname:name="Synthetic Contact":reason="name in body"',
          },
        ],
      },
    ],
    signals: [],
  });

  it('takes no name or number from the contributor tokens: each card is pending on its id', () => {
    const model = derivePrimaryReview(prov, 100000001 /* pending */, [], {});
    const matter = model.candidates.find(c => c.entity === 'sprk_matter');
    const contact = model.candidates.find(c => c.entity === 'contact');
    expect(matter).toMatchObject({ targetName: '86335ce3-4c18-f111-8343-7ced8d1dc988', access: 'pending' });
    expect(matter?.recordNumber).toBeUndefined();
    expect(contact).toMatchObject({ targetName: '8e9918a9-9021-f111-88b5-7c1e520aa4df', access: 'pending' });
    const shown = JSON.stringify(model);
    expect(shown).not.toContain('Synthetic Matter Name');
    expect(shown).not.toContain('SYN-000001');
    expect(shown).not.toContain('Synthetic Contact');
    // The non-display facts still come through: the match reason and the confidence.
    expect(matter?.matchReason).toBe('Matched reference in subject line');
    expect(matter?.confidence).toBe(0.97);
  });
});
