/**
 * msal-matrix.mjs - run Spaarke.Auth's typecheck and Jest suite against every
 * @azure/msal-browser version the package declares as a peer (#3891).
 *
 * Consumers that build @spaarke/auth from source use their own MSAL (3.x, 4.x, 5.x), so
 * the library is tested against the lowest version of each major, plus the newest 5.x.
 * 3.x is the package's own devDependency; the rest are npm-alias devDependencies
 * ("@azure/msal-browser-v4", "-v5-min", "-v5"). jest.config.js maps '@azure/msal-browser'
 * to the alias when MSAL_LEG is set, and tsconfig.msal-v<leg>.json does the same for tsc.
 *
 * Every leg runs even when an earlier one fails; the exit code is non-zero if any failed.
 * Extra CLI args are forwarded to jest (e.g. `--ci --reporters=default`).
 * `--legs=3,5` (first CLI arg) restricts the legs.
 */
import { spawnSync } from 'node:child_process';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const args = process.argv.slice(2);
const legsArg = args.find((a) => a.startsWith('--legs='));
const jestArgs = args.filter((a) => a !== legsArg);
const LEGS = legsArg ? legsArg.slice('--legs='.length).split(',') : ['3', '4', '5-min', '5'];
const bin = (name) => join(root, 'node_modules', '.bin', process.platform === 'win32' ? `${name}.cmd` : name);

const run = (label, cmd, args, env = {}) => {
  console.log(`\n=== ${label}: ${cmd} ${args.join(' ')} ===`);
  const r = spawnSync(cmd, args, {
    cwd: root,
    stdio: 'inherit',
    shell: process.platform === 'win32', // .cmd shims need a shell on Windows
    env: { ...process.env, ...env },
  });
  return r.status === 0;
};

const results = [];
for (const leg of LEGS) {
  const env = { MSAL_LEG: leg };
  const tsconfig = leg === '3' ? 'tsconfig.json' : `tsconfig.msal-v${leg}.json`;
  const typecheck = run(`MSAL ${leg} typecheck`, bin('tsc'), ['--noEmit', '-p', tsconfig], env);
  const tests = run(`MSAL ${leg} jest`, bin('jest'), jestArgs, env);
  results.push({ leg, typecheck, tests });
}

console.log('\n=== MSAL matrix summary ===');
for (const r of results) {
  console.log(`MSAL ${r.leg}: typecheck ${r.typecheck ? 'PASS' : 'FAIL'}, jest ${r.tests ? 'PASS' : 'FAIL'}`);
}
process.exit(results.every((r) => r.typecheck && r.tests) ? 0 : 1);
