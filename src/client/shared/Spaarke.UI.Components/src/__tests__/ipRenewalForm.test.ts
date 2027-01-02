/**
 * ipRenewalForm.test.ts - the renewal period changed by hand, on the IP Renewal form (spaarke-ip-module-r1, slice S9):
 * `sprk_ipright_form.js` (the notice, the enable rules, the launchers) and the ribbon of `sprk_iprenewal` that uses them.
 *
 * Runs the REAL script the way the form does; only `Xrm`, the two BFF libraries and the form context are replaced.
 *   1. Each command is offered exactly when its route says that it is available, and never on a failed read or a new record.
 *   2. "Reported as closed by mistake" while a report is in force; "The state could not be read" for every answer that can't be read;
 *      never silence in place of either. While the feature is not available, a notice only on a period that a person closed; none when
 *      the route says for good that the period takes no report. The payment confirmation is not editable then, and only what the script disabled is enabled.
 *   3. The launcher names the renewal and the command, and shows the form again when the page closes.
 *   4. The script writes nothing and sends nothing but the two GETs.
 *   5. The ribbon's rules and commands are functions of the script, with the two libraries before it.
 *
 * ADR-038 class: MAINTAIN - the only sign on the form that a closed period counts as not settled.
 */
import * as fs from 'fs';
import * as path from 'path';

const CLIENT_ROOT = path.resolve(__dirname, '../../../..');
const REPO_ROOT = path.resolve(CLIENT_ROOT, '../..');
const SCRIPT = path.join(CLIENT_ROOT, 'webresources/js/sprk_ipright_form.js');
const MASTER = path.join(REPO_ROOT, 'src/dataverse/solutions/SpaarkeMaster');
const ID = '10000000-0000-4000-8000-000000000001';
const BASE = 'https://bff.example.test';
const CLOSE = `${BASE}/api/ip/renewals/${ID}/close-period`;
const MISTAKE = `${BASE}/api/ip/renewals/${ID}/closed-by-mistake`;
const DECISION = `${BASE}/api/ip/renewals/${ID}/decision`;
const NOTICE = 'sprk_ip_renewal_mistake';
const CONFIRM = ['sprk_agentconfirmation', 'sprk_agentconfirmedby', 'sprk_agentconfirmedon'];
const OTHER_CHANNEL = 100000001;
const NOT_PAYABLE = 100000002;

const win = window as any;

type Answer = { status: number; body?: unknown } | null | Error | 'never';

const refusal = (code: string) => ({ code, detail: 'The server says why.' });
const notAvailable = refusal('ip_renewal_close_not_available');
const NOT_AVAILABLE: Answer = { status: 503, body: { errorCode: notAvailable.code, title: 'x' } };
const closeBody = (over: Record<string, unknown> = {}) => ({
  period: 5,
  outcome: 'NONE',
  rowVersion: '1',
  answers: [
    { outcome: 'PAID_OTHER_CHANNEL', available: true },
    { outcome: 'NOT_PAYABLE', available: false },
  ],
  refusal: null,
  closesOpenTasks: true,
  ...over,
});
const STATED = { statementId: ID, statedOn: '2026-12-20T10:00:00Z', trusted: true };
const mistakeBody = (over: Record<string, unknown> = {}) => ({
  period: 5,
  outcome: 'PAID_OTHER_CHANNEL',
  rowVersion: '1',
  stated: null,
  statementRefusal: null,
  answers: ['PAID', 'PAID_OTHER_CHANNEL', 'NOT_PAYABLE', 'ABANDONED'].map(outcome => ({
    outcome,
    refusal: refusal('ip_renewal_mistake_not_stated'),
  })),
  ...over,
});
const statedBody = (over: Record<string, unknown> = {}) =>
  mistakeBody({
    stated: STATED,
    statementRefusal: refusal('ip_renewal_mistake_already_stated'),
    answers: [
      { outcome: 'PAID', refusal: null },
      { outcome: 'NOT_PAYABLE', refusal: notAvailable },
    ],
    ...over,
  });
const decisionBody = (over: Record<string, unknown> = {}) => ({
  period: 5,
  decision: 'PAY',
  decidedBy: 'PERSON',
  rowVersion: '1',
  paymentUnderWay: false,
  answers: [
    { decision: 'HOLD', reasonRequired: false, refusal: null },
    { decision: 'ABANDON', reasonRequired: true, refusal: null },
  ],
  refusal: null,
  ...over,
});
const ok = (body: unknown): Answer => ({ status: 200, body });

/** Loads the script with one answer per route; a list gives one answer per call, and its last one stays. */
function load(answers: { close?: Answer | Answer[]; mistake?: Answer | Answer[]; decision?: Answer | Answer[] } = {}) {
  win.Spaarke = undefined;
  const calls: string[] = [];
  const fetch = jest.fn((url: string, options: RequestInit, base: string) => {
    expect(options.method).toBe('GET');
    expect(base).toBe(BASE);
    const given =
      url === CLOSE
        ? answers.close
        : url === MISTAKE
          ? answers.mistake
          : url === DECISION
            ? answers.decision
            : undefined;
    const list = Array.isArray(given) ? given : [given === undefined ? NOT_AVAILABLE : given];
    const answer = list[Math.min(calls.filter(c => c === url).length, list.length - 1)];
    calls.push(url);
    if (answer === 'never') return new Promise(() => undefined);
    if (answer instanceof Error) return Promise.reject(answer);
    if (answer === null) return Promise.resolve(null);
    return Promise.resolve({
      ok: answer!.status < 300,
      status: answer!.status,
      json: () => (answer!.body === undefined ? Promise.reject(new SyntaxError('x')) : Promise.resolve(answer!.body)),
    });
  });
  const writes = Object.fromEntries(
    ['createRecord', 'updateRecord', 'deleteRecord', 'execute', 'retrieveRecord'].map(name => [name, jest.fn()])
  );
  const navigateTo = jest.fn().mockResolvedValue(undefined);
  const openAlertDialog = jest.fn().mockResolvedValue(undefined);
  win.Xrm = { WebApi: writes, Navigation: { navigateTo, openAlertDialog } };
  const script = document.createElement('script');
  script.textContent = fs.readFileSync(SCRIPT, 'utf8');
  document.head.appendChild(script);
  win.Spaarke.BffAuth = { authenticatedFetch: fetch };
  win.Spaarke.AssignedAccess = { getApiBaseUrl: jest.fn().mockResolvedValue(BASE) };
  const ns = win.Spaarke.IpRight;
  ns.resetCache();
  return { ns, calls, writes, navigateTo, openAlertDialog };
}

function renewalForm({
  id = `{${ID.toUpperCase()}}`,
  outcome = OTHER_CHANNEL as number | null,
  canRead = true,
  decidedBy = [{ id: ID, entityType: 'systemuser' }] as unknown[] | null,
  canReadDecidedBy = true,
  withoutDecidedBy = false,
  disabled = [] as string[],
  decision = null as number | null,
} = {}) {
  const shown: Record<string, { text: string; level: string }> = {};
  const loads: Array<(ctx: unknown) => void> = [];
  const controls: Record<string, { value: boolean; setDisabled: (d: boolean) => void; getDisabled: () => boolean }> =
    {};
  for (const column of [...CONFIRM, 'sprk_payerkind']) {
    const control = {
      value: disabled.includes(column),
      setDisabled: (d: boolean) => {
        control.value = d;
      },
      getDisabled: () => control.value,
    };
    controls[column] = control;
  }
  const record = { id };
  const decided = { on: true, decision };
  const decidedOn = {
    controls: [{ setDisabled: () => undefined, setVisible: (on: boolean) => void (decided.on = on) }],
  };
  const formContext = {
    getAttribute: (name: string) =>
      name === 'sprk_decidedon'
        ? decidedOn
        : name === 'sprk_decision'
          ? { controls: [], getValue: () => decided.decision }
          : name === 'sprk_outcome'
            ? { controls: [], getValue: () => (canRead ? outcome : null), getUserPrivilege: () => ({ canRead }) }
            : name === 'sprk_decidedbyid' && !withoutDecidedBy
              ? {
                  controls: [],
                  getValue: () => (canReadDecidedBy ? decidedBy : null),
                  getUserPrivilege: () => ({ canRead: canReadDecidedBy }),
                }
              : controls[name]
                ? { controls: [controls[name]] }
                : null,
    data: {
      entity: { getId: () => record.id },
      addOnLoad: (fn: (ctx: unknown) => void) => void loads.push(fn),
      removeOnLoad: (fn: (ctx: unknown) => void) => void loads.splice(0, loads.length, ...loads.filter(l => l !== fn)),
      refresh: jest.fn(async () => loads.forEach(fn => fn(executionContext))),
    },
    ui: {
      setFormNotification: (text: string, level: string, key: string) => {
        shown[key] = { text, level };
      },
      clearFormNotification: (key: string) => {
        delete shown[key];
      },
      refreshRibbon: jest.fn(),
    },
  };
  const executionContext = { getFormContext: () => formContext };
  const locked = () => CONFIRM.filter(c => controls[c].value);
  return { formContext, executionContext, notice: () => shown[NOTICE], locked, controls, record, loads, decided };
}

const settle = () => new Promise(resolve => setTimeout(resolve, 0));
async function opened(answers: Parameters<typeof load>[0], options?: Parameters<typeof renewalForm>[0]) {
  const script = load(answers);
  const form = renewalForm(options);
  script.ns.onLoadRenewal(form.executionContext);
  await settle();
  return { ...script, ...form };
}

beforeEach(() => {
  jest.spyOn(console, 'warn').mockImplementation(() => undefined);
});
afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});

describe('decided on: shown only beside a decision or an outcome', () => {
  const UNDECIDED = 100000000;
  const PAY = 100000001;
  it.each([
    ['no decision and no outcome (a standing decision taken back)', null, null, false],
    ['undecided and no outcome', UNDECIDED, null, false],
    ['a decision', PAY, null, true],
    ['an outcome without a decision (a close by a person)', null, OTHER_CHANNEL, true],
  ])('%s', async (_name, decision, outcome, shown) => {
    const { decided } = await opened({}, { decision, outcome });
    expect(decided.on).toBe(shown);
  });

  it('is judged again after the record is read again', async () => {
    const { decided, formContext } = await opened({}, { decision: PAY, outcome: null });
    decided.decision = null;
    await formContext.data.refresh();
    expect(decided.on).toBe(false);
  });
});

const FAILURES: Array<[string, Answer]> = [
  ['a refused read', { status: 503, body: { errorCode: 'ip_renewal_mistake_unreadable' } }],
  ['a server error', { status: 500 }],
  ['a renewal that changed in between', { status: 409, body: { errorCode: 'ip_change_conflict' } }],
  ['a missing record', { status: 404, body: { errorCode: 'ip_record_not_found' } }],
  ['no access to the feature', { status: 403, body: { reasonCode: 'sdap.access.deny.internal_callers_only' } }],
  ['no sign-in', null],
  ['no connection', new TypeError('failed')],
  ['a body that is no JSON', { status: 200 }],
  ['a body without the statement', ok({ period: 5 })],
];

describe('the commands are offered by what the routes say', () => {
  it.each<[string, Answer, boolean]>([
    ['one answer is available', ok(closeBody()), true],
    ['the whole route is not available', NOT_AVAILABLE, false],
    ['no answer is available', ok(closeBody({ answers: [{ outcome: 'NOT_PAYABLE', available: false }] })), false],
    ['the server is older and has no such route', { status: 404 }, false],
    ['the period is closed', ok(closeBody({ refusal: refusal('ip_renewal_already_closed') })), false],
    ['a Task is being closed', ok(closeBody({ refusal: refusal('ip_renewal_task_close_in_progress') })), true],
  ])('Close period, when %s', async (_, answer, offered) => {
    const { ns } = load({ close: answer });
    await expect(ns.canClosePeriod(renewalForm().formContext)).resolves.toBe(offered);
  });

  it.each<[string, Answer, boolean]>([
    ['it can be reported', ok(mistakeBody()), true],
    ['the route is not available', NOT_AVAILABLE, false],
    ['only the report is not available', ok(mistakeBody({ statementRefusal: notAvailable })), false],
    ['it is reported already', ok(statedBody()), false],
    [
      'there is nothing to report',
      ok(mistakeBody({ statementRefusal: refusal('ip_renewal_mistake_not_applicable') })),
      false,
    ],
    ['the right is closed', ok(mistakeBody({ statementRefusal: refusal('ip_renewal_period_not_open') })), true],
  ])('Closed by mistake, when %s', async (_, answer, offered) => {
    const { ns } = load({ mistake: answer });
    await expect(ns.canReportMistake(renewalForm().formContext)).resolves.toBe(offered);
  });

  it.each<[string, Answer, boolean]>([
    ['a report is in force', ok(statedBody()), true],
    ['nothing is reported', ok(mistakeBody()), false],
    ['no outcome is available', ok(statedBody({ answers: [{ outcome: 'PAID', refusal: notAvailable }] })), false],
    ['the route is not available', NOT_AVAILABLE, false],
    // The renewals switch is off: closing and reporting are not available, and the report still needs its true outcome.
    ['the renewals switch is off', ok(statedBody({ statementRefusal: notAvailable })), true],
    [
      "the report can't be used",
      ok(
        statedBody({
          stated: { ...STATED, trusted: false },
          answers: [{ outcome: 'PAID', refusal: refusal('ip_renewal_mistake_not_trusted') }],
        })
      ),
      true,
    ],
  ])('Record true outcome, when %s', async (_, answer, offered) => {
    const { ns } = load({ mistake: answer });
    await expect(ns.canRecordTrueOutcome(renewalForm().formContext)).resolves.toBe(offered);
  });

  it.each<[string, Answer, boolean]>([
    ['the period takes a decision', ok(decisionBody()), true],
    [
      'only one decision can be made',
      ok(
        decisionBody({
          answers: [
            { decision: 'HOLD', refusal: refusal('x') },
            { decision: 'PAY', refusal: null },
          ],
        })
      ),
      true,
    ],
    [
      'every decision is refused',
      ok(decisionBody({ answers: [{ decision: 'HOLD', refusal: refusal('ip_renewal.lapse_date_passed') }] })),
      false,
    ],
    ['the period takes none', ok(decisionBody({ refusal: refusal('ip_renewal_period_not_open') })), false],
    ['the answer names no state', ok({ answers: [{ decision: 'HOLD', refusal: null }] }), false],
    ['the route is not available', NOT_AVAILABLE, false],
    ['the server is older and has no such route', { status: 404 }, false],
  ])('Change decision, when %s', async (_, answer, offered) => {
    const { ns, calls } = load({ decision: answer });
    await expect(ns.canChangeDecision(renewalForm().formContext)).resolves.toBe(offered);
    expect(calls).toEqual([DECISION]);
  });

  it.each(FAILURES)('none is offered on %s', async (_, answer) => {
    const { ns } = load({ close: answer, mistake: answer, decision: answer });
    const { formContext } = renewalForm();
    await expect(ns.canClosePeriod(formContext)).resolves.toBe(false);
    await expect(ns.canReportMistake(formContext)).resolves.toBe(false);
    await expect(ns.canRecordTrueOutcome(formContext)).resolves.toBe(false);
    await expect(ns.canChangeDecision(formContext)).resolves.toBe(false);
  });

  it('asks nothing for a record that is not saved, and offers nothing', async () => {
    const { ns, calls } = load({ close: ok(closeBody()), mistake: ok(statedBody()) });
    const { formContext } = renewalForm({ id: '' });
    for (const rule of ['canClosePeriod', 'canReportMistake', 'canRecordTrueOutcome', 'canChangeDecision']) {
      await expect(ns[rule](formContext)).resolves.toBe(false);
    }
    expect(calls).toEqual([]);
  });

  it('asks once for the rules that share a route, and again after a failed read', async () => {
    const { ns, calls } = load({ mistake: [{ status: 500 }, ok(statedBody())] });
    const { formContext } = renewalForm();
    await expect(ns.canRecordTrueOutcome(formContext)).resolves.toBe(false);
    await expect(ns.canRecordTrueOutcome(formContext)).resolves.toBe(true);
    await expect(ns.canReportMistake(formContext)).resolves.toBe(false);
    expect(calls).toEqual([MISTAKE, MISTAKE]);
  });
});

describe('the notice on the form', () => {
  it('says that the period is reported, since when and what to do; the payment confirmation is not editable', async () => {
    const { notice, locked, controls } = await opened({ mistake: ok(statedBody()) });
    expect(notice().level).toBe('WARNING');
    expect(notice().text).toMatch(/^Reported as closed by mistake on 20 December 2026\. .*Record its true outcome\.$/);
    expect(locked()).toEqual(CONFIRM);
    expect(controls.sprk_payerkind.value).toBe(false);
  });

  it("names the IP administrator when the report can't be used", async () => {
    const { notice, locked } = await opened({ mistake: ok(statedBody({ stated: { ...STATED, trusted: false } })) });
    expect(notice().text).toMatch(
      /^Reported as closed by mistake.*ask an IP administrator to record its true outcome\.$/
    );
    expect(locked()).toEqual(CONFIRM);
  });

  it.each(FAILURES)('says that the state could not be read on %s', async (_, answer) => {
    const { notice, locked } = await opened({ mistake: answer });
    expect(notice().text).toMatch(/^The state could not be read\./);
    expect(locked()).toEqual(CONFIRM);
  });

  it('says so too when the read takes too long', async () => {
    jest.useFakeTimers();
    const { ns } = load({ mistake: 'never' });
    const form = renewalForm();
    ns.onLoadRenewal(form.executionContext);
    expect(form.locked()).toEqual(CONFIRM);
    await jest.advanceTimersByTimeAsync(ns.RENEWAL_READ_TIMEOUT_MS);
    expect(form.notice().text).toMatch(/^The state could not be read\./);
  });

  it('shows nothing and leaves the confirmation editable when nothing is reported', async () => {
    const { notice, locked } = await opened({ mistake: ok(mistakeBody()) });
    expect(notice()).toBeUndefined();
    expect(locked()).toEqual([]);
  });

  it('enables only what it disabled itself', async () => {
    const { locked } = await opened({ mistake: ok(mistakeBody()) }, { disabled: ['sprk_agentconfirmedby'] });
    expect(locked()).toEqual(['sprk_agentconfirmedby']);
  });

  it.each<[string, Parameters<typeof renewalForm>[0], boolean]>([
    ['a period that a person closed as paid by another channel', {}, true],
    ['a period that a person closed as not payable', { outcome: NOT_PAYABLE }, true],
    ['a period with such a result that no person decided', { decidedBy: null }, false],
    ['a period with an empty "Decided By"', { decidedBy: [] }, false],
    ['a result that the person may not read', { canRead: false }, false],
    ['a "Decided By" that the person may not read', { canReadDecidedBy: false }, false],
    ['a form without "Decided By"', { withoutDecidedBy: true }, false],
    ['an open period', { outcome: null }, false],
    ['a paid period', { outcome: 100000000 }, false],
  ])(
    'when the feature is not available, %s has a notice and a lock only when a person closed it',
    async (_, options, said) => {
      for (const answer of [NOT_AVAILABLE, { status: 404 }]) {
        const { notice, locked } = await opened({ mistake: answer }, options);
        expect(notice()?.text ?? null).toEqual(
          said
            ? "Whether this period is reported as closed by mistake can't be shown here now, so its payment can't be confirmed here."
            : null
        );
        expect(locked()).toEqual(said ? CONFIRM : []);
      }
    }
  );

  it.each([
    ['the right is not active', 'ip_renewal_period_not_open'],
    ['the row is no history', 'ip_renewal.history_unreadable'],
  ])('when %s, that is an answer and no failed read: no notice, no lock, no command', async (_, code) => {
    const { ns, notice, locked, formContext } = await opened({ mistake: { status: 409, body: { errorCode: code } } });
    expect(notice()).toBeUndefined();
    expect(locked()).toEqual([]);
    expect(console.warn).not.toHaveBeenCalled();
    await expect(ns.canReportMistake(formContext)).resolves.toBe(false);
    await expect(ns.canRecordTrueOutcome(formContext)).resolves.toBe(false);
  });

  it('is read again when the data of the form is loaded again', async () => {
    const now = jest.spyOn(Date, 'now');
    const { notice, locked, formContext, loads } = await opened({ mistake: [ok(statedBody()), ok(mistakeBody())] });
    expect(notice()).toBeDefined();
    expect(loads).toHaveLength(1);
    now.mockReturnValue(Date.now() + 60_000);
    await formContext.data.refresh();
    await settle();
    expect(notice()).toBeUndefined();
    expect(locked()).toEqual([]);
  });

  it('is not shown on a form that has moved on to another record', async () => {
    const { ns } = load({ mistake: ok(statedBody()) });
    const form = renewalForm();
    ns.onLoadRenewal(form.executionContext);
    form.record.id = '20000000-0000-4000-8000-000000000002';
    await settle();
    expect(form.notice()).toBeUndefined();
  });
});

describe('the launchers', () => {
  it.each([
    ['openClosePeriod', 'close', 'Close period'],
    ['openReportMistake', 'mistake', 'Closed by mistake'],
    ['openRecordTrueOutcome', 'outcome', 'Record true outcome'],
    ['openChangeDecision', 'decision', 'Change decision'],
  ])(
    '%s opens the page for this renewal, and the form shows the state again afterwards',
    async (name, action, title) => {
      const { ns, navigateTo, formContext, calls } = await opened({ mistake: ok(statedBody()) });
      calls.length = 0;
      await ns[name](formContext);
      await settle();
      expect(navigateTo).toHaveBeenCalledTimes(1);
      const [page, options] = navigateTo.mock.calls[0];
      expect(page).toMatchObject({ pageType: 'webresource', webresourceName: 'sprk_iprightactions' });
      expect(Object.fromEntries(new URLSearchParams(page.data))).toEqual({ renewalId: ID, action, bffBaseUrl: BASE });
      expect(options).toMatchObject({ target: 2, title });
      expect(formContext.data.refresh).toHaveBeenCalledTimes(1);
      expect(formContext.ui.refreshRibbon).toHaveBeenCalledTimes(1);
      expect(calls).toEqual([MISTAKE]); // read again, not the answer from before the change
    }
  );

  it('opens nothing for a record that is not saved', async () => {
    const { ns, navigateTo, openAlertDialog } = load();
    await ns.openClosePeriod(renewalForm({ id: '' }).formContext);
    expect(navigateTo).not.toHaveBeenCalled();
    expect(openAlertDialog).toHaveBeenCalledTimes(1);
  });
});

it('writes nothing', async () => {
  const { ns, writes, formContext } = await opened({ close: ok(closeBody()), mistake: ok(statedBody()) });
  await ns.canClosePeriod(formContext);
  await ns.openClosePeriod(formContext);
  for (const [name, fn] of Object.entries(writes)) expect([name, fn.mock.calls.length]).toEqual([name, 0]);
});

describe('the ribbon of sprk_iprenewal', () => {
  const xml = new DOMParser().parseFromString(
    fs.readFileSync(path.join(MASTER, 'Entities/sprk_iprenewal/RibbonDiff.xml'), 'utf8').replace(/^\uFEFF/, ''),
    'application/xml'
  );
  const all = (selector: string, root: ParentNode = xml) => [...root.querySelectorAll(selector)];
  const LIBRARIES = [
    '$webresource:sprk_/scripts/bff_auth.js',
    '$webresource:sprk_/scripts/assignedaccess_postsave.js',
    '$webresource:sprk_ipright_form.js',
  ];

  it.each([
    ['Close', 'Close period', 'canClosePeriod', 'openClosePeriod'],
    ['Mistake', 'Closed by mistake', 'canReportMistake', 'openReportMistake'],
    ['Outcome', 'Record true outcome', 'canRecordTrueOutcome', 'openRecordTrueOutcome'],
    ['Decision', 'Change decision', 'canChangeDecision', 'openChangeDecision'],
  ])('%s: the button "%s" has the rule %s and the command %s of the script', (key, label, rule, command) => {
    const { ns } = load();
    const id = `sprk.IpRenewalActions.sprk_iprenewal.${key}`;
    const button = all('Button').find(b => b.getAttribute('Id') === id)!;
    expect(button.closest('CustomAction')!.getAttribute('Location')).toBe(
      'Mscrm.Form.sprk_iprenewal.MainTab.ModernClient.Controls._children'
    );
    const text = all('LocLabel').find(l => `$LocLabels:${l.getAttribute('Id')}` === button.getAttribute('LabelText'))!;
    expect(all('Title', text)[0].getAttribute('description')).toBe(label);

    const definition = all('CommandDefinition').find(c => c.getAttribute('Id') === button.getAttribute('Command'))!;
    const actions = all('JavaScriptFunction', definition);
    expect(actions.map(a => a.getAttribute('Library'))).toEqual(LIBRARIES);
    expect(actions.map(a => a.getAttribute('FunctionName'))).toEqual(['isNaN', 'isNaN', `Spaarke.IpRight.${command}`]);
    expect(typeof ns[command]).toBe('function');

    const [enable] = all('EnableRules > EnableRule', definition);
    const rules = all('RuleDefinitions > EnableRules > EnableRule').find(
      r => r.getAttribute('Id') === enable.getAttribute('Id')
    )!;
    const custom = all('CustomRule', rules);
    expect(custom.map(c => c.getAttribute('Library'))).toEqual(LIBRARIES);
    expect(custom.map(c => c.getAttribute('FunctionName'))).toEqual(['isNaN', 'isNaN', `Spaarke.IpRight.${rule}`]);
    expect(custom.every(c => c.getAttribute('Default') === 'false')).toBe(true);
    expect(typeof ns[rule]).toBe('function');

    const defined = all('RuleDefinitions > DisplayRules > DisplayRule').map(d => d.getAttribute('Id'));
    const used = all('DisplayRules > DisplayRule', definition).map(d => d.getAttribute('Id'));
    expect(used).toHaveLength(2);
    expect(defined).toEqual(expect.arrayContaining(used));
  });

  it('shows them on a saved renewal, to a user who can write rights: that is what the server asks for', () => {
    expect(all('DisplayRule > FormStateRule').map(r => r.getAttribute('State'))).toEqual(['Existing']);
    const [privilege] = all('DisplayRule > EntityPrivilegeRule');
    expect([privilege.getAttribute('EntityName'), privilege.getAttribute('PrivilegeType')]).toEqual([
      'sprk_ipright',
      'Write',
    ]);
  });
});
