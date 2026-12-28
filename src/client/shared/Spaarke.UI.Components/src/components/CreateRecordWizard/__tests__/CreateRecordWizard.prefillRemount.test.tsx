/**
 * The AI pre-fill does not re-run over the user's edits when Enter Info remounts (#4272).
 *
 * Enter Info remounts on Back-then-Next. With uploaded files (the Console) the pre-fill used to run again on every
 * remount and replace what the user had typed. Pinned, through the real Create Matter and Create Project wizards:
 *   - same files, pre-fill already applied: no second request, the form is as the user left it (a cleared name too);
 *   - files changed: it runs again, fills the fields the user did not edit and leaves the edited ones (typed text, a
 *     picked or cleared lookup, a "Generate with AI" text), which get no "AI" tag;
 *   - a failed run runs again, without overwriting what was typed since;
 *   - after a remount the AI values the user did not change keep their "AI" mark (#4812);
 *   - seeded values are not user edits, and reopening the wizard starts a new session.
 * The host-staged mode is pinned in `CreateRecordWizard.hostStagedFiles.test.tsx`.
 *
 * Only the IDataService, the fetch and the AI draft are doubles (ADR-038): the wizards, their steps and `useAiPrefill`
 * are the real ones.
 *
 * Classification (ADR-038 §7): MAINTAIN — pins the "edits survive Back" contract of the pre-fill.
 */
import * as React from 'react';
import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import type { IDataService } from '../../../types/serviceInterfaces';
import { CreateMatterWizard } from '../../CreateMatterWizard/CreateMatterWizard';
import { CreateProjectWizard } from '../../CreateProjectWizard/CreateProjectWizard';
import { fetchAiDraftSummary, streamAiDraftDescription } from '../../CreateMatterWizard/matterService';
import { throwingAuthenticatedFetch } from '../../../__tests__/helpers/authenticatedFetchDouble';

jest.mock('../../CreateMatterWizard/matterService', () => {
  const actual = jest.requireActual('../../CreateMatterWizard/matterService');
  return {
    ...actual,
    fetchAiDraftSummary: jest.fn(async () => ({ summary: 'Drafted text' })),
    streamAiDraftDescription: jest.fn(async () => ({ summary: 'Drafted text' })),
  };
});

const BFF = 'https://bff.example.test';

const ok = (body: unknown) => ({ ok: true, status: 200, json: async () => body }) as unknown as Response;
const unavailable = { ok: false, status: 503, json: async () => ({}) } as unknown as Response;

/** Two rows per reference table, so a user can pick a value other than the one the AI names. */
const ROWS: Record<string, Array<Record<string, string>>> = {
  sprk_mattertype_ref: [
    { sprk_mattertype_refid: 'a1', sprk_mattertypename: 'Litigation' },
    { sprk_mattertype_refid: 'a2', sprk_mattertypename: 'Regulatory' },
  ],
  sprk_practicearea_ref: [
    { sprk_practicearea_refid: 'b1', sprk_practiceareaname: 'Employment' },
    { sprk_practicearea_refid: 'b2', sprk_practiceareaname: 'Tax' },
  ],
  // Two rows here too: the matcher trusts a search that returns a single row, whatever its name.
  sprk_projecttype_ref: [
    { sprk_projecttype_refid: 'c1', sprk_name: 'Advisory' },
    { sprk_projecttype_refid: 'c2', sprk_name: 'Audit' },
  ],
};

const dataService = {
  createRecord: jest.fn(),
  retrieveRecord: jest.fn(async () => ({})),
  retrieveMultipleRecords: jest.fn(async (entity: string) => ({ entities: ROWS[entity] ?? [] })),
  updateRecord: jest.fn(),
  deleteRecord: jest.fn(),
} as unknown as IDataService;

/** The host's fetch: each pre-fill takes the next answer; `count()` is how many were sent. */
function prefillFetch(...answers: Response[]) {
  let sent = 0;
  const fetch = throwingAuthenticatedFetch(async () => answers[sent++]);
  return { fetch, count: () => sent };
}

const textbox = (name: string) => screen.getByRole('textbox', { name });
/** The value a lookup shows as picked; null when nothing is picked. */
const picked = (label: string) =>
  screen.queryByRole('button', { name: `Clear ${label}` })?.parentElement?.textContent ?? null;
const aiTags = () => screen.queryAllByRole('img', { name: 'AI pre-filled' });
const next = () => userEvent.click(screen.getByRole('button', { name: 'Next' }));
const back = () => userEvent.click(screen.getByRole('button', { name: 'Back' }));

async function addFile(): Promise<void> {
  const input = document.querySelector('input[type="file"]') as HTMLInputElement;
  await userEvent.upload(input, new File(['%PDF-1.4'], 'Brief.pdf', { type: 'application/pdf' }));
  expect(await screen.findByText('Brief.pdf')).toBeInTheDocument();
}

/** Swaps the file for another one of the same name and size: a different file all the same. */
async function replaceFile(): Promise<void> {
  await userEvent.click(screen.getByRole('button', { name: 'Remove Brief.pdf' }));
  await addFile();
}

async function replaceText(name: string, value: string): Promise<void> {
  await userEvent.clear(textbox(name));
  await userEvent.type(textbox(name), value);
}

const matterWizard = (fetch: jest.Mock, extra: Record<string, unknown> = {}) => (
  <CreateMatterWizard
    open
    onClose={jest.fn()}
    dataService={dataService}
    authenticatedFetch={fetch as never}
    bffBaseUrl={BFF}
    hideNextSteps
    {...extra}
  />
);

const projectWizard = (fetch: jest.Mock, extra: Record<string, unknown> = {}) => (
  <CreateProjectWizard
    open
    onClose={jest.fn()}
    dataService={dataService}
    authenticatedFetch={fetch as never}
    bffBaseUrl={BFF}
    hideNextSteps
    {...extra}
  />
);

const MATTER_ANSWER = {
  matterName: 'AI matter',
  summary: 'AI summary',
  matterTypeName: 'Litigation',
  practiceAreaName: 'Employment',
};
const PROJECT_ANSWER = { projectName: 'AI project', description: 'AI description', projectTypeName: 'Advisory' };

describe('Create wizards — the AI pre-fill keeps the user edits across Back then Next (#4272)', () => {
  beforeEach(() => {
    jest.spyOn(console, 'info').mockImplementation(() => undefined);
    jest.spyOn(console, 'warn').mockImplementation(() => undefined);
  });
  afterEach(() => jest.restoreAllMocks());

  it('matter, same files: the seed is overwritten once; after Back then Next there is no second request', async () => {
    const prefill = prefillFetch(ok(MATTER_ANSWER), ok(MATTER_ANSWER));
    renderWithProviders(
      matterWizard(prefill.fetch, { initialFormValues: { matterName: 'Seed name', summary: 'Seed summary' } })
    );

    await addFile();
    await next();
    await waitFor(() => expect(textbox('Matter Name')).toHaveValue('AI matter'));
    expect(textbox('Matter Description')).toHaveValue('AI summary');
    await userEvent.clear(textbox('Matter Name'));

    await back();
    await next();

    expect(textbox('Matter Name')).toHaveValue('');
    expect(textbox('Matter Description')).toHaveValue('AI summary');
    expect(picked('Matter Type')).toBe('Litigation');
    expect(picked('Practice Area')).toBe('Employment');
    expect(aiTags()).toHaveLength(3); // Matter Type, Practice Area, Description: the cleared name lost its mark
    expect(screen.getByText('AI Pre-filled')).toBeInTheDocument();
    expect(prefill.count()).toBe(1);
  });

  it('matter, files changed: it runs again and fills only the fields the user did not edit', async () => {
    const prefill = prefillFetch(
      ok(MATTER_ANSWER),
      ok({ ...MATTER_ANSWER, matterName: 'AI matter 2', summary: 'AI summary 2', matterTypeName: 'Regulatory' })
    );
    renderWithProviders(matterWizard(prefill.fetch));

    await addFile();
    await next();
    await waitFor(() => expect(textbox('Matter Name')).toHaveValue('AI matter'));
    await replaceText('Matter Name', 'My matter');
    await userEvent.click(screen.getByRole('button', { name: 'Clear Practice Area' }));
    await userEvent.type(textbox('Practice Area'), 'Ta');
    await userEvent.click(await screen.findByRole('option', { name: /Tax/ }));
    await userEvent.click(screen.getByRole('button', { name: 'Generate description with AI' }));
    await waitFor(() => expect(textbox('Matter Description')).toHaveValue('Drafted text'));

    await back();
    await replaceFile();
    await next();

    await waitFor(() => expect(picked('Matter Type')).toBe('Regulatory'));
    expect(textbox('Matter Name')).toHaveValue('My matter');
    expect(textbox('Matter Description')).toHaveValue('Drafted text');
    expect(picked('Practice Area')).toBe('Tax');
    expect(aiTags()).toHaveLength(1); // Matter Type only: a kept field is not tagged
    expect(prefill.count()).toBe(2);
  });

  it('matter, failed run: it runs again after Back then Next and keeps what was typed since', async () => {
    const prefill = prefillFetch(unavailable, ok(MATTER_ANSWER));
    renderWithProviders(matterWizard(prefill.fetch));

    await addFile();
    await next();
    await waitFor(() => expect(prefill.count()).toBe(1));
    await userEvent.type(await screen.findByRole('textbox', { name: 'Matter Name' }), 'Typed after the failure');

    await back();
    await next();

    await waitFor(() => expect(textbox('Matter Description')).toHaveValue('AI summary'));
    expect(textbox('Matter Name')).toHaveValue('Typed after the failure');
    expect(prefill.count()).toBe(2);
  });

  it('project, same files: no second request; an edited name and a cleared lookup stay as left', async () => {
    const prefill = prefillFetch(ok(PROJECT_ANSWER), ok(PROJECT_ANSWER));
    renderWithProviders(projectWizard(prefill.fetch));

    await addFile();
    await next();
    await waitFor(() => expect(textbox('Project Name')).toHaveValue('AI project'));
    expect(aiTags()).toHaveLength(3);

    await back();
    await next();
    expect(aiTags()).toHaveLength(3); // nothing edited yet: Project Type, Name and Description keep their marks

    await userEvent.clear(textbox('Project Name'));
    await userEvent.click(screen.getByRole('button', { name: 'Clear Project Type' }));

    await back();
    await next();

    expect(textbox('Project Name')).toHaveValue('');
    expect(textbox('Project Description')).toHaveValue('AI description');
    expect(picked('Project Type')).toBeNull();
    expect(aiTags()).toHaveLength(1); // Description only
    expect(prefill.count()).toBe(1);
  });

  it('project, files changed: it runs again and fills only the fields the user did not edit', async () => {
    const prefill = prefillFetch(
      ok(PROJECT_ANSWER),
      ok({ ...PROJECT_ANSWER, projectName: 'AI project 2', practiceAreaName: 'Tax' })
    );
    renderWithProviders(projectWizard(prefill.fetch));

    await addFile();
    await next();
    await waitFor(() => expect(textbox('Project Name')).toHaveValue('AI project'));
    await replaceText('Project Name', 'My project');
    await userEvent.click(screen.getByRole('button', { name: 'Clear Project Type' }));
    await userEvent.click(screen.getByRole('button', { name: 'Generate description with AI' }));
    await waitFor(() => expect(textbox('Project Description')).toHaveValue('Drafted text'));

    await back();
    await replaceFile();
    await next();

    await waitFor(() => expect(picked('Practice Area')).toBe('Tax'));
    expect(textbox('Project Name')).toHaveValue('My project');
    expect(textbox('Project Description')).toHaveValue('Drafted text');
    expect(picked('Project Type')).toBeNull();
    expect(aiTags()).toHaveLength(1); // Practice Area only
    expect(prefill.count()).toBe(2);
  });

  it.each([
    ['matter', matterWizard, MATTER_ANSWER, fetchAiDraftSummary, 'summary', 'Matter Description', 'AI summary'],
    [
      'project',
      projectWizard,
      PROJECT_ANSWER,
      streamAiDraftDescription,
      'description',
      'Project Description',
      'AI description',
    ],
  ])(
    '%s: a "Generate with AI" draft that finishes after Back does not count as a user edit',
    async (_kind, wizard, answer, draft, field, box, aiText) => {
      let finishDraft: (r: { summary: string }) => void = () => undefined;
      (draft as jest.Mock).mockImplementationOnce(() => new Promise(resolve => (finishDraft = resolve)));
      const prefill = prefillFetch(ok(answer), ok({ ...answer, [field]: `${aiText} 2` }));
      renderWithProviders(wizard(prefill.fetch));

      await addFile();
      await next();
      await waitFor(() => expect(textbox(box)).toHaveValue(aiText));
      await userEvent.click(screen.getByRole('button', { name: 'Generate description with AI' }));
      await back();
      await act(async () => finishDraft({ summary: 'Too late' }));
      await replaceFile();
      await next();

      await waitFor(() => expect(textbox(box)).toHaveValue(`${aiText} 2`));
    }
  );

  // The lookup used to keep the first row's id under the second answer's name: shown as picked, saved as the wrong row.
  it.each([
    ['matter', matterWizard, MATTER_ANSWER, 'matterTypeName', 'Matter Type', 'Litigation', 'Matter Name', 'AI matter'],
    [
      'project',
      projectWizard,
      PROJECT_ANSWER,
      'projectTypeName',
      'Project Type',
      'Advisory',
      'Project Name',
      'AI project',
    ],
  ])(
    '%s, files changed: a lookup value with no matching row clears the earlier pick',
    async (_kind, wizard, answer, field, label, firstPick, box, aiName) => {
      const nameField = box === 'Matter Name' ? 'matterName' : 'projectName';
      const prefill = prefillFetch(ok(answer), ok({ ...answer, [field]: 'Qqqq zzzz', [nameField]: `${aiName} 2` }));
      renderWithProviders(wizard(prefill.fetch));

      await addFile();
      await next();
      await waitFor(() => expect(picked(label)).toBe(firstPick));

      await back();
      await replaceFile();
      await next();

      await waitFor(() => expect(textbox(box)).toHaveValue(`${aiName} 2`));
      expect(picked(label)).toBeNull();

      const tags = aiTags().length;
      await back();
      await next();
      expect(aiTags()).toHaveLength(tags); // the empty lookup gets no mark
    }
  );

  it.each([
    ['matter, failed run', matterWizard, MATTER_ANSWER, unavailable, 'Matter Name', 4],
    ['matter, run without values', matterWizard, MATTER_ANSWER, ok({}), 'Matter Name', 4],
    ['project, failed run', projectWizard, PROJECT_ANSWER, unavailable, 'Project Name', 3],
    ['project, run without values', projectWizard, PROJECT_ANSWER, ok({}), 'Project Name', 3],
  ])(
    '%s after a file change: the earlier AI values keep their marks',
    async (_kind, wizard, answer, second, box, n) => {
      const prefill = prefillFetch(ok(answer), second);
      renderWithProviders(wizard(prefill.fetch));

      await addFile();
      await next();
      await waitFor(() => expect(aiTags()).toHaveLength(n));

      await back();
      await replaceFile();
      await next();
      await waitFor(() => expect(prefill.count()).toBe(2));

      expect(await screen.findByRole('textbox', { name: box })).toHaveValue(
        box === 'Matter Name' ? 'AI matter' : 'AI project'
      );
      expect(aiTags()).toHaveLength(n);
      expect(screen.getByText('AI Pre-filled')).toBeInTheDocument();
    }
  );

  it.each([
    ['matter', matterWizard, MATTER_ANSWER, 'Matter Name', 'AI matter'],
    ['project', projectWizard, PROJECT_ANSWER, 'Project Name', 'AI project'],
  ])('%s: reopening the wizard forgets the edits and pre-fills again', async (_kind, wizard, answer, box, aiName) => {
    const prefill = prefillFetch(ok(answer), ok(answer));
    const view = renderWithProviders(wizard(prefill.fetch));

    await addFile();
    await next();
    await waitFor(() => expect(textbox(box)).toHaveValue(aiName));
    await replaceText(box, 'Edited before closing');

    view.rerender(wizard(prefill.fetch, { open: false }));
    view.rerender(wizard(prefill.fetch));
    await addFile();
    await next();

    await waitFor(() => expect(textbox(box)).toHaveValue(aiName));
    expect(prefill.count()).toBe(2);
  });
});
