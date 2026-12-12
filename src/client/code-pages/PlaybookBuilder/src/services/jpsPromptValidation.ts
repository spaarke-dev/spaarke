/**
 * JPS prompt sanity (`sprk_systemprompt`) — authoring-time guard (FR-P4-04).
 *
 * The OpenAI function-schema and Binding JSON column validators live in
 * `@spaarke/ui-components` (`utils/openAiSchemaValidator`), shared with the ScopeConfigEditor PCF (#3094).
 * This one stays here: it is PlaybookBuilder-only (no other host authors JPS prompts).
 *
 * `sprk_systemprompt` carries either flat prompt text (passes through) or a
 * JPS document (starts with `{` — rendered by PromptSchemaRenderer). A JPS
 * body that is not valid JSON silently falls back to JSON-as-plain-text at
 * runtime, so it is an authoring error here.
 */
export function validateJpsPrompt(rawPrompt: string): string | null {
  const trimmed = rawPrompt.trim();
  if (trimmed === '' || !trimmed.startsWith('{')) return null;

  let parsed: unknown;
  try {
    parsed = JSON.parse(trimmed);
  } catch (err) {
    return `prompt starts with '{' (JPS) but is not valid JSON: ${err instanceof Error ? err.message : 'parse error'}`;
  }

  const isObject = (value: unknown): value is Record<string, unknown> =>
    typeof value === 'object' && value !== null && !Array.isArray(value);

  if (!isObject(parsed) || !isObject(parsed['instruction'])) {
    return "JPS prompt must carry an 'instruction' object (role/task/constraints) — see notes/jps/*.jps.json examples";
  }

  return null;
}
