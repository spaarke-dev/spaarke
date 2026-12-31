/**
 * Widget-level tests for the record card's confirm mode (spaarkeai-mcp-bff-api-r3 task 044; spec FR-11, FR-12, FR-03, owner Q6, NFR-09).
 *
 * The widget's own `App` under a plain host connection, mounting the REAL confirm card, the REAL shared `RecordCardShell` and the REAL widget
 * transport; only the host's `callTool` (the bridge) and `openLink` are doubles. The update proposal arrives as the `structuredContent` of the
 * opening `spaarke_update_record` result (`{ draftId, mode: 'confirm' }`); the card reads it through the app-only `spaarke_get_record_draft`
 * and saves or discards through `spaarke_save_record_changes`. Those two tools were still being built when this was written, so the shapes
 * the fake host answers with are the ASSUMPTIONS in `proposal.ts` (notes/task-044-notes.md A1-A13), read from 042's in-flight code; the tests pin what the WIDGET does with them.
 * They prove, in user-visible terms (rendered rows, enabled state, calls made):
 *  - only the changed fields render, old -> new with source and a tick (ticked by default), no text input;
 *  - an ambiguous lookup is a RadioGroup with nothing selected and Save disabled until one is picked (or the row is unticked); no candidate is
 *    "No match" and cannot be ticked; one candidate is the value;
 *  - the file question has the owner's words and no answer selected, and Save waits for it;
 *  - a running file job shows progress and Save waits; proposals appear when it finishes; the failed, nothing_found, not_configured and timed-out
 *    ends are ONE line with the typed rows still saveable; polling stops at a terminal stage;
 *  - Save: one call with the draft id, ticked fields, picks, saveFile and an idempotency key; a double press is one call; a retry after "no
 *    answer" keeps the key, a new action gets a new one; success shows the summary card with the saved values; `record.changed` and any other
 *    refusal are one line and no summary; Cancel discards once; an unreadable or refused proposal read is one line;
 *  - zero fetch / XMLHttpRequest and no window.Xrm.
 */
import * as React from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../App';
import { MESSAGES, parseOpening } from '../card/cardData';
import { NOT_SET, OPEN_LABEL } from '../card/SummaryCard';
import {
  BLOCKER_TEXT,
  CANCEL_LABEL,
  CHOOSE_ONE,
  END_MESSAGES,
  UNRESOLVED_LINE,
  NOTHING_SAVED_HINT,
  NO_MATCH,
  SAVE_LABEL,
  STALE_HINT,
} from '../confirm/ConfirmCard';
import {
  buildSaveArguments,
  EMPTY_SELECTION,
  isTicked,
  parseProposal,
  saveBlockers,
  signatureOf,
} from '../confirm/proposal';
import { CONFIRM_MESSAGES } from '../confirm/proposalTools';
import { McpHostContext, type McpHostConnection } from '../../../shared/mcp/mcpHostContext';

const DRAFT = '9b2d7f41-3c58-4e0a-a6d1-5f8e2c7b1a30';
const MATTER = '4f1c7a52-9b0e-4c36-8d11-2a6f5b7c9e01';
const PROJECT = '7d2e91c4-5a3b-4f68-b1c2-0e9d8a7b6c54';
const LINK = 'https://org.example.crm/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=' + MATTER;
const DANA = 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaa1';
const DANIEL = 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaa2';
const DANIELLE = 'aaaaaaaa-1111-4111-8111-aaaaaaaaaaa3';
const POLL = { intervalMs: 15, maxAttempts: 6, maxWaitMs: 5_000 };

const confirmOpening = { draftId: DRAFT, mode: 'confirm' };

function change(
  field: string,
  label: string,
  currentValue: string | null,
  newValue: string | null,
  extra: Record<string, unknown> = {}
) {
  return {
    field,
    label,
    ...(currentValue === null ? {} : { currentValue }),
    ...(newValue === null ? {} : { newValue }),
    source: 'typed',
    ...extra,
  };
}

/**
 * The body `spaarke_get_record_draft` answers for an update draft (042's `DraftBody` + `ProposalView`). `lookupChoices` is a test convenience:
 * each entry's candidates are folded into the typed change of that field, where the real tool puts them.
 */
function proposalBody(over: Record<string, unknown> = {}) {
  const {
    recordId = MATTER,
    changes = [change('title', 'Title', 'Acme acquisition', 'Acme Corp acquisition')],
    fileProposals = [],
    lookupChoices = [],
    ...rest
  } = over;
  const choices = lookupChoices as Array<{ field: string; candidates: unknown[] }>;
  const withCandidates = (changes as Array<Record<string, unknown> | null>).map(c =>
    c && typeof c === 'object' && choices.some(l => l.field === c.field)
      ? { ...c, candidates: choices.find(l => l.field === c.field)!.candidates }
      : c
  );
  return {
    draftId: DRAFT,
    recordType: 'matter',
    hints: {},
    files: [],
    expiresAt: '2026-12-13T23:00:00Z',
    ...rest,
    proposal: { recordId, saveFileToRecord: null, changes: withCandidates, fileProposals },
  };
}

const ATTACHED = [{ name: 'term-sheet.docx', sizeBytes: 12_345 }];
const assignedTo = change('assignedTo', 'Assigned To', 'Dana Reyes', 'Dan');
const threeCandidates = {
  field: 'assignedTo',
  candidates: [
    { id: DANA, label: 'Dana Reyes' },
    { id: DANIEL, label: 'Daniel Okafor' },
    { id: DANIELLE, label: 'Danielle Roux' },
  ],
};

function savedCard(title = 'Acme Corp acquisition') {
  return {
    recordType: 'matter',
    recordId: MATTER,
    rowVersion: '4712',
    consoleLink: LINK,
    fields: [
      { key: 'number', label: 'Number', editable: false, value: '2026-0142' },
      { key: 'title', label: 'Title', editable: true, value: title },
      { key: 'description', label: 'Description', editable: true, value: 'Saved description text.' },
    ],
  };
}

type Answer =
  | { structuredContent?: unknown; isError?: boolean; content?: Array<{ type: string; text?: string }> }
  | Error
  | 'never';
type Calls = Array<{ name: string; args: Record<string, unknown> }>;
const ok = (structuredContent: unknown) => ({ structuredContent });
const failed = (reasonCode: string, message = 'refused') => ({
  isError: true,
  structuredContent: { reasonCode, message, status: 409 },
  content: [{ type: 'text', text: message }],
});

/** Per tool, a queue of answers (the last repeats); the host answers after the latency of a bridge round trip. */
function host(answers: Record<string, Answer[]>, opening: unknown = confirmOpening) {
  const calls: Calls = [];
  const told: string[] = [];
  const queues = Object.fromEntries(Object.entries(answers).map(([k, v]) => [k, [...v]]));
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>) => {
    calls.push({ name, args });
    await new Promise(resolve => setTimeout(resolve, 5));
    const queue = queues[name];
    if (!queue) throw new Error(`unexpected tool ${name}`);
    const answer = queue.length > 1 ? queue.shift()! : queue[0];
    if (answer === 'never') return new Promise<never>(() => undefined);
    if (answer instanceof Error) throw answer;
    return answer;
  });
  const openLink = jest.fn(async () => true);
  const connection: McpHostConnection = {
    isConnected: true,
    error: null,
    hostContext: { theme: 'light' },
    toolResult: opening,
    callTool,
    openLink,
    requestDisplayMode: jest.fn(async () => null),
    updateModelContext: async text => {
      told.push(text);
    },
  };
  return { connection, calls, told, callTool, openLink, of: (name: string) => calls.filter(c => c.name === name) };
}

function mount(connection: McpHostConnection, props: React.ComponentProps<typeof App> = {}) {
  return render(
    <McpHostContext.Provider value={connection}>
      <App polling={POLL} {...props} />
    </McpHostContext.Provider>
  );
}

const DRAFT_TOOL = 'spaarke_get_record_draft';
const SAVE_TOOL = 'spaarke_save_record_changes';
const CARD_TOOL = 'spaarke_get_record_card';

const saveButton = () => screen.getByRole('button', { name: /^(Save|Saving…)$/ });
const isDisabled = (el: HTMLElement) =>
  el.getAttribute('aria-disabled') === 'true' || (el as HTMLButtonElement).disabled === true;
const rows = () => within(screen.getByRole('list', { name: 'Proposed changes' })).getAllByRole('listitem');
async function ready() {
  await screen.findByRole('list', { name: 'Proposed changes' });
}
const pressSave = () => fireEvent.click(saveButton());

let fetchSpy: jest.Mock;
let xrmReads: jest.Mock;

beforeEach(() => {
  fetchSpy = jest.fn(() => Promise.reject(new Error('the widget must not call fetch')));
  (globalThis as { fetch?: unknown }).fetch = fetchSpy;
  (globalThis as { XMLHttpRequest?: unknown }).XMLHttpRequest = jest.fn(() => {
    throw new Error('the widget must not use XMLHttpRequest');
  });
  xrmReads = jest.fn();
  Object.defineProperty(window, 'Xrm', {
    configurable: true,
    get() {
      xrmReads();
      return undefined;
    },
  });
});

afterEach(() => {
  cleanup();
  delete (window as { Xrm?: unknown }).Xrm;
  delete (globalThis as { fetch?: unknown }).fetch;
  jest.restoreAllMocks();
});

describe('what the card shows (FR-11a)', () => {
  it('reads the proposal once and draws only the changed fields as old -> new with source and a tick, ticked by default', async () => {
    const body = proposalBody({
      changes: [change('title', 'Title', 'Acme acquisition', 'Acme Corp acquisition')],
      fileProposals: [
        change('description', 'Description', 'Buy-side diligence.', 'Buy-side and sell-side diligence.', {
          source: 'file',
        }),
      ],
      files: ATTACHED,
      preFill: { stage: 'done' },
    });
    const h = host({ [DRAFT_TOOL]: [ok(body)] });
    mount(h.connection);
    await ready();

    expect(h.of(DRAFT_TOOL)).toEqual([{ name: DRAFT_TOOL, args: { draftId: DRAFT } }]);
    const items = rows();
    expect(items).toHaveLength(2);

    const [title, description] = items;
    expect(within(title).getByRole('checkbox', { name: 'Title' })).toBeChecked();
    expect(within(title).getByText('Acme acquisition')).toBeInTheDocument();
    expect(within(title).getByText('Acme Corp acquisition')).toBeInTheDocument();
    expect(within(title).getByText('Typed')).toBeInTheDocument();
    expect(within(description).getByRole('checkbox', { name: 'Description' })).toBeChecked();
    expect(within(description).getByText('Buy-side diligence.')).toBeInTheDocument();
    expect(within(description).getByText('Buy-side and sell-side diligence.')).toBeInTheDocument();
    expect(within(description).getByText('From file')).toBeInTheDocument();

    // No other field and nothing editable: no text input of any kind, and the unchanged fields (type, assigned to) have no row.
    expect(screen.queryAllByRole('textbox')).toHaveLength(0);
    expect(screen.queryAllByRole('combobox')).toHaveLength(0);
    expect(screen.queryByText('Matter Type')).toBeNull();
    // The header says what the card is for; one read stayed one read.
    expect(screen.getByRole('heading', { name: 'Proposed changes to this matter' })).toBeInTheDocument();
    await waitFor(() => expect(h.of(DRAFT_TOOL)).toHaveLength(1));
  });

  it('shows a blank old or new value as "Not set" and labels come from the proposal, not from the widget', async () => {
    const body = proposalBody({ changes: [change('title', 'Name of the matter', null, 'New name')] });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    const [row] = rows();
    expect(within(row).getByRole('checkbox', { name: 'Name of the matter' })).toBeInTheDocument();
    expect(within(row).getByText(NOT_SET)).toBeInTheDocument();
  });

  it('a project proposal uses the project words', async () => {
    const body = proposalBody({
      recordType: 'project',
      recordId: PROJECT,
      files: ATTACHED,
      preFill: { stage: 'done' },
    });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    expect(screen.getByRole('heading', { name: 'Proposed changes to this project' })).toBeInTheDocument();
    expect(screen.getByRole('radiogroup', { name: "Save this file to the project's documents?" })).toBeInTheDocument();
  });
});

describe('lookups (FR-11b)', () => {
  const ambiguous = () =>
    proposalBody({
      changes: [change('title', 'Title', 'Acme', 'Acme Corp'), assignedTo],
      lookupChoices: [threeCandidates],
    });

  it('an ambiguous lookup is a RadioGroup with nothing selected; Save waits for a pick', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(ambiguous())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();

    const group = screen.getByRole('radiogroup', { name: 'Choose Assigned To' });
    const radios = within(group).getAllByRole('radio');
    expect(radios.map(r => (r as HTMLInputElement).value)).toEqual([DANA, DANIEL, DANIELLE]);
    expect(radios.some(r => (r as HTMLInputElement).checked)).toBe(false);
    expect(screen.getByText(CHOOSE_ONE)).toBeInTheDocument();

    expect(isDisabled(saveButton())).toBe(true);
    expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT.pick);
    pressSave();
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(h.of(SAVE_TOOL)).toHaveLength(0);

    fireEvent.click(within(group).getByRole('radio', { name: 'Daniel Okafor' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    expect(saveButton()).not.toHaveAccessibleDescription(BLOCKER_TEXT.pick);
    // The pick is now the new value of the row.
    expect(within(rows()[1]).getAllByText('Daniel Okafor').length).toBeGreaterThan(0);
  });

  it('unticking the ambiguous row re-enables Save without a pick', async () => {
    mount(host({ [DRAFT_TOOL]: [ok(ambiguous())] }).connection);
    await ready();
    expect(isDisabled(saveButton())).toBe(true);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Assigned To' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    // The group stays but cannot be used while the row is out.
    const radios = within(screen.getByRole('radiogroup', { name: 'Choose Assigned To' })).getAllByRole('radio');
    radios.forEach(r => expect(r).toBeDisabled());
  });

  it('a lookup with no candidate says "No match" and cannot be ticked', async () => {
    const body = proposalBody({
      changes: [change('title', 'Title', 'Acme', 'Acme Corp'), assignedTo],
      lookupChoices: [{ field: 'assignedTo', candidates: [] }],
    });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    const box = screen.getByRole('checkbox', { name: 'Assigned To' });
    expect(box).not.toBeChecked();
    expect(box).toBeDisabled();
    expect(screen.getByText(NO_MATCH)).toBeInTheDocument();
    // The Title row is still saveable.
    expect(isDisabled(saveButton())).toBe(false);
  });

  it('a lookup with one candidate shows it as the value, with no pick to make', async () => {
    const body = proposalBody({
      changes: [assignedTo],
      lookupChoices: [{ field: 'assignedTo', candidates: [{ id: DANA, label: 'Dana Reyes' }] }],
    });
    const h = host({ [DRAFT_TOOL]: [ok(body)], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    expect(screen.queryByRole('radiogroup', { name: 'Choose Assigned To' })).toBeNull();
    expect(isDisabled(saveButton())).toBe(false);
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({ fields: ['assignedTo'], lookupPicks: { assignedTo: DANA } });
  });
});

describe('the file question (owner Q6, FR-11c)', () => {
  const withFile = (extra: Record<string, unknown> = {}) =>
    proposalBody({ files: ATTACHED, preFill: { stage: 'done' }, ...extra });

  it('asks the matter question with no answer selected, and Save waits for the answer', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(withFile())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();

    const group = screen.getByRole('radiogroup', { name: "Save this file to the matter's documents?" });
    const [yes, no] = within(group).getAllByRole('radio') as HTMLInputElement[];
    expect([yes.value, no.value]).toEqual(['yes', 'no']);
    expect(yes.checked).toBe(false);
    expect(no.checked).toBe(false);
    expect(screen.getByText('Attached: term-sheet.docx')).toBeInTheDocument();

    expect(isDisabled(saveButton())).toBe(true);
    expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT['file-question']);
    pressSave();
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(h.of(SAVE_TOOL)).toHaveLength(0);

    fireEvent.click(yes);
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
  });

  it('with several files the question is in the plural', async () => {
    const body = withFile({ files: [...ATTACHED, { name: 'b.pdf', sizeBytes: 5 }] });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    expect(screen.getByRole('radiogroup', { name: "Save these files to the matter's documents?" })).toBeInTheDocument();
  });

  it('asks no question when no file is attached', async () => {
    mount(host({ [DRAFT_TOOL]: [ok(proposalBody())] }).connection);
    await ready();
    expect(screen.queryByRole('radiogroup')).toBeNull();
    expect(isDisabled(saveButton())).toBe(false);
  });

  it.each([
    ['Yes', true],
    ['No', false],
  ])('sends saveFile=%s as %s with Save', async (label, expected) => {
    const h = host({ [DRAFT_TOOL]: [ok(withFile())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('radio', { name: label }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args.saveFile).toBe(expected);
  });

  it('a file-only save (nothing ticked, answered Yes) is allowed; nothing ticked and No is not', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(withFile())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT.nothing));
    fireEvent.click(screen.getByRole('radio', { name: 'Yes' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({ fields: [], saveFile: true });
  });
});

describe('the file job (FR-03, FR-11d)', () => {
  const running = (stage: string, extra: Record<string, unknown> = {}) =>
    proposalBody({ files: ATTACHED, preFill: { stage }, ...extra });
  const finished = () =>
    proposalBody({
      files: ATTACHED,
      preFill: { stage: 'done' },
      fileProposals: [change('description', 'Description', null, 'From the term sheet', { source: 'file' })],
    });

  it('shows progress with the typed changes at once, then the file proposals when the job finishes, and stops polling', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running('queued')), ok(running('extracting')), ok(finished())] });
    mount(h.connection);
    await ready();

    expect(rows()).toHaveLength(1);
    const progress = screen.getByText('Reading your file…').closest('[role="status"]') as HTMLElement;
    expect(progress).toHaveAttribute('aria-live', 'polite');
    expect(isDisabled(saveButton())).toBe(true);
    expect(saveButton()).toHaveAccessibleDescription(expect.stringContaining(BLOCKER_TEXT.reading));

    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(screen.queryByText('Reading your file…')).toBeNull();
    expect(screen.queryByText('Finding changes in your file…')).toBeNull();
    expect(within(rows()[1]).getByText('From the term sheet')).toBeInTheDocument();

    const reads = h.of(DRAFT_TOOL).length;
    expect(reads).toBe(3);
    await new Promise(resolve => setTimeout(resolve, POLL.intervalMs * 5));
    expect(h.of(DRAFT_TOOL)).toHaveLength(reads); // terminal stage: no more reads
  });

  it("keeps the user's ticks and answers when a later read arrives", async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running('reading')), ok(finished())] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(screen.getByRole('checkbox', { name: 'Title' })).not.toBeChecked();
    expect(screen.getByRole('radio', { name: 'No' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Description' })).toBeChecked();
  });

  it.each(['failed', 'nothing_found', 'not_configured'] as const)(
    'ends at %s with one line, the typed rows saveable and no more polling',
    async stage => {
      const h = host({ [DRAFT_TOOL]: [ok(running('reading')), ok(running(stage))], [SAVE_TOOL]: [ok(savedCard())] });
      mount(h.connection);
      await ready();
      await screen.findByText(END_MESSAGES[stage]);
      expect(rows()).toHaveLength(1);
      // The file question is still the user's to answer; the typed change saves.
      fireEvent.click(screen.getByRole('radio', { name: 'No' }));
      await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
      const reads = h.of(DRAFT_TOOL).length;
      await new Promise(resolve => setTimeout(resolve, POLL.intervalMs * 5));
      expect(h.of(DRAFT_TOOL)).toHaveLength(reads);
      pressSave();
      await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
      expect(h.of(SAVE_TOOL)[0].args).toMatchObject({ fields: ['title'], saveFile: false });
    }
  );

  it('a job already at a terminal stage on the first read is never polled again', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running('failed'))] });
    mount(h.connection);
    await screen.findByText(END_MESSAGES.failed);
    await new Promise(resolve => setTimeout(resolve, POLL.intervalMs * 4));
    expect(h.of(DRAFT_TOOL)).toHaveLength(1);
  });

  it('gives up after the bound with one line, and the typed changes stay saveable', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running('reading'))] });
    mount(h.connection, { polling: { intervalMs: 10, maxAttempts: 3, maxWaitMs: 5_000 } });
    await screen.findByText(END_MESSAGES.timed_out);
    expect(h.of(DRAFT_TOOL)).toHaveLength(3);
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
  });

  it('a read that fails in the middle is one attempt and the poll goes on', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(running('reading')), failed('record.draft_store_unavailable'), ok(finished())],
    });
    mount(h.connection);
    await ready();
    await waitFor(() => expect(rows()).toHaveLength(2));
    expect(h.of(DRAFT_TOOL)).toHaveLength(3);
  });
});

describe('Save (FR-11, FR-12)', () => {
  const twoLookups = () =>
    proposalBody({
      changes: [
        change('title', 'Title', 'Acme', 'Acme Corp'),
        change('description', 'Description', 'Old', 'New'),
        assignedTo,
      ],
      lookupChoices: [threeCandidates],
      files: ATTACHED,
      preFill: { stage: 'done' },
    });

  it('calls spaarke_save_record_changes once with the draft id, the ticked fields, the picks, saveFile and a key; success shows the summary', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(twoLookups())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Description' })); // untick: not sent
    fireEvent.click(screen.getByRole('radio', { name: 'Danielle Roux' }));
    fireEvent.click(screen.getByRole('radio', { name: 'Yes' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();

    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    const [call] = h.of(SAVE_TOOL);
    expect(call.args).toEqual({
      draftId: DRAFT,
      action: 'save',
      fields: ['title', 'assignedTo'],
      lookupPicks: { assignedTo: DANIELLE },
      saveFile: true,
      idempotencyKey: expect.any(String),
    });
    expect((call.args.idempotencyKey as string).length).toBeGreaterThan(8);

    // Summary mode with the saved values (the same card the summary mode draws), no further read of the record.
    expect(await screen.findByRole('heading', { name: 'Acme Corp acquisition' })).toBeInTheDocument();
    expect(screen.getByText('Saved description text.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: OPEN_LABEL })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: SAVE_LABEL })).toBeNull();
    expect(screen.queryByRole('checkbox')).toBeNull();
    expect(h.of(CARD_TOOL)).toHaveLength(0);
  });

  it('a double press while Save is pending makes no second call', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    const button = saveButton();
    fireEvent.click(button);
    fireEvent.click(button);
    fireEvent.click(saveButton());
    await screen.findByRole('heading', { name: 'Acme Corp acquisition' });
    expect(h.of(SAVE_TOOL)).toHaveLength(1);
  });

  it('shows "Saving…" and disables Cancel while the save is pending', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: ['never'] });
    mount(h.connection);
    await ready();
    pressSave();
    const saving = await screen.findByRole('button', { name: 'Saving…' });
    expect(isDisabled(saving)).toBe(true);
    expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(h.of(SAVE_TOOL)).toHaveLength(1);
  });

  it('a saved result with no `fields` (the server omits them when its card read failed) ends in summary mode, read through the card tool', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [ok({ recordType: 'matter', recordId: MATTER, warnings: [], notices: [] })],
      [CARD_TOOL]: [ok(savedCard('Read back title'))],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByRole('heading', { name: 'Read back title' })).toBeInTheDocument();
    expect(h.of(CARD_TOOL)).toEqual([{ name: CARD_TOOL, args: { recordType: 'matter', recordId: MATTER } }]);
  });

  it('a saved result with an EMPTY `fields` list is treated as no card: the card is read again, never drawn empty', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [ok({ ...savedCard(), fields: [], warnings: [], notices: [] })],
      [CARD_TOOL]: [ok(savedCard('Read back title'))],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByRole('heading', { name: 'Read back title' })).toBeInTheDocument();
    expect(screen.getByText('Saved description text.')).toBeInTheDocument();
    expect(h.of(CARD_TOOL)).toHaveLength(1);
  });

  it('shows the server warnings (a file was NOT saved) and notices (information) verbatim, and nothing of the old fixed file line', async () => {
    const warning = 'term-sheet.docx could not be saved to the matter documents.';
    const notice = 'The file is saved; it may take a few minutes to show up in search.';
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [ok({ ...savedCard(), warnings: [warning], notices: [notice] })],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(warning)).toBeInTheDocument();
    expect(screen.getByText(notice)).toBeInTheDocument();
    expect(screen.getByText('Saved.')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Acme Corp acquisition' })).toBeInTheDocument();
    expect(h.of(CARD_TOOL)).toHaveLength(0);
  });

  it('a notice alone is not a warning: only the server line is added, no file-not-saved text', async () => {
    const notice = 'Indexing of the file is delayed.';
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [ok({ ...savedCard(), warnings: [], notices: [notice] })],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(notice)).toBeInTheDocument();
    expect(screen.getAllByRole('status').map(el => el.textContent)).toEqual(['Saved.', notice]);
  });

  it('a file-only Save (fields: []) says the file was saved, never "Saved." or "The changes were saved"', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody({ files: ATTACHED, preFill: { stage: 'done' } }))],
      [SAVE_TOOL]: [ok({ ...savedCard(), warnings: [], notices: [] })],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    fireEvent.click(screen.getByRole('radio', { name: 'Yes' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    expect(await screen.findByText('The file was saved.')).toBeInTheDocument();
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({ fields: [], saveFile: true });
    expect(screen.queryByText('Saved.')).toBeNull();
    expect(screen.queryByText(/The changes were saved/)).toBeNull();
  });

  it('a Save of ticked fields still says "Saved."', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.queryByText('The file was saved.')).toBeNull();
  });

  it('record.changed shows "The record changed; ask again.", writes nothing here and keeps Save disabled', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.changed', 'whatever the tool says')],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText('The record changed; ask again.')).toBeInTheDocument();
    expect(screen.queryByText('whatever the tool says')).toBeNull();
    expect(isDisabled(saveButton())).toBe(true);
    expect(saveButton()).toHaveAccessibleDescription(STALE_HINT);
    expect(screen.queryByText('Saved.')).toBeNull();
    // Even a new tick does not bring Save back; Cancel is still there.
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    expect(isDisabled(saveButton())).toBe(true);
    pressSave();
    await new Promise(resolve => setTimeout(resolve, 20));
    expect(h.of(SAVE_TOOL)).toHaveLength(1);
    expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(false);
  });

  it('any other refusal shows its message, does not switch to summary and gets a new key on the next press', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.field_not_editable', 'Assigned To cannot be changed here.'), ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText('Assigned To cannot be changed here.')).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Acme Corp acquisition' })).toBeNull();
    expect(screen.getByRole('checkbox', { name: 'Title' })).toBeInTheDocument();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));

    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(2));
    const [first, second] = h.of(SAVE_TOOL);
    expect(second.args.idempotencyKey).not.toBe(first.args.idempotencyKey);
  });

  it('when the host gives no answer the next press re-sends the same key; a changed selection gets a new one', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(twoLookups())],
      [SAVE_TOOL]: [new Error('bridge down'), new Error('bridge down'), ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('radio', { name: 'Dana Reyes' }));
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));

    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.saveUnknown)).toBeInTheDocument();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(2));
    const [first, second] = h.of(SAVE_TOOL);
    expect(second.args).toEqual(first.args); // an unchanged retry, key included

    await screen.findByText(CONFIRM_MESSAGES.saveUnknown);
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Description' })); // a different action now
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(3));
    expect(h.of(SAVE_TOOL)[2].args.idempotencyKey).not.toBe(first.args.idempotencyKey);
  });
});

describe('what the model is told (#4850)', () => {
  const twoChanges = proposalBody({
    changes: [
      change('title', 'Title', 'Acme acquisition', 'Acme Corp acquisition'),
      change('description', 'Description', null, 'New text'),
    ],
  });

  it('after Save: the record, the saved changes by label (never an unticked one), and that nothing is waiting', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(twoChanges)],
      [SAVE_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    expect(h.told).toEqual([]);
    fireEvent.click(screen.getByRole('checkbox', { name: 'Description' }));
    pressSave();
    await screen.findByText('Saved.');
    expect(h.told).toHaveLength(1);
    expect(h.told[0]).toMatch(/are saved in Spaarke: Title\. Nothing on that card is waiting/);
    // Search lags behind a save: without this the model searched, saw the old value and doubted a confirmed save.
    expect(h.told[0]).toMatch(/confirmed this, so it needs no check\. Spaarke search can show the old values/);
    expect(h.told[0]).toContain(`matter ${MATTER}`);
    expect(h.told[0]).not.toContain('Description');
  });

  it.each([
    ['no answer', new Error('bridge down'), /not known whether/],
    ['the server cannot tell', failed('record.save_outcome_unknown'), /not known whether/],
    ['a refusal', failed('record.invalid_value', 'Too long.'), /refused it and that Save changed nothing/],
    ['a changed record', failed('record.changed'), /refused it and that Save changed nothing/],
    ['an earlier Save went through', failed('mcp.idempotency_key_reused'), /already saved earlier/],
    ['the proposal is gone', failed('record.draft_not_found'), /no longer exists/],
  ])('a Save that ends in "%s" is never told as saved', async (_name, answer, expected) => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [answer as Answer] });
    mount(h.connection);
    await ready();
    pressSave();
    await waitFor(() => expect(h.told).toHaveLength(1));
    expect(h.told[0]).toMatch(expected);
    expect(h.told[0]).not.toContain('are saved in Spaarke');
    expect(h.told[0]).not.toContain('needs no check');
  });

  it.each([
    ['Yes', [], /are saved in Spaarke: Title\. The attached files are saved to its documents\./],
    ['Yes', ['term-sheet.docx was not saved.'], /documents, except as follows\. term-sheet\.docx was not saved\./],
    ['No', [], /were not saved to its documents: the user chose not to\./],
  ])(
    'after Save with a file, answered %s (warnings %j): says what happened to the file',
    async (answer, warnings, expected) => {
      const h = host({
        [DRAFT_TOOL]: [ok(proposalBody({ files: ATTACHED, preFill: { stage: 'done' } }))],
        [SAVE_TOOL]: [ok({ ...savedCard(), warnings })],
      });
      mount(h.connection);
      await ready();
      fireEvent.click(screen.getByRole('radio', { name: new RegExp(`^${answer}`) }));
      pressSave();
      await waitFor(() => expect(h.told).toHaveLength(1));
      expect(h.told[0]).toMatch(expected);
    }
  );

  it('a refusal after an unanswered Save stays "not known", for the model and for a Cancel that is not confirmed', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [
        new Error('bridge down'),
        failed('mcp.idempotency_unavailable'),
        failed('record.draft_store_unavailable'),
      ],
    });
    mount(h.connection);
    await ready();
    pressSave();
    await waitFor(() => expect(h.told).toHaveLength(1));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.told).toHaveLength(2));
    expect(h.told[1]).toMatch(/not known whether/);
    await waitFor(() => expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
    expect(h.told[2]).toContain(CONFIRM_MESSAGES.cancelMaybeSaved);
  });

  it('after Cancel: the same line the card shows', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok({ discarded: true })] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    await screen.findByText(CONFIRM_MESSAGES.cancelled);
    expect(h.told).toEqual([
      `The user pressed Cancel on the Spaarke card for matter ${MATTER}. ${CONFIRM_MESSAGES.cancelled}`,
    ]);
  });

  it('a host without the capability still saves', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok(savedCard())] });
    mount({ ...h.connection, updateModelContext: undefined });
    await ready();
    pressSave();
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
  });
});

describe('Cancel (FR-11c) and Open in Spaarke', () => {
  it('Cancel calls the discard path once and shows a cancelled state', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok({ discarded: true })] });
    mount(h.connection);
    await ready();
    const cancel = screen.getByRole('button', { name: CANCEL_LABEL });
    fireEvent.click(cancel);
    fireEvent.click(cancel);
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelled)).toBeInTheDocument();
    expect(h.of(SAVE_TOOL)).toEqual([
      { name: SAVE_TOOL, args: { draftId: DRAFT, action: 'discard', idempotencyKey: expect.any(String) } },
    ]);
    expect(screen.queryByRole('button', { name: SAVE_LABEL })).toBeNull();
    expect(screen.queryByRole('checkbox')).toBeNull();
  });

  it('says so when the discard could not be confirmed, and treats an already-gone proposal as cancelled', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [failed('record.draft_store_unavailable')] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelUnconfirmed)).toBeInTheDocument();
    // One bar only: an unconfirmed discard never also says "Cancelled. Nothing was saved."
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelled)).toBeNull();
    expect(screen.getAllByRole('status')).toHaveLength(1);
    cleanup();

    const gone = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [failed('record.draft_not_found')] });
    mount(gone.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelled)).toBeInTheDocument();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelUnconfirmed)).toBeNull();
  });

  it('Open in Spaarke reads the record card for its link and asks the host to open it', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [CARD_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(h.openLink).toHaveBeenCalledWith(LINK));
    expect(h.of(CARD_TOOL)).toEqual([{ name: CARD_TOOL, args: { recordType: 'matter', recordId: MATTER } }]);
  });

  it('says so when the host did not open the link', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [CARD_TOOL]: [ok(savedCard())] });
    h.openLink.mockResolvedValue(false);
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: OPEN_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.linkNotOpened)).toBeInTheDocument();
  });
});

describe('a proposal that cannot be shown', () => {
  it.each([
    ['an isError from the draft read', failed('record.draft_not_found'), CONFIRM_MESSAGES.notFound],
    ['a store fault', failed('record.draft_store_unavailable'), CONFIRM_MESSAGES.unavailable],
    [
      'a proposal too large to show (the server words)',
      failed(
        'record.proposal_too_large',
        'This change is too large to show on the record card. Stage it again with shorter values or fewer files.'
      ),
      'This change is too large to show on the record card. Stage it again with shorter values or fewer files.',
    ],
    [
      'a proposal too large to show with no words',
      { isError: true, structuredContent: { reasonCode: 'record.proposal_too_large' } },
      CONFIRM_MESSAGES.tooLarge,
    ],
    ['no caller', failed('DATAVERSE_USER_CONTEXT_REQUIRED'), CONFIRM_MESSAGES.signIn],
    [
      'a create draft (no changes, no record)',
      ok({ draftId: DRAFT, recordType: 'matter', hints: { title: 'x' }, files: [] }),
      CONFIRM_MESSAGES.malformed,
    ],
    ['a body that is not a proposal', ok({ hello: 'world' }), CONFIRM_MESSAGES.malformed],
    ['a result with no body', {}, CONFIRM_MESSAGES.malformed],
    ['a record id that is not a GUID', ok(proposalBody({ recordId: 'not-a-guid' })), CONFIRM_MESSAGES.malformed],
    ['an unknown record type', ok(proposalBody({ recordType: 'invoice' })), CONFIRM_MESSAGES.malformed],
  ])('%s is one error line, not a blank card', async (_name, answer, line) => {
    const h = host({ [DRAFT_TOOL]: [answer] });
    mount(h.connection);
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(line);
    expect(screen.queryByRole('button', { name: SAVE_LABEL })).toBeNull();
    expect(h.of(SAVE_TOOL)).toHaveLength(0);
  });

  it('a host that gives no answer is the one host line', async () => {
    mount(host({ [DRAFT_TOOL]: [new Error('down')] }).connection);
    expect(await screen.findByRole('alert')).toHaveTextContent(CONFIRM_MESSAGES.host);
  });

  it('junk entries in the changes list are dropped and the one usable entry still renders', async () => {
    const h = host({
      [DRAFT_TOOL]: [
        ok(proposalBody({ changes: [null, 5, { field: '' }, { field: 'title', label: 7, newValue: {} }] })),
      ],
    });
    mount(h.connection);
    await screen.findByRole('button', { name: SAVE_LABEL });
    // The one usable entry (a title with no readable values) still renders; the junk entries are dropped.
    expect(rows()).toHaveLength(1);
  });

  it('a proposal with no changes and no file says so', async () => {
    mount(host({ [DRAFT_TOOL]: [ok(proposalBody({ changes: [] }))] }).connection);
    expect(await screen.findByText('There are no changes to review.')).toBeInTheDocument();
    expect(isDisabled(saveButton())).toBe(true);
  });
});

describe('theme, isolation and accessibility', () => {
  it('follows the host theme (light, then dark) without reading the proposal again', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())] });
    const view = mount(h.connection);
    await ready();
    expect(document.querySelector('[data-theme="light"]')).not.toBeNull();
    view.rerender(
      <McpHostContext.Provider value={{ ...h.connection, hostContext: { theme: 'dark' } }}>
        <App polling={POLL} />
      </McpHostContext.Provider>
    );
    await waitFor(() => expect(document.querySelector('[data-theme="dark"]')).not.toBeNull());
    expect(screen.getByRole('checkbox', { name: 'Title' })).toBeInTheDocument();
    expect(h.of(DRAFT_TOOL)).toHaveLength(1);
  });

  it('every control is a real keyboard-operable control and the disabled Save is focusable with its reason attached', async () => {
    const body = proposalBody({
      changes: [assignedTo],
      lookupChoices: [threeCandidates],
      files: ATTACHED,
      preFill: { stage: 'done' },
    });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    const save = saveButton();
    save.focus();
    expect(save).toHaveFocus();
    expect(save).toHaveAccessibleDescription(`${BLOCKER_TEXT.pick} ${BLOCKER_TEXT['file-question']}`);
    expect(screen.getByText(NOTHING_SAVED_HINT)).toBeInTheDocument();
    // Only native form controls and buttons: nothing is a clickable div.
    expect(document.querySelectorAll('[role="button"], [onclick]')).toHaveLength(0);
  });

  it('makes no network request, uses no XMLHttpRequest and never reads window.Xrm, across read, save, cancel and open', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [ok(savedCard())],
      [CARD_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(h.openLink).toHaveBeenCalled());
    pressSave();
    await screen.findByRole('heading', { name: 'Acme Corp acquisition' });
    cleanup();
    const again = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [ok({})] });
    mount(again.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    await screen.findByText(CONFIRM_MESSAGES.cancelled);

    expect(fetchSpy).not.toHaveBeenCalled();
    expect(globalThis.XMLHttpRequest).not.toHaveBeenCalled();
    expect(xrmReads).not.toHaveBeenCalled();
  });
});

describe('opening result and proposal parsing', () => {
  it('opens confirm mode from { draftId, mode: confirm }, with the id as a bare lowercase GUID', () => {
    expect(parseOpening({ draftId: DRAFT, mode: 'confirm' })).toEqual({ status: 'confirm', draftId: DRAFT });
    expect(parseOpening({ draftId: `{${DRAFT.toUpperCase()}}`, mode: 'confirm' })).toEqual({
      status: 'confirm',
      draftId: DRAFT,
    });
  });

  it.each([
    ['no draft id', { mode: 'confirm' }],
    ['a draft id that is not a GUID', { draftId: 'abc', mode: 'confirm' }],
  ])('does not open confirm mode with %s', (_n, body) => {
    expect(parseOpening(body)).toEqual({ status: 'malformed' });
  });

  it('shows one info line, and calls no tool, when the update tool staged nothing (every value already set)', () => {
    const h = host({}, { mode: 'unchanged', recordType: 'matter' });
    mount(h.connection);
    expect(screen.getByRole('status')).toHaveTextContent(CONFIRM_MESSAGES.unchanged);
    expect(h.calls).toEqual([]);
  });

  it('opens from the real update result, which also names the record type and id', () => {
    expect(parseOpening({ draftId: DRAFT, mode: 'confirm', recordType: 'matter', recordId: MATTER })).toEqual({
      status: 'confirm',
      draftId: DRAFT,
    });
  });

  it('a draft id without the confirm mode is not a record to show', () => {
    expect(parseOpening({ draftId: DRAFT })).toEqual({ status: 'malformed' });
  });

  it('merges typed and file proposals once per field (typed wins) and defaults the source by where the change came from', () => {
    const parsed = parseProposal(
      proposalBody({
        changes: [change('title', 'Title', 'a', 'b', { source: undefined }), change('title', 'Title', 'a', 'repeated')],
        fileProposals: [
          change('title', 'Title', 'a', 'from file'),
          change('description', 'Description', null, 'd', { source: undefined }),
        ],
      })
    );
    expect(parsed?.changes.map(c => [c.field, c.source, c.proposed])).toEqual([
      ['title', 'typed', 'b'],
      ['description', 'file', 'd'],
    ]);
  });

  it('keeps candidate ids as bare lowercase GUIDs and drops candidates whose id is not a GUID', () => {
    const parsed = parseProposal(
      proposalBody({
        changes: [assignedTo],
        lookupChoices: [
          {
            field: 'assignedTo',
            candidates: [
              { id: `{${DANA.toUpperCase()}}`, label: 'Dana' },
              { id: 'x', label: 'bad' },
            ],
          },
        ],
      })
    );
    expect(parsed?.changes[0].candidates).toEqual([{ id: DANA, label: 'Dana' }]);
  });

  it('builds no Save payload while a rule blocks it, and the payload signature ignores the key', () => {
    const parsed = parseProposal(proposalBody({ changes: [assignedTo], lookupChoices: [threeCandidates] }))!;
    expect(saveBlockers(parsed, EMPTY_SELECTION)).toEqual(['pick']);
    expect(buildSaveArguments(parsed, EMPTY_SELECTION, 'k')).toBeNull();
    const picked = { ...EMPTY_SELECTION, picks: { assignedTo: DANIEL.toUpperCase() } };
    const args = buildSaveArguments(parsed, picked, 'k1')!;
    expect(args.lookupPicks).toEqual({ assignedTo: DANIEL });
    expect(signatureOf(args)).toBe(signatureOf({ ...args, idempotencyKey: 'k2' }));
    expect(isTicked(parsed.changes[0], EMPTY_SELECTION)).toBe(true);
  });

  it('a pick that is not one of the candidates is no pick', () => {
    const parsed = parseProposal(proposalBody({ changes: [assignedTo], lookupChoices: [threeCandidates] }))!;
    const stranger = { ...EMPTY_SELECTION, picks: { assignedTo: 'bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb' } };
    expect(saveBlockers(parsed, stranger)).toEqual(['pick']);
  });
});

// ---- fix round 1 -------------------------------------------------------------------------------------------------------------------
describe('lookups proposed from a file (FR-11b, decisions.md "Task 044 - lookups proposed from a file")', () => {
  const fileLookup = (candidates: unknown, extra: Record<string, unknown> = {}) =>
    proposalBody({
      files: ATTACHED,
      preFill: { stage: 'done' },
      fileProposals: [
        change('assignedTo', 'Assigned To', 'Dana Reyes', 'Dan', {
          source: 'file',
          targetEntity: 'systemuser',
          ...(candidates === undefined ? {} : { candidates }),
          ...extra,
        }),
      ],
    });

  it('several candidates behave like a typed lookup: nothing selected, the pick gates Save', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(fileLookup(threeCandidates.candidates))],
      [SAVE_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    const group = screen.getByRole('radiogroup', { name: 'Choose Assigned To' });
    expect(
      within(group)
        .getAllByRole('radio')
        .some(r => (r as HTMLInputElement).checked)
    ).toBe(false);
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT.pick));
    expect(isDisabled(saveButton())).toBe(true);
    fireEvent.click(within(group).getByRole('radio', { name: 'Danielle Roux' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({
      fields: ['title', 'assignedTo'],
      lookupPicks: { assignedTo: DANIELLE },
    });
  });

  it('one resolved candidate is the value and its id is the pick; an empty list is "No match" and cannot be ticked', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(fileLookup([{ id: DANA, label: 'Dana Reyes' }]))],
      [SAVE_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({
      fields: ['title', 'assignedTo'],
      lookupPicks: { assignedTo: DANA },
    });
    cleanup();

    mount(host({ [DRAFT_TOOL]: [ok(fileLookup([]))] }).connection);
    await ready();
    expect(screen.getByRole('checkbox', { name: 'Assigned To' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: 'Assigned To' })).not.toBeChecked();
    expect(screen.getByText(NO_MATCH)).toBeInTheDocument();
  });

  it.each([
    ['a file lookup', undefined],
    ['a file lookup whose candidates are null', null],
  ])('%s with no candidate list is not saveable: unticked, disabled, one line says why', async (_name, candidates) => {
    mount(host({ [DRAFT_TOOL]: [ok(fileLookup(candidates))] }).connection);
    await ready();
    const box = screen.getByRole('checkbox', { name: 'Assigned To' });
    expect(box).not.toBeChecked();
    expect(box).toBeDisabled();
    expect(screen.getByText(UNRESOLVED_LINE)).toBeInTheDocument();
    expect(UNRESOLVED_LINE).toBe('Spaarke could not match this value; ask Copilot again.');
  });

  it('a typed lookup with a targetEntity and no candidates is not saveable either; other rows still save, without it', async () => {
    const body = proposalBody({
      changes: [
        change('title', 'Title', 'Acme', 'Acme Corp'),
        change('assignedTo', 'Assigned To', 'Dana', 'Dan', { targetEntity: 'systemuser' }),
      ],
    });
    const h = host({ [DRAFT_TOOL]: [ok(body)], [SAVE_TOOL]: [ok(savedCard())] });
    mount(h.connection);
    await ready();
    expect(screen.getByRole('checkbox', { name: 'Assigned To' })).toBeDisabled();
    expect(isDisabled(saveButton())).toBe(false);
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(1));
    expect(h.of(SAVE_TOOL)[0].args).toMatchObject({ fields: ['title'], lookupPicks: {} });
  });

  it('when nothing can be ticked and no file is attached the hint says no match was found', async () => {
    const body = proposalBody({
      changes: [change('assignedTo', 'Assigned To', 'Dana', 'Dan')],
      lookupChoices: [{ field: 'assignedTo', candidates: [] }],
    });
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    expect(isDisabled(saveButton())).toBe(true);
    expect(BLOCKER_TEXT.unmatched).toBe(
      'No match was found, so nothing can be saved. Cancel, then ask again with the full name.'
    );
    expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT.unmatched);
  });

  it('a plain "nothing ticked" keeps the ordinary hint', async () => {
    mount(host({ [DRAFT_TOOL]: [ok(proposalBody())] }).connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    await waitFor(() => expect(saveButton()).toHaveAccessibleDescription(BLOCKER_TEXT.nothing));
  });
});

describe('Cancel when a Save may be outstanding (F1)', () => {
  it('says the earlier Save may have gone through when Cancel finds the proposal gone after an unanswered Save', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [new Error('bridge down'), failed('record.draft_not_found')],
    });
    mount(h.connection);
    await ready();
    pressSave();
    await screen.findByText(CONFIRM_MESSAGES.saveUnknown);
    await waitFor(() => expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
    expect(CONFIRM_MESSAGES.cancelMaybeSaved).toBe(
      'Your earlier Save may have gone through; open the record to check.'
    );
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelled)).toBeNull();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelUnconfirmed)).toBeNull();
    expect(screen.getAllByRole('status')).toHaveLength(1);
  });

  it('an unconfirmed discard after an unanswered Save also warns about the Save, in one bar', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [new Error('bridge down'), failed('record.draft_store_unavailable')],
    });
    mount(h.connection);
    await ready();
    pressSave();
    await screen.findByText(CONFIRM_MESSAGES.saveUnknown);
    await waitFor(() => expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelled)).toBeNull();
    expect(screen.getAllByRole('status')).toHaveLength(1);
  });

  it('with no Save outstanding, a proposal that is already gone is still "Cancelled. Nothing was saved."', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [failed('record.draft_not_found')] });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelled)).toBeInTheDocument();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeNull();
  });

  it('a Save that was refused (not unknown) leaves no doubt: Cancel then says "Nothing was saved"', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.field_not_editable', 'No.'), failed('record.draft_not_found')],
    });
    mount(h.connection);
    await ready();
    pressSave();
    await screen.findByText('No.');
    await waitFor(() => expect(isDisabled(screen.getByRole('button', { name: CANCEL_LABEL }))).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelled)).toBeInTheDocument();
  });
});

describe('mcp.idempotency_in_progress (F1)', () => {
  it('is an unknown outcome, not a refusal: its own line, and the next press re-sends the same key', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [
        failed('mcp.idempotency_in_progress', 'A request with this key is still running.'),
        ok(savedCard()),
      ],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.saveInProgress)).toBeInTheDocument();
    expect(screen.queryByText('A request with this key is still running.')).toBeNull();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(2));
    const [first, second] = h.of(SAVE_TOOL);
    expect(second.args).toEqual(first.args);
    expect(await screen.findByRole('heading', { name: 'Acme Corp acquisition' })).toBeInTheDocument();
  });
});

describe('the server reason codes of spaarke_save_record_changes (043 contract)', () => {
  it.each(['record.save_outcome_unknown'])(
    '%s keeps the maybe-saved state: its own line, Save disabled, the key kept, no second call',
    async code => {
      const h = host({
        [DRAFT_TOOL]: [ok(proposalBody())],
        [SAVE_TOOL]: [failed(code, 'Server wording the card does not show.'), ok({ discarded: true })],
      });
      mount(h.connection);
      await ready();
      pressSave();
      expect(await screen.findByText(CONFIRM_MESSAGES.saveMaybeSaved)).toBeInTheDocument();
      expect(screen.queryByText('Server wording the card does not show.')).toBeNull();
      expect(isDisabled(saveButton())).toBe(true);
      expect(saveButton()).toHaveAccessibleDescription(CONFIRM_MESSAGES.saveMaybeSavedHint);
      pressSave();
      await new Promise(resolve => setTimeout(resolve, 30));
      expect(h.of(SAVE_TOOL)).toHaveLength(1);
      expect(screen.queryByText('Saved.')).toBeNull();

      // The attempt is still held, so Cancel cannot claim that nothing was saved.
      fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
      expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
      expect(screen.queryByText(CONFIRM_MESSAGES.cancelled)).toBeNull();
    }
  );

  it('mcp.idempotency_key_reused is "already saved with other choices": its own line, Save locked, Open offered, no second call', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [
        failed('mcp.idempotency_key_reused', 'Server wording the card does not show.'),
        failed('record.already_saved'),
      ],
      [CARD_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.saveAlreadySaved)).toBeInTheDocument();
    expect(CONFIRM_MESSAGES.saveAlreadySaved).toBe(
      'These changes were already saved with other choices. Open the record to check.'
    );
    expect(screen.queryByText('Server wording the card does not show.')).toBeNull();
    expect(screen.queryByText(CONFIRM_MESSAGES.saveMaybeSaved)).toBeNull();
    expect(isDisabled(saveButton())).toBe(true);
    expect(screen.getByRole('checkbox', { name: 'Title' })).toBeDisabled();
    pressSave();
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(h.of(SAVE_TOOL)).toHaveLength(1);

    // Open is offered and works; Cancel then reports the server's own "already saved", never "Nothing was saved".
    fireEvent.click(screen.getByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(h.openLink).toHaveBeenCalledWith(LINK));
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelAlreadySaved)).toBeInTheDocument();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelled)).toBeNull();
  });

  it('record.draft_not_found on Save locks Save with the not-found line, and sends no second Save', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [
        failed('record.draft_not_found', 'Server wording the card does not show.'),
        failed('record.draft_not_found'),
      ],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.notFound)).toBeInTheDocument();
    expect(screen.queryByText('Server wording the card does not show.')).toBeNull();
    expect(isDisabled(saveButton())).toBe(true);
    expect(saveButton()).toHaveAccessibleDescription(CONFIRM_MESSAGES.saveGoneHint);
    pressSave();
    await new Promise(resolve => setTimeout(resolve, 30));
    expect(h.of(SAVE_TOOL)).toHaveLength(1);

    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelled)).toBeInTheDocument();
  });

  it('record.draft_not_found on the retry of an unanswered Save still lets Cancel say the earlier Save may have gone through', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [new Error('bridge down'), failed('record.draft_not_found'), failed('record.draft_not_found')],
    });
    mount(h.connection);
    await ready();
    pressSave();
    await screen.findByText(CONFIRM_MESSAGES.saveUnknown);
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.notFound)).toBeInTheDocument();
    expect(isDisabled(saveButton())).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
  });

  it('record.proposal_too_large on Save shows the server words and leaves Save usable (nothing was written)', async () => {
    const words =
      'This change is too large to show on the record card. Stage it again with shorter values or fewer files.';
    const h = host({ [DRAFT_TOOL]: [ok(proposalBody())], [SAVE_TOOL]: [failed('record.proposal_too_large', words)] });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(words)).toBeInTheDocument();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
  });

  it('record.unavailable on Save (a ticked change that could not be checked) shows the server words and leaves Save usable', async () => {
    const words =
      'Spaarke could not check one of the ticked changes just now, so nothing was saved. Try again shortly.';
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.unavailable', words), ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(words)).toBeInTheDocument();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(2));
  });

  it('record.file_not_saved (a file-only Save that saved no file) shows its words, keeps the proposal and leaves Save usable with a new key', async () => {
    const words = 'The file could not be saved to the matter documents. Nothing was changed.';
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody({ files: ATTACHED, preFill: { stage: 'done' } }))],
      [SAVE_TOOL]: [failed('record.file_not_saved', words), ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    fireEvent.click(screen.getByRole('radio', { name: 'Yes' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    expect(await screen.findByText(words)).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: 'Title' })).toBeInTheDocument();
    expect(screen.queryByText('Saved.')).toBeNull();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
    pressSave();
    await waitFor(() => expect(h.of(SAVE_TOOL)).toHaveLength(2));
    expect(h.of(SAVE_TOOL)[1].args.idempotencyKey).not.toBe(h.of(SAVE_TOOL)[0].args.idempotencyKey);
  });

  it('record.file_not_saved with no message still shows one plain line', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [{ isError: true, structuredContent: { reasonCode: 'record.file_not_saved' } }],
    });
    mount(h.connection);
    await ready();
    pressSave();
    expect(await screen.findByText(CONFIRM_MESSAGES.fileNotSaved)).toBeInTheDocument();
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
  });

  it('Cancel: record.already_saved says the change was saved (never "Nothing was saved") and offers Open in Spaarke', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.already_saved', 'Server wording.')],
      [CARD_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelAlreadySaved)).toBeInTheDocument();
    expect(screen.queryByText(/Nothing was saved/)).toBeNull();
    expect(screen.queryByText(CONFIRM_MESSAGES.cancelUnconfirmed)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: OPEN_LABEL }));
    await waitFor(() => expect(h.openLink).toHaveBeenCalledWith(LINK));
  });

  it('Cancel: record.save_outcome_unknown says the earlier Save may have gone through (never "Nothing was saved"), even with no Save pressed here', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(proposalBody())],
      [SAVE_TOOL]: [failed('record.save_outcome_unknown', 'Server wording.')],
      [CARD_TOOL]: [ok(savedCard())],
    });
    mount(h.connection);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: CANCEL_LABEL }));
    expect(await screen.findByText(CONFIRM_MESSAGES.cancelMaybeSaved)).toBeInTheDocument();
    expect(screen.queryByText(/Nothing was saved/)).toBeNull();
    expect(screen.getAllByRole('status')).toHaveLength(1);
    expect(screen.getByRole('button', { name: OPEN_LABEL })).toBeInTheDocument();
  });
});

describe('a refused opening of the card (F1)', () => {
  it.each([
    'record.field_not_editable',
    'record.files_too_large',
    'record.files_unreadable',
    'mcp.rate_limited',
    'inquiry.not_ready',
  ])('%s is the tool-neutral line, not a "show the record again" line', reasonCode => {
    expect(parseOpening({ reasonCode, message: 'x', status: 400 })).toEqual({
      status: 'failed',
      kind: 'error',
      message: MESSAGES.notOpened,
    });
    const h = host({}, { reasonCode, message: 'x', status: 400 });
    mount(h.connection);
    expect(screen.getByRole('alert')).toHaveTextContent("Spaarke could not open this card; Copilot's reply says why.");
    expect(screen.getByRole('alert')).not.toHaveTextContent(/show the record/i);
    expect(h.calls).toHaveLength(0);
  });

  it('summary codes keep their summary-mode text', () => {
    expect(parseOpening({ reasonCode: 'record.not_found' })).toMatchObject({ message: MESSAGES.notFound });
    expect(parseOpening({ reasonCode: 'record.something_new' })).toMatchObject({ message: MESSAGES.generic });
    expect(parseOpening({ reasonCode: 'widget.timeout' })).toMatchObject({ message: MESSAGES.host });
  });
});

describe('the card header (F4)', () => {
  it('shows the record number and title like the summary card when the proposal carries them', async () => {
    const body = proposalBody();
    (body.proposal as Record<string, unknown>).recordNumber = '2026-0142';
    (body.proposal as Record<string, unknown>).recordTitle = 'Acme acquisition';
    mount(host({ [DRAFT_TOOL]: [ok(body)] }).connection);
    await ready();
    expect(screen.getByText('2026-0142')).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Acme acquisition' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: /Proposed changes to this/ })).toBeNull();
  });

  it('falls back to the generic wording when the proposal carries neither', async () => {
    mount(host({ [DRAFT_TOOL]: [ok(proposalBody())] }).connection);
    await ready();
    expect(screen.getByRole('heading', { name: 'Proposed changes to this matter' })).toBeInTheDocument();
  });
});

describe('the file job bounds and lifecycle (F2, K4)', () => {
  const running = () => proposalBody({ files: ATTACHED, preFill: { stage: 'reading' } });

  it('goes on after a read the host never answers, and shows what the file proposed (#4961)', async () => {
    const h = host({
      [DRAFT_TOOL]: [ok(running()), 'never', ok(proposalBody({ files: ATTACHED, preFill: { stage: 'done' } }))],
    });
    mount(h.connection, { polling: { ...POLL, readTimeoutMs: 40 } });
    await waitFor(() => expect(h.of(DRAFT_TOOL)).toHaveLength(3));
    await waitFor(() => expect(screen.queryByText('Reading your file…')).toBeNull());
    expect(screen.queryByText(END_MESSAGES.timed_out)).toBeNull();
  });

  it('unmounting in the middle of the poll makes no further reads', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running())] });
    const view = mount(h.connection, { polling: { intervalMs: 10, maxAttempts: 50, maxWaitMs: 5_000 } });
    await waitFor(() => expect(h.of(DRAFT_TOOL).length).toBeGreaterThanOrEqual(2));
    view.unmount();
    const reads = h.of(DRAFT_TOOL).length;
    await new Promise(resolve => setTimeout(resolve, 100));
    expect(h.of(DRAFT_TOOL)).toHaveLength(reads);
  });

  it('a small wall-clock bound ends the wait with the timed-out line even when many attempts remain', async () => {
    const h = host({ [DRAFT_TOOL]: [ok(running())] });
    mount(h.connection, { polling: { intervalMs: 10, maxAttempts: 10_000, maxWaitMs: 60 } });
    await screen.findByText(END_MESSAGES.timed_out);
    const reads = h.of(DRAFT_TOOL).length;
    expect(reads).toBeLessThan(50);
    await new Promise(resolve => setTimeout(resolve, 80));
    expect(h.of(DRAFT_TOOL)).toHaveLength(reads);
    fireEvent.click(screen.getByRole('radio', { name: 'No' }));
    await waitFor(() => expect(isDisabled(saveButton())).toBe(false));
  });

  it('a new draft id opens a fresh card: the earlier ticks and answers are not carried over', async () => {
    const OTHER = '1c3e5a70-2b4d-4f6a-8c9e-0d1f2a3b4c5d';
    const first = host({ [DRAFT_TOOL]: [ok(proposalBody({ files: ATTACHED, preFill: { stage: 'done' } }))] });
    const view = mount(first.connection);
    await ready();
    fireEvent.click(screen.getByRole('checkbox', { name: 'Title' }));
    fireEvent.click(screen.getByRole('radio', { name: 'Yes' }));
    expect(screen.getByRole('checkbox', { name: 'Title' })).not.toBeChecked();

    const second = host(
      { [DRAFT_TOOL]: [ok(proposalBody({ draftId: OTHER, files: ATTACHED, preFill: { stage: 'done' } }))] },
      { draftId: OTHER, mode: 'confirm' }
    );
    view.rerender(
      <McpHostContext.Provider value={second.connection}>
        <App polling={POLL} />
      </McpHostContext.Provider>
    );
    await waitFor(() => expect(second.of(DRAFT_TOOL)).toHaveLength(1));
    await ready();
    expect(screen.getByRole('checkbox', { name: 'Title' })).toBeChecked();
    expect(screen.getByRole('radio', { name: 'Yes' })).not.toBeChecked();
  });
});
