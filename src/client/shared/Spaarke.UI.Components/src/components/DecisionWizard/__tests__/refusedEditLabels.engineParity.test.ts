/**
 * refusedEditLabels.engineParity.test.ts - the label map and the redline engine's refusal codes cannot drift apart
 * (spaarke-intake-pipeline-r1 task 015b review).
 *
 * `REFUSED_EDIT_LABELS` is a hand copy of the engine's `EDIT_REFUSAL_CODES` (`src/accelerators/core/engines/ooxml_redline.py`) plus the
 * BFF's own `edit_invalid`. The engine says its set is closed and that a new code is added "only with a message to that project", which
 * is a prose rule. This test is the mechanical one: it READS the engine source (never imports it) and fails on ANY difference, in
 * either direction, between {engine codes + `edit_invalid`} and the map's keys. A code the engine gained but the map lacks would show the
 * generic label; a key the engine dropped would be dead text.
 *
 * Enforced by: this test. Maintenance: when it fails, add (or remove) the code in `refusedEditLabels.ts` with a short neutral label, and
 * tell the intake project.
 */
import * as fs from 'fs';
import * as path from 'path';
import { REFUSED_EDIT_LABELS } from '../refusedEditLabels';

/** The code the BFF adds itself (the precheck of an edit it cannot even send); it is not an engine code. */
const BFF_ONLY_CODES = ['edit_invalid'];

const ENGINE_SOURCE = path.resolve(
  __dirname,
  // __tests__ -> DecisionWizard -> components -> src -> Spaarke.UI.Components -> shared -> client -> (repo) src
  '../../../../../../../accelerators/core/engines/ooxml_redline.py'
);

/** The keys of the engine's `EDIT_REFUSAL_CODES` dict literal, from the Python source text. Throws when the literal is not found. */
export function extractEngineEditRefusalCodes(source: string): string[] {
  const start = /^EDIT_REFUSAL_CODES\s*=\s*\{/m.exec(source);
  if (!start) throw new Error('EDIT_REFUSAL_CODES = { ... } was not found in the engine source.');
  const rest = source.slice(start.index + start[0].length);
  const end = rest.indexOf('\n}');
  if (end < 0) throw new Error('The end of the EDIT_REFUSAL_CODES literal was not found in the engine source.');
  const keys = [...rest.slice(0, end).matchAll(/^\s*"([a-z_]+)"\s*:/gm)].map(m => m[1]);
  if (keys.length === 0)
    throw new Error('EDIT_REFUSAL_CODES holds no codes: the extraction no longer matches the source.');
  return keys;
}

/** Every difference between the expected codes and the label keys, in either direction (empty when they agree). */
export function codeDifferences(expected: readonly string[], labelKeys: readonly string[]): string[] {
  const want = new Set(expected);
  const have = new Set(labelKeys);
  return [
    ...[...want].filter(c => !have.has(c)).map(c => `missing label for ${c}`),
    ...[...have].filter(c => !want.has(c)).map(c => `label for unknown code ${c}`),
  ].sort();
}

describe('the label map and the engine refusal codes', () => {
  it('agree exactly, in both directions (engine codes + edit_invalid vs the label keys)', () => {
    const engine = extractEngineEditRefusalCodes(fs.readFileSync(ENGINE_SOURCE, 'utf8'));

    expect(engine.length).toBeGreaterThanOrEqual(11);
    expect(codeDifferences([...engine, ...BFF_ONLY_CODES], Object.keys(REFUSED_EDIT_LABELS))).toEqual([]);
  });

  describe('the detector itself (must-fire and must-not-fire controls)', () => {
    const fixture = (codes: string[]) =>
      [
        '# comment',
        'EDIT_REFUSAL_CODES = {',
        ...codes.map(c => `    "${c}": "plain words, with a comma",`),
        '}',
        'OTHER = {"x": 1}',
      ].join('\n');

    it('extracts exactly the dict keys and nothing after the literal', () => {
      expect(extractEngineEditRefusalCodes(fixture(['a_b', 'c']))).toEqual(['a_b', 'c']);
    });

    it('fires when the engine gains a code the map lacks', () => {
      const engine = extractEngineEditRefusalCodes(
        fixture([...Object.keys(REFUSED_EDIT_LABELS).filter(k => !BFF_ONLY_CODES.includes(k)), 'brand_new_code'])
      );

      expect(codeDifferences([...engine, ...BFF_ONLY_CODES], Object.keys(REFUSED_EDIT_LABELS))).toEqual([
        'missing label for brand_new_code',
      ]);
    });

    it('fires when the map keeps a code the engine dropped', () => {
      const withoutOne = Object.keys(REFUSED_EDIT_LABELS).filter(k => !BFF_ONLY_CODES.includes(k) && k !== 'not_found');
      const engine = extractEngineEditRefusalCodes(fixture(withoutOne));

      expect(codeDifferences([...engine, ...BFF_ONLY_CODES], Object.keys(REFUSED_EDIT_LABELS))).toEqual([
        'label for unknown code not_found',
      ]);
    });

    it('does not fire when they agree', () => {
      const engine = extractEngineEditRefusalCodes(
        fixture(Object.keys(REFUSED_EDIT_LABELS).filter(k => !BFF_ONLY_CODES.includes(k)))
      );

      expect(codeDifferences([...engine, ...BFF_ONLY_CODES], Object.keys(REFUSED_EDIT_LABELS))).toEqual([]);
    });

    it('throws, rather than passing on nothing, when the literal moves or changes shape', () => {
      expect(() => extractEngineEditRefusalCodes('x = 1')).toThrow(/not found/);
      expect(() => extractEngineEditRefusalCodes('EDIT_REFUSAL_CODES = {\n}')).toThrow(/no codes/);
    });
  });
});
