#!/usr/bin/env node
// Build gate for the Spaarke Copilot / Cowork plugin package (spaarkeai-mcp-bff-api-r1 task 040).
//
// The package carries skills and one declarative agent (Spaarke Contracts, specialist-legal-agents-contracts-r2 task 032), and no
// agentConnectors (the MCP server is registered once per tenant as the federated connector "Spaarke MCP"; notes/decisions.md,
// 2026-11-23). The agent has its own private MCP action on the same URL (rule R1', .claude/constraints/copilot-tenant.md). This
// gate fails the build on:
//   - a skill folder or frontmatter name that does not match ^spaarke(-[a-z0-9]+)+$, is longer than 64 characters,
//     or differs from its folder (naming note section 1, agreed with spaarke-legal-ai-accelerator-r1, OD-20);
//   - a manifestVersion other than 1.30;
//   - any agentConnectors key;
//   - an agentSkills list that is not exactly the folders under skills/;
//   - a skill description outside 1..1024 characters;
//   - a tenant or client id next to an identity name, a token, a private key, a secret-valued JSON key, or an
//     env.*.json value that is not a placeholder (ADR-028: no secret or tenant id in the package);
//   - a declarative agent that is not shaped as AGENT_SCHEMA_VERSION with its own action file, whose instructions are over
//     MAX_AGENT_INSTRUCTIONS, that exposes a tool outside AGENT_TOOLS (the closed list), that uses dynamic discovery ("*"), or
//     whose agent text names a Legal for Cowork skill (D-A13; the names are read from the accelerator's gates.py, read-only);
//   - a JSON file under appPackage/ that the manifest does not reference.
// The name-and-trigger, collision and notice gates run in the build (scripts/package-gates.mjs), not here.
//
// Usage: node scripts/validate-plugin.mjs [packageRoot]   (default: the folder above scripts/). Exit 1 on any error.
// No third-party dependencies.

import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export const SKILL_NAME_PATTERN = /^spaarke(-[a-z0-9]+)+$/;
export const MAX_NAME_LENGTH = 64;
export const MAX_DESCRIPTION_LENGTH = 1024;
export const MAX_SKILLS = 20;
export const REQUIRED_MANIFEST_VERSION = '1.30';

// The Spaarke Contracts agent (task 032). Working functions only: key terms, obligations, the document check and export have no
// MCP tool yet, so none is named here. A new tool is added to this list in the same change that ships the tool.
export const AGENT_TOOLS = [
  'spaarke_search_documents',
  'spaarke_list_documents',
  'spaarke_review_agreement',
  'spaarke_summarize_redline',
  'spaarke_get_agreement_review',
];
export const AGENT_MCP_PATH = '/mcp/legal-operations';
// In source the action holds these two placeholders and nothing else; the build fills them (scripts/package-gates.mjs).
export const SOURCE_REFERENCE_ID = '${{SPAARKE_COPILOT_AUTH_CONFIG_ID}}';
export const SOURCE_URL = 'https://${{SPAARKE_BFF_HOST}}' + AGENT_MCP_PATH;
export const AGENT_SCHEMA_VERSION = 'v1.6';
export const PLUGIN_SCHEMA_VERSION = 'v2.4';
export const MAX_AGENT_INSTRUCTIONS = 8000; // declarative agent v1.6: instructions at most 8000 characters
export const MAX_AGENT_DESCRIPTION = 1000;
export const MAX_AGENT_NAME = 100;
export const MAX_STARTERS = 12;
export const MAX_HUMAN_DESCRIPTION = 100; // plugin description_for_human: at most 100 characters
export const AGENT_NAME_PATTERN = /^Spaarke( [A-Za-z0-9]+)+$/; // R3: packages and agents are "Spaarke ..."
const TOOL_NAME_IN_TEXT = /\bspaarke_[a-z0-9_]+\b/g;

const GATES_PY = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..', '..', '..', 'src', 'accelerators', 'build', 'gates.py');

/**
 * The Microsoft Legal for Cowork skill names the accelerator lint refuses (RESERVED_NAMES in src/accelerators/build/gates.py), read from
 * that file so there is one list. Read-only. Throws when the list cannot be found: a gate that cannot read its list must fail, not pass.
 */
export function readReservedNames(gatesFile = GATES_PY) {
  const text = readFileSync(gatesFile, 'utf8');
  const block = /RESERVED_NAMES\s*=\s*\{([^}]*)\}/.exec(text);
  const names = block ? [...block[1].matchAll(/["']([a-z0-9-]+)["']/g)].map((m) => m[1]) : [];
  if (names.length === 0) {
    throw new Error(`no RESERVED_NAMES list found in ${gatesFile}`);
  }
  return names;
}

/** The reserved names that appear as whole words (hyphen-aware, as gates.py reads them) in `text`. */
export function reservedNamesIn(text, names) {
  return names.filter((n) => new RegExp(`(?<![\\w-])${n.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}(?![\\w-])`).test(text));
}

const GUID = '[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}';
const ZERO_GUID = /^0{8}-0{4}-0{4}-0{4}-0{12}$/;
// An environment placeholder, resolved at build time as env.dev.json does for the April package: ${{NAME}} or <name>.
const PLACEHOLDER = /^(\$\{\{\s*[A-Za-z0-9_]+\s*\}\}|<[^<>]+>)$/;
const SECRET_KEY = /secret|password|passwd|api[_-]?key|token|credential|connection[_-]?string|reference[_-]?id/i;
const IDENTITY_GUID = new RegExp(
  `\\b(?:tenant|tid|client|app(?:lication)?[_-]?id|directory|aad)[\\w-]*["']?\\s*[:=]\\s*["']?${GUID}`,
  'i',
);
const AUTHORITY_GUID = new RegExp(`(?:login\\.microsoftonline\\.com|sts\\.windows\\.net)/${GUID}`, 'i');
const JWT = /\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\./;
const PRIVATE_KEY = /-----BEGIN [A-Z ]*PRIVATE KEY-----/;
const SKIP_DIRS = new Set(['node_modules', 'dist', 'scripts', '.git']);
const TEXT_EXTENSIONS = new Set(['.json', '.md']);

/** Errors for one skill name (a folder name or a frontmatter name). `label` says where the name came from. */
export function checkSkillName(name, label) {
  const errors = [];
  if (typeof name !== 'string' || name.length === 0) {
    return [`${label}: the name is missing`];
  }
  if (name.length > MAX_NAME_LENGTH) {
    errors.push(`${label}: '${name}' is ${name.length} characters, longer than ${MAX_NAME_LENGTH}`);
  }
  if (!SKILL_NAME_PATTERN.test(name)) {
    errors.push(`${label}: '${name}' does not match ${SKILL_NAME_PATTERN} (lower-case kebab-case starting with 'spaarke-')`);
  }
  return errors;
}

/** The scalar `key: value` lines of a SKILL.md frontmatter block; a surrounding pair of quotes is removed. Null when there is none. */
export function parseFrontmatter(text) {
  const match = /^---\r?\n([\s\S]*?)\r?\n---(?:\r?\n|$)/.exec(text);
  if (!match) {
    return null;
  }
  const fields = {};
  for (const line of match[1].split(/\r?\n/)) {
    const pair = /^([A-Za-z_][\w-]*):\s*(.*)$/.exec(line);
    if (pair) {
      fields[pair[1]] = pair[2].trim().replace(/^(["'])([\s\S]*)\1$/, '$2');
    }
  }
  return fields;
}

function walk(dir, visit) {
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    if (entry.isDirectory()) {
      if (!SKIP_DIRS.has(entry.name)) {
        walk(path.join(dir, entry.name), visit);
      }
    } else {
      visit(path.join(dir, entry.name));
    }
  }
}

function skillFolders(root) {
  const dir = path.join(root, 'skills');
  if (!existsSync(dir)) {
    return [];
  }
  return readdirSync(dir, { withFileTypes: true })
    .filter((e) => e.isDirectory())
    .map((e) => e.name)
    .sort();
}

function checkManifest(root, folders, errors) {
  const file = path.join(root, 'appPackage', 'manifest.json');
  if (!existsSync(file)) {
    errors.push('appPackage/manifest.json is missing');
    return;
  }
  let manifest;
  try {
    manifest = JSON.parse(readFileSync(file, 'utf8'));
  } catch (e) {
    errors.push(`appPackage/manifest.json is not valid JSON: ${e.message}`);
    return;
  }

  if (manifest.manifestVersion !== REQUIRED_MANIFEST_VERSION) {
    errors.push(`manifest: manifestVersion is '${manifest.manifestVersion}', it must be exactly '${REQUIRED_MANIFEST_VERSION}'`);
  }
  if (Object.prototype.hasOwnProperty.call(manifest, 'agentConnectors')) {
    errors.push(
      "manifest: 'agentConnectors' must not be present. This package carries skills only; the server is registered once per tenant as the connector 'Spaarke MCP'",
    );
  }

  const skills = manifest.agentSkills;
  if (!Array.isArray(skills) || skills.length === 0) {
    errors.push("manifest: 'agentSkills' must list the skill folders under skills/");
    return manifest;
  }
  if (skills.length > MAX_SKILLS) {
    errors.push(`manifest: agentSkills has ${skills.length} entries, the schema allows at most ${MAX_SKILLS}`);
  }
  const declared = [];
  for (const [i, entry] of skills.entries()) {
    const folder = entry && typeof entry.folder === 'string' ? entry.folder.replace(/^\.\//, '') : null;
    const m = folder === null ? null : /^skills\/([^/]+)\/?$/.exec(folder);
    if (!m) {
      errors.push(`manifest: agentSkills[${i}].folder must be 'skills/<name>' relative to the package root, got ${JSON.stringify(entry?.folder)}`);
    } else {
      declared.push(m[1]);
    }
  }
  const missing = folders.filter((f) => !declared.includes(f));
  const unknown = declared.filter((f) => !folders.includes(f));
  if (missing.length > 0) {
    errors.push(`manifest: agentSkills does not list the skill folder(s) ${missing.map((f) => `'${f}'`).join(', ')} under skills/`);
  }
  if (unknown.length > 0) {
    errors.push(`manifest: agentSkills lists ${unknown.map((f) => `'${f}'`).join(', ')}, which has no folder under skills/`);
  }
  if (new Set(declared).size !== declared.length) {
    errors.push('manifest: agentSkills lists a folder more than once');
  }
  return manifest;
}

function checkSkills(root, folders, errors) {
  if (folders.length === 0) {
    errors.push('skills/ holds no skill folder');
  }
  for (const folder of folders) {
    errors.push(...checkSkillName(folder, `skills/${folder} (folder)`));
    const file = path.join(root, 'skills', folder, 'SKILL.md');
    if (!existsSync(file)) {
      errors.push(`skills/${folder}/SKILL.md is missing`);
      continue;
    }
    const fields = parseFrontmatter(readFileSync(file, 'utf8'));
    if (!fields) {
      errors.push(`skills/${folder}/SKILL.md has no frontmatter block`);
      continue;
    }
    errors.push(...checkSkillName(fields.name, `skills/${folder}/SKILL.md (frontmatter name)`));
    if (fields.name && fields.name !== folder) {
      errors.push(`skills/${folder}/SKILL.md: frontmatter name '${fields.name}' must equal the folder name '${folder}'`);
    }
    const length = (fields.description ?? '').length;
    if (length < 1 || length > MAX_DESCRIPTION_LENGTH) {
      errors.push(`skills/${folder}/SKILL.md: description is ${length} characters, it must be 1 to ${MAX_DESCRIPTION_LENGTH}`);
    }
  }
}

function readAppJson(root, file, errors, label) {
  const full = path.join(root, 'appPackage', file);
  if (!/^[A-Za-z0-9._-]+\.json$/.test(file) || !existsSync(full)) {
    errors.push(`${label}: appPackage/${file} is missing (a plain file name beside manifest.json)`);
    return null;
  }
  try {
    return JSON.parse(readFileSync(full, 'utf8'));
  } catch (e) {
    errors.push(`${label}: appPackage/${file} is not valid JSON: ${e.message}`);
    return null;
  }
}

const isText = (v, max = Infinity) => typeof v === 'string' && v.trim().length > 0 && v.length <= max;

/**
 * The action (plugin) file of the agent: one RemoteMCPServer runtime on the legal-operations URL, exposing only AGENT_TOOLS. The tools are
 * named in functions (name and description), run_for_functions and the runtime's tool description (spec.mcp_tool_description.tools,
 * the Microsoft sample's shape), where each tool carries its inputSchema. In SOURCE files (`source`) the OAuth reference id and the URL are
 * exactly the two placeholders; the build fills them and checks the filled values.
 */
function checkAgentAction(plugin, label, errors, texts, { source = false } = {}) {
  if (plugin.schema_version !== PLUGIN_SCHEMA_VERSION) {
    errors.push(`${label}: schema_version is '${plugin.schema_version}', it must be '${PLUGIN_SCHEMA_VERSION}'`);
  }
  for (const key of ['name_for_human', 'description_for_human', 'description_for_model']) {
    if (!isText(plugin[key])) {
      errors.push(`${label}: '${key}' is missing`);
    } else if (key === 'description_for_human' && plugin[key].length > MAX_HUMAN_DESCRIPTION) {
      errors.push(`${label}: 'description_for_human' is ${plugin[key].length} characters, at most ${MAX_HUMAN_DESCRIPTION}`);
    } else {
      texts.push([`${label} ${key}`, plugin[key]]);
    }
  }
  if (typeof plugin.namespace !== 'string' || !/^[a-z][a-z0-9]*$/.test(plugin.namespace)) {
    errors.push(`${label}: 'namespace' must be lower-case letters and digits`);
  }

  const functions = Array.isArray(plugin.functions) ? plugin.functions : [];
  const names = functions.map((f) => f?.name);
  for (const [i, f] of functions.entries()) {
    if (!AGENT_TOOLS.includes(f?.name)) {
      errors.push(`${label}: functions[${i}] '${f?.name}' is not one of the agent's tools (${AGENT_TOOLS.join(', ')})`);
    }
    if (isText(f?.description)) {
      texts.push([`${label} ${f?.name} description`, f.description]);
    } else {
      errors.push(`${label}: functions[${i}] has no description`);
    }
    if (f && Object.prototype.hasOwnProperty.call(f, 'parameters')) {
      errors.push(`${label}: functions[${i}] '${f.name}' carries OpenAPI-style 'parameters'; the input schema belongs in the runtime's tool description (inputSchema)`);
    }
  }
  if (new Set(names).size !== names.length) {
    errors.push(`${label}: a function is listed more than once`);
  }
  for (const tool of AGENT_TOOLS.filter((t) => !names.includes(t))) {
    errors.push(`${label}: the tool '${tool}' is not listed in functions`);
  }

  const runtimes = Array.isArray(plugin.runtimes) ? plugin.runtimes : [];
  if (runtimes.length !== 1) {
    errors.push(`${label}: 'runtimes' must hold exactly one RemoteMCPServer runtime, it holds ${runtimes.length}`);
    return;
  }
  const [runtime] = runtimes;
  if (runtime.type !== 'RemoteMCPServer') {
    errors.push(`${label}: the runtime type is '${runtime.type}', it must be 'RemoteMCPServer'`);
  }
  if (runtime.auth?.type !== 'OAuthPluginVault' || !isText(runtime.auth?.reference_id)) {
    errors.push(`${label}: the runtime auth must be OAuthPluginVault with a reference_id (the Teams Developer Portal OAuth registration)`);
  } else if (source && runtime.auth.reference_id !== SOURCE_REFERENCE_ID) {
    errors.push(`${label}: auth.reference_id must be exactly ${SOURCE_REFERENCE_ID} in source (the build fills it); a literal or another placeholder is refused`);
  }
  const url = runtime.spec?.url;
  if (typeof url !== 'string' || !new RegExp(`^https://[^/?#]+${AGENT_MCP_PATH}$`).test(url)) {
    errors.push(`${label}: spec.url must be https://<host>${AGENT_MCP_PATH} with no query string, got ${JSON.stringify(url)}`);
  } else if (source && url !== SOURCE_URL) {
    errors.push(`${label}: spec.url must be exactly ${SOURCE_URL} in source (the build fills the host); a hard-coded host is refused`);
  }
  const run = Array.isArray(runtime.run_for_functions) ? runtime.run_for_functions : [];
  if (run.includes('*')) {
    errors.push(`${label}: run_for_functions must not use '*' (dynamic discovery would expose every tool of the area)`);
  }
  const extra = run.filter((n) => !AGENT_TOOLS.includes(n) && n !== '*');
  if (extra.length > 0) {
    errors.push(`${label}: run_for_functions lists ${extra.map((n) => `'${n}'`).join(', ')}, outside the agent's tools (${AGENT_TOOLS.join(', ')})`);
  }
  const unlisted = AGENT_TOOLS.filter((t) => !run.includes(t));
  if (unlisted.length > 0 && !run.includes('*')) {
    errors.push(`${label}: run_for_functions does not list ${unlisted.map((n) => `'${n}'`).join(', ')}`);
  }

  // The runtime's tool description: both spellings (the plugin schema v2.4 mcp_tool_description, used here, and the older sample's x-mcp_tool_description),
  // on the spec and on the runtime. Each must hold inline tools: exactly AGENT_TOOLS, each with a description and an inputSchema.
  const described = [];
  for (const [where, holder] of [['spec', runtime.spec], ['runtime', runtime]]) {
    for (const key of ['x-mcp_tool_description', 'mcp_tool_description']) {
      if (holder && Object.prototype.hasOwnProperty.call(holder, key)) {
        described.push([`${where}.${key}`, holder[key]]);
      }
    }
  }
  if (described.length === 0) {
    errors.push(`${label}: the runtime has no tool description (spec.mcp_tool_description.tools with each tool's inputSchema)`);
  }
  for (const [where, desc] of described) {
    if (desc?.file !== undefined || !Array.isArray(desc?.tools)) {
      errors.push(`${label}: ${where} must hold an inline 'tools' list (no 'file')`);
      continue;
    }
    const listed = desc.tools.map((t) => t?.name);
    for (const t of desc.tools) {
      if (!AGENT_TOOLS.includes(t?.name)) {
        errors.push(`${label}: ${where} lists '${t?.name}', outside the agent's tools (${AGENT_TOOLS.join(', ')})`);
        continue;
      }
      if (!isText(t.description)) {
        errors.push(`${label}: ${where} tool '${t.name}' has no description`);
      } else {
        texts.push([`${label} ${where} ${t.name} description`, t.description]);
      }
      if (t.inputSchema?.type !== 'object' || typeof t.inputSchema?.properties !== 'object') {
        errors.push(`${label}: ${where} tool '${t.name}' needs an inputSchema of type object with properties`);
      } else {
        for (const [p, def] of Object.entries(t.inputSchema.properties)) {
          if (typeof def?.description === 'string') {
            texts.push([`${label} ${where} ${t.name}.${p} description`, def.description]);
          }
        }
      }
    }
    for (const tool of AGENT_TOOLS.filter((n) => !listed.includes(n))) {
      errors.push(`${label}: ${where} does not describe the tool '${tool}'`);
    }
    if (new Set(listed).size !== listed.length) {
      errors.push(`${label}: ${where} lists a tool more than once`);
    }
  }
}

/**
 * The action check on a FILLED action file (the build runs it after the placeholders are replaced, so the final URL is checked as
 * written into the zip). Returns the errors.
 */
export function validateFilledAction(plugin, label = 'filled action') {
  const errors = [];
  checkAgentAction(plugin, label, errors, []);
  return errors;
}

/** The declarative agent (Spaarke Contracts) and its action file, if the manifest names any. */
function checkAgents(root, manifest, errors) {
  const referenced = new Set(['manifest.json']);
  const agents = manifest.copilotAgents;
  if (agents !== undefined) {
    const list = agents?.declarativeAgents;
    if (!Array.isArray(list) || list.length !== 1) {
      errors.push("manifest: 'copilotAgents.declarativeAgents' must hold exactly one agent (the manifest schema allows one)");
    } else {
      let reserved = [];
      try {
        reserved = readReservedNames();
      } catch (e) {
        errors.push(`agent: cannot read the Legal for Cowork skill names, so the D-A13 check cannot run: ${e.message}`);
      }
      const [entry] = list;
      const label = `agent '${entry?.id}'`;
      if (typeof entry?.id !== 'string' || !/^[A-Za-z0-9_-]+$/.test(entry.id)) {
        errors.push(`manifest: copilotAgents.declarativeAgents[0].id must be letters, digits, '-' or '_'`);
      }
      const agent = typeof entry?.file === 'string' ? readAppJson(root, entry.file, errors, label) : null;
      if (typeof entry?.file === 'string') {
        referenced.add(entry.file);
      }
      if (agent) {
        const texts = [];
        if (agent.version !== AGENT_SCHEMA_VERSION || !String(agent.$schema ?? '').includes(`/declarative-agent/${AGENT_SCHEMA_VERSION}/`)) {
          errors.push(`${label}: version and $schema must be declarative agent ${AGENT_SCHEMA_VERSION}`);
        }
        if (!isText(agent.name, MAX_AGENT_NAME) || !AGENT_NAME_PATTERN.test(agent.name)) {
          errors.push(`${label}: name ${JSON.stringify(agent.name)} must start with 'Spaarke' (R3) and be at most ${MAX_AGENT_NAME} characters`);
        } else {
          texts.push(['name', agent.name]);
        }
        if (!isText(agent.description, MAX_AGENT_DESCRIPTION)) {
          errors.push(`${label}: description must be 1 to ${MAX_AGENT_DESCRIPTION} characters`);
        } else {
          texts.push(['description', agent.description]);
        }
        if (!isText(agent.instructions, MAX_AGENT_INSTRUCTIONS)) {
          errors.push(`${label}: instructions must be 1 to ${MAX_AGENT_INSTRUCTIONS} characters, they are ${String(agent.instructions ?? '').length}`);
        } else {
          texts.push(['instructions', agent.instructions]);
          for (const tool of new Set(agent.instructions.match(TOOL_NAME_IN_TEXT) ?? [])) {
            if (!AGENT_TOOLS.includes(tool)) {
              errors.push(`${label}: the instructions name the tool '${tool}', outside the agent's tools (${AGENT_TOOLS.join(', ')})`);
            }
          }
        }
        const starters = agent.conversation_starters;
        if (!Array.isArray(starters) || starters.length < 1 || starters.length > MAX_STARTERS) {
          errors.push(`${label}: conversation_starters must hold 1 to ${MAX_STARTERS} starters`);
        } else {
          for (const [i, s] of starters.entries()) {
            if (!isText(s?.title, 100) || !isText(s?.text)) {
              errors.push(`${label}: conversation_starters[${i}] needs a title (at most 100 characters) and a text`);
            } else {
              texts.push([`starter ${i + 1} title`, s.title], [`starter ${i + 1} text`, s.text]);
            }
          }
        }
        const actions = agent.actions;
        if (!Array.isArray(actions) || actions.length !== 1) {
          errors.push(`${label}: actions must hold exactly the agent's one private MCP action`);
        } else {
          const action = actions[0];
          if (typeof action?.id !== 'string' || !/^[A-Za-z0-9_-]+$/.test(action.id)) {
            errors.push(`${label}: actions[0].id must be letters, digits, '-' or '_'`);
          }
          const plugin = typeof action?.file === 'string' ? readAppJson(root, action.file, errors, `${label} action`) : null;
          if (typeof action?.file === 'string') {
            referenced.add(action.file);
          }
          if (plugin) {
            checkAgentAction(plugin, `${label} action ${action.file}`, errors, texts, { source: true });
          }
        }
        for (const [where, text] of texts) {
          const named = reservedNamesIn(text, reserved);
          if (named.length > 0) {
            errors.push(`${label}: ${where} names the Legal for Cowork skill(s) ${named.map((n) => `'${n}'`).join(', ')}; no Spaarke text names or depends on one (D-A13)`);
          }
        }
      }
    }
  }
  const dir = path.join(root, 'appPackage');
  if (existsSync(dir)) {
    for (const f of readdirSync(dir).filter((n) => n.endsWith('.json') && !referenced.has(n))) {
      errors.push(`appPackage/${f} is not referenced by the manifest (an agent file the manifest does not name is dead weight in the package)`);
    }
  }
}

function jsonValues(node, trail, visit) {
  if (Array.isArray(node)) {
    node.forEach((v, i) => jsonValues(v, `${trail}[${i}]`, visit));
  } else if (node !== null && typeof node === 'object') {
    for (const [k, v] of Object.entries(node)) {
      jsonValues(v, trail ? `${trail}.${k}` : k, visit);
    }
  } else {
    visit(trail, node);
  }
}

// Deliberately narrow: the manifest id and the $schema URL are GUID/URL text and must pass. Only an identity GUID next to an
// identity name, an authority URL with a GUID, a JWT, a private key and secret-named JSON keys with real values are refused.
function checkSecrets(root, errors) {
  walk(root, (file) => {
    const rel = path.relative(root, file).split(path.sep).join('/');
    const base = path.basename(file);
    if (!TEXT_EXTENSIONS.has(path.extname(file)) || statSync(file).size > 1_000_000) {
      return;
    }
    const text = readFileSync(file, 'utf8');
    for (const [pattern, what] of [
      [IDENTITY_GUID, 'a tenant, client or application id'],
      [AUTHORITY_GUID, 'a tenant id in an authority URL'],
      [JWT, 'a token'],
      [PRIVATE_KEY, 'a private key'],
    ]) {
      if (pattern.test(text)) {
        errors.push(`${rel}: contains ${what}; the package holds none (ADR-028)`);
      }
    }
    if (path.extname(file) !== '.json') {
      return;
    }
    let json;
    try {
      json = JSON.parse(text);
    } catch {
      return;
    }
    const isEnvFile = /^env\..+\.json$/.test(base);
    jsonValues(json, '', (trail, value) => {
      if (typeof value !== 'string' || value === '' || PLACEHOLDER.test(value)) {
        return;
      }
      const key = trail.split('.').pop();
      if (SECRET_KEY.test(key)) {
        errors.push(`${rel}: '${trail}' holds a value; a secret-named key must be empty or a placeholder`);
      } else if (isEnvFile && new RegExp(`^${GUID}$`, 'i').test(value) && !ZERO_GUID.test(value)) {
        errors.push(`${rel}: '${trail}' holds an id; env files hold placeholders, resolved per environment`);
      }
    });
  });
}

/** Validates the package at `root`. Returns the list of errors (empty when the package passes). */
export function validatePackage(root) {
  const errors = [];
  const folders = skillFolders(root);
  const manifest = checkManifest(root, folders, errors);
  if (manifest) {
    checkAgents(root, manifest, errors);
  }
  checkSkills(root, folders, errors);
  checkSecrets(root, errors);
  return errors;
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  // Extra arguments (the client-tests workflow appends test-runner flags to `npm test`) are ignored; the first path-like one is the root.
  const arg = process.argv.slice(2).find((a) => !a.startsWith('-'));
  const root = path.resolve(arg ?? path.join(path.dirname(fileURLToPath(import.meta.url)), '..'));
  const errors = validatePackage(root);
  if (errors.length > 0) {
    console.error(`Plugin package ${root} failed validation (${errors.length}):`);
    for (const e of errors) {
      console.error(`  - ${e}`);
    }
    process.exit(1);
  }
  console.log(`Plugin package ${root} is valid: manifest ${REQUIRED_MANIFEST_VERSION}, skills [${skillFolders(root).join(', ')}], no agentConnectors.`);
}
