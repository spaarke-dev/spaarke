/**
 * parseDataParams.test — each launch value is decoded exactly once (spaarke-mda-darkmode-theme-r3 task 060, review
 * round 1, finding 4).
 *
 * The encoding chain: a ribbon script builds `data` as `key=<encodeURIComponent(value)>&...`; `navigateTo` puts the whole
 * string in the code page URL as `?data=<encodeURIComponent(data)>`; the code page parses that URL. The value is
 * therefore encoded twice on the URL and must be decoded twice: once by the URL query (`URLSearchParams.get('data')`)
 * and once by the key=value parse. A third decode turned an encoded `&` / `=` inside a record name into a separator (it
 * could inject `entityId` / `entityType`) and threw on a `%` (the whole launch data was dropped).
 *
 * Classification (ADR-038 §7): MAINTAIN — the shared launch-data decoder every code page uses.
 */
import { parseDataParams } from '../parseDataParams';

const ID = 'aaaaaaaa-1111-4111-8111-111111111111';

/** The `?data=` search a code page receives for a launch built the way `sprk_wizard_commands.js` builds it. */
function platformSearch(recordName: string, extra = ''): string {
  const data = `entityType=sprk_matter&entityId=${ID}&recordName=${encodeURIComponent(recordName)}${extra}`;
  return `?data=${encodeURIComponent(data)}`;
}

describe('parseDataParams — a launch value is decoded exactly once', () => {
  it.each([
    ['an ampersand', 'Smith & Jones'],
    ['an equals sign', 'a=b'],
    ['a percent sign', '100% Owned'],
    ['a literal percent escape', 'Report %26 Notes'],
    ['a plus sign', 'C++ Licensing'],
    ['a plus between words', 'Smith+Jones'],
    [
      'a name that spells an injected parameter',
      `x&entityId=bbbbbbbb-2222-4222-8222-222222222222&entityType=sprk_project`,
    ],
    ['non-ASCII characters', 'Müller – Société Générale'],
  ])('keeps %s inside the record name', (_label, name) => {
    const params = parseDataParams(platformSearch(name, '&bffBaseUrl=https%3A%2F%2Fbff.example'));
    expect(params.recordName).toBe(name);
    expect(params.entityId).toBe(ID);
    expect(params.entityType).toBe('sprk_matter');
    expect(params.bffBaseUrl).toBe('https://bff.example');
    expect(Object.keys(params).sort()).toEqual(['bffBaseUrl', 'entityId', 'entityType', 'recordName']);
  });

  it('reads an envelope the launcher encoded whole before navigateTo (WorkspaceGrid, subgrid commands, search)', () => {
    // `navigateTo({ data: encodeURIComponent(dataString) })`: the platform encodes the already-encoded string again.
    const dataString = `entityType=sprk_matter&entityId=${ID}&recordName=${encodeURIComponent('Smith & Jones')}`;
    const params = parseDataParams(`?data=${encodeURIComponent(encodeURIComponent(dataString))}`);
    expect(params).toEqual({ entityType: 'sprk_matter', entityId: ID, recordName: 'Smith & Jones' });
  });

  it('still reads a plain Xrm data envelope and raw URL parameters', () => {
    expect(parseDataParams('?data=mode%3Dedit%26id%3D42')).toEqual({ mode: 'edit', id: '42' });
    expect(parseDataParams('?documentId=abc-123&matterId=def-456')).toEqual({
      documentId: 'abc-123',
      matterId: 'def-456',
    });
  });
});
