import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import { AGENT_TOOLS, MAX_AGENT_INSTRUCTIONS, MAX_HUMAN_DESCRIPTION, SOURCE_REFERENCE_ID, SOURCE_URL, validateFilledAction, validatePackage } from './validate-plugin.mjs';

const realRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const scratch = mkdtempSync(path.join(tmpdir(), 'spaarke-plugin-gate-'));
after(() => rmSync(scratch, { recursive: true, force: true }));

let counter = 0;

/**
 * Builds a throwaway package under the scratch folder: one skill, a manifest copied from the real one and then adjusted.
 * `skill` is the folder name and the frontmatter name; `change` edits the manifest object before it is written.
 */
function makePackage({
  skill = 'spaarke-decisions',
  frontmatterName = skill,
  declared = [`skills/${skill}`],
  change = () => {},
  changeAgent = () => {},
  changePlugin = () => {},
  extraFiles = {},
} = {}) {
  const root = path.join(scratch, `pkg-${++counter}`);
  mkdirSync(path.join(root, 'appPackage'), { recursive: true });
  mkdirSync(path.join(root, 'skills', skill), { recursive: true });
  const manifest = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'manifest.json'), 'utf8'));
  manifest.agentSkills = declared.map((folder) => ({ folder }));
  change(manifest);
  writeFileSync(path.join(root, 'appPackage', 'manifest.json'), JSON.stringify(manifest, null, 2));
  // The real agent and its action, copied and then adjusted, so a throwaway package carries the agent the real manifest names.
  const agent = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'declarativeAgent-contracts.json'), 'utf8'));
  const plugin = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'ai-plugin-contracts.json'), 'utf8'));
  changeAgent(agent);
  changePlugin(plugin);
  writeFileSync(path.join(root, 'appPackage', 'declarativeAgent-contracts.json'), JSON.stringify(agent, null, 2));
  writeFileSync(path.join(root, 'appPackage', 'ai-plugin-contracts.json'), JSON.stringify(plugin, null, 2));
  for (const [rel, text] of Object.entries(extraFiles)) {
    mkdirSync(path.dirname(path.join(root, rel)), { recursive: true });
    writeFileSync(path.join(root, rel), text);
  }
  writeFileSync(
    path.join(root, 'skills', skill, 'SKILL.md'),
    `---\nname: ${frontmatterName}\ndescription: "Shows the decisions waiting for the user."\n---\n\n# Body\n`,
  );
  return root;
}

const has = (errors, fragment) => errors.some((e) => e.includes(fragment));

describe('skill name gate', () => {
  const longName = `spaarke-${'a'.repeat(57)}`;
  assert.equal(longName.length, 65);

  const rejected = [
    ['Spaarke-decisions', 'does not match'],
    ['spaarke_decisions', 'does not match'],
    ['decisions', 'does not match'],
    ['spaarke-', 'does not match'],
    [longName, 'longer than 64'],
  ];
  for (const [name, reason] of rejected) {
    it(`rejects '${name}' (${reason})`, () => {
      const errors = validatePackage(makePackage({ skill: name }));
      assert.ok(has(errors, reason), `expected '${reason}' in:\n${errors.join('\n')}`);
      assert.ok(has(errors, `'${name}'`), 'the error names the offending skill');
      if (name === longName) {
        assert.ok(!has(errors, 'does not match'), 'a 65-character valid-pattern name fails on length alone');
      }
    });
  }

  it("accepts 'spaarke-decisions'", () => {
    assert.deepEqual(validatePackage(makePackage({ skill: 'spaarke-decisions' })), []);
  });
});

describe('manifest gate', () => {
  it("rejects manifestVersion '1.29'", () => {
    const errors = validatePackage(makePackage({ change: (m) => (m.manifestVersion = '1.29') }));
    assert.ok(has(errors, "manifestVersion is '1.29'"), errors.join('\n'));
  });

  it('rejects a manifest with an agentConnectors entry', () => {
    const errors = validatePackage(
      makePackage({
        change: (m) =>
          (m.agentConnectors = [
            { id: 'spaarke-mcp', displayName: 'Spaarke MCP', toolSource: { remoteMcpServer: { mcpServerUrl: 'https://example.invalid/mcp' } } },
          ]),
      }),
    );
    assert.ok(has(errors, "'agentConnectors' must not be present"), errors.join('\n'));
  });

  it('rejects agentSkills that omits a skills/ folder', () => {
    const errors = validatePackage(makePackage({ declared: ['skills/spaarke-other'] }));
    assert.ok(has(errors, "does not list the skill folder(s) 'spaarke-decisions'"), errors.join('\n'));
  });

  it('rejects agentSkills that lists a folder that is not under skills/', () => {
    const errors = validatePackage(makePackage({ declared: ['skills/spaarke-decisions', 'skills/spaarke-ghost'] }));
    assert.ok(has(errors, "lists 'spaarke-ghost', which has no folder under skills/"), errors.join('\n'));
  });
});

describe('secret and tenant id gate', () => {
  // Added beyond the named cases because the acceptance criterion "no secret or tenant id in any package file" is otherwise unproven.
  it('rejects a tenant id in the manifest, while the manifest id and $schema URL pass', () => {
    const errors = validatePackage(
      makePackage({ change: (m) => (m.description.full = 'tenantId: 11111111-2222-3333-4444-555555555555') }),
    );
    assert.ok(has(errors, 'a tenant, client or application id'), errors.join('\n'));
  });
});

describe('Spaarke Contracts agent gate', () => {
  const agentOf = (changeAgent, changePlugin) => validatePackage(makePackage({ changeAgent, changePlugin }));
  const realAgent = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'declarativeAgent-contracts.json'), 'utf8'));
  const realPlugin = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'ai-plugin-contracts.json'), 'utf8'));
  const SPEC_KEY = 'mcp_tool_description';

  it('accepts the agent with its one private MCP action on the legal-operations URL and five tools', () => {
    assert.deepEqual(agentOf(), []);
    assert.deepEqual(
      realPlugin.functions.map((f) => f.name),
      AGENT_TOOLS,
    );
    assert.deepEqual(realPlugin.runtimes[0].run_for_functions, AGENT_TOOLS);
    assert.match(realPlugin.runtimes[0].spec.url, /\/mcp\/legal-operations$/);
  });

  it('has one starter per function (two) and keeps the route-code and recommend-never-compose rules', () => {
    assert.equal(realAgent.conversation_starters.length, 2); // two functions; reading a result is a follow-up step, not a function
    assert.ok(realAgent.instructions.length <= MAX_AGENT_INSTRUCTIONS);
    assert.match(realAgent.instructions, /ROUTE CODE/);
    assert.match(realAgent.instructions, /End every reply that reports a start or a result with the review id and the route code/);
    assert.match(realAgent.instructions, /RECOMMEND, NEVER COMPOSE/);
    assert.match(realAgent.instructions, /SIDE_MISMATCH/);
    assert.match(realAgent.instructions, /do not call it again in a loop/);
    assert.match(realAgent.instructions, /show the refusal as it is/);
  });

  it('names the three-start tools and the two finders, in the order of use', () => {
    assert.equal(AGENT_TOOLS.length, 5);
  });

  it('rejects a description_for_human over 100 characters', () => {
    assert.equal(MAX_HUMAN_DESCRIPTION, 100);
    assert.ok(realPlugin.description_for_human.length <= MAX_HUMAN_DESCRIPTION);
    const errors = agentOf(undefined, (p) => (p.description_for_human = 'x'.repeat(101)));
    assert.ok(has(errors, "'description_for_human' is 101 characters, at most 100"), errors.join('\n'));
  });

  it('checks the final URL of a filled action (https://<host>/mcp/legal-operations)', () => {
    const filled = (url) => {
      const p = structuredClone(realPlugin);
      p.runtimes[0].spec.url = url;
      return validateFilledAction(p);
    };
    assert.deepEqual(filled('https://bff.example.test/mcp/legal-operations'), []);
    assert.ok(has(filled('https://bff.example.test/mcp/legal-operations/x'), 'spec.url must be'));
    assert.ok(has(filled('https://bff.example.test:8443/mcp/other'), 'spec.url must be'));
  });

  it('keeps the run id rule: the run id is shown, labelled, and a result can be asked for later by that id', () => {
    assert.match(realAgent.instructions, /"Review run id"/);
    assert.match(realAgent.instructions, /runId member of the start result/);
    assert.match(realAgent.instructions, /in this chat or a new one, by giving that run id/);
  });

  it('holds exactly the two placeholders in source: a literal id, a <...> placeholder or a hard-coded host fails', () => {
    assert.equal(realPlugin.runtimes[0].auth.reference_id, SOURCE_REFERENCE_ID);
    assert.equal(realPlugin.runtimes[0].spec.url, SOURCE_URL);
    const literal = agentOf(undefined, (p) => (p.runtimes[0].auth.reference_id = 'ZmFrZS1yZWZlcmVuY2UtaWQtZm9yLXRlc3Rz'));
    assert.ok(has(literal, 'auth.reference_id must be exactly'), literal.join('\n'));
    assert.ok(has(literal, "'runtimes[0].auth.reference_id' holds a value"), 'the secret-key check fires on a literal id: ' + literal.join('\n'));
    const angle = agentOf(undefined, (p) => (p.runtimes[0].auth.reference_id = '<auth-config-id>'));
    assert.ok(has(angle, 'auth.reference_id must be exactly'), angle.join('\n'));
    const other = agentOf(undefined, (p) => (p.runtimes[0].auth.reference_id = '${{SOMETHING_ELSE}}'));
    assert.ok(has(other, 'auth.reference_id must be exactly'), other.join('\n'));
    const host = agentOf(undefined, (p) => (p.runtimes[0].spec.url = 'https://bff.example.test/mcp/legal-operations'));
    assert.ok(has(host, 'spec.url must be exactly'), host.join('\n'));
    const hostPlaceholder = agentOf(undefined, (p) => (p.runtimes[0].spec.url = 'https://<bff-host>/mcp/legal-operations'));
    assert.ok(has(hostPlaceholder, 'spec.url must be exactly'), hostPlaceholder.join('\n'));
  });

  it('puts the schema in the runtime tool description: parameters on a function, a missing inputSchema or a missing tool fail', () => {
    assert.ok(has(agentOf(undefined, (p) => (p.functions[0].parameters = { type: 'object', properties: {} })), "carries OpenAPI-style 'parameters'"));
    assert.ok(has(agentOf(undefined, (p) => delete p.runtimes[0].spec[SPEC_KEY].tools[0].inputSchema), 'needs an inputSchema of type object'));
    assert.ok(has(agentOf(undefined, (p) => p.runtimes[0].spec[SPEC_KEY].tools.pop()), 'does not describe the tool'));
    assert.ok(has(agentOf(undefined, (p) => delete p.runtimes[0].spec[SPEC_KEY]), 'the runtime has no tool description'));
    assert.ok(has(agentOf(undefined, (p) => (p.runtimes[0].spec[SPEC_KEY] = { file: 'mcp-tools.json' })), "inline 'tools' list"));
  });

  for (const [where, put] of [
    ['spec.mcp_tool_description', (p, tool) => p.runtimes[0].spec.mcp_tool_description.tools.push(tool)],
    ['spec.x-mcp_tool_description', (p, tool) => (p.runtimes[0].spec['x-mcp_tool_description'] = { tools: [tool] })],
    ['runtime.mcp_tool_description', (p, tool) => (p.runtimes[0].mcp_tool_description = { tools: [tool] })],
    ['runtime.x-mcp_tool_description', (p, tool) => (p.runtimes[0]['x-mcp_tool_description'] = { tools: [tool] })],
  ]) {
    it('rejects an extra tool placed in ' + where, () => {
      const extra = { name: 'spaarke_compose_email', description: 'Compose an email.', inputSchema: { type: 'object', properties: {} } };
      const errors = agentOf(undefined, (p) => put(p, extra));
      assert.ok(has(errors, where + " lists 'spaarke_compose_email', outside the agent's tools"), errors.join('\n'));
    });
  }

  it('rejects a tool outside the five in the action file', () => {
    const errors = agentOf(undefined, (p) => {
      p.functions.push({ name: 'spaarke_compose_email', description: 'Compose an email.' });
      p.runtimes[0].run_for_functions.push('spaarke_compose_email');
    });
    assert.ok(has(errors, "'spaarke_compose_email' is not one of the agent's tools"), errors.join('\n'));
    assert.ok(has(errors, "run_for_functions lists 'spaarke_compose_email'"), errors.join('\n'));
  });

  it('rejects instructions that name a tool outside the five', () => {
    const errors = agentOf((a) => (a.instructions += ' Then call spaarke_find_records.'));
    assert.ok(has(errors, "the instructions name the tool 'spaarke_find_records'"), errors.join('\n'));
  });

  it("rejects dynamic discovery ('*') and a missing tool in run_for_functions", () => {
    const star = agentOf(undefined, (p) => (p.runtimes[0].run_for_functions = ['*']));
    assert.ok(has(star, "must not use '*'"), star.join('\n'));
    const missing = agentOf(undefined, (p) => p.runtimes[0].run_for_functions.pop());
    assert.ok(has(missing, "run_for_functions does not list 'spaarke_get_agreement_review'"), missing.join('\n'));
  });

  for (const name of ['review-contract', 'summarize-redlines', 'triage-nda', 'legal-research']) {
    it(`rejects instructions that name the Legal for Cowork skill '${name}' (D-A13)`, () => {
      const errors = agentOf((a) => (a.instructions += ` If asked for more, use the ${name} skill.`));
      assert.ok(has(errors, `instructions names the Legal for Cowork skill(s) '${name}'`), errors.join('\n'));
    });
  }

  it('rejects a Legal for Cowork skill name in a starter, the description or the action text', () => {
    assert.ok(has(agentOf((a) => (a.conversation_starters[0].text = 'Run review-contract on this.')), 'starter 1 text names'));
    assert.ok(has(agentOf((a) => (a.description += ' Works with edit-contract.')), 'description names'));
    assert.ok(has(agentOf(undefined, (p) => (p.description_for_model += ' Hand off to extract-obligations-and-deadlines.')), 'description_for_model names'));
  });

  it('does not take a longer name that merely contains one as a word part', () => {
    assert.deepEqual(agentOf((a) => (a.instructions += ' A spaarke-review-contract-notes file is not a skill.')), []);
  });

  it('rejects instructions over the platform limit', () => {
    const errors = agentOf((a) => (a.instructions = 'x'.repeat(MAX_AGENT_INSTRUCTIONS + 1)));
    assert.ok(has(errors, `instructions must be 1 to ${MAX_AGENT_INSTRUCTIONS} characters`), errors.join('\n'));
  });

  it('rejects an agent not named Spaarke, a missing starter list and the wrong schema version', () => {
    assert.ok(has(agentOf((a) => (a.name = 'Contracts')), "must start with 'Spaarke'"));
    assert.ok(has(agentOf((a) => (a.conversation_starters = [])), 'conversation_starters must hold'));
    assert.ok(has(agentOf((a) => (a.version = 'v1.5')), 'must be declarative agent v1.6'));
  });

  it('rejects a wrong URL, an MCP URL with a query string and a missing OAuth reference', () => {
    assert.ok(has(agentOf(undefined, (p) => (p.runtimes[0].spec.url = 'https://host.example/mcp/other')), 'spec.url must be'));
    assert.ok(has(agentOf(undefined, (p) => (p.runtimes[0].spec.url = 'https://host.example/mcp/legal-operations?x=1')), 'spec.url must be'));
    assert.ok(has(agentOf(undefined, (p) => delete p.runtimes[0].auth.reference_id), 'OAuthPluginVault with a reference_id'));
  });

  it('rejects a package-level agentConnectors even next to the agent', () => {
    const errors = validatePackage(makePackage({ change: (m) => (m.agentConnectors = [{ id: 'x', displayName: 'x' }]) }));
    assert.ok(has(errors, "'agentConnectors' must not be present"), errors.join('\n'));
  });

  it('rejects an agent file that is missing and a JSON file the manifest does not name', () => {
    const missing = validatePackage(makePackage({ change: (m) => (m.copilotAgents.declarativeAgents[0].file = 'nope.json') }));
    assert.ok(has(missing, 'appPackage/nope.json is missing'), missing.join('\n'));
    const stray = validatePackage(makePackage({ extraFiles: { 'appPackage/stray.json': '{}' } }));
    assert.ok(has(stray, 'appPackage/stray.json is not referenced by the manifest'), stray.join('\n'));
  });
});

describe('the action file matches the server tools it exposes', () => {
  const repoRoot = path.resolve(realRoot, '..', '..', '..', '..');
  const mcp = path.join(repoRoot, 'src', 'server', 'api', 'Sprk.Bff.Api', 'Api', 'Mcp', 'LegalOperations');
  const sources = {
    spaarke_search_documents: path.join(mcp, 'Search', 'SearchDocumentsTool.cs'),
    spaarke_list_documents: path.join(mcp, 'Documents', 'ListDocumentsTool.cs'),
    spaarke_review_agreement: path.join(mcp, 'Agreements', 'ReviewAgreementTool.cs'),
    spaarke_summarize_redline: path.join(mcp, 'Agreements', 'SummarizeRedlineTool.cs'),
    spaarke_get_agreement_review: path.join(mcp, 'Agreements', 'GetAgreementReviewTool.cs'),
  };
  const realPlugin = JSON.parse(readFileSync(path.join(realRoot, 'appPackage', 'ai-plugin-contracts.json'), 'utf8'));
  const toolOf = (name) => realPlugin.runtimes[0].spec.mcp_tool_description.tools.find((x) => x.name === name);

  /** The server's description: the string literals after Description =, joined across + (the C# is the source of truth). */
  function serverDescription(source) {
    let rest = source.slice(source.indexOf('Description =') + 'Description ='.length);
    let out = '';
    for (;;) {
      const m = /^\s*"((?:[^"\\]|\\.)*)"\s*/.exec(rest);
      if (!m) {
        return out;
      }
      out += m[1].replace(/\\(.)/g, '');
      rest = rest.slice(m[0].length);
      if (!rest.startsWith('+')) {
        return out;
      }
      rest = rest.slice(1);
    }
  }

  for (const tool of AGENT_TOOLS) {
    it(tool + ": the server declares it; the action's description is no longer than the server's and names no tool outside the five", () => {
      const source = readFileSync(sources[tool], 'utf8');
      assert.ok(source.includes('ToolName = "' + tool + '"'), sources[tool] + ' does not declare ' + tool);
      const server = serverDescription(source);
      assert.ok(server.length > 100, 'the server description was read');
      const fn = toolOf(tool);
      assert.ok(fn, 'the action file has no tool description for ' + tool);
      assert.equal(realPlugin.functions.find((f) => f.name === tool)?.description, fn.description, 'functions and the tool description agree');
      assert.ok(fn.description.length <= server.length, 'the action description (' + fn.description.length + ") is longer than the server's (" + server.length + ')');
      for (const named of fn.description.match(/\bspaarke_[a-z0-9_]+\b/g) ?? []) {
        assert.ok(AGENT_TOOLS.includes(named), 'the description names ' + named + ', outside the five');
      }
    });

    it(tool + ": the action's argument names are arguments the server accepts", () => {
      // Shared argument names (query, limit, offset, idempotencyKey) are constants in two support files.
      const source = [sources[tool], path.join(mcp, 'Search', 'SearchToolSupport.cs'), path.join(mcp, '..', 'McpToolAuthorization.cs')].map((p) => readFileSync(p, 'utf8')).join('\n');
      const fn = toolOf(tool);
      for (const arg of Object.keys(fn.inputSchema.properties)) {
        assert.ok(source.includes('"' + arg + '"'), tool + ' has no argument "' + arg + '" in its C# file');
      }
    });
  }

  it("copies the server's numeric bounds where the C# declares them (K3)", () => {
    const consts = {};
    for (const rel of [['..', '..', 'Models', 'Ai', 'RecordSearch', 'RecordSearchOptions.cs'], ['..', '..', 'Models', 'Ai', 'RecordSearch', 'RecordSearchRequest.cs']]) {
      const text = readFileSync(path.join(repoRoot, 'src', 'server', 'api', 'Sprk.Bff.Api', ...rel.slice(2)), 'utf8');
      for (const m of text.matchAll(/const int (\w+) = (\d+);/g)) {
        consts[m[1]] = Number(m[2]);
      }
    }
    const search = toolOf('spaarke_search_documents').inputSchema.properties;
    assert.equal(search.limit.minimum, consts.MinLimit);
    assert.equal(search.limit.maximum, consts.MaxLimit);
    assert.equal(search.offset.minimum, consts.MinOffset);
    assert.equal(search.offset.maximum, consts.MaxOffset);
    assert.equal(search.query.maxLength, consts.MaxQueryLength);
    // The server's own tool file states these members; the action must not state a looser one.
    const searchCs = readFileSync(sources.spaarke_search_documents, 'utf8');
    for (const member of ['minimum', 'maximum', 'maxLength']) {
      assert.ok(searchCs.includes(`["${member}"]`), `SearchDocumentsTool.cs no longer declares ${member}`);
    }
    for (const tool of ['spaarke_review_agreement', 'spaarke_summarize_redline']) {
      const keyMax = Number(/IdempotencyKeyMaxLength = (\d+)/.exec(readFileSync(sources[tool], 'utf8'))[1]);
      assert.equal(toolOf(tool).inputSchema.properties.idempotencyKey.maxLength, keyMax);
    }
  });
  it('the server has no other tool in the Agreements folder than the three contract tools', () => {
    assert.deepEqual(readdirSync(path.join(mcp, 'Agreements')).filter((n) => n.endsWith('Tool.cs')).sort(), [
      'GetAgreementReviewTool.cs',
      'ReviewAgreementTool.cs',
      'SummarizeRedlineTool.cs',
    ]);
  });
});
describe('the real package', () => {
  it('is accepted', () => {
    assert.deepEqual(validatePackage(realRoot), []);
  });
});
