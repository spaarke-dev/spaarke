// The three dialog web resources, run for real in jsdom: each is loaded from its HTML file with the `?data=` query
// Xrm.Navigation.navigateTo passes (JSON with a one-time `resultKey`), and its inline script runs. The contract
// (Spaarke.Event._openDialog): confirm stores the result object in sessionStorage under the key BEFORE the dialog closes;
// Cancel and Escape store nothing. Closing clicks the LAST dialogCloseIconButton (the topmost dialog renders last).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));
const require = createRequire(import.meta.url);
// jsdom is not a dependency of this folder: use the one the shared component library installs when it is not resolvable here.
function loadJsdom() {
  try {
    return require('jsdom');
  } catch (e) {
    return require(join(here, '..', '..', '..', 'client', 'shared', 'Spaarke.UI.Components', 'node_modules', 'jsdom'));
  }
}
const { JSDOM } = loadJsdom();

const KEY = 'sprk_event_dialog_test_key';
const CLOSE = '[data-id="dialogCloseIconButton"]';

/**
 * Load a dialog as the platform does and add two stacked close buttons (an outer dialog's, then the topmost one's).
 * @returns {{ window: any, clicks: string[], stored: () => string|null }}
 */
function openDialog(file, data) {
  const html = readFileSync(join(here, '..', 'dialogs', file), 'utf8');
  const url = `https://org.crm.dynamics.com/WebResources/${file}?data=${encodeURIComponent(JSON.stringify({ resultKey: KEY, ...data }))}`;
  const dom = new JSDOM(html, { url, runScripts: 'dangerously', pretendToBeVisual: true });
  const { window } = dom;
  const clicks = [];
  for (const name of ['outer', 'topmost']) {
    const button = window.document.createElement('button');
    button.setAttribute('data-id', 'dialogCloseIconButton');
    button.addEventListener('click', () => clicks.push(name));
    window.document.body.appendChild(button);
  }
  return { window, clicks, stored: () => window.sessionStorage.getItem(KEY) };
}

const escape = window => window.document.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
const click = (window, selector) => window.document.querySelector(selector).click();

const DIALOGS = [
  {
    name: 'Complete',
    file: 'sprk_event_complete_dialog.html',
    data: { eventName: 'Board filing' },
    confirm: window => click(window, '#completeBtn'),
    expected: { confirmed: true },
  },
  {
    name: 'Reschedule',
    file: 'sprk_event_reschedule_dialog.html',
    data: { eventName: 'Board filing', dueDate: '2026-10-02' },
    confirm: window => {
      assert.equal(window.document.getElementById('newDueDate').value, '2026-10-02', 'prefilled with the current due date');
      window.document.getElementById('newDueDate').value = '2026-10-20';
      click(window, '#rescheduleBtn');
    },
    expected: { confirmed: true, dueDate: '2026-10-20' },
  },
  {
    name: 'Reassign',
    file: 'sprk_event_reassign_dialog.html',
    data: { eventName: 'Board filing', currentName: 'Dana Current', attorneyName: 'Avery Attorney', paralegalName: 'Pat Paralegal' },
    confirm: window => {
      click(window, '.radio-option[data-target="attorney"]');
      click(window, '#reassignBtn');
    },
    expected: { confirmed: true, choice: 'attorney' },
  },
];

for (const { name, file, data, confirm, expected } of DIALOGS) {
  test(`${name} dialog: confirm stores the result under the key, then clicks the TOPMOST close button`, () => {
    const { window, clicks, stored } = openDialog(file, data);
    assert.equal(window.document.getElementById('eventName').textContent, 'Board filing', 'the dialog read its ?data=');
    assert.equal(stored(), null, 'nothing stored before the user confirms');

    confirm(window);

    assert.deepEqual(JSON.parse(stored()), expected);
    assert.deepEqual(clicks, ['topmost'], 'closed the last (topmost) dialog, not the outer one');
  });

  test(`${name} dialog: Cancel stores nothing and still closes`, () => {
    const { window, clicks, stored } = openDialog(file, data);
    click(window, '#cancelBtn');
    assert.equal(stored(), null);
    assert.equal(window.sessionStorage.length, 0);
    assert.deepEqual(clicks, ['topmost']);
  });

  test(`${name} dialog: Escape stores nothing and still closes`, () => {
    const { window, clicks, stored } = openDialog(file, data);
    escape(window);
    assert.equal(stored(), null);
    assert.equal(window.sessionStorage.length, 0);
    assert.deepEqual(clicks, ['topmost']);
  });

  test(`${name} dialog: Escape after confirming does not replace or clear the stored result`, () => {
    const { window, clicks, stored } = openDialog(file, data);
    confirm(window);
    escape(window);
    assert.deepEqual(JSON.parse(stored()), expected);
    assert.equal(clicks.length, 1, 'closes once');
  });

  test(`${name} dialog: with no platform close button it says so instead of failing`, () => {
    const { window, stored } = openDialog(file, data);
    for (const button of window.document.querySelectorAll(CLOSE)) button.remove();
    confirm(window);
    assert.deepEqual(JSON.parse(stored()), expected);
    assert.equal(window.document.getElementById('done').style.display, 'block');
  });
}

// The SpaarkeMaster solution carries the same bytes as the source (the web resources are deployed from there).
test('the SpaarkeMaster web resource mirrors are byte-identical to their sources', () => {
  const master = join(here, '..', '..', '..', 'dataverse', 'solutions', 'SpaarkeMaster', 'WebResources');
  const pairs = [
    [join(here, '..', 'sprk_event_ribbon_commands.js'), 'sprk_event_ribbon_commands.js'],
    ...DIALOGS.map(d => [join(here, '..', 'dialogs', d.file), d.file]),
  ];
  for (const [source, mirror] of pairs) {
    assert.ok(readFileSync(source).equals(readFileSync(join(master, mirror))), `${mirror} differs from its source`);
  }
});
