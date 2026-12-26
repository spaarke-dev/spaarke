import { previewNumber } from '../services/numberPreview';

const y2027 = new Date(2027, 5, 1);

describe('the numbering example', () => {
  it('renders the documented example and the default pattern', () => {
    expect(previewNumber('{client}-{type}{yyyy}-{seq:4}', 'client', y2027)).toEqual({ ok: true, example: 'ACME-P2027-0012' });
    expect(previewNumber('{type}{yyyy}-{seq:4}', 'firm', y2027)).toEqual({ ok: true, example: 'P2027-0012' });
  });

  it('renders a two-digit year, literal text and a wider sequence', () => {
    expect(previewNumber('IP/{yy}/{seq:6}', 'firm', y2027)).toEqual({ ok: true, example: 'IP/27/000012' });
    expect(previewNumber('{SEQ:2}', 'firm', y2027)).toMatchObject({ ok: true, example: '12' });
  });

  it('a pattern the BFF would refuse has no example, with the reason', () => {
    const cases: Array<[string, 'firm' | 'client' | 'type', RegExp]> = [
      ['', 'firm', /Type a pattern/],
      ['{type}', 'firm', /needs one \{seq:n\}/],
      ['{seq:2}{seq:3}', 'firm', /only one/],
      ['{seq:4}{bogus}', 'firm', /not a token/],
      ['{seq:0}', 'firm', /not a token/],
      ['{seq:10}', 'firm', /not a token/],
      ['{seq:4', 'firm', /never closed/],
      ['seq:4}', 'firm', /closing brace/],
      ['{type}-{seq:4}', 'client', /needs \{client\}/],
      ['{client}-{seq:4}', 'type', /needs \{type\}/],
    ];
    for (const [pattern, scope, reason] of cases) {
      const result = previewNumber(pattern, scope, y2027);
      expect(result.ok).toBe(false);
      expect(result.ok ? '' : result.reason).toMatch(reason);
    }
  });
});
