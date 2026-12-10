/**
 * templatePicker.test.tsx — Wave E (owner UAT 2026-07-30): compose template picker.
 *
 * The compose toolbar exposes a template button ONLY when the host supplies BOTH
 * `onListEmailTemplates` + `onRenderEmailTemplate`. Opening the menu lists templates; picking
 * one renders it via the host callback — passing the PRIMARY regarding (`associations[0]`) so
 * `{!entity.field}` codes merge server-side — and fills subject + body. When applying would
 * overwrite existing content, an "Apply template?" confirm gates the replace.
 */
import * as React from 'react';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import { renderWithProviders } from '../../../__mocks__/pcfMocks';
import { EmailComposer } from '../EmailComposer';
import type { ICommunicationAssociation } from '../../../services/communicationApi';
import type {
  IEmailComposerProps,
  IEmailComposerHandle,
  IEmailTemplateSummary,
  IEmailTemplateRenderResult,
} from '../EmailComposer.types';

const noopFetch = jest.fn();

const TEMPLATES: IEmailTemplateSummary[] = [
  { id: 't-1', name: 'Welcome Letter' },
  { id: 't-2', name: 'Status Update' },
];

const RENDERED: IEmailTemplateRenderResult = {
  subject: 'Welcome, Acme',
  body: '<p>Dear Acme,</p>',
  isHtml: true,
};

function renderComposer(overrides: Partial<IEmailComposerProps>) {
  const ref = React.createRef<IEmailComposerHandle>();
  const utils = renderWithProviders(
    <EmailComposer
      ref={ref}
      mode="compose"
      mount="page"
      authenticatedFetch={noopFetch as unknown as IEmailComposerProps['authenticatedFetch']}
      {...overrides}
    />
  );
  return { ref, ...utils };
}

describe('EmailComposer — compose template picker (Wave E)', () => {
  const primary: ICommunicationAssociation = {
    entityType: 'sprk_matter',
    entityId: 'm-1',
    entityName: 'Acme Matter',
  };

  it('is hidden unless BOTH list + render callbacks are supplied', () => {
    renderComposer({ onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES) });
    expect(screen.queryByRole('button', { name: /apply template/i })).not.toBeInTheDocument();
  });

  it('lists templates on open and applies the picked one — passing the primary regarding', async () => {
    const onListEmailTemplates = jest.fn().mockResolvedValue(TEMPLATES);
    const onRenderEmailTemplate = jest.fn().mockResolvedValue(RENDERED);
    const { ref } = renderComposer({
      associations: [primary],
      onListEmailTemplates,
      onRenderEmailTemplate,
    });

    // Open the template menu → list loads.
    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    const item = await screen.findByRole('menuitem', { name: 'Welcome Letter' });
    expect(onListEmailTemplates).toHaveBeenCalledTimes(1);

    // Pick it — empty body/subject → applies directly (no confirm).
    fireEvent.click(item);

    await waitFor(() => {
      expect(onRenderEmailTemplate).toHaveBeenCalledWith({
        templateId: 't-1',
        regardingEntityType: 'sprk_matter',
        regardingRecordId: 'm-1',
      });
    });
    await waitFor(() => {
      expect(ref.current?.getState().subject).toBe('Welcome, Acme');
    });
    expect(ref.current?.getState().body).toContain('Dear Acme');
    expect(ref.current?.getState().bodyFormat).toBe('HTML');
  });

  it('omits the regarding when there is no association', async () => {
    const onRenderEmailTemplate = jest.fn().mockResolvedValue(RENDERED);
    renderComposer({
      associations: [],
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate,
    });

    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Status Update' }));

    await waitFor(() => {
      expect(onRenderEmailTemplate).toHaveBeenCalledWith({
        templateId: 't-2',
        regardingEntityType: undefined,
        regardingRecordId: undefined,
      });
    });
  });

  it('prompts a confirm before overwriting an existing subject; cancel keeps it', async () => {
    const onRenderEmailTemplate = jest.fn().mockResolvedValue(RENDERED);
    const { ref } = renderComposer({
      initialSubject: 'Draft in progress',
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate,
    });

    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Welcome Letter' }));

    // Existing subject → confirm gate, render NOT yet called.
    await screen.findByText('Apply template?');
    expect(onRenderEmailTemplate).not.toHaveBeenCalled();

    // `hidden: true` (FAILURE-MODES G-21): tabster can leave this confirm surface aria-hidden in jsdom.
    const confirm = await screen.findByRole('alertdialog', { hidden: true });
    fireEvent.click(within(confirm).getByRole('button', { name: 'Cancel', hidden: true }));
    await waitFor(() => {
      expect(screen.queryByText('Apply template?')).not.toBeInTheDocument();
    });
    expect(onRenderEmailTemplate).not.toHaveBeenCalled();
    expect(ref.current?.getState().subject).toBe('Draft in progress'); // unchanged
  });

  it('confirming the overwrite applies the template', async () => {
    const onRenderEmailTemplate = jest.fn().mockResolvedValue(RENDERED);
    const { ref } = renderComposer({
      initialSubject: 'Draft in progress',
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate,
    });

    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Welcome Letter' }));
    await screen.findByText('Apply template?');
    // `hidden: true` (FAILURE-MODES G-21): tabster can leave this confirm surface aria-hidden in jsdom, and an
    // aria-hidden root has no computed accessible name, so assert the name contract (`aria-labelledby`) directly.
    const confirm = await screen.findByRole('alertdialog', { hidden: true });
    const labelId = confirm.getAttribute('aria-labelledby');
    expect(labelId).toBeTruthy();
    const label = document.getElementById(labelId as string);
    expect(confirm).toContainElement(label as HTMLElement);
    expect(label).toHaveTextContent(/^Apply template\?$/);
    fireEvent.click(within(confirm).getByRole('button', { name: 'Apply', hidden: true }));

    await waitFor(() => {
      expect(onRenderEmailTemplate).toHaveBeenCalledTimes(1);
    });
    await waitFor(() => {
      expect(ref.current?.getState().subject).toBe('Welcome, Acme');
    });
  });
});

// Ontology task 189 (#3806, uac-r2 change 2 / NFR-03): the BFF list stops at 500 templates and says so with
// `truncated`; the picker must tell the user instead of cutting the list silently. A host's plain array still works.
describe('EmailComposer — template list truncation notice (task 189)', () => {
  const NOTICE = 'Only the first 500 templates are listed';
  const fiveHundred: IEmailTemplateSummary[] = Array.from({ length: 500 }, (_, i) => ({
    id: `t-${i}`,
    name: `Template ${String(i).padStart(3, '0')}`,
  }));

  async function openPicker(list: IEmailComposerProps['onListEmailTemplates']) {
    renderComposer({ onListEmailTemplates: list, onRenderEmailTemplate: jest.fn().mockResolvedValue(RENDERED) });
    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
  }

  it('truncated: true → every listed template, then the notice under them', async () => {
    await openPicker(jest.fn().mockResolvedValue({ templates: fiveHundred, truncated: true }));

    const notice = await screen.findByRole('menuitem', { name: NOTICE });
    expect(screen.getByRole('menuitem', { name: 'Template 000' })).toBeInTheDocument();
    expect(screen.getByRole('menuitem', { name: 'Template 499' })).toBeInTheDocument();
    const items = screen.getAllByRole('menuitem');
    expect(items).toHaveLength(501);
    expect(items[items.length - 1]).toBe(notice);
  });

  it('truncated: false → no notice', async () => {
    await openPicker(jest.fn().mockResolvedValue({ templates: TEMPLATES, truncated: false }));

    expect(await screen.findByRole('menuitem', { name: 'Welcome Letter' })).toBeInTheDocument();
    expect(screen.queryByText(/templates are listed/)).not.toBeInTheDocument();
  });

  it('a host returning a plain array (the Xrm hosts) lists it with no notice', async () => {
    await openPicker(jest.fn().mockResolvedValue(TEMPLATES));

    expect(await screen.findByRole('menuitem', { name: 'Status Update' })).toBeInTheDocument();
    expect(screen.queryByText(/templates are listed/)).not.toBeInTheDocument();
  });
});

// PR #3827 review (F1): a failed template RENDER used to set an error inside the already-closed menu, which the next open
// cleared, so the user saw nothing. It is now a dismissible bar outside the menu; a LIST failure stays in the menu.
describe('EmailComposer — a failed template apply is visible outside the menu', () => {
  const APPLY_ERROR = 'Could not apply the template.';

  async function pickWelcome() {
    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));
    fireEvent.click(await screen.findByRole('menuitem', { name: 'Welcome Letter' }));
  }

  it('a render rejection shows the bar (outside the menu, which has closed)', async () => {
    renderComposer({
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate: jest.fn().mockRejectedValue(new Error('Template render failed (500)')),
    });

    await pickWelcome();

    const bar = await screen.findByText(APPLY_ERROR);
    expect(bar.closest('[role="menu"]')).toBeNull();
  });

  it('Dismiss clears it', async () => {
    renderComposer({
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate: jest.fn().mockRejectedValue(new Error('boom')),
    });
    await pickWelcome();
    await screen.findByText(APPLY_ERROR);

    fireEvent.click(screen.getByRole('button', { name: 'Dismiss' }));

    expect(screen.queryByText(APPLY_ERROR)).not.toBeInTheDocument();
  });

  it('the next successful apply clears it', async () => {
    const onRenderEmailTemplate = jest.fn().mockRejectedValueOnce(new Error('boom')).mockResolvedValue(RENDERED);
    const { ref } = renderComposer({
      onListEmailTemplates: jest.fn().mockResolvedValue(TEMPLATES),
      onRenderEmailTemplate,
    });
    await pickWelcome();
    await screen.findByText(APPLY_ERROR);

    await pickWelcome();

    await waitFor(() => expect(ref.current?.getState().subject).toBe('Welcome, Acme'));
    expect(screen.queryByText(APPLY_ERROR)).not.toBeInTheDocument();
  });

  it('a LIST failure stays inside the menu and raises no bar', async () => {
    renderComposer({
      onListEmailTemplates: jest.fn().mockRejectedValue(new Error('Template list failed (503)')),
      onRenderEmailTemplate: jest.fn().mockResolvedValue(RENDERED),
    });

    fireEvent.click(screen.getByRole('button', { name: /apply template/i }));

    const item = await screen.findByRole('menuitem', { name: 'Could not load templates.' });
    expect(item.closest('[role="menu"]')).not.toBeNull();
    expect(screen.queryByText(APPLY_ERROR)).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Dismiss' })).not.toBeInTheDocument();
  });
});
