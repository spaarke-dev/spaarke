/**
 * RuleProvenancePanel (spaarke-rules-engine-r1 task 601, FR-27): what the panel shows for an engine Task and for a manual one, the
 * assurance label (never shown as verified), the "not available" answer, and that it is a side panel, not a modal.
 */
import '@testing-library/jest-dom';
import * as React from 'react';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { NOT_ENGINE_EXPLANATION, RuleProvenancePanel, UNKNOWN_ORIGIN_EXPLANATION } from '../RuleProvenancePanel';
import { NOT_AVAILABLE_MESSAGE, RULE_ASSURANCE_NOT_VERIFIED } from '../rulesReadService';
import type { RuleTaskProvenance, RulesReadCall } from '../rulesReadService';

const TASK = '10000000-0000-4000-8000-000000000001';
const HASH = `sha256:${'a'.repeat(64)}`;

const engineTask = (overrides: Partial<RuleTaskProvenance> = {}): RuleTaskProvenance => ({
  taskId: TASK,
  source: 'engine',
  stamp: {
    ruleKey: 'US-PAT-OA-RESPONSE',
    ruleVersion: 3,
    releaseId: 'rel-2026.12.1',
    contentHash: HASH,
    engineVersion: '1.4.0',
    calendarVersion: 'USPTO-2026.2',
    sourceActionId: '40000000-0000-4000-8000-000000000001',
    runId: 'run-77',
  },
  assuranceTier: 'migrated-draft',
  assuranceLabel: `${RULE_ASSURANCE_NOT_VERIFIED} (migrated-draft: assembled by the migration tool from legacy rules)`,
  effectiveFrom: '2020-01-01',
  effectiveTo: null,
  sources: [
    {
      authorityCode: '35USC133',
      edition: '2024',
      locator: 's. 133',
      quote: 'Upon failure to prosecute...',
      url: 'https://example.test/133',
    },
  ],
  explanation: 'When an Office Action is mailed, respond within 3 months.',
  ...overrides,
});

const serviceAnswering = (answer: RulesReadCall<RuleTaskProvenance>) => ({
  getTaskProvenance: jest.fn().mockResolvedValue(answer),
});

const renderPanel = (service: ReturnType<typeof serviceAnswering>, taskId: string | null = TASK, onClose = jest.fn()) =>
  render(
    <FluentProvider theme={webLightTheme}>
      <div data-testid="host">
        <p>Timeline content</p>
        <RuleProvenancePanel taskId={taskId} service={service} onClose={onClose} taskName="Respond to Office Action" />
      </div>
    </FluentProvider>
  );

describe('RuleProvenancePanel', () => {
  it('shows every stamp field, the hash, the explanation, the sources and the draft label for an engine Task', async () => {
    const service = serviceAnswering({ ok: true, value: engineTask() });
    renderPanel(service);

    const stamp = await screen.findByTestId('rule-provenance-stamp');
    expect(service.getTaskProvenance).toHaveBeenCalledWith(TASK);
    for (const text of ['US-PAT-OA-RESPONSE', '3', 'rel-2026.12.1', HASH, '1.4.0', 'USPTO-2026.2', 'run-77']) {
      expect(stamp).toHaveTextContent(text);
    }
    for (const term of ['Rule key', 'Version', 'Release', 'Content hash']) expect(stamp).toHaveTextContent(term);
    expect(screen.getByTestId('rule-provenance-explanation')).toHaveTextContent('respond within 3 months');
    expect(screen.getByTestId('rule-provenance-sources')).toHaveTextContent('35USC133, 2024, s. 133');
    expect(screen.getByRole('link', { name: /35USC133/ })).toHaveAttribute('href', 'https://example.test/133');
    const label = screen.getByTestId('rule-provenance-assurance');
    expect(label.textContent!.startsWith(RULE_ASSURANCE_NOT_VERIFIED)).toBe(true);
    expect(screen.queryByText(/^verified$/i)).not.toBeInTheDocument();
  });

  it('omits the hash row when the stamp has none', async () => {
    renderPanel(
      serviceAnswering({ ok: true, value: engineTask({ stamp: { ...engineTask().stamp!, contentHash: null } }) })
    );
    const stamp = await screen.findByTestId('rule-provenance-stamp');
    expect(stamp).not.toHaveTextContent('Content hash');
  });

  it('never shows a label that is not the draft label: a missing or other label reads RULE_ASSURANCE_NOT_VERIFIED', async () => {
    for (const assuranceLabel of [null, 'counsel-verified']) {
      const { unmount } = renderPanel(serviceAnswering({ ok: true, value: engineTask({ assuranceLabel }) }));
      expect(await screen.findByTestId('rule-provenance-assurance')).toHaveTextContent(RULE_ASSURANCE_NOT_VERIFIED);
      expect(screen.queryByText('counsel-verified')).not.toBeInTheDocument();
      unmount();
    }
  });

  it('says "manual" and shows no rule stamp for a manual Task', async () => {
    renderPanel(serviceAnswering({ ok: true, value: { taskId: TASK, source: 'manual', sources: [] } }));
    expect(await screen.findByTestId('rule-provenance-origin')).toHaveTextContent('manual');
    expect(screen.getByText(NOT_ENGINE_EXPLANATION)).toBeInTheDocument();
    expect(screen.queryByTestId('rule-provenance-stamp')).not.toBeInTheDocument();
    expect(screen.queryByTestId('rule-provenance-assurance')).not.toBeInTheDocument();
  });

  it('an unknown origin (an engine row without a stamp) is never said to be "not created by a rule"', async () => {
    renderPanel(serviceAnswering({ ok: true, value: { taskId: TASK, source: 'unknown', sources: [] } }));
    expect(await screen.findByText(UNKNOWN_ORIGIN_EXPLANATION)).toBeInTheDocument();
    expect(screen.queryByText(NOT_ENGINE_EXPLANATION)).not.toBeInTheDocument();
    expect(screen.queryByTestId('rule-provenance-stamp')).not.toBeInTheDocument();
  });

  it('a Task the caller may not read is the plain "not available" sentence', async () => {
    renderPanel(serviceAnswering({ ok: false, status: 404, errorCode: null, message: NOT_AVAILABLE_MESSAGE }));
    expect(await screen.findByText(NOT_AVAILABLE_MESSAGE)).toBeInTheDocument();
    expect(screen.queryByTestId('rule-provenance-stamp')).not.toBeInTheDocument();
  });

  it('is a side panel, not a modal: inline beside the content, no dialog, no aria-modal, the content stays usable', async () => {
    renderPanel(serviceAnswering({ ok: true, value: engineTask() }));
    const panel = await screen.findByTestId('rule-provenance-panel');
    expect(screen.getByTestId('host')).toContainElement(panel);
    expect(document.querySelector('[aria-modal="true"]')).toBeNull();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Where this Task came from' })).toBe(panel);
    expect(screen.getByText('Timeline content')).toBeVisible();
  });

  it('reads nothing while closed and calls onClose from the close button', async () => {
    const service = serviceAnswering({ ok: true, value: engineTask() });
    const { unmount } = renderPanel(service, null);
    expect(service.getTaskProvenance).not.toHaveBeenCalled();
    unmount();

    const onClose = jest.fn();
    renderPanel(service, TASK, onClose);
    await waitFor(() => expect(service.getTaskProvenance).toHaveBeenCalledTimes(1));
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });
});
