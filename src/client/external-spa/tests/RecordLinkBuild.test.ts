// R4 D-53 (#3469): `recordSearchFor` / `recordPathFor` build the link that opens a record on the workspace (what the retired
// `/project/{id}` route redirects to). They are the inverse of `parseRecordLink`, never build a link the parser would ignore,
// keep every other query parameter and leave exactly one `record`.
import { describe, expect, it } from 'vitest';
import {
  parseRecordLink,
  recordPathFor,
  recordSearchFor,
  RECORD_LINK_TOKENS,
} from '../src/components/detail/record-targets';

const ID = '3F2C9A10-5B6D-4E7F-8A9B-0C1D2E3F4A5B';
const LOWER = ID.toLowerCase();

describe('recordSearchFor', () => {
  it('a project GUID: record=project:{lowercase id}, with customer kept', () => {
    const search = recordSearchFor('?customer=acme', 'sprk_project', ID);
    expect(search).toBe(`?customer=acme&record=project:${LOWER}`);
    expect(parseRecordLink(search as string)).toEqual({ entityName: 'sprk_project', recordId: LOWER });
  });

  it('no other query: just the record', () => {
    expect(recordSearchFor('', 'sprk_project', ID)).toBe(`?record=project:${LOWER}`);
  });

  it('an existing record parameter (one or several) is replaced: exactly one record, others kept in order', () => {
    const search = recordSearchFor(
      `?record=matter:${LOWER}&customer=acme&record=invoice:${LOWER}&x=1`,
      'sprk_project',
      ID
    ) as string;
    const params = new URLSearchParams(search);
    expect(params.getAll('record')).toEqual([`project:${LOWER}`]);
    expect(params.get('customer')).toBe('acme');
    expect(params.get('x')).toBe('1');
    expect(parseRecordLink(search)?.entityName).toBe('sprk_project');
  });

  it.each(['not-a-guid', '', '../api', `${LOWER}x`, '00000000-0000-0000-0000-00000000000'])(
    'must-not-fire: id %j is not a GUID -> null',
    id => {
      expect(recordSearchFor('?customer=acme', 'sprk_project', id)).toBeNull();
      expect(recordPathFor('sprk_project', id)).toBeNull();
    }
  );

  it.each(['sprk_gridconfiguration', 'constructor', '', 'project'])(
    'must-not-fire: entity %j has no link token -> null',
    entity => {
      expect(recordSearchFor('?customer=acme', entity, ID)).toBeNull();
      expect(recordPathFor(entity, ID)).toBeNull();
    }
  );

  it('every entity with a token round-trips through parseRecordLink', () => {
    for (const entityName of Object.values(RECORD_LINK_TOKENS)) {
      expect(parseRecordLink(recordSearchFor('', entityName, ID) as string)).toEqual({ entityName, recordId: LOWER });
    }
  });
});

describe('recordPathFor', () => {
  it('is the workspace root with the record link', () => {
    expect(recordPathFor('sprk_project', ID)).toBe(`/?record=project:${LOWER}`);
  });
});
