/**
 * Widget-level tests for the record-create MCP App (spaarkeai-mcp-bff-api-r3 task 029; spec FR-04 a–h, FR-05, FR-06, FR-16, NFR-09).
 *
 * The widget's own `App` under a plain host connection (no ext-apps SDK), mounting the REAL `CreateMatterWizard` /
 * `CreateProjectWizard` from `@spaarke/ui-components` over the REAL widget transport, fetch shim and adapters; only the host's
 * `callTool` (the postMessage bridge) and `openLink` are doubles (ADR-038). The draft arrives as `{ draftId }`, the
 * `structuredContent` of `spaarke_create_record`. Covered (POML acceptance criteria 2–9 and 12):
 *  - matter and project drafts open the right wizard seeded from the hints, the staged files listed as added (read-only), no Next Steps;
 *  - successive draft reads walk "Reading your file → Finding details → Filling the form → Done", the pre-fill values reach the form,
 *    and polling stops at done;
 *  - failed / nothing_found / not_configured: one line, polling stops, the form stays editable; no files: no polling;
 *  - Create calls spaarke_commit_record_create once with the draft id and the form values; number, title, link and warnings shown;
 *    a commit isError shows the error and no success; a Secure Project create is refused before any call;
 *  - Cancel calls the discard once and shows a cancelled state; an isError discard is a warning, not "cancelled";
 *  - zero real fetch / XMLHttpRequest and no window.Xrm access in every test.
 */
import * as React from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { App } from '../App';
import { END_MESSAGES, STEP_LABELS } from '../progress/PrefillProgress';
import { RECHECK, SECURE_REFUSED } from '../adapters/recordCreateFetch';
import { MESSAGES } from '../App';
import { McpHostContext, type McpHostConnection } from '../../../shared/mcp/mcpHostContext';
import { _resetNavPropCacheForTests } from '@spaarke/ui-components/services/PolymorphicResolverService';
import {
  CONSOLE_LINK,
  DRAFT_ID,
  MATTER_TYPE_ID,
  PRACTICE_AREA_ID,
  PROJECT_TYPE_ID,
  RECORD_ID,
  TWO_FILES,
  draftBody,
  installResponseStandIn,
  lookupBody,
  ok,
  toolError,
  type ToolAnswer,
} from './fixtures';

installResponseStandIn();

type Call = { name: string; args: Record<string, unknown> };

interface HostScript {
  /** Answers of spaarke_get_record_draft, in order; the first is the widget's own read. `'gate'` waits for `release`. */
  drafts: Array<ToolAnswer | 'gate'>;
  lookup?: (args: Record<string, unknown>) => ToolAnswer;
  /** `'reject'`: the host does not answer (the bridge rejects). `'gate'`: waits for `releaseCommit`. */
  commit?: (args: Record<string, unknown>) => ToolAnswer | 'reject' | 'gate';
}

const LOOKUP_ROWS: Record<string, Array<{ id: string; name: string }>> = {
  'Matter Type': [{ id: MATTER_TYPE_ID, name: 'Litigation' }],
  'Project Type': [{ id: PROJECT_TYPE_ID, name: 'Internal' }],
  'Practice Area': [{ id: PRACTICE_AREA_ID, name: 'Corporate' }],
};

const defaultLookup = (args: Record<string, unknown>) =>
  ok(lookupBody(String(args.field), LOOKUP_ROWS[String(args.field)] ?? []));

function scriptedHost(script: HostScript) {
  const calls: Call[] = [];
  const told: string[] = [];
  const gates: Array<(answer: ToolAnswer) => void> = [];
  const commitGates: Array<(answer: ToolAnswer) => void> = [];
  let draftIndex = 0;
  const callTool = jest.fn(async (name: string, args: Record<string, unknown>): Promise<ToolAnswer> => {
    calls.push({ name, args });
    if (name === 'spaarke_get_record_draft') {
      const next = script.drafts[Math.min(draftIndex, script.drafts.length - 1)];
      draftIndex += 1;
      if (next === 'gate') return new Promise<ToolAnswer>(resolve => gates.push(resolve));
      return next;
    }
    if (name === 'spaarke_search_record_lookup') return (script.lookup ?? defaultLookup)(args);
    if (name === 'spaarke_commit_record_create') {
      const answer = script.commit
        ? script.commit(args)
        : ok(args.action === 'discard' ? { draftId: DRAFT_ID, discarded: true } : {});
      if (answer === 'reject') throw new Error('bridge closed');
      if (answer === 'gate') return new Promise<ToolAnswer>(resolve => commitGates.push(resolve));
      return answer;
    }
    return toolError('mcp.unknown_tool', 'unknown tool');
  });
  const openLink = jest.fn(() => Promise.resolve(true));
  const connection: McpHostConnection = {
    isConnected: true,
    error: null,
    hostContext: { theme: 'light' },
    toolResult: { draftId: DRAFT_ID },
    callTool,
    openLink,
    requestDisplayMode: () => Promise.resolve(null),
    updateModelContext: async text => {
      told.push(text);
    },
  };
  const release = async (answer: ToolAnswer) => {
    await waitFor(() => expect(gates.length).toBeGreaterThan(0));
    await act(async () => {
      gates.shift()!(answer);
    });
  };
  const releaseCommit = async (answer: ToolAnswer) => {
    await waitFor(() => expect(commitGates.length).toBeGreaterThan(0));
    await act(async () => {
      commitGates.shift()!(answer);
    });
  };
  const count = (name: string) => calls.filter(c => c.name === name).length;
  return { calls, told, callTool, openLink, connection, release, releaseCommit, count };
}

const POLL = { intervalMs: 5, maxAttempts: 20, maxWaitMs: 10_000 };

function renderApp(host: ReturnType<typeof scriptedHost>) {
  return render(
    <McpHostContext.Provider value={host.connection}>
      <App pollOptions={POLL} />
    </McpHostContext.Provider>
  );
}

const stage = (s: string, fields?: Record<string, string>) => ({
  stage: s,
  reasonCode: null,
  ...(fields ? { fields } : {}),
});
const draftWith = (overrides: Record<string, unknown>) => ok(draftBody(overrides));
const sleep = (ms: number) => act(() => new Promise<void>(resolve => setTimeout(resolve, ms)));

/** A lookup field holds a row: its name is shown with a Clear button (LookupField). */
function expectLookup(label: string, name: string) {
  expect(screen.getByRole('button', { name: `Clear ${label}` })).toBeInTheDocument();
  expect(screen.getByText(name)).toBeInTheDocument();
}

const nextButton = () => screen.getByRole('button', { name: 'Next' });
const finishButton = () => screen.getByRole('button', { name: 'Finish' });
const cancelButton = () => screen.getByRole('button', { name: 'Cancel' });
const currentStepLabel = () =>
  screen
    .getByRole('status', { name: 'Filling the form from your files' })
    .querySelector('[aria-current="step"]')
    ?.textContent?.replace('→', '')
    .trim();

// ── Isolation: no real fetch, no XMLHttpRequest, no Xrm, in any test ─────────────────────────────────────────────────────────
let fetchSpy: jest.Mock;
let xhrOpen: jest.SpyInstance;
let xrmReads = 0;
const originalFetch = (globalThis as { fetch?: unknown }).fetch;

beforeEach(() => {
  _resetNavPropCacheForTests();
  fetchSpy = jest.fn(() => Promise.reject(new Error('real fetch called')));
  (globalThis as unknown as { fetch: unknown }).fetch = fetchSpy;
  xhrOpen = jest.spyOn(XMLHttpRequest.prototype, 'open');
  xrmReads = 0;
  Object.defineProperty(window, 'Xrm', {
    configurable: true,
    get: () => {
      xrmReads += 1;
      return undefined;
    },
  });
});

afterEach(() => {
  cleanup();
  expect(fetchSpy).not.toHaveBeenCalled();
  expect(xhrOpen).not.toHaveBeenCalled();
  expect(xrmReads).toBe(0);
  xhrOpen.mockRestore();
  delete (window as unknown as { Xrm?: unknown }).Xrm;
  (globalThis as unknown as { fetch: unknown }).fetch = originalFetch;
});

describe('opening the wizard', () => {
  it('opens CreateMatterWizard seeded from the hints, with both staged files listed as added, read-only, and no Next Steps', async () => {
    const host = scriptedHost({
      drafts: [
        draftWith({
          hints: {
            title: 'Acme dispute',
            description: 'Breach of supply contract.',
            type: 'Litigation',
            practiceArea: 'Corporate',
          },
          files: TWO_FILES,
          preFill: stage('nothing_found'),
        }),
      ],
    });
    renderApp(host);

    await screen.findByText('Engagement letter.pdf');
    expect(screen.getByText('Scope of work.docx')).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Uploaded files (2)' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Remove / })).toBeNull();
    expect(screen.queryByText('Next Steps')).toBeNull();
    // The type and practice area hints were resolved through the lookup tool (FR-05) before the wizard opened.
    expect(host.calls.filter(c => c.name === 'spaarke_search_record_lookup').map(c => c.args)).toEqual(
      expect.arrayContaining([
        { recordType: 'matter', field: 'Matter Type', query: 'Litigation' },
        { recordType: 'matter', field: 'Practice Area', query: 'Corporate' },
      ])
    );

    fireEvent.click(nextButton());
    expect(await screen.findByRole('textbox', { name: 'Matter Name' })).toHaveValue('Acme dispute');
    expect(screen.getByRole('textbox', { name: 'Matter Description' })).toHaveValue('Breach of supply contract.');
    expectLookup('Matter Type', 'Litigation');
    expectLookup('Practice Area', 'Corporate');
    // Enter Info is the last step: Finish, not Next (no Next Steps step).
    expect(finishButton()).toBeInTheDocument();
  });

  it('opens CreateProjectWizard the same way for a project draft', async () => {
    const host = scriptedHost({
      drafts: [
        draftWith({
          recordType: 'project',
          hints: { title: 'Data room clean-up', description: 'Tidy the folders.', type: 'Internal' },
          files: TWO_FILES,
          preFill: stage('nothing_found'),
        }),
      ],
    });
    renderApp(host);

    await screen.findByText('Engagement letter.pdf');
    expect(screen.getByRole('list', { name: 'Uploaded files (2)' })).toBeInTheDocument();
    expect(screen.queryByText('Next Steps')).toBeNull();
    fireEvent.click(nextButton());
    expect(await screen.findByRole('textbox', { name: 'Project Name' })).toHaveValue('Data room clean-up');
    expect(screen.getByRole('textbox', { name: 'Project Description' })).toHaveValue('Tidy the folders.');
    expectLookup('Project Type', 'Internal');
  });
});

describe('pre-fill progress', () => {
  it('walks the four labels from successive draft reads, fills the form at done and stops polling', async () => {
    const host = scriptedHost({
      drafts: [
        draftWith({ hints: { title: 'Hint title' }, files: TWO_FILES, preFill: stage('queued') }),
        'gate',
        'gate',
        'gate',
      ],
    });
    renderApp(host);

    await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[0])); // queued
    await host.release(draftWith({ files: TWO_FILES, preFill: stage('reading') }));
    expect(currentStepLabel()).toBe(STEP_LABELS[0]);
    await host.release(draftWith({ files: TWO_FILES, preFill: stage('extracting') }));
    await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[1]));
    await host.release(
      draftWith({
        files: TWO_FILES,
        preFill: stage('done', {
          title: 'AI matter name',
          description: 'AI summary',
          type: 'Litigation',
          practiceArea: 'Corporate',
        }),
      })
    );
    await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[2]));
    const polls = host.count('spaarke_get_record_draft');

    // Enter Info: the wizard asks for the pre-fill once; the values reach the form through its own merge (AI value wins over the hint).
    fireEvent.click(nextButton());
    await waitFor(() => expect(screen.getByRole('textbox', { name: 'Matter Name' })).toHaveValue('AI matter name'));
    expect(screen.getByRole('textbox', { name: 'Matter Description' })).toHaveValue('AI summary');
    await waitFor(() => expectLookup('Matter Type', 'Litigation'));
    expectLookup('Practice Area', 'Corporate');
    await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[3]));

    await sleep(40); // eight poll intervals
    expect(host.count('spaarke_get_record_draft')).toBe(polls);
    // The form stays editable.
    fireEvent.change(screen.getByRole('textbox', { name: 'Matter Name' }), { target: { value: 'User edit' } });
    expect(screen.getByRole('textbox', { name: 'Matter Name' })).toHaveValue('User edit');
  });

  it.each([['failed'], ['nothing_found'], ['not_configured']] as const)(
    'shows one line for %s, stops polling and leaves the form editable',
    async end => {
      const host = scriptedHost({
        drafts: [draftWith({ hints: { title: 'Hint title' }, files: TWO_FILES, preFill: stage('reading') }), 'gate'],
      });
      renderApp(host);
      await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[0]));
      await host.release(draftWith({ files: TWO_FILES, preFill: { stage: end, reasonCode: 'no_text' } }));

      expect(await screen.findByText(END_MESSAGES[end])).toBeInTheDocument();
      expect(screen.queryByRole('status', { name: 'Filling the form from your files' })).toBeNull();
      const polls = host.count('spaarke_get_record_draft');
      await sleep(40);
      expect(host.count('spaarke_get_record_draft')).toBe(polls);

      fireEvent.click(nextButton());
      const name = await screen.findByRole('textbox', { name: 'Matter Name' });
      expect(name).toHaveValue('Hint title');
      expect(name).not.toBeDisabled();
      fireEvent.change(name, { target: { value: 'Typed' } });
      expect(name).toHaveValue('Typed');
    }
  );

  it('does not poll a draft with no files and shows no progress', async () => {
    const host = scriptedHost({ drafts: [draftWith({ hints: { title: 'Text only' }, files: [], preFill: null })] });
    renderApp(host);
    await screen.findByText(/No files are added to this matter/);
    await sleep(40);
    expect(host.count('spaarke_get_record_draft')).toBe(1);
    expect(screen.queryByRole('status', { name: 'Filling the form from your files' })).toBeNull();
  });

  it('stops after the attempt bound when the draft never leaves queued', async () => {
    const host = scriptedHost({ drafts: [draftWith({ files: TWO_FILES, preFill: stage('queued') })] });
    renderApp(host);
    expect(await screen.findByText(END_MESSAGES.timed_out)).toBeInTheDocument();
    expect(host.count('spaarke_get_record_draft')).toBe(1 + POLL.maxAttempts);
  });
});

it('goes on polling after a draft read that never answers, and fills the form from the next one (#4961)', async () => {
  const done = stage('done', { title: 'AI matter name' });
  const host = scriptedHost({
    drafts: [
      draftWith({ files: TWO_FILES, preFill: stage('queued') }),
      'gate', // the host never answers this read
      draftWith({ files: TWO_FILES, preFill: done }),
    ],
  });
  render(
    <McpHostContext.Provider value={host.connection}>
      <App pollOptions={{ ...POLL, readTimeoutMs: 50 }} />
    </McpHostContext.Provider>
  );

  await waitFor(() => expect(currentStepLabel()).toBe(STEP_LABELS[2]));
  fireEvent.click(nextButton());
  await waitFor(() => expect(screen.getByRole('textbox', { name: 'Matter Name' })).toHaveValue('AI matter name'));
  expect(host.count('spaarke_get_record_draft')).toBe(3);
});

/** A matter draft whose hints make the form valid (name, and type and practice area resolved), so Finish is enabled. */
const validMatterDraft = () =>
  draftWith({
    hints: { title: 'Acme dispute', type: 'Litigation', practiceArea: 'Corporate' },
    files: TWO_FILES,
    preFill: stage('nothing_found'),
  });

async function toEnterInfo() {
  await screen.findByText('Engagement letter.pdf');
  fireEvent.click(nextButton());
  await screen.findByRole('textbox', { name: 'Matter Name' });
  await waitFor(() => expect(finishButton()).not.toBeDisabled());
}

it('ends the poll at the wall-clock bound when a draft read never answers', async () => {
  const host = scriptedHost({ drafts: [draftWith({ files: TWO_FILES, preFill: stage('queued') }), 'gate'] });
  render(
    <McpHostContext.Provider value={host.connection}>
      <App pollOptions={{ intervalMs: 5, maxAttempts: 20, maxWaitMs: 200, graceMs: 50 }} />
    </McpHostContext.Provider>
  );
  expect(await screen.findByText(END_MESSAGES.timed_out)).toBeInTheDocument();
  expect(host.count('spaarke_get_record_draft')).toBe(2); // the first read, then one poll that never answered
});

describe('Create', () => {
  it('calls spaarke_commit_record_create once with the draft id and the form values, and shows number, title, link and warnings', async () => {
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: () =>
        ok({
          id: RECORD_ID,
          number: 'MAT-0042',
          title: 'Acme dispute',
          consoleLink: CONSOLE_LINK,
          warnings: ['File 2 of 2 was not saved.'],
        }),
    });
    renderApp(host);
    await toEnterInfo();
    fireEvent.click(finishButton());

    await screen.findByText('MAT-0042 · Acme dispute');
    const commits = host.calls.filter(c => c.name === 'spaarke_commit_record_create');
    expect(commits).toHaveLength(1);
    expect(commits[0].args).toEqual({
      draftId: DRAFT_ID,
      action: 'commit',
      payload: {
        sprk_mattername: 'Acme dispute',
        // The binds use the discovered navigation property names (the widget answers discovery from its static list, F1-a).
        'sprk_MatterType@odata.bind': `/sprk_mattertype_refs(${MATTER_TYPE_ID})`,
        'sprk_PracticeArea@odata.bind': `/sprk_practicearea_refs(${PRACTICE_AREA_ID})`,
      },
    });
    // The model is told once, with the record and the warning (#4850).
    expect(host.told).toHaveLength(1);
    expect(host.told[0]).toMatch(/matter is created in Spaarke: MAT-0042 Acme dispute/);
    expect(host.told[0]).toContain(RECORD_ID);
    expect(host.told[0]).toContain('File 2 of 2 was not saved.');
    expect(host.told[0]).toMatch(/needs no check\. Spaarke search may not list the new record/);
    // The wizard's own success screen lists the returned warnings.
    expect(await screen.findByText('File 2 of 2 was not saved.')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Open in Spaarke' }));
    expect(host.openLink).toHaveBeenCalledWith(CONSOLE_LINK);

    // Closing the success screen keeps the summary (with the warnings) and never discards.
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Finish' })).toBeNull());
    expect(screen.getByText('MAT-0042 · Acme dispute')).toBeInTheDocument();
    expect(screen.getByText('File 2 of 2 was not saved.')).toBeInTheDocument();
    expect(host.calls.filter(c => c.name === 'spaarke_commit_record_create')).toHaveLength(1);
  });

  it('shows the error of a commit isError and reports no success', async () => {
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: () => toolError('record.draft_not_found', 'No draft with that id was found for the signed-in user.', 404),
    });
    renderApp(host);
    await toEnterInfo();
    fireEvent.click(finishButton());

    expect(await screen.findByText(/No draft with that id was found for the signed-in user\./)).toBeInTheDocument();
    expect(screen.queryByText(/created/)).toBeNull();
    expect(screen.queryByRole('button', { name: 'Open in Spaarke' })).toBeNull();
  });

  it('commits a PROJECT with its type and practice area binds (the project service skips a bind it cannot discover)', async () => {
    const host = scriptedHost({
      drafts: [
        draftWith({
          recordType: 'project',
          hints: { title: 'Data room clean-up', type: 'Internal', practiceArea: 'Corporate' },
          files: [],
          preFill: null,
        }),
      ],
      commit: () =>
        ok({ id: RECORD_ID, number: 'PRJ-0007', title: 'Data room clean-up', consoleLink: CONSOLE_LINK, warnings: [] }),
    });
    renderApp(host);
    await screen.findByText(/No files are added to this project/);
    fireEvent.click(nextButton());
    await screen.findByRole('textbox', { name: 'Project Name' });
    await waitFor(() => expect(finishButton()).not.toBeDisabled());
    fireEvent.click(finishButton());

    await screen.findByText('PRJ-0007 · Data room clean-up');
    const commits = host.calls.filter(c => c.name === 'spaarke_commit_record_create');
    expect(commits).toHaveLength(1);
    expect(commits[0].args).toEqual({
      draftId: DRAFT_ID,
      action: 'commit',
      payload: {
        sprk_projectname: 'Data room clean-up',
        'sprk_ProjectType_Ref@odata.bind': `/sprk_projecttype_refs(${PROJECT_TYPE_ID})`,
        'sprk_PracticeArea@odata.bind': `/sprk_practicearea_refs(${PRACTICE_AREA_ID})`,
      },
    });
  });

  it('a commit the host does not answer is asked again by the form: one Finish, no error shown, one create told', async () => {
    let attempt = 0;
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: () => {
        attempt += 1;
        return attempt === 1
          ? 'reject'
          : ok({ id: RECORD_ID, number: 'MAT-0042', title: 'Acme dispute', consoleLink: CONSOLE_LINK, warnings: [] });
      },
    });
    renderApp(host);
    await toEnterInfo();
    fireEvent.click(finishButton());

    await screen.findByText('MAT-0042 · Acme dispute', {}, { timeout: RECHECK.everyMs + 3_000 });
    const commits = host.calls.filter(c => c.name === 'spaarke_commit_record_create');
    expect(commits.map(c => c.args.action)).toEqual(['commit', 'commit']);
    expect(commits[1].args).toEqual(commits[0].args);
    expect(host.told).toHaveLength(1);
    expect(host.told[0]).toMatch(/is created in Spaarke/);
  }, 15_000);

  it('an outcome the server cannot tell is told as unknown, never as created or as not created (#4850)', async () => {
    const message = 'Spaarke could not confirm whether the matter was created.';
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: () => toolError('record.create_outcome_unknown', message, 500),
    });
    renderApp(host);
    await toEnterInfo();
    fireEvent.click(finishButton());

    expect(await screen.findByText(new RegExp(message))).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Open in Spaarke' })).toBeNull();
    expect(host.told).toHaveLength(1);
    expect(host.told[0]).toMatch(/did not confirm/);
    expect(host.told[0]).toMatch(/do not start another create .* an empty search proves nothing/);
    expect(host.told[0]).not.toContain('needs no check');
  });

  it('refuses a Secure Project create before any commit call', async () => {
    const host = scriptedHost({
      drafts: [
        draftWith({
          recordType: 'project',
          hints: { title: 'Secret', type: 'Internal', practiceArea: 'Corporate' },
          files: [],
          preFill: null,
        }),
      ],
    });
    renderApp(host);
    await screen.findByText(/No files are added to this project/);
    fireEvent.click(nextButton());
    await screen.findByRole('textbox', { name: 'Project Name' });
    fireEvent.click(screen.getByRole('switch'));
    await waitFor(() => expect(finishButton()).not.toBeDisabled());
    fireEvent.click(finishButton());

    expect(
      await screen.findByText(new RegExp(SECURE_REFUSED.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')))
    ).toBeInTheDocument();
    expect(host.count('spaarke_commit_record_create')).toBe(0);
  });
});

describe('Cancel', () => {
  it('calls the discard once and shows a cancelled state', async () => {
    const host = scriptedHost({ drafts: [validMatterDraft()] });
    renderApp(host);
    await screen.findByText('Engagement letter.pdf');
    fireEvent.click(cancelButton());

    expect(await screen.findByText('The create was cancelled. Nothing was created.')).toBeInTheDocument();
    expect(host.told).toEqual([
      'The user pressed Cancel on the form to create the matter "Acme dispute". The create was cancelled. Nothing was created.',
    ]);
    expect(host.calls.filter(c => c.name === 'spaarke_commit_record_create').map(c => c.args)).toEqual([
      { draftId: DRAFT_ID, action: 'discard' },
    ]);
    expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull();
  });

  it('shows an isError discard (unknown create outcome) as a warning, not as cancelled', async () => {
    const message = 'The draft was discarded, but Spaarke could not confirm whether the matter was created.';
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: () => toolError('record.create_outcome_unknown', message, 500),
    });
    renderApp(host);
    await screen.findByText('Engagement letter.pdf');
    fireEvent.click(cancelButton());

    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.queryByText('The create was cancelled. Nothing was created.')).toBeNull();
  });
});

describe('Cancel (more)', () => {
  it('shows the unknown-outcome line, not the transport text, when the discard gets no answer', async () => {
    const host = scriptedHost({ drafts: [validMatterDraft()], commit: () => 'reject' });
    renderApp(host);
    await screen.findByText('Engagement letter.pdf');
    fireEvent.click(cancelButton());

    expect(await screen.findByText(MESSAGES.cancelUnknown)).toBeInTheDocument();
    expect(screen.queryByText('The host did not answer.')).toBeNull();
    expect(screen.queryByText(MESSAGES.cancelled)).toBeNull();
  });

  it('sends no discard when Cancel is pressed while the commit is pending', async () => {
    const host = scriptedHost({
      drafts: [validMatterDraft()],
      commit: args => (args.action === 'commit' ? 'gate' : ok({ draftId: DRAFT_ID, discarded: true })),
    });
    renderApp(host);
    await toEnterInfo();
    fireEvent.click(finishButton());
    await waitFor(() => expect(host.count('spaarke_commit_record_create')).toBe(1));

    fireEvent.click(cancelButton());
    await sleep(20);
    expect(host.calls.filter(c => c.name === 'spaarke_commit_record_create').map(c => c.args.action)).toEqual([
      'commit',
    ]);

    await host.releaseCommit(
      ok({ id: RECORD_ID, number: 'MAT-0042', title: 'Acme dispute', consoleLink: CONSOLE_LINK, warnings: [] })
    );
    await screen.findByText('MAT-0042 · Acme dispute');
    expect(host.calls.filter(c => c.name === 'spaarke_commit_record_create').map(c => c.args.action)).toEqual([
      'commit',
    ]);
  });
});

describe('opening failures', () => {
  it('shows the draft read refusal as one line', async () => {
    const host = scriptedHost({ drafts: [toolError('record.draft_not_found', 'No draft with that id was found.')] });
    renderApp(host);
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByText('No draft with that id was found.')).toBeInTheDocument();
  });
});
