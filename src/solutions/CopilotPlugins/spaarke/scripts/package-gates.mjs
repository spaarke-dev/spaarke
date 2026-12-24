#!/usr/bin/env node
// Package gates for the Spaarke Copilot plugin (specialist-legal-agents-contracts-r2 task 032, spec FR-25, D-A13). The build runs them
// before it zips, after validate-plugin.mjs, and refuses to build on any error:
//
//   (a) Microsoft name and trigger gate   scripts/microsoft-name-gate.py, which calls the accelerator's lint (src/accelerators/build/
//       gates.py, read-only): a packaged skill or the agent that takes a Microsoft Legal for Cowork skill name, carries a trademark
//       in its name, or names one of those skills in its description fails. Python is invoked as the build does: `py -3` on Windows,
//       `python3` elsewhere, with a script path and no stdin. A gate that cannot run fails.
//   (b) G6 shared-set collision gate      scripts/g6-shared-set.json is the 18-prompt set of the Phase 0 G6 test (T1-T5, X1-X13). The
//       live routing run is a tenant test (task 044); this is its static half: the set is well formed, no packaged description,
//       instruction or starter reproduces a prompt of the set verbatim (a package tuned to the test passes it vacuously), and the
//       package does not collide with itself (a skill name, the agent name or a starter used twice).
//   (c) Notice gate                       text adapted from Microsoft (MIT) or Anthropic (Apache 2.0) keeps its notice: a packaged text
//       file that says it was adapted from, derived from or copied from one of them (or carries an SPDX or copyright line for them)
//       needs appPackage/NOTICE.md with that licence's text and the file's path.
//
// Usage: node scripts/package-gates.mjs [packageRoot]. Exit 1 on any error. No third-party dependencies.

import { spawnSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const defaultRoot = path.resolve(here, '..');
const PYTHON = process.platform === 'win32' ? ['py', '-3'] : ['python3'];
const NAME_GATE = path.join(here, 'microsoft-name-gate.py');
const G6_FILE = path.join(here, 'g6-shared-set.json');

export const G6_IDS = ['T1', 'T2', 'T3', 'T4', 'T5', ...Array.from({ length: 13 }, (_, i) => `X${i + 1}`)];
export const NOTICE_FILE = 'appPackage/NOTICE.md';
const MIN_WORDS = 5;

const normalize = (s) => String(s).toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim();

function readJson(file) {
  return JSON.parse(readFileSync(file, 'utf8'));
}

/** (a) The accelerator lint, run in Python on the package. Returns the error list. */
export function checkNameGate(root, { gates, script = NAME_GATE } = {}) {
  const [cmd, ...pre] = PYTHON;
  const args = [...pre, script, root, ...(gates ? ['--gates', gates] : [])];
  const run = spawnSync(cmd, args, { encoding: 'utf8', timeout: 60_000 });
  if (run.error) {
    return [`name and trigger gate: could not run "${PYTHON.join(' ')}": ${run.error.message}`];
  }
  const lines = `${run.stdout ?? ''}${run.stderr ?? ''}`.split(/\r?\n/).filter((l) => l.trim().length > 0);
  if (run.status === 0) {
    return [];
  }
  const fails = lines.filter((l) => l.startsWith('FAIL '));
  // Exit 1 is "a rule fired" only when it says which. A crash (a traceback) also exits 1 and prints no FAIL line: that is not a pass.
  if (run.status === 1 && fails.length > 0) {
    return fails.map((l) => `name and trigger gate: ${l.slice(5)}`);
  }
  return [`name and trigger gate: the gate could not run (exit ${run.status}, no rule finding): ${lines.join(' | ')}`];
}

/** Every text the package shows a model or a user, as [where, text]: skill descriptions, the agent's description, instructions and starters. */
function packagedTexts(root) {
  const texts = [];
  const app = path.join(root, 'appPackage');
  const manifest = readJson(path.join(app, 'manifest.json'));
  const starters = [];
  const names = [];
  for (const entry of manifest.agentSkills ?? []) {
    const folder = String(entry.folder ?? '').replace(/^\.\//, '');
    const file = path.join(root, folder, 'SKILL.md');
    if (existsSync(file)) {
      const text = readFileSync(file, 'utf8');
      const desc = /^description:\s*(.*)$/m.exec(text)?.[1] ?? '';
      names.push(`skill ${path.basename(folder)}`);
      texts.push([`${folder}/SKILL.md description`, desc], [`${folder}/SKILL.md`, text]);
    }
  }
  for (const entry of manifest.copilotAgents?.declarativeAgents ?? []) {
    const agent = readJson(path.join(app, entry.file));
    names.push(`agent ${agent.name}`);
    texts.push([`${entry.file} description`, agent.description ?? ''], [`${entry.file} instructions`, agent.instructions ?? '']);
    for (const s of agent.conversation_starters ?? []) {
      texts.push([`${entry.file} starter '${s.title}'`, s.text ?? '', true], [`${entry.file} starter title '${s.title}'`, s.title ?? '', true]);
      starters.push(normalize(s.text ?? ''));
    }
  }
  return { texts, starters, names };
}

/** (b) The G6 shared-set collision gate (static half). Returns the error list. */
export function checkCollisionGate(root, { setFile = G6_FILE } = {}) {
  const errors = [];
  let set;
  try {
    set = readJson(setFile);
  } catch (e) {
    return [`collision gate: cannot read the G6 shared set ${setFile}: ${e.message}`];
  }
  const prompts = Array.isArray(set.prompts) ? set.prompts : [];
  const ids = prompts.map((p) => p?.id);
  if (ids.length !== G6_IDS.length || !G6_IDS.every((id) => ids.includes(id)) || new Set(ids).size !== ids.length) {
    errors.push(`collision gate: the G6 shared set must hold exactly ${G6_IDS.join(', ')}`);
  }
  for (const p of prompts) {
    if (typeof p?.text !== 'string' || p.text.trim() === '' || !(set.owners ?? []).includes(p?.owner)) {
      errors.push(`collision gate: G6 prompt '${p?.id}' needs a text and an owner (${(set.owners ?? []).join(', ')})`);
    }
  }

  let packaged;
  try {
    packaged = packagedTexts(root);
  } catch (e) {
    return [...errors, `collision gate: cannot read the package texts: ${e.message}`];
  }
  const prompted = prompts.filter((p) => typeof p?.text === 'string' && normalize(p.text).length > 0);
  for (const [where, text, whole] of packaged.texts) {
    const hay = ` ${normalize(text)} `;
    for (const p of prompted) {
      const needle = normalize(p.text);
      // A starter or title is a prompt when it is the whole prompt; in running text only a prompt of MIN_WORDS words or more counts, since a
      // short one ("Review this agreement.") is an ordinary phrase.
      const hit = whole ? normalize(text) === needle : needle.split(' ').length >= MIN_WORDS && hay.includes(` ${needle} `);
      if (hit) {
        errors.push(`collision gate: ${where} reproduces G6 prompt ${p.id} ("${p.text}") verbatim; write the trigger in your own words so the G6 re-run tests routing, not the wording`);
      }
    }
  }
  const dup = (items) => items.filter((v, i) => v !== '' && items.indexOf(v) !== i);
  for (const s of new Set(dup(packaged.starters))) {
    errors.push(`collision gate: the starter "${s}" is used more than once`);
  }
  const labels = packaged.names.map((n) => n.replace(/^(skill|agent) /, '').toLowerCase().replace(/[^a-z0-9]+/g, '-'));
  for (const n of new Set(dup(labels))) {
    errors.push(`collision gate: the name '${n}' is taken by more than one skill or agent in the package`);
  }
  return errors;
}

const SOURCE_MARKERS = [
  { re: /\b(?:adapted|derived|copied|excerpted)\s+(?:from|with permission from)\b[^\n]*\bMicrosoft\b/i, licence: 'MIT', source: 'Microsoft' },
  { re: /\b(?:adapted|derived|copied|excerpted)\s+(?:from|with permission from)\b[^\n]*\bAnthropic\b/i, licence: 'Apache-2.0', source: 'Anthropic' },
  { re: /\bCopyright\b[^\n]*\bMicrosoft\b/i, licence: 'MIT', source: 'Microsoft' },
  { re: /\bCopyright\b[^\n]*\bAnthropic\b/i, licence: 'Apache-2.0', source: 'Anthropic' },
  { re: /SPDX-License-Identifier:\s*MIT\b/i, licence: 'MIT', source: 'MIT-licensed' },
  { re: /SPDX-License-Identifier:\s*Apache-2\.0\b/i, licence: 'Apache-2.0', source: 'Apache-licensed' },
  { re: /\blicen[sc]ed under (?:the )?MIT\b/i, licence: 'MIT', source: 'MIT-licensed' },
  { re: /\blicen[sc]ed under (?:the )?Apache\b/i, licence: 'Apache-2.0', source: 'Apache-licensed' },
];
const NOTICE_TEXT = {
  MIT: [/Permission is hereby granted, free of charge/i, /\bCopyright\b/i],
  'Apache-2.0': [/Apache License/i, /Version 2\.0/i, /\bCopyright\b/i],
};

function textFiles(dir, prefix = '') {
  if (!existsSync(dir)) {
    return [];
  }
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? textFiles(path.join(dir, e.name), `${prefix}${e.name}/`) : /\.(md|json|txt)$/i.test(e.name) ? [`${prefix}${e.name}`] : [],
  );
}

/** (c) The notice gate. Returns the error list. */
export function checkNoticeGate(root) {
  const errors = [];
  const files = [
    ...textFiles(path.join(root, 'appPackage'), 'appPackage/'),
    ...textFiles(path.join(root, 'skills'), 'skills/'),
  ].filter((f) => f !== NOTICE_FILE);
  const needed = new Map(); // licence -> [files]
  for (const rel of files) {
    const text = readFileSync(path.join(root, rel), 'utf8');
    for (const m of SOURCE_MARKERS) {
      if (m.re.test(text)) {
        needed.set(m.licence, [...new Set([...(needed.get(m.licence) ?? []), rel])]);
      }
    }
  }
  if (needed.size === 0) {
    return errors;
  }
  const noticeFile = path.join(root, NOTICE_FILE);
  if (!existsSync(noticeFile)) {
    for (const [licence, rels] of needed) {
      errors.push(`notice gate: ${rels.join(', ')} carries text adapted from a ${licence} source, and the package has no ${NOTICE_FILE}`);
    }
    return errors;
  }
  const notice = readFileSync(noticeFile, 'utf8');
  for (const [licence, rels] of needed) {
    for (const re of NOTICE_TEXT[licence]) {
      if (!re.test(notice)) {
        errors.push(`notice gate: ${NOTICE_FILE} lacks the ${licence} notice text (${re}) for ${rels.join(', ')}`);
      }
    }
    for (const rel of rels) {
      if (!notice.includes(rel)) {
        errors.push(`notice gate: ${NOTICE_FILE} does not name ${rel}, which carries ${licence} text`);
      }
    }
  }
  return errors;
}

// ---- placeholders (the build fills them from the environment; K1: the filled values are checked) ----
const PLACEHOLDER_IN_JSON = /\$\{\{\s*([A-Za-z0-9_]+)\s*\}\}/g;
// A bare host name: dot-separated labels, no scheme, path, port or credentials.
export const HOST_VALUE = /^(?=.{1,253}$)[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$/;
// An OAuth registration id as the Teams Developer Portal shows it: base64 or a GUID.
export const ID_VALUE = /^[A-Za-z0-9+/_=-]{8,512}$/;
const OTHER_VALUE = /^[A-Za-z0-9_.=+/:-]+$/;

/** Why `value` is not acceptable for the placeholder `key`, or null. `*_HOST` is a bare host, `*_ID` an id, anything else a plain token. */
export function placeholderValueProblem(key, value) {
  if (/_HOST$/.test(key)) {
    if (!HOST_VALUE.test(value)) {
      return `${key} must be a bare host name (no scheme, path or port), got ${JSON.stringify(value)}`;
    }
    // Syntax only beyond this: no name that cannot be the BFF's public host. localhost, an IP address (every label a number at the end) and a
    // single-label name resolve inside one machine or one network, never from Copilot.
    const labels = value.toLowerCase().split('.');
    if (labels.length < 2 || labels.at(-1) === 'localhost' || /^\d+$/.test(labels.at(-1))) {
      return `${key} must be a public host name (not localhost, an IP address or a single-label name), got ${JSON.stringify(value)}`;
    }
    return null;
  }
  if (/_ID$/.test(key)) {
    return ID_VALUE.test(value) ? null : `${key} must be an id (8 to 512 letters, digits, + / _ = -), got ${JSON.stringify(value)}`;
  }
  return OTHER_VALUE.test(value) ? null : `${key} holds characters a package value never has`;
}

/**
 * Fills ${{NAME}} placeholders in the package's JSON files (appPackage/*.json) from environment variables of the same name, the way the
 * Agents Toolkit fills env.*.json. A name with no variable stays as written and is added to `unresolved`. A value that fails
 * placeholderValueProblem throws. Other entries pass through.
 */
export function fillPlaceholders(name, data, unresolved, env = process.env) {
  if (!/^[^/]+\.json$/.test(name)) {
    return data;
  }
  const text = data.toString('utf8').replace(PLACEHOLDER_IN_JSON, (whole, key) => {
    const value = env[key];
    if (value === undefined || value === '') {
      unresolved.add(key);
      return whole;
    }
    const problem = placeholderValueProblem(key, value);
    if (problem) {
      throw new Error(`${problem}; refusing to write it into ${name}`);
    }
    return value;
  });
  return Buffer.from(text, 'utf8');
}
/** All three gates. Returns the error list (empty when they pass). */
export function runPackageGates(root, options = {}) {
  return [...checkNameGate(root, options), ...checkCollisionGate(root, options), ...checkNoticeGate(root)];
}

const isMain = process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url);
if (isMain) {
  const arg = process.argv.slice(2).find((a) => !a.startsWith('-'));
  const root = path.resolve(arg ?? defaultRoot);
  const errors = runPackageGates(root);
  if (errors.length > 0) {
    console.error(`Package gates failed for ${root} (${errors.length}):`);
    for (const e of errors) {
      console.error(`  - ${e}`);
    }
    process.exit(1);
  }
  console.log(`Package gates passed for ${root}: Microsoft name and trigger, G6 collision, notice.`);
}
