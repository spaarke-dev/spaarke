/**
 * resolveParentBinding — the one decision about whether a parent type can hold `sprk_document` rows (#3355).
 *
 * The upload wizard runs it BEFORE uploading so a parent type with no document lookup (e.g. `contact`) is refused with
 * nothing stored; `DocumentRecordService.createDocuments` runs the same function per file.
 *
 * Classification (ADR-038 §7): MAINTAIN — shared upload contract.
 */

import { DocumentRecordService, resolveParentBinding, UnsupportedParentError } from '../DocumentRecordService';
import type { NavMapClient } from '../NavMapClient';
import type { EntityDocumentConfig, ILogger, ParentContext, SpeFileMetadata } from '../types';

const silentLogger: ILogger = {
  info: () => undefined,
  warn: () => undefined,
  error: () => undefined,
  debug: () => undefined,
};

const matterConfig: EntityDocumentConfig = {
  entityName: 'sprk_matter',
  lookupFieldName: 'sprk_matter',
  relationshipSchemaName: 'sprk_matter_document',
  navigationPropertyName: 'sprk_Matter',
  containerIdField: 'sprk_containerid',
  displayNameField: 'sprk_matternumber',
  entitySetName: 'sprk_matters',
};

// No hardcoded navigationPropertyName: the NavMap answer is the only source.
const contactConfig: EntityDocumentConfig = {
  entityName: 'contact',
  lookupFieldName: 'sprk_contact',
  relationshipSchemaName: 'contact_document',
  containerIdField: 'sprk_containerid',
  displayNameField: 'fullname',
  entitySetName: 'contacts',
};

const resolver = (name: string): EntityDocumentConfig | null =>
  ({ sprk_matter: matterConfig, contact: contactConfig })[name as 'sprk_matter' | 'contact'] ?? null;

function navMap(impl: (child: string, relationship: string) => Promise<unknown>): NavMapClient {
  return { getLookupNavigation: impl } as unknown as NavMapClient;
}

const notFound = () => Object.assign(new Error('Metadata not found.'), { status: 404 });

describe('resolveParentBinding', () => {
  it('returns the NavMap navigation property and target entity set', async () => {
    const calls: Array<[string, string]> = [];
    const client = navMap(async (child, relationship) => {
      calls.push([child, relationship]);
      return { navigationPropertyName: 'sprk_Matter', targetEntity: 'sprk_matter', source: 'dataverse' };
    });

    const binding = await resolveParentBinding(client, resolver, 'sprk_matter', silentLogger);

    expect(binding).toEqual({ navigationPropertyName: 'sprk_Matter', targetEntitySetName: 'sprk_matters' });
    expect(calls).toEqual([['sprk_document', 'sprk_matter_document']]);
  });

  it('throws UnsupportedParentError, without asking NavMap, when no entity config exists', async () => {
    let asked = false;
    const client = navMap(async () => {
      asked = true;
      return {};
    });

    await expect(resolveParentBinding(client, resolver, 'sprk_unknown', silentLogger)).rejects.toBeInstanceOf(
      UnsupportedParentError
    );
    expect(asked).toBe(false);
  });

  it('rethrows the NavMap error (with its status) when the lookup is missing and there is no hardcoded fallback', async () => {
    const client = navMap(async () => {
      throw notFound();
    });

    await expect(resolveParentBinding(client, resolver, 'contact', silentLogger)).rejects.toMatchObject({
      status: 404,
    });
  });

  it('falls back to the hardcoded navigation property when NavMap fails and the config has one', async () => {
    const client = navMap(async () => {
      throw notFound();
    });

    const binding = await resolveParentBinding(client, resolver, 'sprk_matter', silentLogger);

    expect(binding).toEqual({ navigationPropertyName: 'sprk_Matter', targetEntitySetName: 'sprk_matters' });
  });
});

describe('DocumentRecordService.createDocuments with a binding the caller already resolved (#3355)', () => {
  const file = { id: 'item-1', name: 'a.docx', size: 1, driveId: 'drive-1' } as unknown as SpeFileMetadata;
  const parent: ParentContext = { parentEntityName: 'sprk_matter', parentRecordId: 'rec-1', parentDisplayName: 'M' };
  const binding = { navigationPropertyName: 'sprk_Matter', targetEntitySetName: 'sprk_matters' };

  function service(navMapCalls: string[]) {
    const created: Array<Record<string, unknown>> = [];
    const svc = new DocumentRecordService({
      dataverseClient: {
        createRecord: async (_entity: string, data: Record<string, unknown>) => {
          created.push(data);
          return { id: `doc-${created.length}` };
        },
        updateRecord: async () => undefined,
      },
      attachFile: async () => undefined,
      // NavMap is down for every call after the preflight.
      navMapClient: navMap(async (_child, relationship) => {
        navMapCalls.push(relationship);
        throw Object.assign(new Error('Server error occurred while querying metadata.'), { status: 500 });
      }),
      getEntityConfig: (name: string) => ({ ...contactConfig, entityName: name }),
      logger: silentLogger,
    });
    return { svc, created };
  }

  it('creates every record from the given binding and asks NavMap nothing', async () => {
    const calls: string[] = [];
    const { svc, created } = service(calls);

    const results = await svc.createDocuments(
      [file, { ...file, id: 'item-2', name: 'b.docx' }],
      parent,
      { documentName: '' },
      binding
    );

    expect(results.map(r => r.success)).toEqual([true, true]);
    expect(calls).toEqual([]);
    expect(created.every(p => p['sprk_Matter@odata.bind'] === '/sprk_matters(rec-1)')).toBe(true);
  });

  it('without a binding still resolves per file (the previous behaviour): a NavMap failure fails the file', async () => {
    const calls: string[] = [];
    const { svc } = service(calls);

    const [result] = await svc.createDocuments([file], parent, { documentName: '' });

    expect(result.success).toBe(false);
    expect(calls).toEqual(['contact_document']);
  });
});
