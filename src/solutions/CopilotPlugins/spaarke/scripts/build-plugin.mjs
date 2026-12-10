#!/usr/bin/env node
// Builds dist/spaarke-plugin.zip: manifest.json, the icons and the Spaarke Contracts agent files at the zip root, skills/<name>/... beside them.
// Runs the validator and then the package gates (scripts/package-gates.mjs: Microsoft name and trigger, G6 collision, notice) first and
// refuses to build an invalid package. ${{NAME}} placeholders in the agent's action file are filled from environment variables of the
// same name (SPAARKE_COPILOT_AUTH_CONFIG_ID, SPAARKE_BFF_HOST), and the values are checked (a bare host, an id). A placeholder left unset FAILS the build and
// leaves no zip, unless --allow-placeholders is given (a local dry run: dist/spaarke-plugin.dry.zip is written with a warning and is not uploadable).
// Usage: node scripts/build-plugin.mjs [--allow-placeholders] [--package-root DIR]. Pure Node (zlib), so it works the same on Windows and Linux.
// Entries are sorted and carry a fixed timestamp, so the same sources always give the same zip.
// Then runs the Copilot package guard (rules R1-R4, .claude/constraints/copilot-tenant.md) on the zip it wrote, as a
// product package, and deletes the zip if the guard fails or cannot run, so no unchecked package is left to upload.

import { spawnSync } from 'node:child_process';
import { mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { deflateRawSync } from 'node:zlib';

import { fillPlaceholders, runPackageGates } from './package-gates.mjs';
import { validateFilledAction, validatePackage } from './validate-plugin.mjs';

const here = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const allowPlaceholders = args.includes('--allow-placeholders');
const rootArg = args.indexOf('--package-root');
// --package-root builds another copy of the package (the tests do); the scripts and the repo stay these.
const root = rootArg >= 0 ? path.resolve(args[rootArg + 1]) : here;
// A dry run never writes the real zip's name: nothing named spaarke-plugin.zip can hold a placeholder.
const out = path.join(root, 'dist', allowPlaceholders ? 'spaarke-plugin.dry.zip' : 'spaarke-plugin.zip');
const repoRoot = path.resolve(here, '..', '..', '..', '..');
const guard = path.join(repoRoot, 'scripts', 'quality', 'check-copilot-packages.py');

// Windows: the py launcher (the Store "python3" alias can be a stub that never returns). Elsewhere: python3.
const PYTHON = process.platform === 'win32' ? ['py', '-3'] : ['python3'];

/** Runs the guard on the built zip. Returns true when it passes; prints why when it does not. */
function guardPasses(zip) {
  const [cmd, ...pre] = PYTHON;
  const run = spawnSync(cmd, [...pre, guard, '--root', repoRoot, '--package', zip, '--product'], {
    encoding: 'utf8',
    timeout: 60_000,
  });
  if (run.error) {
    console.error(`Could not run the Copilot package guard with "${PYTHON.join(' ')}": ${run.error.message}`);
    return false;
  }
  process.stdout.write(run.stdout ?? '');
  process.stderr.write(run.stderr ?? '');
  return run.status === 0;
}

const CRC_TABLE = Uint32Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) {
    c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  }
  return c >>> 0;
});

function crc32(buffer) {
  let c = 0xffffffff;
  for (const byte of buffer) {
    c = CRC_TABLE[(c ^ byte) & 0xff] ^ (c >>> 8);
  }
  return (c ^ 0xffffffff) >>> 0;
}

function filesUnder(dir, prefix) {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? filesUnder(path.join(dir, e.name), `${prefix}${e.name}/`) : [{ name: `${prefix}${e.name}`, file: path.join(dir, e.name) }],
  );
}

export function zipEntries(packageRoot) {
  const appPackage = readdirSync(path.join(packageRoot, 'appPackage'), { withFileTypes: true })
    .filter((e) => e.isFile())
    .map((e) => ({ name: e.name, file: path.join(packageRoot, 'appPackage', e.name) }));
  const skills = filesUnder(path.join(packageRoot, 'skills'), 'skills/');
  return [...appPackage, ...skills].sort((a, b) => (a.name < b.name ? -1 : 1));
}

export function buildZip(entries, transform = (_name, data) => data) {
  const DOS_TIME = 0;
  const DOS_DATE = (0 << 9) | (1 << 5) | 1; // 1980-01-01
  const local = [];
  const central = [];
  let offset = 0;
  for (const { name, file } of entries) {
    const data = transform(name, readFileSync(file));
    const deflated = deflateRawSync(data);
    const store = deflated.length >= data.length;
    const body = store ? data : deflated;
    const method = store ? 0 : 8;
    const nameBytes = Buffer.from(name, 'utf8');
    const crc = crc32(data);

    const head = Buffer.alloc(30);
    head.writeUInt32LE(0x04034b50, 0);
    head.writeUInt16LE(20, 4); // version needed
    head.writeUInt16LE(0x0800, 6); // UTF-8 names
    head.writeUInt16LE(method, 8);
    head.writeUInt16LE(DOS_TIME, 10);
    head.writeUInt16LE(DOS_DATE, 12);
    head.writeUInt32LE(crc, 14);
    head.writeUInt32LE(body.length, 18);
    head.writeUInt32LE(data.length, 22);
    head.writeUInt16LE(nameBytes.length, 26);
    local.push(head, nameBytes, body);

    const dir = Buffer.alloc(46);
    dir.writeUInt32LE(0x02014b50, 0);
    dir.writeUInt16LE(20, 4); // version made by
    dir.writeUInt16LE(20, 6); // version needed
    dir.writeUInt16LE(0x0800, 8);
    dir.writeUInt16LE(method, 10);
    dir.writeUInt16LE(DOS_TIME, 12);
    dir.writeUInt16LE(DOS_DATE, 14);
    dir.writeUInt32LE(crc, 16);
    dir.writeUInt32LE(body.length, 20);
    dir.writeUInt32LE(data.length, 24);
    dir.writeUInt16LE(nameBytes.length, 28);
    dir.writeUInt32LE(offset, 42);
    central.push(dir, nameBytes);

    offset += head.length + nameBytes.length + body.length;
  }
  const centralSize = central.reduce((n, b) => n + b.length, 0);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(entries.length, 8);
  end.writeUInt16LE(entries.length, 10);
  end.writeUInt32LE(centralSize, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...local, ...central, end]);
}

// No earlier zip survives a build that does not finish: a failed build leaves nothing to upload.
rmSync(out, { force: true });

function fail(title, list) {
  console.error(`Refusing to build: ${title} (${list.length}):`);
  for (const e of list) {
    console.error(`  - ${e}`);
  }
  process.exit(1);
}

const errors = validatePackage(root);
if (errors.length > 0) {
  fail('the package failed validation', errors);
}

const gateErrors = runPackageGates(root);
if (gateErrors.length > 0) {
  fail('the package failed the package gates', gateErrors);
}

const entries = zipEntries(root);
const unresolved = new Set();
const filled = [];
let zip;
try {
  zip = buildZip(entries, (name, data) => {
    const out2 = fillPlaceholders(name, data, unresolved);
    if (/^[^/]+\.json$/.test(name)) {
      filled.push([name, out2]);
    }
    return out2;
  });
} catch (e) {
  fail('a placeholder value is not acceptable', [e.message]);
}

// The action check again on the JSON as it will be written, so the final URL is https://<host>/mcp/legal-operations.
const filledErrors = [];
for (const [name, data] of filled) {
  let json;
  try {
    json = JSON.parse(data.toString('utf8'));
  } catch (e) {
    filledErrors.push(`${name}: the filled file is not valid JSON: ${e.message}`);
    continue;
  }
  if (Array.isArray(json?.runtimes)) {
    filledErrors.push(...validateFilledAction(json, `filled ${name}`));
  }
}
if (filledErrors.length > 0) {
  fail('the filled package failed the action check', filledErrors);
}

if (unresolved.size > 0) {
  const names = [...unresolved].map((n) => '${{' + n + '}}').join(', ');
  const how =
    'Set them as environment variables (the Teams Developer Portal OAuth registration id and the BFF host; docs/guides/SPAARKE-COPILOT-CONNECTOR-RUNBOOK.md), ' +
    'or pass --allow-placeholders for a local dry run. Leave the upload to the owner (R6).';
  if (!allowPlaceholders) {
    fail('unresolved placeholders would ship in the zip', [`${names} ${unresolved.size === 1 ? 'is' : 'are'} not set. ${how}`]);
  }
  console.warn(`WARNING (--allow-placeholders): the zip holds unresolved placeholders: ${names}. It is not uploadable. ${how}`);
}

mkdirSync(path.dirname(out), { recursive: true });
writeFileSync(out, zip);
console.log(`Wrote ${path.relative(process.cwd(), out) || out} (${entries.length} entries):`);
for (const e of entries) {
  console.log(`  ${e.name}`);
}

if (!guardPasses(out)) {
  rmSync(out, { force: true });
  console.error('Deleted the zip: the Copilot package guard did not pass. Rules: .claude/constraints/copilot-tenant.md');
  process.exit(1);
}
