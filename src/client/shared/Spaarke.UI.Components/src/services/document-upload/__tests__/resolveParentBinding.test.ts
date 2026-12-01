/**
 * resolveParentBinding — the one decision about whether a parent type can hold `sprk_document` rows (#3355).
 *
 * The upload wizard runs it BEFORE uploading so a parent type with no document lookup (e.g. `contact`) is refused with
 * nothing stored; `DocumentRecordService.createDocuments` runs the same function per file.
 *
 * Classification (ADR-038 §7): MAINTAIN — shared upload contract.
 */

import { resolveParentBinding, UnsupportedParentError } from '../DocumentRecordService';
import type { NavMapClient } from '../NavMapClient';
import type { EntityDocumentConfig, ILogger } from '../types';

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
