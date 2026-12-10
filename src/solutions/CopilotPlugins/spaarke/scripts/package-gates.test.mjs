import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import {
  checkCollisionGate,
  checkNameGate,
  checkNoticeGate,
  fillPlaceholders,
  G6_IDS,
  NOTICE_FILE,
  placeholderValueProblem,
  runPackageGates,
} from './package-gates.mjs';

const realRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const scratch = mkdtempSync(path.join(tmpdir(), 'spaarke-plugin-pkg-gates-'));
after(() => rmSync(scratch, { recursive: true, force: true }));

let counter = 0;
const has = (errors, fragment) => errors.some((e) => e.includes(fragment));

/** A throwaway copy of the real package (manifest, agent, skills), adjusted by `change(root)`. */
function copyPackage(change = () => {}) {
  const root = path.join(scratch, `pkg-${++counter}`);
  cpSync(path.join(realRoot, 'appPackage'), path.join(root, 'appPackage'), { recursive: true });
  cpSync(path.join(realRoot, 'skills'), path.join(root, 'skills'), { recursive: true });
  change(root);
  return root;
}

const editJson = (root, rel, edit) => {
  const file = path.join(root, rel);
  const json = JSON.parse(readFileSync(file, 'utf8'));
  edit(json);
  writeFileSync(file, JSON.stringify(json, null, 2));
};
const appendTo = (root, rel, text) => writeFileSync(path.join(root, rel), readFileSync(path.join(root, rel), 'utf8') + text);

// The name gate needs Python with PyYAML (the accelerator lint imports it). Where that is missing the Python tests say so and skip;
// the build itself never skips: a gate that cannot run fails the build.
const probe = checkNameGate(realRoot);
const pythonOk = !probe.some((e) => e.includes('could not run'));
const needsPython = pythonOk ? {} : { skip: `Python with PyYAML is not available (${probe[0]})` };

const MIT_NOTICE = `# Notices\n\nskills/spaarke-tasks/SKILL.md\nCopyright (c) Microsoft Corporation.\nPermission is hereby granted, free of charge, to any person obtaining a copy of this software.\n`;
const APACHE_NOTICE = `# Notices\n\nskills/spaarke-tasks/SKILL.md\nCopyright Anthropic.\nLicensed under the Apache License, Version 2.0 (the "License").\n`;

describe('the real package passes the three gates', () => {
  it('Microsoft name and trigger gate', needsPython, () => {
    assert.deepEqual(checkNameGate(realRoot), []);
  });
  it('G6 collision gate', () => {
    assert.deepEqual(checkCollisionGate(realRoot), []);
  });
  it('notice gate (the package carries no adapted text, so no notice is needed)', () => {
    assert.deepEqual(checkNoticeGate(realRoot), []);
  });
  it('all together', needsPython, () => {
    assert.deepEqual(runPackageGates(realRoot), []);
  });
});

describe('Microsoft name and trigger gate', () => {
  it('fails a packaged skill that reuses a Microsoft skill name', needsPython, () => {
    const root = copyPackage((r) => {
      const skill = readFileSync(path.join(r, 'skills', 'spaarke-tasks', 'SKILL.md'), 'utf8').replace('name: spaarke-tasks', 'name: review-contract');
      mkdirSync(path.join(r, 'skills', 'review-contract'));
      writeFileSync(path.join(r, 'skills', 'review-contract', 'SKILL.md'), skill);
      editJson(r, 'appPackage/manifest.json', (m) => m.agentSkills.push({ folder: 'skills/review-contract' }));
    });
    const errors = checkNameGate(root);
    assert.ok(has(errors, "[name-collision] name 'review-contract' collides with a Microsoft legal skill"), errors.join('\n'));
  });

  it('fails a skill description that names a Legal for Cowork skill', needsPython, () => {
    const root = copyPackage((r) => {
      const file = path.join(r, 'skills', 'spaarke-tasks', 'SKILL.md');
      writeFileSync(file, readFileSync(file, 'utf8').replace('Not for calendar meetings', 'Not for calendar meetings, and for NDAs use triage-nda; not for'));
    });
    const errors = checkNameGate(root);
    assert.ok(has(errors, '[description-handoff]') && has(errors, 'triage-nda'), errors.join('\n'));
  });

  it("fails the agent's own text that names a Legal for Cowork skill, and an agent named like one", needsPython, () => {
    const named = copyPackage((r) => editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.instructions += ' Also use summarize-redlines.')));
    assert.ok(has(checkNameGate(named), "agent 'Spaarke Contracts': [description-handoff]"), checkNameGate(named).join('\n'));
    const renamed = copyPackage((r) => editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.name = 'Review Contract')));
    assert.ok(has(checkNameGate(renamed), "[name-collision] name 'review-contract'"), checkNameGate(renamed).join('\n'));
  });

  it('fails when the accelerator lint cannot be read (a gate that cannot run must not pass)', needsPython, () => {
    const errors = checkNameGate(realRoot, { gates: path.join(scratch, 'no-such-gates.py') });
    assert.ok(has(errors, 'the gate could not run'), errors.join('\n'));
  });
});

describe('G6 shared-set collision gate', () => {
  it('knows the 18 prompts of the set', () => {
    const set = JSON.parse(readFileSync(path.join(realRoot, 'scripts', 'g6-shared-set.json'), 'utf8'));
    assert.deepEqual(set.prompts.map((p) => p.id), G6_IDS);
    assert.equal(set.prompts.filter((p) => p.owner === 'spaarke').length, 8);
    assert.equal(set.prompts.filter((p) => p.owner === 'microsoft').length, 9);
  });

  it('fails a starter that is a shared-set prompt verbatim, whatever its punctuation or case', () => {
    const root = copyPackage((r) =>
      editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.conversation_starters[0].text = 'review this employment contract')),
    );
    const errors = checkCollisionGate(root);
    assert.ok(has(errors, 'reproduces G6 prompt X12'), errors.join('\n'));
  });

  it('fails a skill description that holds a shared-set prompt verbatim', () => {
    const root = copyPackage((r) => appendTo(r, 'skills/spaarke-tasks/SKILL.md', '\nTry: Triage this inbound NDA as green, yellow or red.\n'));
    assert.ok(has(checkCollisionGate(root), 'reproduces G6 prompt X7'), checkCollisionGate(root).join('\n'));
  });

  it('fails a starter used twice and a set with a prompt missing', () => {
    const twice = copyPackage((r) =>
      editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.conversation_starters[1].text = a.conversation_starters[0].text)),
    );
    assert.ok(has(checkCollisionGate(twice), 'is used more than once'), checkCollisionGate(twice).join('\n'));

    const broken = path.join(scratch, 'g6-broken.json');
    const set = JSON.parse(readFileSync(path.join(realRoot, 'scripts', 'g6-shared-set.json'), 'utf8'));
    set.prompts.pop();
    writeFileSync(broken, JSON.stringify(set));
    assert.ok(has(checkCollisionGate(realRoot, { setFile: broken }), 'must hold exactly T1'), 'a short set fails');
  });
});

describe('notice gate', () => {
  const adaptedMicrosoft = (r) => appendTo(r, 'skills/spaarke-tasks/SKILL.md', "\nAdapted from Microsoft's open-source Legal skills (MIT).\n");
  const adaptedAnthropic = (r) => appendTo(r, 'skills/spaarke-tasks/SKILL.md', '\nAdapted from Anthropic\'s skills (Apache 2.0).\n');

  it('fails MIT text (adapted from Microsoft) with no notice file', () => {
    const errors = checkNoticeGate(copyPackage(adaptedMicrosoft));
    assert.ok(has(errors, `no ${NOTICE_FILE}`) && has(errors, 'MIT'), errors.join('\n'));
  });

  it('fails Apache 2.0 text (adapted from Anthropic) with no notice file', () => {
    const errors = checkNoticeGate(copyPackage(adaptedAnthropic));
    assert.ok(has(errors, `no ${NOTICE_FILE}`) && has(errors, 'Apache-2.0'), errors.join('\n'));
  });

  it('fails a notice file that lacks the licence text or does not name the file', () => {
    const noText = checkNoticeGate(
      copyPackage((r) => {
        adaptedMicrosoft(r);
        writeFileSync(path.join(r, NOTICE_FILE), '# Notices\n\nskills/spaarke-tasks/SKILL.md uses Microsoft text.\n');
      }),
    );
    assert.ok(has(noText, 'lacks the MIT notice text'), noText.join('\n'));
    const noName = checkNoticeGate(
      copyPackage((r) => {
        adaptedAnthropic(r);
        writeFileSync(path.join(r, NOTICE_FILE), APACHE_NOTICE.replace('skills/spaarke-tasks/SKILL.md', 'somewhere else'));
      }),
    );
    assert.ok(has(noName, 'does not name skills/spaarke-tasks/SKILL.md'), noName.join('\n'));
  });

  it('passes when the notice carries the licence text and names the file', () => {
    assert.deepEqual(
      checkNoticeGate(
        copyPackage((r) => {
          adaptedMicrosoft(r);
          writeFileSync(path.join(r, NOTICE_FILE), MIT_NOTICE);
        }),
      ),
      [],
    );
    assert.deepEqual(
      checkNoticeGate(
        copyPackage((r) => {
          adaptedAnthropic(r);
          writeFileSync(path.join(r, NOTICE_FILE), APACHE_NOTICE);
        }),
      ),
      [],
    );
  });

  it('does not fire on ordinary mentions of Microsoft products', () => {
    assert.deepEqual(checkNoticeGate(copyPackage((r) => appendTo(r, 'skills/spaarke-tasks/SKILL.md', '\nUse this instead of Microsoft To Do, based on Microsoft 365 data.\n'))), []);
  });
});

describe('a lint that crashes is a failure, never a pass (F1)', () => {
  const crashingGates = path.join(scratch, 'crashing-gates.py');
  writeFileSync(crashingGates, 'RESERVED_NAMES = set()\n\ndef lint_skill(folder, topic_ids, version=None):\n    raise RuntimeError("lint exploded")\n');
  const crashingScript = path.join(scratch, 'crashing-gate.py');
  writeFileSync(crashingScript, 'raise RuntimeError("the gate script itself exploded")\n');

  it('a gates.py whose lint_skill raises fails the gate', needsPython, () => {
    const errors = checkNameGate(realRoot, { gates: crashingGates });
    assert.ok(has(errors, 'the gate could not run') && has(errors, 'lint exploded'), errors.join('\n'));
  });

  it('a gate script that dies with a traceback (exit 1, no FAIL line) fails the gate', needsPython, () => {
    const errors = checkNameGate(realRoot, { script: crashingScript });
    assert.ok(has(errors, 'the gate could not run') && has(errors, 'no rule finding'), errors.join('\n'));
  });

  it('the build gates return an error (so the build refuses) when the lint crashes', needsPython, () => {
    assert.ok(has(runPackageGates(realRoot, { gates: crashingGates }), 'the gate could not run'));
  });

  it('a SKILL.md with no frontmatter fails (K9: frontmatter and skill-md findings are kept)', needsPython, () => {
    const root = copyPackage((r) => writeFileSync(path.join(r, 'skills', 'spaarke-tasks', 'SKILL.md'), '# no frontmatter here\n'));
    const errors = checkNameGate(root);
    assert.ok(has(errors, '[frontmatter]'), errors.join('\n'));
    const gone = copyPackage((r) => rmSync(path.join(r, 'skills', 'spaarke-tasks', 'SKILL.md')));
    assert.ok(has(checkNameGate(gone), '[skill-md]'), checkNameGate(gone).join('\n'));
  });
});

describe('trademark rule (must fire)', () => {
  it('fails a skill whose name carries a trademark', needsPython, () => {
    const root = copyPackage((r) => {
      const text = readFileSync(path.join(r, 'skills', 'spaarke-tasks', 'SKILL.md'), 'utf8').replace('name: spaarke-tasks', 'name: spaarke-copilot-notes');
      mkdirSync(path.join(r, 'skills', 'spaarke-copilot-notes'));
      writeFileSync(path.join(r, 'skills', 'spaarke-copilot-notes', 'SKILL.md'), text);
    });
    const errors = checkNameGate(root);
    assert.ok(has(errors, "[trademark] name 'spaarke-copilot-notes' contains an upstream trademark"), errors.join('\n'));
  });

  it('fails an agent whose name carries a trademark', needsPython, () => {
    const root = copyPackage((r) => editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.name = 'Spaarke Claude Helper')));
    assert.ok(has(checkNameGate(root), "agent 'Spaarke Claude Helper': [trademark]"), checkNameGate(root).join('\n'));
  });
});

describe('placeholder values (K1)', () => {
  const bad = ['https://bff.example.test', 'bff.example.test/mcp', 'bff.example.test:8443', 'bff example', '-bff.test', 'bff..test', 'user@bff.test'];
  for (const host of bad) {
    it(`rejects the host ${JSON.stringify(host)}`, () => {
      assert.ok(placeholderValueProblem('SPAARKE_BFF_HOST', host), host);
      assert.throws(() => fillPlaceholders('a.json', Buffer.from('{"u":"${{SPAARKE_BFF_HOST}}"}'), new Set(), { SPAARKE_BFF_HOST: host }), /bare host name/);
    });
  }
  for (const host of ['localhost', 'bff.localhost', '127.0.0.1', '10.0.0.4', 'bff', 'bff.1']) {
    it(`refuses the host ${host} (localhost, an IP address or a single-label name)`, () => {
      assert.match(placeholderValueProblem('SPAARKE_BFF_HOST', host), /public host name/);
    });
  }
  it('accepts a bare host and an id, and rejects a short or odd id', () => {
    assert.equal(placeholderValueProblem('SPAARKE_BFF_HOST', 'bff-dev.example.test'), null);
    assert.equal(placeholderValueProblem('SPAARKE_COPILOT_AUTH_CONFIG_ID', 'ZmFrZS1yZWZlcmVuY2UtaWQtZm9yLXRlc3Rz'), null);
    assert.ok(placeholderValueProblem('SPAARKE_COPILOT_AUTH_CONFIG_ID', 'short'));
    assert.ok(placeholderValueProblem('SPAARKE_COPILOT_AUTH_CONFIG_ID', 'has space in it 123'));
  });
  it('fills a set value and records an unset name as unresolved', () => {
    const unresolved = new Set();
    const out = fillPlaceholders('a.json', Buffer.from('{"u":"https://${{SPAARKE_BFF_HOST}}/x","r":"${{SPAARKE_COPILOT_AUTH_CONFIG_ID}}"}'), unresolved, { SPAARKE_BFF_HOST: 'h.example.test' });
    assert.equal(out.toString(), '{"u":"https://h.example.test/x","r":"${{SPAARKE_COPILOT_AUTH_CONFIG_ID}}"}');
    assert.deepEqual([...unresolved], ['SPAARKE_COPILOT_AUTH_CONFIG_ID']);
  });
});

describe('build-plugin.mjs as a child process (K7)', () => {
  const build = path.join(realRoot, 'scripts', 'build-plugin.mjs');
  const VALID = { SPAARKE_BFF_HOST: 'bff.example.test', SPAARKE_COPILOT_AUTH_CONFIG_ID: 'ZmFrZS1yZWZlcmVuY2UtaWQtZm9yLXRlc3Rz' };
  const UNSET = { SPAARKE_BFF_HOST: '', SPAARKE_COPILOT_AUTH_CONFIG_ID: '' };
  const zipOf = (root) => path.join(root, 'dist', 'spaarke-plugin.zip');
  const runBuild = (root, env, extra = []) =>
    spawnSync(process.execPath, [build, '--package-root', root, ...extra], { encoding: 'utf8', env: { ...process.env, ...env }, timeout: 120_000 });
  const staleZip = (root) => {
    mkdirSync(path.join(root, 'dist'), { recursive: true });
    writeFileSync(zipOf(root), 'stale');
  };

  it('a forced gate failure exits non-zero and leaves no zip (a stale one is removed too)', () => {
    const root = copyPackage((r) =>
      editJson(r, 'appPackage/declarativeAgent-contracts.json', (a) => (a.conversation_starters[0].text = 'Triage this inbound NDA as green, yellow or red.')),
    );
    staleZip(root);
    const run = runBuild(root, VALID);
    assert.notEqual(run.status, 0, run.stdout);
    assert.ok(`${run.stderr}`.includes('reproduces G6 prompt X7'), run.stderr);
    assert.ok(!existsSync(zipOf(root)), 'no zip is left');
  });

  it('valid env values exit 0, write the zip and pass the guard with no warning', needsPython, () => {
    const root = copyPackage();
    const run = runBuild(root, VALID);
    assert.equal(run.status, 0, `${run.stdout}\n${run.stderr}`);
    assert.ok(existsSync(zipOf(root)), 'the zip is written');
    assert.ok(run.stdout.includes('passes') && !run.stderr.includes('WARNING'), run.stdout);
  });

  it('an unresolved placeholder with no flag exits non-zero and leaves no zip', needsPython, () => {
    const root = copyPackage();
    staleZip(root);
    const run = runBuild(root, UNSET);
    assert.notEqual(run.status, 0, run.stdout);
    assert.ok(run.stderr.includes('unresolved placeholders'), run.stderr);
    assert.ok(!existsSync(zipOf(root)), 'no zip is left');
  });

  it('--allow-placeholders writes spaarke-plugin.dry.zip with a warning, never spaarke-plugin.zip', needsPython, () => {
    const root = copyPackage();
    const run = runBuild(root, UNSET, ['--allow-placeholders']);
    assert.equal(run.status, 0, `${run.stdout}\n${run.stderr}`);
    assert.ok(run.stderr.includes('--allow-placeholders'));
    assert.ok(existsSync(path.join(root, 'dist', 'spaarke-plugin.dry.zip')), 'the dry zip is written');
    assert.ok(!existsSync(zipOf(root)), 'the real zip name is not written');
  });

  it('a bad host exits non-zero and leaves no zip', needsPython, () => {
    const root = copyPackage();
    const run = runBuild(root, { ...VALID, SPAARKE_BFF_HOST: 'https://bff.example.test/mcp' });
    assert.notEqual(run.status, 0);
    assert.ok(run.stderr.includes('bare host name'), run.stderr);
    assert.ok(!existsSync(zipOf(root)));
  });
});