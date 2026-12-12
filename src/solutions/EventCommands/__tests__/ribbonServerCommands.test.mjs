// sprk_event ribbon commands — Complete, Reschedule and Reassign go through the BFF's event routes, never a client write
// (CLAUDE.md section 17: one server-side owner). The routes (EventEndpoints.cs):
//   POST  /api/v1/events/{id}/complete      no body
//   PATCH /api/v1/events/{id}/due-assignee  UpdateEventDueAssigneeRequest { dueDate?: "YYYY-MM-DD", assigneeContactId?: guid }
// The dialogs open with Xrm.Navigation.navigateTo and hand their result back through sessionStorage under a one-time key
// (Spaarke.Event._openDialog). Here navigateTo is a double that plays the dialog: it writes (or does not write) the key.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadRibbon } from './ribbonHarness.mjs';

const EVENT_ID = 'a1510000-0000-4000-8000-0000000000e1';
const ATTORNEY = 'c1510000-0000-4000-8000-0000000000a1';
const PARALEGAL = 'c1510000-0000-4000-8000-0000000000b2';
const OTHER = 'c1510000-0000-4000-8000-0000000000c3';
const BASE = 'https://bff.example';

/** A Response-like object (the script reads ok, status and text()). */
function response(status, body) {
  const text = body === undefined ? '' : typeof body === 'string' ? body : JSON.stringify(body);
  return { ok: status >= 200 && status < 300, status, text: () => Promise.resolve(text) };
}

/**
 * @param {object} o
 * @param {object|null|'reject'} [o.dialog]  What the dialog does: a result object it stores, null (cancel / Escape: stores
 *                                           nothing, navigateTo resolves when the dialog closes), or 'reject' (navigateTo
 *                                           rejects: the dialog never opened).
 * @param {number} [o.status]  The saved event's statuscode, as Xrm.WebApi.retrieveRecord("?$select=statuscode") returns it.
 * @param {boolean} [o.statusFails]  The statuscode read rejects.
 * @param {boolean} [o.refreshFails]  formContext.data.refresh rejects.
 */
function setup({
  dialog = { confirmed: true },
  reply = response(200, { id: EVENT_ID }),
  helpers = true,
  token = 'T',
  dirty = false,
  dueDate = null,
  row = {},
  picked = [],
  status = 659490001, // Open
  refreshFails = false,
  statusFails = false,
} = {}) {
  const calls = { dialogs: [], fetches: [], alerts: [], notes: [], webApiWrites: 0, setValues: [], order: [], refreshes: 0, ribbons: 0, lookups: [], statusReads: 0 };
  const store = new Map();
  const sessionStorage = {
    getItem: k => (store.has(k) ? store.get(k) : null),
    setItem: (k, v) => store.set(k, String(v)),
    removeItem: k => store.delete(k),
  };
  const xrm = {
    WebApi: {
      updateRecord: () => { calls.webApiWrites++; return Promise.resolve({}); },
      createRecord: () => { calls.webApiWrites++; return Promise.resolve({}); },
      retrieveRecord: (entity, id, query) => {
        if (query === '?$select=statuscode') {
          calls.statusReads++;
          calls.statusRead = { entity, id, query };
          if (statusFails) return Promise.reject(new Error('status read failed'));
          return Promise.resolve({ statuscode: status });
        }
        calls.retrieve = { entity, id, query };
        return Promise.resolve(row);
      },
    },
    Navigation: {
      navigateTo: (page, options) => {
        const data = JSON.parse(page.data);
        calls.dialogs.push({ page: { ...page }, options: JSON.parse(JSON.stringify(options)), data });
        if (dialog === 'reject') return Promise.reject(new Error('closed'));
        if (dialog) sessionStorage.setItem(data.resultKey, JSON.stringify(dialog));
        return Promise.resolve();
      },
      openAlertDialog: a => { calls.alerts.push(a); return Promise.resolve(); },
      openConfirmDialog: c => { calls.confirm = c; return Promise.resolve({ confirmed: false }); },
    },
    Utility: {
      lookupObjects: o => { calls.lookups.push(JSON.parse(JSON.stringify(o))); return Promise.resolve(picked); },
      getGlobalContext: () => ({ userSettings: { userId: '{U}', userName: 'U' } }),
    },
    App: { addGlobalNotification: n => { calls.notes.push(n); return Promise.resolve(); } },
  };
  const Spaarke = helpers
    ? {
        BffAuth: { getToken: base => { calls.tokenFor = base; return Promise.resolve(token); } },
        AssignedAccess: { getApiBaseUrl: () => Promise.resolve(BASE) },
      }
    : {};
  const fetch = (url, init) => {
    calls.order.push('fetch');
    calls.fetches.push({ url, method: init.method, headers: { ...init.headers }, body: init.body });
    return Promise.resolve(reply);
  };
  const loaded = loadRibbon(xrm, undefined, { fetch, sessionStorage, Spaarke });

  const attr = (name, value) => ({ getValue: () => value, setValue: v => calls.setValues.push(name) });
  const attrs = {
    sprk_eventname: attr('sprk_eventname', 'Board filing'),
    sprk_duedate: attr('sprk_duedate', dueDate),
  };
  const form = {
    getAttribute: name => attrs[name] ?? null,
    data: {
      entity: { getId: () => `{${EVENT_ID.toUpperCase()}}`, getIsDirty: () => dirty },
      save: () => { calls.order.push('save'); return Promise.resolve(); },
      refresh: () => { calls.refreshes++; return refreshFails ? Promise.reject(new Error('refresh failed')) : Promise.resolve(); },
    },
    ui: { refreshRibbon: () => { calls.ribbons++; } },
  };
  return { Spaarke: loaded.Spaarke, calls, form, store };
}

/** Nothing reached the server and nothing was written on the client. */
function assertNothingWritten(calls) {
  assert.equal(calls.fetches.length, 0, 'no BFF call');
  assert.equal(calls.webApiWrites, 0, 'no Xrm.WebApi write');
  assert.deepEqual(calls.setValues, [], 'no form attribute written');
  assert.equal(calls.refreshes, 0, 'no refresh');
}

/** The one BFF call was the route, as the signed-in user, and nothing else was written. */
function assertOneCall(calls, method, path, body) {
  assert.equal(calls.fetches.length, 1);
  const [call] = calls.fetches;
  assert.equal(call.url, BASE + path);
  assert.equal(call.method, method);
  assert.equal(call.headers.Authorization, 'Bearer T');
  assert.equal(calls.tokenFor, BASE);
  if (body === undefined) {
    assert.equal(call.body, undefined, 'no body');
  } else {
    assert.equal(call.headers['Content-Type'], 'application/json');
    assert.deepEqual(JSON.parse(call.body), body);
  }
  assert.equal(calls.webApiWrites, 0, 'no Xrm.WebApi write');
  assert.deepEqual(calls.setValues, [], 'no form attribute written');
}

// ── Complete ─────────────────────────────────────────────────────────────────────────────────────────────────────────

test('Complete opens its dialog with navigateTo (target 2) and the event name, then POSTs /complete with no body', async () => {
  const { Spaarke, calls, form, store } = setup();

  const ok = await Spaarke.Event.CompleteEvent(form);

  assert.equal(ok, true);
  const [d] = calls.dialogs;
  assert.deepEqual(d.page.pageType, 'webresource');
  assert.equal(d.page.webresourceName, 'sprk_event_complete_dialog.html');
  assert.equal(d.page.webResourceName, undefined, "Xrm's property is webresourceName (lowercase r)");
  assert.deepEqual(calls.statusRead, { entity: 'sprk_event', id: EVENT_ID, query: '?$select=statuscode' }, 'the saved status is read first');
  assert.equal(d.options.target, 2);
  assert.equal(d.options.position, 1);
  assert.equal(d.data.eventName, 'Board filing', 'read from sprk_eventname');
  assert.match(d.data.resultKey, /^sprk_event_dialog_/);
  assertOneCall(calls, 'POST', `/api/v1/events/${EVENT_ID}/complete`, undefined);
  assert.equal(calls.refreshes, 1);
  assert.equal(calls.ribbons, 1);
  assert.equal(calls.alerts.length, 0);
  assert.equal(store.size, 0, 'the one-time key is removed after it is read');
});

for (const [label, dialog] of [['Cancel (nothing stored)', null], ['Escape / close (nothing stored)', null], ['an unconfirmed result', { confirmed: false }]]) {
  test(`Complete: ${label} sends nothing and writes nothing`, async () => {
    const { Spaarke, calls, form } = setup({ dialog });
    assert.equal(await Spaarke.Event.CompleteEvent(form), null);
    assertNothingWritten(calls);
    assert.equal(calls.alerts.length, 0);
  });
}

test("Complete: a refused complete shows the server's message and does not refresh", async () => {
  const detail = "Cannot complete event with status 'Completed'.";
  const { Spaarke, calls, form } = setup({ reply: response(400, { title: 'Invalid Status Transition', detail }) });

  assert.equal(await Spaarke.Event.CompleteEvent(form), false);

  assert.equal(calls.fetches.length, 1);
  assert.equal(calls.alerts.length, 1);
  assert.equal(calls.alerts[0].text, `Failed to complete event: ${detail}`);
  assert.equal(calls.refreshes, 0);
  assert.equal(calls.notes.length, 0);
});

// Sign-in failures must never send an unauthenticated call (the secure_child_ribbon.js contract).
test('Complete: without the sign-in helpers, or without a token, nothing is sent and the user is told', async () => {
  for (const options of [{ helpers: false }, { token: null }]) {
    const { Spaarke, calls, form } = setup(options);
    assert.equal(await Spaarke.Event.CompleteEvent(form), false);
    assertNothingWritten(calls);
    assert.equal(calls.alerts.length, 1);
    assert.match(calls.alerts[0].text, /^Failed to complete event: (The sign-in helper|Sign-in needed)/);
  }
});

// A refresh after the call would otherwise drop the user's unsaved edits.
test('Complete: a form with unsaved edits is saved BEFORE the server call', async () => {
  const { Spaarke, calls, form } = setup({ dirty: true });
  await Spaarke.Event.CompleteEvent(form);
  assert.deepEqual(calls.order, ['save', 'fetch']);
});

// ── Reschedule ───────────────────────────────────────────────────────────────────────────────────────────────────────

test('Reschedule PATCHes /due-assignee with exactly { dueDate } from the dialog', async () => {
  const { Spaarke, calls, form, store } = setup({ dialog: { confirmed: true, dueDate: '2026-10-20' }, dueDate: new Date(2026, 9, 2) });

  assert.equal(await Spaarke.Event.RescheduleEvent(form), true);

  const [d] = calls.dialogs;
  assert.equal(d.page.webresourceName, 'sprk_event_reschedule_dialog.html');
  assert.equal(d.data.dueDate, '2026-10-02');
  assertOneCall(calls, 'PATCH', `/api/v1/events/${EVENT_ID}/due-assignee`, { dueDate: '2026-10-20' });
  assert.equal(calls.refreshes, 1);
  assert.equal(store.size, 0);
});

test('Reschedule: Cancel / Escape sends nothing and writes nothing', async () => {
  for (const dialog of [null, { confirmed: false }]) {
    const { Spaarke, calls, form } = setup({ dialog, dueDate: new Date(2026, 9, 2) });
    assert.equal(await Spaarke.Event.RescheduleEvent(form), null);
    assertNothingWritten(calls);
  }
});

test('Reschedule: a result that is not a YYYY-MM-DD day is refused before any call', async () => {
  for (const dueDate of ['', '20/10/2026', '2026-10-20T00:00:00Z', undefined]) {
    const { Spaarke, calls, form } = setup({ dialog: { confirmed: true, dueDate } });
    assert.equal(await Spaarke.Event.RescheduleEvent(form), false);
    assertNothingWritten(calls);
    assert.equal(calls.alerts.length, 1, String(dueDate));
  }
});

// The due-assignee route answers a bad shape with a ValidationProblem (errors, no detail): its message must still show.
test("Reschedule: a validation 400 shows the server's first error", async () => {
  const { Spaarke, calls, form } = setup({
    dialog: { confirmed: true, dueDate: '2026-10-20' },
    reply: response(400, { title: 'One or more validation errors occurred.', errors: { body: ['Name a new due date, a new assignee, or both.'] } }),
  });
  assert.equal(await Spaarke.Event.RescheduleEvent(form), false);
  assert.equal(calls.alerts[0].text, 'Failed to reschedule event: Name a new due date, a new assignee, or both.');
  assert.equal(calls.refreshes, 0);
});

// ── Reassign ─────────────────────────────────────────────────────────────────────────────────────────────────────────

const PEOPLE = {
  _sprk_assignedto_value: 'c1510000-0000-4000-8000-0000000000d4',
  '_sprk_assignedto_value@OData.Community.Display.V1.FormattedValue': 'Dana Current',
  _sprk_assignedattorney1_value: ATTORNEY,
  '_sprk_assignedattorney1_value@OData.Community.Display.V1.FormattedValue': 'Avery Attorney',
  _sprk_assignedparalegal1_value: PARALEGAL,
  '_sprk_assignedparalegal1_value@OData.Community.Display.V1.FormattedValue': 'Pat Paralegal',
};

for (const [choice, id] of [['attorney', ATTORNEY], ['paralegal', PARALEGAL]]) {
  test(`Reassign to the ${choice} PATCHes /due-assignee with exactly { assigneeContactId } of that contact`, async () => {
    const { Spaarke, calls, form } = setup({ dialog: { confirmed: true, choice }, row: PEOPLE });

    assert.equal(await Spaarke.Event.ReassignEvent(form), true);

    assert.deepEqual(calls.retrieve, {
      entity: 'sprk_event',
      id: EVENT_ID,
      query: '?$select=_sprk_assignedto_value,_sprk_assignedattorney1_value,_sprk_assignedparalegal1_value',
    });
    const [d] = calls.dialogs;
    assert.equal(d.page.webresourceName, 'sprk_event_reassign_dialog.html');
    assert.equal(d.data.currentName, 'Dana Current');
    assert.equal(d.data.attorneyName, 'Avery Attorney');
    assert.equal(d.data.paralegalName, 'Pat Paralegal');
    assertOneCall(calls, 'PATCH', `/api/v1/events/${EVENT_ID}/due-assignee`, { assigneeContactId: id });
    assert.equal(calls.refreshes, 1);
  });
}

test('Reassign to another person picks a CONTACT after the dialog and sends its id', async () => {
  const { Spaarke, calls, form } = setup({
    dialog: { confirmed: true, choice: 'other' },
    row: PEOPLE,
    picked: [{ id: `{${OTHER.toUpperCase()}}`, name: 'Olive Other', entityType: 'contact' }],
  });

  assert.equal(await Spaarke.Event.ReassignEvent(form), true);

  assert.deepEqual(calls.lookups[0].entityTypes, ['contact']);
  assert.equal(calls.lookups[0].allowMultiSelect, false);
  assertOneCall(calls, 'PATCH', `/api/v1/events/${EVENT_ID}/due-assignee`, { assigneeContactId: OTHER });
});

test('Reassign: Cancel, Escape, or no contact picked sends nothing and writes nothing', async () => {
  for (const options of [{ dialog: null }, { dialog: { confirmed: false } }, { dialog: { confirmed: true, choice: 'other' }, picked: [] }]) {
    const { Spaarke, calls, form } = setup({ row: PEOPLE, ...options });
    assert.equal(await Spaarke.Event.ReassignEvent(form), null);
    assertNothingWritten(calls);
    assert.equal(calls.alerts.length, 0);
  }
});

test("Reassign: a refused reassign shows the server's message", async () => {
  const detail = 'You do not have the rights this action needs on the record.';
  const { Spaarke, calls, form } = setup({ dialog: { confirmed: true, choice: 'attorney' }, row: PEOPLE, reply: response(403, { detail }) });
  assert.equal(await Spaarke.Event.ReassignEvent(form), false);
  assert.equal(calls.alerts[0].text, `Failed to reassign event: ${detail}`);
  assert.equal(calls.refreshes, 0);
});

// ── navigateTo rejecting (the dialog never opened) is NOT a Cancel ──────────────────────────────────────────────────────

const OPENERS = [
  ['Complete', 'CompleteEvent', 'Complete Event', {}],
  ['Reschedule', 'RescheduleEvent', 'Reschedule Event', { dueDate: new Date(2026, 9, 2) }],
  ['Reassign', 'ReassignEvent', 'Reassign Event', { row: PEOPLE }],
];

for (const [name, fn, title, extra] of OPENERS) {
  test(`${name}: a rejected navigateTo removes the one-time key, logs, tells the user, and changes nothing`, async () => {
    const { Spaarke, calls, form, store } = setup({ dialog: 'reject', ...extra });
    const errors = [];
    const original = console.error;
    console.error = (...args) => errors.push(args);
    try {
      assert.equal(await Spaarke.Event[fn](form), null);
    } finally {
      console.error = original;
    }
    assertNothingWritten(calls);
    assert.equal(calls.dialogs.length, 1);
    assert.equal(store.size, 0, 'no one-time key left behind');
    assert.equal(errors.length, 1, 'console.error was called');
    assert.equal(calls.alerts.length, 1);
    assert.equal(calls.alerts[0].title, title);
    assert.equal(calls.alerts[0].text, 'The dialog could not be opened. closed');
  });
}

// ── An event that is no longer open work never opens its dialog ──────────────────────────────────────────────────────

for (const [name, fn, title, extra] of OPENERS) {
  for (const [label, status] of [['Completed', 659490002], ['Closed', 659490003], ['Cancelled', 659490004]]) {
    test(`${name}: a ${label} event alerts and opens no dialog`, async () => {
      const { Spaarke, calls, form } = setup({ status, ...extra });
      assert.equal(await Spaarke.Event[fn](form), null);
      assert.equal(calls.statusReads, 1);
      assert.equal(calls.dialogs.length, 0, 'no dialog');
      assertNothingWritten(calls);
      assert.equal(calls.alerts.length, 1);
      assert.equal(calls.alerts[0].title, title);
      assert.match(calls.alerts[0].text, new RegExp(`^This event is ${label} and cannot be`));
      assert.match(calls.alerts[0].text, /Nothing was changed\.$/);
    });
  }

  for (const [label, status] of [['Draft', 1], ['Open', 659490001], ['On Hold', 659490006], ['Reassigned', 659490007]]) {
    test(`${name}: a ${label} event opens its dialog`, async () => {
      const { Spaarke, calls, form } = setup({ status, dialog: null, ...extra });
      assert.equal(await Spaarke.Event[fn](form), null);
      assert.equal(calls.statusReads, 1);
      assert.equal(calls.dialogs.length, 1, 'the dialog opened');
      assert.equal(calls.alerts.length, 0);
    });
  }

  test(`${name}: when the status cannot be read, the user is told and no dialog opens`, async () => {
    const { Spaarke, calls, form } = setup({ statusFails: true, ...extra });
    const original = console.error;
    console.error = () => {};
    try {
      assert.equal(await Spaarke.Event[fn](form), null);
    } finally {
      console.error = original;
    }
    assert.equal(calls.dialogs.length, 0, 'no dialog');
    assertNothingWritten(calls);
    assert.equal(calls.alerts.length, 1);
    assert.match(calls.alerts[0].text, /^The event's status could not be checked: status read failed/);
  });
}

// ── A refresh that fails after the server accepted the change is not an action failure ──────────────────────────────────

test('Complete: the server accepted it but the form refresh failed - success text plus "Reload the page", no "Failed to"', async () => {
  const { Spaarke, calls, form } = setup({ refreshFails: true });
  const original = console.error;
  console.error = () => {};
  let ok;
  try {
    ok = await Spaarke.Event.CompleteEvent(form);
  } finally {
    console.error = original;
  }
  assert.equal(ok, true);
  assert.equal(calls.fetches.length, 1);
  assert.equal(calls.alerts.length, 0, 'no error alert');
  assert.equal(calls.notes.length, 1);
  assert.equal(calls.notes[0].message, 'Event completed successfully. Reload the page to see the change.');
  assert.equal(calls.ribbons, 0);
});

// ── sprk_eventname ───────────────────────────────────────────────────────────────────────────────────────────────────

test('the other form commands name the event by sprk_eventname (the primary name), not sprk_name', async () => {
  const { Spaarke, calls, form } = setup();
  Spaarke.Event.CloseEvent(form);
  assert.match(calls.confirm.text, /"Board filing"/);
});
