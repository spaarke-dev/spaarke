// sprk_event ribbon commands — Date Only writes and reads (spaarke-ontology-platform-r1 task 098, 2026-10-05).
//
// sprk_event's six date columns are Dataverse Date Only: the Web API accepts ONLY "YYYY-MM-DD" (a timestamp is HTTP 400)
// and the day written must be the user's LOCAL calendar day. The former code sent new Date().toISOString() — refused,
// and the UTC date anyway (23:30 on Oct 5 in New York is "2026-10-06T03:30:00.000Z").
//
// Run:  TZ=America/New_York node --test src/solutions/EventCommands/__tests__/
// (TZ is also forced below; a UTC process would pass trivially because local == UTC there.)
process.env.TZ = 'America/New_York';

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { loadRibbon } from './ribbonHarness.mjs';

const LATE_EVENING = new Date(2026, 9, 5, 23, 30); // 23:30 EDT on Oct 5 = 03:30Z on Oct 6

function xrmDouble() {
  const updates = [];
  return {
    updates,
    WebApi: {
      retrieveRecord: () => Promise.resolve({ statuscode: 659490001 }), // the open-status guard reads the saved status
      updateRecord: (entity, id, data) => {
        updates.push({ entity, id, data });
        return Promise.resolve({ id });
      },
    },
    Navigation: {
      openConfirmDialog: () => Promise.resolve({ confirmed: true }),
      openAlertDialog: () => Promise.resolve(),
      openWebResource: (url) => updates.push({ dialogUrl: url }),
    },
    App: { addGlobalNotification: () => Promise.resolve() },
    Utility: { getGlobalContext: () => ({ getQueryStringParameters: () => ({}) }) },
  };
}

const flush = () => new Promise(r => setTimeout(r, 0));

test('the harness is behind UTC (the guard is meaningful)', () => {
  assert.equal(LATE_EVENING.toISOString().slice(0, 10), '2026-10-06');
});

test('bulk complete (form subgrid) writes the LOCAL day as YYYY-MM-DD', async () => {
  const xrm = xrmDouble();
  const { Spaarke } = loadRibbon(xrm, LATE_EVENING);
  Spaarke.Event._executeBulkComplete(['e1'], { refresh() {} });
  await flush();
  assert.equal(xrm.updates[0].data.sprk_completeddate, '2026-10-05');
});

test('homepage Complete Selected writes the LOCAL day as YYYY-MM-DD', async () => {
  const xrm = xrmDouble();
  const { Spaarke } = loadRibbon(xrm, LATE_EVENING);
  Spaarke.Event.Homepage.CompleteSelected(['e1', 'e2'], 'sprk_event');
  await flush();
  await flush();
  const writes = xrm.updates.filter(u => u.data);
  assert.equal(writes.length, 2);
  for (const w of writes) assert.equal(w.data.sprk_completeddate, '2026-10-05');
});

function formDouble(values) {
  const set = {};
  const attr = name => ({
    getValue: () => (name in values ? values[name] : null),
    setValue: v => {
      set[name] = v;
    },
  });
  return {
    set,
    getAttribute: name => (name in values || name === 'sprk_completeddate' || name === 'sprk_duedate' ? attr(name) : null),
    data: { entity: { getId: () => '{E1}' }, save: () => Promise.resolve() },
  };
}

// Complete now sends no date (the server records the completing user's local day - EventCompletionDate) and Reschedule
// opens a dialog instead of prompt() (ribbonServerCommands.test.mjs pins both calls). What stays a client date concern:
// the reschedule dialog is prefilled with the due date as the FORM shows it - the local day, not the UTC one.
test('the reschedule dialog receives the due date as the form shows it (local day)', async () => {
  const xrm = xrmDouble();
  xrm.Navigation.navigateTo = page => {
    xrm.updates.push({ dialogData: JSON.parse(page.data) });
    return Promise.resolve();
  };
  const { Spaarke } = loadRibbon(xrm, LATE_EVENING, { sessionStorage: { getItem: () => null, setItem() {}, removeItem() {} } });
  const form = formDouble({ sprk_duedate: new Date(2026, 9, 2) }); // a Date Only getValue() is that day at LOCAL midnight
  await Spaarke.Event.RescheduleEvent(form);
  assert.equal(xrm.updates.find(u => u.dialogData).dialogData.dueDate, '2026-10-02');
  assert.equal(xrm.updates.filter(u => u.data).length, 0, 'nothing written');
});
