/**
 * ConnectionsWriteHandler tests — the FR-21 / ADR-024 delegation contract.
 *
 * The PCF MUST NOT reimplement regarding write logic: `applyRegardingSelection`
 * must delegate the SET path to the shared `applyResolverFields`. We mock the
 * shared service and assert it is called (with the catalog-derived nav args) and
 * that the host record's regarding is persisted through the BFF re-file
 * (`refileThroughBff` — UAC-r2 task 147 r1: a regarding write moves the owner, so it is never a
 * `webApi.updateRecord`; without the re-file it is refused). The two host-field writers (status advance +
 * override-reason persist) stay on `webApi.updateRecord` and are asserted to write the right columns.
 */

// Mock the shared library BEFORE importing the handler.
jest.mock('@spaarke/ui-components', () => {
  const CATALOG = [
    {
      entityType: 'sprk_matter',
      entitySet: 'sprk_matters',
      lookupAttribute: 'sprk_regardingmatter',
      navPropHint: 'matter',
    },
    { entityType: 'contact', entitySet: 'contacts', lookupAttribute: 'sprk_regardingcontact', navPropHint: 'contact' },
  ];
  return {
    __esModule: true,
    TODO_REGARDING_CATALOG: CATALOG,
    // The handler no longer carries private copies of these — it calls the shared ones. Pass the REAL implementations
    // through (from TS source) so the nav-prop discovery + its single shared cache, and the catalog lookup, are
    // exercised for real rather than stubbed.
    discoverNavProps: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/services/PolymorphicResolverService'
    ).discoverNavProps,
    _resetNavPropCacheForTests: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/services/PolymorphicResolverService'
    )._resetNavPropCacheForTests,
    findHostRegardingLookup: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/services/PolymorphicResolverService'
    ).findHostRegardingLookup,
    NO_REGARDING_LOOKUP_MESSAGE: 'No field for that type.',
    REGARDING_LOOKUPS_UNREAD_MESSAGE: 'Fields not read.',
    findRegardingCatalogEntry: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/services/TodoRegardingUpdateBuilder'
    ).findRegardingCatalogEntry,
    applyResolverFields: jest.fn().mockResolvedValue({ recordNumber: 'MTR-2025-0001', displayName: 'Acme v. Beta' }),
    // Real implementation (task 089 / ADR-044): the mock must match it, not just the
    // signature — `ConnectionsWriteHandler.ts` calls `cleanGuid(...).length === 36` to
    // validate the host record id, so a stub that doesn't lowercase/brace-strip would
    // pass tests a real mismatch would catch.
    cleanGuid: (id: string | null | undefined) => (id ?? '').replace(/[{}]/g, '').trim().toLowerCase(),
    // Same behaviour as the shared helper (PolymorphicResolverService.nullRecordNumberWhenTargetHasNone, which has its
    // own unit tests): null the number when the payload has none AND the host carries the regarding pair.
    nullRecordNumberWhenTargetHasNone: (
      payload: Record<string, unknown>,
      navProps: Array<{ columnName: string }>
    ): void => {
      if (payload['sprk_regardingrecordnumber'] !== undefined) return;
      if (!navProps.some(n => n.columnName.toLowerCase() === 'sprk_regardingrecordtype')) return;
      payload['sprk_regardingrecordnumber'] = null;
    },
    // Task 158 fix round 3 (item 4): a refused re-file is told from a saved one with documents still being filed (409
    // refile_unfinished) by the shared test — the real one, from TS source.
    isRefileUnfinished: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/utils/adapters/bffChildWriteAdapter'
    ).isRefileUnfinished,
  };
});

import { applyResolverFields, discoverNavProps } from '@spaarke/ui-components';
import {
  applyRegardingSelection,
  advanceAssociationStatus,
  persistOverrideReason,
  unlinkRegarding,
  _resetNavPropCacheForTests,
  type IResolverWriteContext,
} from '@spaarke/communication-components/logic/connections';

const NAV_PROPS_RESPONSE = {
  ok: true,
  json: async () => ({
    value: [
      {
        ReferencingAttribute: 'sprk_regardingmatter',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingMatter',
        ReferencedEntity: 'sprk_matter',
      },
      {
        ReferencingAttribute: 'sprk_regardingcontact',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingContact',
        ReferencedEntity: 'contact',
      },
    ],
  }),
};

function mkCtx(overrides?: Partial<IResolverWriteContext>): IResolverWriteContext {
  return {
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    webApi: { updateRecord: jest.fn().mockResolvedValue({}) } as any,
    hostEntity: 'sprk_communication',
    hostRecordId: '22222222-2222-2222-2222-222222222222',
    refileThroughBff: jest.fn().mockResolvedValue(undefined),
    // Task 158 part 3c: the association status goes through the BFF filing route, alone.
    associationStatusThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 0 }),
    ...overrides,
  };
}

beforeEach(() => {
  _resetNavPropCacheForTests();
  (applyResolverFields as jest.Mock).mockClear();
});

describe('applyRegardingSelection', () => {
  // #5206
  const contactLookups = (...columns: string[]) =>
    jest.fn().mockResolvedValue({
      ok: true,
      json: async () => ({
        value: columns.map(c => ({
          ReferencingAttribute: c,
          ReferencingEntityNavigationPropertyName: c,
          ReferencedEntity: 'contact',
        })),
      }),
    }) as unknown as typeof fetch;
  const contact = { entityType: 'contact', recordId: 'con-1', recordName: 'Jane Doe' };

  it('files a contact in the person field of the message', async () => {
    const ctx = mkCtx();
    const lookups = contactLookups('sprk_createdbycontact', 'sprk_regardingperson');
    const result = await applyRegardingSelection(ctx, contact, undefined, lookups);
    expect(result.success).toBe(true);
    expect((applyResolverFields as jest.Mock).mock.calls[0][7]).toBe('sprk_regardingperson');
  });

  it('writes nothing when the host has no regarding lookup for the record type', async () => {
    const ctx = mkCtx();
    const result = await applyRegardingSelection(ctx, contact, undefined, contactLookups('sprk_createdbycontact'));
    expect(result).toMatchObject({ success: false, error: 'No field for that type.' });
    expect(applyResolverFields).not.toHaveBeenCalled();
    expect(ctx.refileThroughBff).not.toHaveBeenCalled();
  });

  it('says so when the fields of the message could not be read', async () => {
    const ctx = mkCtx();
    const result = await applyRegardingSelection(ctx, contact, undefined, contactLookups());
    expect(result).toMatchObject({ success: false, error: 'Fields not read.' });
    expect(ctx.refileThroughBff).not.toHaveBeenCalled();
  });

  it('delegates the SET path to the shared applyResolverFields and persists through the BFF re-file', async () => {
    const ctx = mkCtx();
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);

    const result = await applyRegardingSelection(
      ctx,
      { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme v. Beta' },
      undefined,
      fetchMock as unknown as typeof fetch
    );

    expect(result.success).toBe(true);
    // The shared service is the SOLE regarding write logic (FR-21 / ADR-024).
    expect(applyResolverFields).toHaveBeenCalledTimes(1);
    const args = (applyResolverFields as jest.Mock).mock.calls[0];
    expect(args[3]).toBe('sprk_matter'); // entityType
    expect(args[4]).toBe('sprk_matters'); // entitySet
    expect(args[5]).toBe('mtr-1'); // recordId
    expect(args[7]).toBe('sprk_regardingmatter'); // the host's own lookup
    // Host record persisted — through the BFF re-file, never webApi.updateRecord (UAC-r2 task 147 r1).
    expect(ctx.refileThroughBff).toHaveBeenCalledWith(
      'sprk_communication',
      '22222222-2222-2222-2222-222222222222',
      expect.any(Object)
    );
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
    // ADDITIVE (multi-association): sibling typed lookups are NOT nulled — the
    // handler must never emit a `...@odata.bind: null` (that would discard other
    // associations; code-review C1).
    const payload = (ctx.refileThroughBff as jest.Mock).mock.calls[0][2];
    const nulledBinds = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
    expect(nulledBinds).toHaveLength(0);
  });

  it('files two selections additively — the second write does NOT clear the first (C1 regression guard)', async () => {
    const ctx = mkCtx();
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);

    await applyRegardingSelection(
      ctx,
      { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme v. Beta' },
      undefined,
      fetchMock as unknown as typeof fetch
    );
    await applyRegardingSelection(
      ctx,
      { entityType: 'contact', recordId: 'con-1', recordName: 'Jane Doe' },
      undefined,
      fetchMock as unknown as typeof fetch
    );

    // Both slots delegated to the shared SET path — neither call nulls the other.
    expect(applyResolverFields).toHaveBeenCalledTimes(2);
    const allPayloads = (ctx.refileThroughBff as jest.Mock).mock.calls.map(c => c[2]);
    for (const payload of allPayloads) {
      const nulledBinds = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
      expect(nulledBinds).toHaveLength(0);
    }
    // The two writes targeted the two different entity types (matter, contact).
    const targetedTypes = (applyResolverFields as jest.Mock).mock.calls.map(c => c[3]);
    expect(targetedTypes).toEqual(['sprk_matter', 'contact']);
  });

  it('REFUSES the regarding write when the BFF re-file is not wired — nothing goes through webApi (fail closed)', async () => {
    const ctx = mkCtx({ refileThroughBff: undefined });
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);

    const result = await applyRegardingSelection(
      ctx,
      { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme v. Beta' },
      undefined,
      fetchMock as unknown as typeof fetch
    );

    expect(result.success).toBe(false);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it("a refused re-file surfaces the server's message and writes nothing else", async () => {
    const refusal = new Error('The record was not found, or you do not have access to it.');
    const ctx = mkCtx({ refileThroughBff: jest.fn().mockRejectedValue(refusal) });
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);

    const result = await applyRegardingSelection(
      ctx,
      { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme v. Beta' },
      undefined,
      fetchMock as unknown as typeof fetch
    );

    expect(result.success).toBe(false);
    expect(result.error).toContain('The record was not found, or you do not have access to it.');
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });

  describe('the primary changes to a target with no number (045c review round 3)', () => {
    /** A host that carries the regarding pair (the record-type lookup). */
    const PAIR_NAV_PROPS_RESPONSE = {
      ok: true,
      json: async () => ({
        value: [
          {
            ReferencingAttribute: 'sprk_regardingmatter',
            ReferencingEntityNavigationPropertyName: 'sprk_RegardingMatter',
            ReferencedEntity: 'sprk_matter',
          },
          {
            ReferencingAttribute: 'sprk_regardingcontact',
            ReferencingEntityNavigationPropertyName: 'sprk_RegardingContact',
            ReferencedEntity: 'contact',
          },
          {
            ReferencingAttribute: 'sprk_regardingrecordtype',
            ReferencingEntityNavigationPropertyName: 'sprk_RegardingRecordType',
            ReferencedEntity: 'sprk_recordtype_ref',
          },
        ],
      }),
    };

    it('nulls the previous primary number when the shared write left none', async () => {
      const ctx = mkCtx();
      (applyResolverFields as jest.Mock).mockResolvedValueOnce({ recordNumber: null, displayName: 'Jane Doe' });

      await applyRegardingSelection(
        ctx,
        { entityType: 'contact', recordId: 'con-1', recordName: 'Jane Doe' },
        undefined,
        jest.fn().mockResolvedValue(PAIR_NAV_PROPS_RESPONSE) as unknown as typeof fetch
      );

      const payload = (ctx.refileThroughBff as jest.Mock).mock.calls[0][2];
      expect('sprk_regardingrecordnumber' in payload).toBe(true);
      expect(payload['sprk_regardingrecordnumber']).toBeNull();
    });

    it('keeps the number the shared write produced', async () => {
      const ctx = mkCtx();
      (applyResolverFields as jest.Mock).mockImplementationOnce(async (_w, payload: Record<string, unknown>) => {
        payload['sprk_regardingrecordnumber'] = 'MAT-2';
        return { recordNumber: 'MAT-2', displayName: 'Acme' };
      });

      await applyRegardingSelection(
        ctx,
        { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme' },
        undefined,
        jest.fn().mockResolvedValue(PAIR_NAV_PROPS_RESPONSE) as unknown as typeof fetch
      );

      const payload = (ctx.refileThroughBff as jest.Mock).mock.calls[0][2];
      expect(payload['sprk_regardingrecordnumber']).toBe('MAT-2');
    });

    it('writes no number key to a host without the regarding pair (a missing column is a 400)', async () => {
      const ctx = mkCtx();
      (applyResolverFields as jest.Mock).mockResolvedValueOnce({ recordNumber: null, displayName: 'Jane Doe' });

      await applyRegardingSelection(
        ctx,
        { entityType: 'contact', recordId: 'con-1', recordName: 'Jane Doe' },
        undefined,
        jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch
      );

      const payload = (ctx.refileThroughBff as jest.Mock).mock.calls[0][2];
      expect('sprk_regardingrecordnumber' in payload).toBe(false);
    });
  });

  it('rejects an unknown entity type without calling the shared service', async () => {
    const ctx = mkCtx();
    const result = await applyRegardingSelection(
      ctx,
      { entityType: 'sprk_unknown', recordId: 'x', recordName: 'X' },
      undefined,
      jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch
    );
    expect(result.success).toBe(false);
    expect(applyResolverFields).not.toHaveBeenCalled();
  });
});

describe('advanceAssociationStatus', () => {
  // Task 158 part 3c (owner ruling 2): Resolved goes through the BFF's filing route with a status-only body (the caller's
  // own update, which files the email's documents with it) — never through context.webAPI.
  it('sends sprk_associationstatus = Resolved (100000000) through the BFF, never context.webAPI', async () => {
    const ctx = mkCtx();
    const res = await advanceAssociationStatus(ctx);
    expect(res.success).toBe(true);
    expect(ctx.associationStatusThroughBff).toHaveBeenCalledWith('sprk_communication', expect.any(String), 100000000);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('a host without the BFF status change is refused and writes nothing through context.webAPI', async () => {
    const ctx = mkCtx({ associationStatusThroughBff: undefined });
    const res = await advanceAssociationStatus(ctx);
    expect(res.success).toBe(false);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('is a no-op (success) without a persisted host record', async () => {
    const ctx = mkCtx({ hostRecordId: undefined });
    const res = await advanceAssociationStatus(ctx);
    expect(res.success).toBe(true);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });
});

describe('unlinkRegarding', () => {
  it('nulls exactly ONE typed lookup (the unlinked entity) and touches no sibling', async () => {
    const ctx = mkCtx();
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);

    const res = await unlinkRegarding(ctx, 'sprk_matter', fetchMock as unknown as typeof fetch);

    expect(res.success).toBe(true);
    // Single re-file that nulls ONLY the matter nav-prop — additive-safe removal, through the BFF.
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
    const payload = (ctx.refileThroughBff as jest.Mock).mock.calls[0][2];
    expect(payload).toEqual({ 'sprk_RegardingMatter@odata.bind': null });
    // Exactly one nulled bind — never a bulk clear-and-set.
    const nulledBinds = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
    expect(nulledBinds).toHaveLength(1);
  });

  it('errors when the host entity has no regarding lookup for that type', async () => {
    const ctx = mkCtx();
    const fetchMock = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);
    const res = await unlinkRegarding(ctx, 'sprk_project', fetchMock as unknown as typeof fetch);
    expect(res.success).toBe(false);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
    expect(ctx.refileThroughBff).not.toHaveBeenCalled();
  });

  it('is a no-op (success) without a persisted host record', async () => {
    const ctx = mkCtx({ hostRecordId: undefined });
    const res = await unlinkRegarding(ctx, 'sprk_matter', jest.fn() as unknown as typeof fetch);
    expect(res.success).toBe(true);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });
});

describe('persistOverrideReason', () => {
  it('mutates the decision block and rewrites sprk_associationprovenance (feedback signal only)', async () => {
    const ctx = mkCtx();
    const provenance = JSON.stringify({ decision: { status: 'Suggested' }, candidates: [] });

    const res = await persistOverrideReason(
      ctx,
      provenance,
      'sprk_regardingmatter',
      'wrong matter',
      '2026-07-15T00:00:00.000Z'
    );

    expect(res.success).toBe(true);
    const call = (ctx.webApi.updateRecord as jest.Mock).mock.calls[0];
    const written = JSON.parse(call[2].sprk_associationprovenance);
    expect(written.decision.overrideReason).toBe('wrong matter');
    expect(written.decision.overriddenField).toBe('sprk_regardingmatter');
    expect(written.decision.overriddenAt).toBe('2026-07-15T00:00:00.000Z');
    // No status write here — override capture must not advance the filing.
    expect(call[2].sprk_associationstatus).toBeUndefined();
  });

  // Data minimisation: names are resolved through the reader's own access, so a form loaded before the server rewrote
  // the column must not write the older display tokens back with the override reason.
  it('an override save on a v1 document writes no name=/number= tokens and keeps everything else', async () => {
    const ctx = mkCtx();
    const v1 = {
      version: 1,
      direction: 'Incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch', 'ContactNameMatch', 'DocumentAssociation', 'SemanticMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: 'aaaaaaaa-0000-4000-8000-000000000001',
          targetName: 'Kept Target Name',
          reinforcedConfidence: 0.9,
          deterministicConfidence: 0.9,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.9,
              // A raw quote inside the name (written before values were escaped).
              provenance:
                'record-name-match:sprk_matter:where=subject:matched=name:name="Token "Quoted" Matter":' +
                'number="TOK-0001":reason="name in subject"',
            },
            {
              rung: 'DocumentAssociation',
              confidence: 0.8,
              provenance:
                'attachment-document:document=dddddddd-0000-4000-8000-000000000001:name="Token Exhibit.pdf":' +
                'link=sprk_matter:target=sprk_matter',
            },
            {
              rung: 'SemanticMatch',
              confidence: 0.7,
              provenance: 'semantic:sprk_matter:score=0.81:Token Semantic Reason; name Token Matter',
            },
            { rung: 'ThreadContinuity', confidence: 0.6, provenance: 'thread:in-reply-to' },
          ],
        },
        {
          field: 'sprk_regardingperson',
          targetEntity: 'contact',
          targetId: 'aaaaaaaa-0000-4000-8000-000000000002',
          reinforcedConfidence: 0.75,
          deterministicConfidence: 0.75,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'ContactNameMatch',
              confidence: 0.75,
              provenance: 'contact-name-match:where=body:matched=fullname:name="Token Contact":reason="name in body"',
            },
          ],
        },
      ],
      signals: [
        {
          category: 'SemanticMatch',
          confidence: 0.7,
          provenance: 'semantic:sprk_project:score=0.72:Token Signal Reason',
          obligations: ['respond'],
        },
      ],
    };

    const res = await persistOverrideReason(
      ctx,
      JSON.stringify(v1),
      'sprk_regardingmatter',
      'wrong matter',
      '2026-07-15T00:00:00.000Z'
    );

    expect(res.success).toBe(true);
    const raw = (ctx.webApi.updateRecord as jest.Mock).mock.calls[0][2].sprk_associationprovenance as string;
    expect(raw).not.toMatch(/name=|number=|Token|TOK-0001/);
    const written = JSON.parse(raw);
    const [matter, contact] = written.candidates;
    expect(matter.contributors.map((c: { provenance: string }) => c.provenance)).toEqual([
      'record-name-match:sprk_matter:where=subject:matched=name:reason="name in subject"',
      'attachment-document:document=dddddddd-0000-4000-8000-000000000001:link=sprk_matter:target=sprk_matter',
      'semantic:sprk_matter:score=0.81:hybrid record-index match',
      'thread:in-reply-to',
    ]);
    expect(contact.contributors[0].provenance).toBe(
      'contact-name-match:where=body:matched=fullname:reason="name in body"'
    );
    expect(written.signals[0].provenance).toBe('semantic:sprk_project:score=0.72:hybrid record-index match');
    // Everything else is kept as it was.
    expect(written.signals[0].obligations).toEqual(['respond']);
    // A stored candidate name is a display value too: provenance stores ids, not display values.
    expect(matter.targetName).toBeUndefined();
    expect(raw).not.toContain('Kept Target Name');
    // The row was cleaned, so it is now the id-only form.
    expect(written.version).toBe(2);
    expect(matter.contributors.map((c: { rung: string }) => c.rung)).toEqual(
      v1.candidates[0]!.contributors.map(c => c.rung)
    );
    expect(written.rungsFired).toEqual(v1.rungsFired);
    expect(written.decision).toEqual({
      status: 'Suggested',
      autoFiled: false,
      overrideReason: 'wrong matter',
      overriddenField: 'sprk_regardingmatter',
      overriddenAt: '2026-07-15T00:00:00.000Z',
    });
  });

  it('an override save removes a stored targetName from every candidate and marks the row version 2', async () => {
    const ctx = mkCtx();
    const v1 = {
      version: 1,
      decision: { status: 'Suggested' },
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetId: 'aaaaaaaa-0000-4000-8000-000000000001',
          targetName: 'Name One',
          contributors: [],
        },
        { field: 'sprk_regardingproject', targetId: 'aaaaaaaa-0000-4000-8000-000000000003', targetName: 'Name Two' },
      ],
      signals: [],
    };

    const res = await persistOverrideReason(
      ctx,
      JSON.stringify(v1),
      'sprk_regardingmatter',
      'r',
      '2026-07-15T00:00:00.000Z'
    );

    expect(res.success).toBe(true);
    const raw = (ctx.webApi.updateRecord as jest.Mock).mock.calls[0][2].sprk_associationprovenance as string;
    expect(raw).not.toMatch(/Name One|Name Two|targetName/);
    const written = JSON.parse(raw);
    expect(written.candidates.map((c: { targetId: string }) => c.targetId)).toEqual([
      'aaaaaaaa-0000-4000-8000-000000000001',
      'aaaaaaaa-0000-4000-8000-000000000003',
    ]);
    expect(written.version).toBe(2);
  });

  it('must not fire: an override save on a row with nothing to remove keeps its version', async () => {
    const ctx = mkCtx();
    const clean = {
      version: 1,
      decision: { status: 'Suggested' },
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetId: 'aaaaaaaa-0000-4000-8000-000000000001',
          contributors: [{ rung: 'ThreadContinuity', confidence: 0.6, provenance: 'thread:in-reply-to' }],
        },
      ],
      signals: [],
    };

    const res = await persistOverrideReason(
      ctx,
      JSON.stringify(clean),
      'sprk_regardingmatter',
      'r',
      '2026-07-15T00:00:00.000Z'
    );

    expect(res.success).toBe(true);
    const written = JSON.parse((ctx.webApi.updateRecord as jest.Mock).mock.calls[0][2].sprk_associationprovenance);
    expect(written.version).toBe(1);
    expect(written.candidates[0].contributors[0].provenance).toBe('thread:in-reply-to');
  });

  it('fails gracefully when the provenance JSON is unparseable', async () => {
    const ctx = mkCtx();
    const res = await persistOverrideReason(ctx, '{bad', 'sprk_regardingmatter', 'x', '2026-07-15T00:00:00.000Z');
    expect(res.success).toBe(false);
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });
});

// Pattern D (#2803 / #2804): the handler keeps no private nav-prop cache or catalog lookup of its own. It reads and fills
// the SHARED cache, so the metadata query runs once per host entity however many writers ask for it.
describe('shared nav-prop discovery (no private copy)', () => {
  it('reuses the shared cache: a host discovered through the shared discoverNavProps is not queried again', async () => {
    const sharedFetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);
    await discoverNavProps('sprk_communication', sharedFetch as unknown as typeof fetch);

    const handlerFetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);
    await applyRegardingSelection(
      mkCtx(),
      { entityType: 'sprk_matter', recordId: 'mtr-1', recordName: 'Acme v. Beta' },
      undefined,
      handlerFetch as unknown as typeof fetch
    );

    expect(sharedFetch).toHaveBeenCalledTimes(1);
    expect(handlerFetch).not.toHaveBeenCalled();
  });

  it('_resetNavPropCacheForTests clears the shared cache', async () => {
    const first = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);
    await discoverNavProps('sprk_communication', first as unknown as typeof fetch);

    _resetNavPropCacheForTests();

    const second = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE);
    await discoverNavProps('sprk_communication', second as unknown as typeof fetch);
    expect(second).toHaveBeenCalledTimes(1);
  });

  it("an unknown entity type is refused with this handler's own error prefix", async () => {
    const result = await applyRegardingSelection(
      mkCtx(),
      { entityType: 'sprk_nothing', recordId: 'x-1', recordName: 'X' },
      undefined,
      jest.fn() as unknown as typeof fetch
    );

    expect(result.success).toBe(false);
    expect(result.error).toBe(
      '[CommunicationConnections] Unknown entity type "sprk_nothing". Allowed: sprk_matter, contact.'
    );
  });
});
