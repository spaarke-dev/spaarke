/**
 * Which search a record form gets (#3635): a search within the record only for the record types the BFF supports.
 */
import { resolveRecordSearchScope, searchScopeForRecordTable } from '../../services/recordSearchScope';

const RECORD_ID = '3a785f76-c773-f011-b4cb-6045bdd8b757';

describe('searchScopeForRecordTable', () => {
  it.each([
    ['sprk_matter', 'matter'],
    ['sprk_project', 'project'],
    ['sprk_invoice', 'invoice'],
    ['sprk_workassignment', 'sprk_workassignment'],
    ['SPRK_MATTER', 'matter'],
  ])('%s → %s', (table, scope) => {
    expect(searchScopeForRecordTable(table)).toBe(scope);
  });

  it.each(['sprk_budget', 'sprk_document', 'account', 'contact', 'sprk_event', '', null, undefined])(
    '%s → not supported',
    table => {
      expect(searchScopeForRecordTable(table)).toBeNull();
    }
  );
});

describe('resolveRecordSearchScope', () => {
  it('a supported record form searches within that record, whatever scope is configured', () => {
    expect(resolveRecordSearchScope('sprk_matter', RECORD_ID, 'entity')).toEqual({
      scope: 'matter',
      unsupportedRecordType: false,
    });
    expect(resolveRecordSearchScope('sprk_project', RECORD_ID, 'all')).toEqual({
      scope: 'project',
      unsupportedRecordType: false,
    });
  });

  it('a Budget form with the default scope is not available, and is not sent as sprk_budget', () => {
    expect(resolveRecordSearchScope('sprk_budget', RECORD_ID, 'entity')).toEqual({
      scope: 'entity',
      unsupportedRecordType: true,
    });
  });

  it.each(['sprk_document', 'account', 'contact'])('a %s form is not available', table => {
    expect(resolveRecordSearchScope(table, RECORD_ID, 'entity').unsupportedRecordType).toBe(true);
  });

  it('a record form whose table is unknown is not available', () => {
    expect(resolveRecordSearchScope(null, RECORD_ID, 'entity').unsupportedRecordType).toBe(true);
  });

  it('an unsupported record form configured for all records searches all records', () => {
    expect(resolveRecordSearchScope('sprk_budget', RECORD_ID, 'all')).toEqual({
      scope: 'all',
      unsupportedRecordType: false,
    });
  });

  it('off a record form, the configured scope is kept', () => {
    expect(resolveRecordSearchScope(null, null, 'all')).toEqual({ scope: 'all', unsupportedRecordType: false });
    expect(resolveRecordSearchScope('sprk_budget', null, 'entity')).toEqual({
      scope: 'entity',
      unsupportedRecordType: false,
    });
  });
});
