#!/usr/bin/env node
/**
 * Ajv check over the docketing content (spaarke-rules-engine-r1 task 202; owner question Q-105-1).
 *
 * The content CLI is .NET and has no JSON Schema engine (ADR-029), so CI runs Ajv (JSON Schema
 * draft 2020-12) over every content file: this is the check the README calls "Validating".
 * Called by scripts/ci/rules-content-check.ps1 (step "ajv"); needs `ajv` and `ajv-formats` on NODE_PATH.
 *
 * Usage: node rules-content-ajv.cjs <content-folder>
 * Exit:  0 every file valid and the control examples behave; 1 a content file is invalid, a
 *        control example behaves wrongly, or no file was found for a group; 2 usage.
 *
 * Groups (folder -> schema). A group with no file at all is an error, so a moved folder cannot
 * turn the check into a silent no-op:
 *   rules/**          -> rule.schema.json
 *   catalog/*         -> catalog.schema.json
 *   signal-map/*      -> signal-map.schema.json
 *   calendars/**      -> calendar.schema.json
 *   parameters/*      -> parameters.schema.json
 *   settings/*        -> settings.schema.json (the default docketing settings, task 303; not release content)
 *   settings/interpreter-thresholds.json -> interpreter-thresholds.schema.json (task 509; not release content)
 *   golden/date-edge-cases/case-*.json -> golden/golden-case-v1.schema.json
 * Must-fire control: every example in schema/examples/manifest.json is checked the way the
 * manifest says (valid examples pass, invalid ones fail), so an Ajv that accepts everything fails.
 * Per-rule golden cases (rule-golden-v1) and fact fixtures have no JSON Schema; the CLI `golden`
 * command reads them.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const Ajv2020 = require('ajv/dist/2020');
const addFormats = require('ajv-formats');

const root = process.argv[2];
if (!root || !fs.existsSync(root)) {
  console.error('usage: node rules-content-ajv.cjs <content-folder>');
  process.exit(2);
}

function listJson(dir, recursive) {
  if (!fs.existsSync(dir)) return [];
  const out = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (recursive) out.push(...listJson(full, true));
    } else if (entry.name.toLowerCase().endsWith('.json')) {
      out.push(full);
    }
  }
  return out.sort();
}

function readJson(file) {
  return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^﻿/, ''));
}

const ajv = new Ajv2020({ strict: false, allErrors: true });
addFormats(ajv); // date, date-time, uri: a format the schema names is checked, never silently ignored
const schemaFiles = [
  ...listJson(path.join(root, 'schema'), false).filter((f) => f.endsWith('.schema.json')),
  path.join(root, 'golden', 'golden-case-v1.schema.json'),
];
const byName = new Map();
for (const file of schemaFiles) {
  const schema = readJson(file);
  ajv.addSchema(schema);
  byName.set(path.basename(file), schema.$id);
}

function validatorFor(schemaName) {
  const id = byName.get(schemaName);
  if (!id) throw new Error('schema not found: ' + schemaName);
  return ajv.getSchema(id);
}

function describe(errors) {
  // The first few errors, one line each: the rule schema wraps most mistakes in if/oneOf errors.
  return (errors || []).slice(0, 6).map((e) => '    ' + (e.instancePath || '/') + ' ' + e.message + (e.params ? ' ' + JSON.stringify(e.params) : ''));
}

let failures = 0;
const rel = (f) => path.relative(root, f).split(path.sep).join('/');

const isInterpreterThresholds = (f) => path.basename(f) === 'interpreter-thresholds.json';

const groups = [
  { name: 'rules', files: listJson(path.join(root, 'rules'), true), schema: 'rule.schema.json' },
  { name: 'catalog', files: listJson(path.join(root, 'catalog'), false), schema: 'catalog.schema.json' },
  // Optional until task 209 lands the first signal map: an empty folder is reported, not failed.
  { name: 'signal-map', files: listJson(path.join(root, 'signal-map'), false), schema: 'signal-map.schema.json', optional: true },
  { name: 'calendars', files: listJson(path.join(root, 'calendars'), true), schema: 'calendar.schema.json' },
  { name: 'parameters', files: listJson(path.join(root, 'parameters'), false), schema: 'parameters.schema.json' },
  { name: 'settings', files: listJson(path.join(root, 'settings'), false).filter((f) => !isInterpreterThresholds(f)), schema: 'settings.schema.json' },
  { name: 'interpreter-thresholds', files: listJson(path.join(root, 'settings'), false).filter(isInterpreterThresholds), schema: 'interpreter-thresholds.schema.json' },
  {
    name: 'date-edge-cases',
    files: listJson(path.join(root, 'golden', 'date-edge-cases'), false).filter((f) => /case-.*\.json$/.test(path.basename(f))),
    schema: 'golden-case-v1.schema.json',
  },
];

for (const group of groups) {
  if (group.files.length === 0 && group.optional) {
    console.warn(`warning AJV-NO-FILES ${group.name}: no .json file yet (optional until task 209)`);
    continue;
  }
  if (group.files.length === 0) {
    // The seed tree legitimately has no rules yet, but a release tree must have every group: say so loudly.
    console.error(`error AJV-NO-FILES ${group.name}: no .json file found for this group`);
    failures++;
    continue;
  }
  const validate = validatorFor(group.schema);
  let bad = 0;
  for (const file of group.files) {
    let data;
    try {
      data = readJson(file);
    } catch (ex) {
      console.error(`error AJV-PARSE ${rel(file)}: ${ex.message}`);
      bad++;
      continue;
    }
    if (!validate(data)) {
      console.error(`error AJV-SCHEMA ${rel(file)} (${group.schema}):`);
      console.error(describe(validate.errors).join('\n'));
      bad++;
    }
  }
  failures += bad;
  console.log(`${group.name}: ${group.files.length} file(s), ${bad} invalid`);
}

// Must-fire control: the manifest of valid and invalid examples.
const manifestFile = path.join(root, 'schema', 'examples', 'manifest.json');
if (!fs.existsSync(manifestFile)) {
  console.error('error AJV-CONTROL schema/examples/manifest.json is missing');
  failures++;
} else {
  const manifest = readJson(manifestFile);
  let controlBad = 0;
  let checked = 0;
  for (const example of manifest.examples || []) {
    const schemaName = example.schema + '.schema.json';
    if (!byName.has(schemaName)) {
      console.error(`error AJV-CONTROL ${example.file}: unknown schema '${example.schema}'`);
      controlBad++;
      continue;
    }
    const data = readJson(path.join(root, 'schema', 'examples', example.file));
    const ok = validatorFor(schemaName)(data);
    checked++;
    if ((example.expect === 'valid') !== ok) {
      console.error(`error AJV-CONTROL ${example.file}: expected ${example.expect}, Ajv says ${ok ? 'valid' : 'invalid'}`);
      controlBad++;
    }
  }
  if (checked === 0) {
    console.error('error AJV-CONTROL the manifest lists no example');
    controlBad++;
  }
  failures += controlBad;
  console.log(`control examples: ${checked} checked, ${controlBad} wrong`);
}

console.log(failures === 0 ? 'Ajv: OK' : `Ajv: ${failures} problem(s)`);
process.exit(failures === 0 ? 0 : 1);
