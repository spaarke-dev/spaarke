import { validateJpsPrompt } from '../jpsPromptValidation';

describe('validateJpsPrompt', () => {
  it('accepts flat text prompts (pass-through path)', () => {
    expect(validateJpsPrompt('Summarize the document below.')).toBeNull();
  });

  it('accepts empty', () => {
    expect(validateJpsPrompt('')).toBeNull();
  });

  it('accepts a valid JPS document with an instruction object', () => {
    expect(
      validateJpsPrompt(JSON.stringify({ instruction: { role: 'You are…', task: 'Do…' }, output: { fields: [] } }))
    ).toBeNull();
  });

  it('rejects a {-prefixed body that is not valid JSON', () => {
    expect(validateJpsPrompt('{ "instruction": ')).toContain('not valid JSON');
  });

  it('rejects JPS JSON without an instruction object', () => {
    expect(validateJpsPrompt('{"output":{"fields":[]}}')).toContain("'instruction' object");
  });
});
