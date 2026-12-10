/**
 * EmailAssociationsAndTracking — unit tests (email-communication-solution-r5
 * task 035, FR-13/FR-14/FR-19). Covers the task's closed acceptance set:
 *
 *  - Interactive confirm persists ADDITIVELY (sibling regarding preserved).
 *  - Reply-chain auto-association displays as "Filed automatically" (display
 *    only — no client recompute).
 *  - Ambiguous/low-confidence matches render in a "Needs your decision" group
 *    distinct from "Suggested" (FR-19 uncertainty state).
 *  - Dismissing a FILED association removes ONLY that one — siblings intact
 *    (the additive model's inverse-of-add, never a bulk clear).
 *  - Tracking flags (monitor/high-priority/access) read + write.
 *  - Dark mode (ADR-021).
 *  - Negative: the view is built on the task-020 PRODUCTION `logic/connections`
 *    extraction, not the stale `CommunicationPage` `ConnectionsEditor` stub.
 */
import * as fs from 'fs';
import * as path from 'path';
import * as React from 'react';
import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import { FluentProvider, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { ChildRecordWriteError } from '@spaarke/ui-components';
import { EmailConnectionsReview } from '../EmailConnectionsReview';
import { EmailTrackingPanel } from '../EmailTrackingPanel';
import {
  _resetNavPropCacheForTests,
  type FiledAssociation,
  type IResolverWriteContext,
} from '../../../logic/connections';
import type { EmailConnectionsReviewProps, EmailTrackingPanelProps } from '../EmailAssociationsAndTracking.types';
import { DEFAULT_LINK_CATALOG } from '../EmailConnectionsReview.helpers';

/**
 * Matches a candidate card's "{REC#} : {name}" line as one string. Since task 153 the number is its own element (a link
 * to the record), so the line is split across elements; match the innermost element whose whole text is the line.
 */
function cardText(text: string) {
  return (_content: string, el: Element | null): boolean =>
    !!el && el.textContent === text && Array.from(el.children).every(c => c.textContent !== text);
}

function renderWithProvider(ui: React.ReactElement, theme = webLightTheme) {
  return render(<FluentProvider theme={theme}>{ui}</FluentProvider>);
}

/** Render, then wait until every candidate's display values are resolved (no card still loading). */
async function renderReady(ui: React.ReactElement, theme = webLightTheme) {
  const result = renderWithProvider(ui, theme);
  await waitFor(() => expect(screen.queryAllByTestId('candidate-display-loading')).toHaveLength(0));
  return result;
}

const MTR1 = 'dddddddd-0000-4000-8000-000000000001';
const MTR2 = 'dddddddd-0000-4000-8000-000000000002';
const MTR3 = 'dddddddd-0000-4000-8000-000000000003';
const MTR4 = 'dddddddd-0000-4000-8000-000000000004';
const ORG1 = 'dddddddd-0000-4000-8000-0000000000a1';

/**
 * The records the reader can read, as the host webApi returns them: candidate names are resolved through the reader's
 * own access (`cand()` registers each candidate here). A record not listed is not readable.
 */
const READABLE = new Map<string, { name: string; number?: string }>();

// jsdom has no `ResizeObserver` implementation; Fluent's `MessageBar` reflow
// hook needs one. Stubbed locally (not in the package-wide jest.setup.ts) to
// avoid touching shared test infra outside this task's scope.
beforeAll(() => {
  if (typeof (global as unknown as { ResizeObserver?: unknown }).ResizeObserver === 'undefined') {
    class ResizeObserverStub {
      observe(): void {}
      unobserve(): void {}
      disconnect(): void {}
    }
    (global as unknown as { ResizeObserver: unknown }).ResizeObserver = ResizeObserverStub;
  }
});

const HOST_ID = '22222222-2222-2222-2222-222222222222';

const NAV_PROPS_RESPONSE = {
  ok: true,
  json: async () => ({
    value: [
      {
        ReferencingAttribute: 'sprk_regardingmatter',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingMatter',
        ReferencedEntity: 'sprk_matter',
      },
      {
        ReferencingAttribute: 'sprk_regardingcontact',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingContact',
        ReferencedEntity: 'contact',
      },
      {
        ReferencingAttribute: 'sprk_regardingorganization',
        ReferencingEntityNavigationPropertyName: 'sprk_RegardingOrganization',
        ReferencedEntity: 'sprk_organization',
      },
    ],
  }),
};

function makeWriteContext(): IResolverWriteContext {
  return {
    webApi: {
      updateRecord: jest.fn().mockResolvedValue({}),
      retrieveMultipleRecords: jest.fn(async (entity: string, query: string) => {
        // Catalog: every table names its display column `test_name` and its number column `test_number`.
        if (entity === 'sprk_recordtype_ref') {
          return {
            entities: [{ sprk_recorddisplaynamefield: 'test_name', sprk_regardingrecordnumberfield: 'test_number' }],
          };
        }
        const queried = Array.from(query.matchAll(/eq ([0-9a-f-]{36})/g)).map(m => m[1]);
        return {
          entities: queried
            .filter(id => READABLE.has(id))
            .map(id => ({
              [`${entity}id`]: id,
              test_name: READABLE.get(id)!.name,
              test_number: READABLE.get(id)!.number,
            })),
        };
      }),
    } as unknown as IResolverWriteContext['webApi'],
    hostEntity: 'sprk_communication',
    hostRecordId: HOST_ID,
    // UAC-r2 task 147 r1: every regarding write (confirm, new record, undo) is a re-file through the BFF's communications
    // filing route; webApi.updateRecord carries only the override-reason column.
    refileThroughBff: jest.fn().mockResolvedValue(undefined),
    // Task 158 part 3c (owner ruling 2): the Confirm and Undo status changes go through the same BFF route, alone.
    associationStatusThroughBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 0 }),
  };
}

// `sprk_associationstatus` = Resolved (human-confirmed → green).
const STATUS_RESOLVED = 100000000;
const STATUS_PENDING = 100000001;

/** Build a single provenance candidate carrying a RecordNameMatch (→ number + reason). */
function cand(
  field: string,
  entity: string,
  id: string,
  name: string,
  confidence: number,
  opts: { written?: boolean; conflict?: boolean; number?: string } = {}
): Record<string, unknown> {
  READABLE.set(id, { name, number: opts.number || undefined });
  return {
    field,
    targetEntity: entity,
    targetId: id,
    targetName: name,
    reinforcedConfidence: confidence,
    deterministicConfidence: confidence,
    written: opts.written ?? false,
    conflict: opts.conflict ?? false,
    contributors: [
      {
        rung: 'RecordNameMatch',
        confidence,
        provenance: `record-name-match:${entity}:where=subject:matched=name:name="${name}":number="${opts.number ?? ''}":reason="name in subject"`,
      },
    ],
  };
}

function provenance(candidates: Record<string, unknown>[], autoFiled = false): string {
  return JSON.stringify({
    version: 1,
    direction: 'inbound',
    decision: {
      status: '',
      autoFiled,
      killSwitchEnabled: false,
      autoFileThreshold: 0.85,
      topDeterministicConfidence: 0,
      topConfidence: 0,
      aiInvolved: false,
      reason: '',
    },
    rungsFired: [],
    candidates,
    signals: [],
  });
}

function baseProps(overrides: Partial<EmailConnectionsReviewProps> = {}): EmailConnectionsReviewProps {
  return {
    communicationId: HOST_ID,
    associationStatus: STATUS_PENDING,
    // Built only when not overridden: `cand()` registers the readable record, so an unused default must not re-register.
    associationProvenanceJson:
      'associationProvenanceJson' in overrides
        ? undefined
        : provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.82, { number: 'MAT-1' }),
            cand('sprk_regardingorganization', 'sprk_organization', ORG1, 'Acme Corp', 0.75, { number: 'ORG-1' }),
          ]),
    filedAssociations: [] as FiledAssociation[],
    writeContext: makeWriteContext(),
    ...overrides,
  };
}

describe('EmailConnectionsReview (single-primary redesign 2026-07-29)', () => {
  const originalFetch = global.fetch;

  beforeEach(() => {
    _resetNavPropCacheForTests();
    global.fetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch;
  });

  afterAll(() => {
    global.fetch = originalFetch;
  });

  it('REQUIRES REVIEW: renders the ≥70% candidates as selectable cards; clicking one reveals Confirm beneath it', async () => {
    await renderReady(<EmailConnectionsReview {...baseProps()} />);

    // Both ≥70% candidates render as radio cards; nothing is pre-selected in the red state.
    expect(screen.getByRole('radio', { name: /Acme v Beta/ })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: /Acme Corp/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirm' })).not.toBeInTheDocument();

    // Clicking a card selects it → Confirm appears.
    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    expect(screen.getByRole('button', { name: 'Confirm' })).toBeInTheDocument();
  });

  it('confirming a candidate persists ADDITIVELY via applyRegardingSelection (no sibling lookup nulled)', async () => {
    const props = baseProps();
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
    const call = (props.writeContext.refileThroughBff as jest.Mock).mock.calls[0];
    expect(call[0]).toBe('sprk_communication');
    expect(call[1]).toBe(HOST_ID);
    const payload = call[2] as Record<string, unknown>;
    const nulledBinds = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
    expect(nulledBinds).toHaveLength(0);
  });

  // Provenance stores ids, not display values: an unresolved candidate's targetName is its id, and the write must not
  // store that id as the regarding name (the catalog read falls back to the name it is given when it reads nothing).
  it('must fire: confirming a candidate whose name the reader cannot read writes an empty regarding name, never the id', async () => {
    const props = baseProps({
      associationProvenanceJson: provenance([cand('sprk_regardingmatter', 'sprk_matter', MTR3, 'Unread Matter', 0.82)]),
    });
    READABLE.delete(MTR3);
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: 'Matter' }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
    const payload = (props.writeContext.refileThroughBff as jest.Mock).mock.calls[0][2] as Record<string, unknown>;
    expect(payload.sprk_regardingrecordname).toBe('');
    expect(JSON.stringify(payload)).not.toContain('Unread Matter');
    expect(payload.sprk_regardingrecordname).not.toBe(MTR3);
  });

  it('must not fire: confirming a candidate the reader can read writes its name', async () => {
    const props = baseProps();
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
    const payload = (props.writeContext.refileThroughBff as jest.Mock).mock.calls[0][2] as Record<string, unknown>;
    expect(payload.sprk_regardingrecordname).toBe('Acme v Beta');
  });

  it('UAC-r2 147 r1: with NO BFF re-file wired, a confirm is refused and nothing is written through webApi (fail closed)', async () => {
    const ctx = { ...makeWriteContext(), refileThroughBff: undefined };
    const props = baseProps({ writeContext: ctx });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await new Promise(resolve => setTimeout(resolve, 50));
    expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
  });

  it('FR-A4 (R-1): fires recordAffinity with the confirmed target after a successful confirm (fire-and-forget learning)', async () => {
    const recordAffinity = jest.fn();
    const props = baseProps({ writeContext: { ...makeWriteContext(), recordAffinity } });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(recordAffinity).toHaveBeenCalledWith('sprk_matter', MTR1));
  });

  it('FR-A4 (R-1): does NOT record affinity when the confirmation write fails (learning only follows a real confirm)', async () => {
    const recordAffinity = jest.fn();
    const ctx = makeWriteContext();
    (ctx.refileThroughBff as jest.Mock).mockRejectedValue(new Error('write failed'));
    const props = baseProps({ writeContext: { ...ctx, recordAffinity } });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    await waitFor(() => expect(ctx.refileThroughBff).toHaveBeenCalled());
    expect(recordAffinity).not.toHaveBeenCalled();
  });

  // Task 158 fix round 3 (item 4): the BFF's 409 refile_unfinished on the Confirm's FILING write is no refusal — the filing
  // was saved and some of the email's documents are still being filed. The Confirm goes on (the status is advanced), the
  // panel shows the warning and the host re-reads the row. A real refusal stays an error and confirms nothing.
  it('fix round 3 item 4: a Confirm whose filing the BFF saved with documents still being filed (409 refile_unfinished) is confirmed, with the warning', async () => {
    const recordAffinity = jest.fn();
    const ctx = makeWriteContext();
    (ctx.refileThroughBff as jest.Mock).mockRejectedValue(
      new ChildRecordWriteError('saved, documents not filed yet', 409, 'refile_unfinished')
    );
    const onAssociationsChanged = jest.fn();
    const props = baseProps({ writeContext: { ...ctx, recordAffinity }, onAssociationsChanged });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    const warning = await screen.findByTestId('association-still-filing-warning');
    expect(warning).toHaveTextContent('Confirmed. Some documents from this email are still being filed.');
    expect(ctx.associationStatusThroughBff).toHaveBeenCalledWith('sprk_communication', HOST_ID, STATUS_RESOLVED);
    expect(screen.queryByText(/saved, documents not filed yet/)).not.toBeInTheDocument();
    expect(recordAffinity).toHaveBeenCalledWith('sprk_matter', MTR1);
    expect(onAssociationsChanged).toHaveBeenCalled();
  });

  it('fix round 3 item 4: a real refusal of the Confirm filing (409 other than refile_unfinished) stays an error and confirms nothing', async () => {
    const ctx = makeWriteContext();
    (ctx.refileThroughBff as jest.Mock).mockRejectedValue(
      new ChildRecordWriteError('the owner is not settled', 409, 'record_owner.unsettled')
    );
    const props = baseProps({ writeContext: ctx });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

    expect(await screen.findByText('the owner is not settled')).toBeInTheDocument();
    expect(ctx.associationStatusThroughBff).not.toHaveBeenCalled();
    expect(screen.queryByTestId('association-still-filing-warning')).not.toBeInTheDocument();
  });

  // ── Task 064 (E1b): "New record" launcher → confirmable candidate ──────────
  it('E1b: "New record" launcher resolving a ref FILES it via the additive applyRegardingSelection path (no second write path)', async () => {
    const onLaunchCreateRecord = jest
      .fn()
      .mockResolvedValue({ id: 'mtr-new', entityType: 'sprk_matter', name: 'New Matter 42' });
    const props = baseProps({ onLaunchCreateRecord });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('create-new-record'));

    await waitFor(() => expect(onLaunchCreateRecord).toHaveBeenCalledTimes(1));
    // The created record flows through the SAME confirm → applyRegardingSelection write.
    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
    const call = (props.writeContext.refileThroughBff as jest.Mock).mock.calls[0];
    expect(call[0]).toBe('sprk_communication');
    expect(call[1]).toBe(HOST_ID);
    const payload = call[2] as Record<string, unknown>;
    // The matter regarding lookup is bound to the newly-created record (additive; no nulled siblings).
    const bind = Object.entries(payload).find(([k]) => k.endsWith('@odata.bind'));
    expect(bind?.[1]).toEqual(expect.stringContaining('mtr-new'));
    const nulled = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
    expect(nulled).toHaveLength(0);
  });

  it('E1b: "New record" launcher resolving null (wizard cancelled) writes NOTHING', async () => {
    const onLaunchCreateRecord = jest.fn().mockResolvedValue(null);
    const props = baseProps({ onLaunchCreateRecord });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('create-new-record'));

    await waitFor(() => expect(onLaunchCreateRecord).toHaveBeenCalledTimes(1));
    // No confirm write on a cancelled create.
    expect(props.writeContext.refileThroughBff).not.toHaveBeenCalled();
  });

  it('E1b: with NO launcher, the tile falls back to the fire-and-forget onCreateNewRecord (existing consumers unchanged)', async () => {
    const onCreateNewRecord = jest.fn();
    const props = baseProps({ onCreateNewRecord });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('create-new-record'));

    expect(onCreateNewRecord).toHaveBeenCalledTimes(1);
    expect(props.writeContext.refileThroughBff).not.toHaveBeenCalled();
  });

  it('NEEDS CONFIRMATION: an auto-matched (autoFiled) top candidate is pre-selected with a Confirm', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          associationProvenanceJson: provenance(
            [cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1' })],
            true // autoFiled → needs-confirmation (yellow), pre-selected green card
          ),
        })}
      />
    );

    expect(screen.getByRole('radio', { name: /Acme v Beta/ })).toBeInTheDocument();
    // Pre-selected (no user click needed) → Confirm is already shown.
    expect(screen.getByRole('button', { name: 'Confirm' })).toBeInTheDocument();
  });

  it('CONFIRMED: shows ONLY the "Link another record" tile — no candidate cards or blank slots (the chip lives in the section header) (owner UAT 2026-07-31)', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          associationStatus: STATUS_RESOLVED,
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, {
              number: 'MAT-1',
              written: true,
            }),
          ]),
          filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
        })}
      />
    );

    // Confirmed → the primary is the section-header chip (rendered by the parent), so
    // the cards row shows NO candidate card, no Confirm, and no "No confident match".
    expect(screen.queryByRole('radio', { name: /Acme v Beta/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirm' })).not.toBeInTheDocument();
    expect(screen.queryByText(/No confident match/i)).not.toBeInTheDocument();
    // Only the link tile remains.
    expect(screen.getByRole('button', { name: /Link another record/i })).toBeInTheDocument();
  });

  it('HAS MATCHES: renders only the actual candidate cards + Link tile — NO "No confident match" fillers (owner UAT 2026-07-31)', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1' }),
          ]),
        })}
      />
    );

    expect(screen.getByRole('radio', { name: /Acme v Beta/ })).toBeInTheDocument();
    // A single match → no blank filler slots padding the row to a fixed count.
    expect(screen.queryByText(/No confident match/i)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Link another record/i })).toBeInTheDocument();
  });

  it('NO MATCHES: renders a single "No confident match" card + the Link tile (owner UAT 2026-07-31)', async () => {
    await renderReady(<EmailConnectionsReview {...baseProps({ associationProvenanceJson: provenance([]) })} />);

    expect(screen.getAllByText(/No confident match/i)).toHaveLength(1);
    expect(screen.getByRole('button', { name: /Link another record/i })).toBeInTheDocument();
  });

  it('offers a "Link another record" tile (interactive) and hides it in readOnly', async () => {
    const { rerender } = await renderReady(<EmailConnectionsReview {...baseProps()} />);
    expect(screen.getByRole('button', { name: /Link another record/i })).toBeInTheDocument();

    rerender(
      <FluentProvider theme={webLightTheme}>
        <EmailConnectionsReview {...baseProps({ readOnly: true })} />
      </FluentProvider>
    );
    expect(screen.queryByRole('button', { name: /Link another record/i })).not.toBeInTheDocument();
  });

  it('a SINGLE click on the "Link another record" tile opens the record-type dropdown directly — no intermediate step (owner UAT #6)', async () => {
    await renderReady(<EmailConnectionsReview {...baseProps()} />);

    // One click on the tile opens the type dropdown (a Fluent Menu) directly.
    fireEvent.click(screen.getByRole('button', { name: /link another record/i }));
    const items = await screen.findAllByRole('menuitem');
    expect(items.length).toBeGreaterThan(0);

    // Non-MDA / dev host: `Xrm.Utility.lookupObjects` is absent, so picking a
    // type is a silent no-op (no throw) — the expected dev-host behavior.
    expect(() => fireEvent.click(items[0])).not.toThrow();
  });

  it('the record-type menu shows friendly names and omits Communication and Document (owner 2026-10-13)', async () => {
    await renderReady(<EmailConnectionsReview {...baseProps()} />);

    fireEvent.click(screen.getByRole('button', { name: /link another record/i }));
    const labels = (await screen.findAllByRole('menuitem')).map(i => i.textContent?.trim());

    expect(labels).toEqual(expect.arrayContaining(['Matter', 'Analysis', 'Report Card', 'Contact']));
    expect(labels).not.toContain('Communication');
    expect(labels).not.toContain('Document');
    expect(labels.some(l => l?.startsWith('sprk_'))).toBe(false);
  });

  it('renders correctly under a dark FluentProvider theme (ADR-021) with no console errors', async () => {
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => {});
    await renderReady(<EmailConnectionsReview {...baseProps()} />, webDarkTheme);

    expect(screen.getByTestId('email-connections-review')).toBeInTheDocument();
    expect(errorSpy).not.toHaveBeenCalled();
    errorSpy.mockRestore();
  });
});

describe('EmailConnectionsReview — reconcile variant (owner UAT round-3 2026-08-13)', () => {
  beforeEach(() => {
    _resetNavPropCacheForTests();
    global.fetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch;
  });

  it('item 3: compact cards show an always-visible "Confirm" button (reverted from "Select"; no click-to-reveal)', async () => {
    const props = baseProps({ variant: 'reconcile' });
    await renderReady(<EmailConnectionsReview {...props} />);
    // Compact (prototype) cards render Confirm inline immediately — no select-then-reveal step.
    expect(screen.getAllByRole('button', { name: 'Confirm' }).length).toBeGreaterThan(0);
    expect(screen.queryByRole('button', { name: 'Select' })).not.toBeInTheDocument();
    // Clicking a card's Confirm fires the additive write directly.
    fireEvent.click(screen.getAllByRole('button', { name: 'Confirm' })[0]);
    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
  });

  it('item 4: "Look up another record" is a labelled field that opens the record-type menu', async () => {
    await renderReady(<EmailConnectionsReview {...baseProps({ variant: 'reconcile' })} />);
    expect(screen.getByText('Look up another record')).toBeInTheDocument();
    // The default variant's card tile with the "Link another record" label is NOT rendered.
    expect(screen.queryByRole('button', { name: /Link another record/i })).not.toBeInTheDocument();
    fireEvent.click(screen.getByTestId('link-another-record'));
    const items = await screen.findAllByRole('menuitem');
    expect(items.length).toBeGreaterThan(0);
  });

  it('item 5: "New record" is a full-width button that still fires the additive create-and-file path', async () => {
    const onLaunchCreateRecord = jest
      .fn()
      .mockResolvedValue({ id: 'mtr-new', entityType: 'sprk_matter', name: 'New Matter 42' });
    const props = baseProps({ variant: 'reconcile', onLaunchCreateRecord });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('create-new-record'));
    await waitFor(() => expect(onLaunchCreateRecord).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
  });

  it('item 6: a confirmed primary shows the "Filed to …" success banner', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          variant: 'reconcile',
          associationStatus: STATUS_RESOLVED,
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, {
              number: 'MAT-1',
              written: true,
            }),
          ]),
          filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
        })}
      />
    );
    const banner = screen.getByTestId('association-filed-banner');
    expect(banner).toBeInTheDocument();
    expect(banner).toHaveTextContent(/Filed to/i);
    expect(banner).toHaveTextContent(/Acme v Beta/);
  });

  it('item 2f: reconcile+confirmed keeps candidate cards switchable — primary card shows Undo, others Confirm (no double-Undo banner)', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          variant: 'reconcile',
          associationStatus: STATUS_RESOLVED,
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, {
              number: 'MAT-1',
              written: true,
            }),
            cand('sprk_regardingorganization', 'sprk_organization', ORG1, 'Acme Corp', 0.8, { number: 'ORG-1' }),
          ]),
          filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
        })}
      />
    );

    // Cards stay visible after confirm (they were hidden before item 2f) — the compact
    // card renders "{REC#} : {name}". The primary name also appears in the filed banner,
    // so match the card's specific "MAT-1 : …" / "ORG-1 : …" form.
    expect(screen.getByText(cardText('MAT-1 : Acme v Beta'))).toBeInTheDocument();
    expect(screen.getByText(cardText('ORG-1 : Acme Corp'))).toBeInTheDocument();
    // The current primary (mtr-1) card carries Undo; the other candidate keeps Confirm (switch).
    expect(screen.getByTestId('candidate-undo')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Confirm' })).toBeInTheDocument();
    // The primary IS represented as a card, so the filed banner's own Undo is suppressed
    // (no redundant second Undo).
    expect(screen.queryByTestId('association-undo')).not.toBeInTheDocument();
  });

  it('item 2f: clicking Undo on the primary card un-files it (clearPrimaryRegarding write path)', async () => {
    const props = baseProps({
      variant: 'reconcile',
      associationStatus: STATUS_RESOLVED,
      associationProvenanceJson: provenance([
        cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1', written: true }),
      ]),
      filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
    });
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('candidate-undo'));
    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
  });

  // ── Task 158 part 3c (owner ruling 2; uac-r2 conditions b, d, e): Confirm and Undo change the status through the BFF ──
  describe('task 158 part 3c: the status goes through the BFF filing route', () => {
    const STATUS_SUGGESTED = 100000003;

    it('the Confirm sends the status ALONE through the BFF (Resolved), never through webApi.updateRecord', async () => {
      const props = baseProps();
      await renderReady(<EmailConnectionsReview {...props} />);

      fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

      await waitFor(() => expect(props.writeContext.associationStatusThroughBff).toHaveBeenCalledTimes(1));
      expect(props.writeContext.associationStatusThroughBff).toHaveBeenCalledWith(
        'sprk_communication',
        HOST_ID,
        STATUS_RESOLVED
      );
      expect(props.writeContext.webApi.updateRecord).not.toHaveBeenCalled();
    });

    it('a refused Confirm shows the server words as an error and leaves the panel unconfirmed', async () => {
      const recordAffinity = jest.fn();
      const ctx = makeWriteContext();
      (ctx.associationStatusThroughBff as jest.Mock).mockRejectedValue(
        new Error('The caller may not read or link every record the documents would be filed to.')
      );
      const props = baseProps({ writeContext: { ...ctx, recordAffinity } });
      await renderReady(<EmailConnectionsReview {...props} />);

      fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

      expect(
        await screen.findByText(/could not be confirmed: The caller may not read or link every record/)
      ).toBeInTheDocument();
      // Unconfirmed: no learning signal, no success note, and the selected card still offers its Confirm.
      expect(recordAffinity).not.toHaveBeenCalled();
      expect(screen.queryByTestId('association-confirm-notice')).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: 'Confirm' })).toBeInTheDocument();
      expect(props.writeContext.webApi.updateRecord).not.toHaveBeenCalled();
    });

    it('the success message says how many documents stayed where they were', async () => {
      const ctx = makeWriteContext();
      (ctx.associationStatusThroughBff as jest.Mock).mockResolvedValue({ documentsLeftBehind: 2 });
      await renderReady(<EmailConnectionsReview {...baseProps({ writeContext: ctx })} />);

      fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

      const notice = await screen.findByTestId('association-confirm-notice');
      expect(notice).toHaveTextContent('2 documents from this email stayed where they were');
    });

    it('no note when every document followed (or the answer gave no count): nothing is claimed either way', async () => {
      const ctx = makeWriteContext();
      (ctx.associationStatusThroughBff as jest.Mock).mockResolvedValue({ documentsLeftBehind: null });
      const recordAffinity = jest.fn();
      await renderReady(<EmailConnectionsReview {...baseProps({ writeContext: { ...ctx, recordAffinity } })} />);

      fireEvent.click(screen.getByRole('radio', { name: /Acme v Beta/ }));
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

      await waitFor(() => expect(recordAffinity).toHaveBeenCalled());
      expect(screen.queryByTestId('association-confirm-notice')).not.toBeInTheDocument();
    });

    it('the Undo after a Confirm here restores the status the panel saw before it (Suggested), not null', async () => {
      const ctx = makeWriteContext();
      const filedProps = (status: number) =>
        baseProps({
          variant: 'reconcile',
          writeContext: ctx,
          associationStatus: status,
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1', written: true }),
            cand('sprk_regardingorganization', 'sprk_organization', ORG1, 'Acme Corp', 0.8, { number: 'ORG-1' }),
          ]),
          filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
        });
      const view = await renderReady(<EmailConnectionsReview {...filedProps(STATUS_SUGGESTED)} />);

      // Suggested (auto-matched): confirm the green primary card.
      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
      await waitFor(() =>
        expect(ctx.associationStatusThroughBff).toHaveBeenCalledWith('sprk_communication', HOST_ID, STATUS_RESOLVED)
      );

      // The host re-reads the row: now Resolved. Undo restores Suggested.
      view.rerender(
        <FluentProvider theme={webLightTheme}>
          <EmailConnectionsReview {...filedProps(STATUS_RESOLVED)} />
        </FluentProvider>
      );
      fireEvent.click(await screen.findByTestId('candidate-undo'));

      await waitFor(() => expect(ctx.associationStatusThroughBff).toHaveBeenCalledTimes(2));
      expect((ctx.associationStatusThroughBff as jest.Mock).mock.calls[1]).toEqual([
        'sprk_communication',
        HOST_ID,
        STATUS_SUGGESTED,
      ]);
      expect(ctx.webApi.updateRecord).not.toHaveBeenCalled();
    });

    it('an Undo of a primary confirmed elsewhere sends null (the panel never saw its prior status)', async () => {
      const props = baseProps({
        variant: 'reconcile',
        associationStatus: STATUS_RESOLVED,
        associationProvenanceJson: provenance([
          cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1', written: true }),
        ]),
        filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
      });
      await renderReady(<EmailConnectionsReview {...props} />);

      fireEvent.click(screen.getByTestId('candidate-undo'));

      await waitFor(() =>
        expect(props.writeContext.associationStatusThroughBff).toHaveBeenCalledWith('sprk_communication', HOST_ID, null)
      );
      expect(props.writeContext.webApi.updateRecord).not.toHaveBeenCalled();
    });

    // ── Task 158 fix round 1 ──
    const filedReconcileProps = (ctx: IResolverWriteContext, status: number) =>
      baseProps({
        variant: 'reconcile',
        writeContext: ctx,
        associationStatus: status,
        associationProvenanceJson: provenance([
          cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, { number: 'MAT-1', written: true }),
          cand('sprk_regardingorganization', 'sprk_organization', ORG1, 'Acme Corp', 0.8, { number: 'ORG-1' }),
        ]),
        filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
      });

    it('finding 2: a Confirm the BFF saved with documents still being filed (409 refile_unfinished) shows confirmed with a warning, and a later Undo sends the prior status', async () => {
      const ctx = makeWriteContext();
      const recordAffinity = jest.fn();
      const withAffinity = { ...ctx, recordAffinity };
      // The handler's BFF status function answers the 409 refile_unfinished as saved-with-documents-still-filing.
      (ctx.associationStatusThroughBff as jest.Mock).mockResolvedValueOnce({
        documentsLeftBehind: null,
        documentsStillFiling: true,
      });
      const onAssociationsChanged = jest.fn();
      const view = await renderReady(
        <EmailConnectionsReview
          {...filedReconcileProps(withAffinity, STATUS_SUGGESTED)}
          onAssociationsChanged={onAssociationsChanged}
        />
      );

      fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));

      const warning = await screen.findByTestId('association-still-filing-warning');
      expect(warning).toHaveTextContent('Confirmed. Some documents from this email are still being filed.');
      // Confirmed, not refused: no error, the learning signal fires and the host re-reads the row.
      expect(screen.queryByText(/could not be confirmed/)).not.toBeInTheDocument();
      expect(recordAffinity).toHaveBeenCalled();
      expect(onAssociationsChanged).toHaveBeenCalled();

      view.rerender(
        <FluentProvider theme={webLightTheme}>
          <EmailConnectionsReview {...filedReconcileProps(withAffinity, STATUS_RESOLVED)} />
        </FluentProvider>
      );
      fireEvent.click(await screen.findByTestId('candidate-undo'));

      await waitFor(() => expect(ctx.associationStatusThroughBff).toHaveBeenCalledTimes(2));
      expect((ctx.associationStatusThroughBff as jest.Mock).mock.calls[1]).toEqual([
        'sprk_communication',
        HOST_ID,
        STATUS_SUGGESTED,
      ]);
    });

    it('finding 4(e): the Undo says how many documents its clear of the filing left behind', async () => {
      const ctx = makeWriteContext();
      (ctx.refileThroughBff as jest.Mock).mockResolvedValue({ documentsLeftBehind: 1 });
      await renderReady(<EmailConnectionsReview {...filedReconcileProps(ctx, STATUS_RESOLVED)} />);

      fireEvent.click(screen.getByTestId('candidate-undo'));

      const notice = await screen.findByTestId('association-confirm-notice');
      expect(notice).toHaveTextContent(
        'Undone. 1 document from this email stayed where it was, because you cannot change it.'
      );
    });

    it('finding 4(c): an Undo whose status reset fails after the clear is an error with a Retry, never a success', async () => {
      const ctx = makeWriteContext();
      (ctx.associationStatusThroughBff as jest.Mock).mockRejectedValueOnce(new Error('denied'));
      const onAssociationsChanged = jest.fn();
      await renderReady(
        <EmailConnectionsReview
          {...filedReconcileProps(ctx, STATUS_RESOLVED)}
          onAssociationsChanged={onAssociationsChanged}
        />
      );

      fireEvent.click(screen.getByTestId('candidate-undo'));

      expect(
        await screen.findByText(/The filing was cleared, but the review status was not reset: denied/)
      ).toBeInTheDocument();
      expect(screen.queryByTestId('association-confirm-notice')).not.toBeInTheDocument();
      const retry = screen.getByTestId('association-status-reset-retry');

      fireEvent.click(retry);

      await waitFor(() => expect(ctx.associationStatusThroughBff).toHaveBeenCalledTimes(2));
      expect((ctx.associationStatusThroughBff as jest.Mock).mock.calls[1]).toEqual([
        'sprk_communication',
        HOST_ID,
        null,
      ]);
      expect(ctx.refileThroughBff).toHaveBeenCalledTimes(1); // the retry resets the status only
      await waitFor(() => expect(screen.queryByTestId('association-status-reset-retry')).not.toBeInTheDocument());
      expect(screen.queryByText(/was not reset/)).not.toBeInTheDocument();
    });
  });

  it('the default variant does NOT render the filed banner (email-form layout unchanged)', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          associationStatus: STATUS_RESOLVED,
          associationProvenanceJson: provenance([
            cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Acme v Beta', 0.95, {
              number: 'MAT-1',
              written: true,
            }),
          ]),
          filedAssociations: [{ entityType: 'sprk_matter', recordId: MTR1, recordName: 'Acme v Beta' }],
        })}
      />
    );
    expect(screen.queryByTestId('association-filed-banner')).not.toBeInTheDocument();
    // Default confirmed state still shows the "Link another record" card tile.
    expect(screen.getByRole('button', { name: /Link another record/i })).toBeInTheDocument();
  });
});

describe('R3-CARD-2: "See all" candidates modal (top-3 strip cap)', () => {
  beforeEach(() => {
    _resetNavPropCacheForTests();
    global.fetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch;
  });

  /** Four above-floor candidates → the strip shows top-3, the 4th ("Delta") is off-strip. */
  function fourCandidateProps(overrides: Partial<EmailConnectionsReviewProps> = {}): EmailConnectionsReviewProps {
    return baseProps({
      associationProvenanceJson: provenance([
        cand('sprk_regardingmatter', 'sprk_matter', MTR1, 'Alpha', 0.95, { number: 'MAT-1' }),
        cand('sprk_regardingmatter', 'sprk_matter', MTR2, 'Bravo', 0.9, { number: 'MAT-2' }),
        cand('sprk_regardingmatter', 'sprk_matter', MTR3, 'Charlie', 0.85, { number: 'MAT-3' }),
        cand('sprk_regardingmatter', 'sprk_matter', MTR4, 'Delta', 0.8, { number: 'MAT-4' }),
      ]),
      ...overrides,
    });
  }

  it('shows a "See all (N)" trigger ONLY when more above-floor candidates exist than the top-3 strip', async () => {
    // 4 candidates → 1 hidden → trigger with the full count.
    const { unmount } = await renderReady(<EmailConnectionsReview {...fourCandidateProps()} />);
    expect(screen.getByTestId('see-all-candidates')).toHaveTextContent('See all (4)');
    unmount();

    // 2 candidates (baseProps) → nothing hidden → no trigger.
    await renderReady(<EmailConnectionsReview {...baseProps()} />);
    expect(screen.queryByTestId('see-all-candidates')).not.toBeInTheDocument();
  });

  it('the modal lists EVERY candidate including the off-strip 4th ("Delta"), which the strip does not show', async () => {
    await renderReady(<EmailConnectionsReview {...fourCandidateProps()} />);

    // The strip caps at 3 — Delta is NOT rendered as a strip radio card.
    expect(screen.queryByRole('radio', { name: /Delta/ })).not.toBeInTheDocument();

    fireEvent.click(screen.getByTestId('see-all-candidates'));
    const modal = screen.getByTestId('see-all-candidates-modal');
    // All four compact rows are present in the modal, the hidden 4th included.
    expect(within(modal).getByText(cardText('MAT-1 : Alpha'))).toBeInTheDocument();
    expect(within(modal).getByText(cardText('MAT-4 : Delta'))).toBeInTheDocument();
    expect(within(modal).getAllByRole('button', { name: 'Confirm' })).toHaveLength(4);
  });

  it('confirming the off-strip 4th candidate in the modal files it via the additive applyRegardingSelection path', async () => {
    const props = fourCandidateProps();
    await renderReady(<EmailConnectionsReview {...props} />);

    fireEvent.click(screen.getByTestId('see-all-candidates'));
    const modal = screen.getByTestId('see-all-candidates-modal');
    // Rows are rendered in ranked order — the 4th Confirm is Delta's (mtr-4).
    const confirms = within(modal).getAllByRole('button', { name: 'Confirm' });
    fireEvent.click(confirms[3]);

    await waitFor(() => expect(props.writeContext.refileThroughBff).toHaveBeenCalled());
    const call = (props.writeContext.refileThroughBff as jest.Mock).mock.calls[0];
    expect(call[0]).toBe('sprk_communication');
    expect(call[1]).toBe(HOST_ID);
    const payload = call[2] as Record<string, unknown>;
    // Bound to the hidden 4th record; additive (no nulled sibling lookups).
    const bind = Object.entries(payload).find(([k]) => k.endsWith('@odata.bind'));
    expect(bind?.[1]).toEqual(expect.stringContaining(MTR4));
    const nulled = Object.entries(payload).filter(([k, v]) => k.endsWith('@odata.bind') && v === null);
    expect(nulled).toHaveLength(0);
  });

  it('the "See all" trigger works in the reconcile variant too', async () => {
    await renderReady(<EmailConnectionsReview {...fourCandidateProps({ variant: 'reconcile' })} />);
    expect(screen.getByTestId('see-all-candidates')).toHaveTextContent('See all (4)');
  });

  it('readOnly: the modal opens but candidate rows carry no Confirm button', async () => {
    await renderReady(<EmailConnectionsReview {...fourCandidateProps({ readOnly: true })} />);
    fireEvent.click(screen.getByTestId('see-all-candidates'));
    const modal = screen.getByTestId('see-all-candidates-modal');
    expect(within(modal).getByText(cardText('MAT-4 : Delta'))).toBeInTheDocument();
    expect(within(modal).queryByRole('button', { name: 'Confirm' })).not.toBeInTheDocument();
  });
});

describe('R3-CARD-1: a GUID-only candidate shows type + reason, never the raw GUID', () => {
  const GUID = '99999999-8888-7777-6666-555555555555';

  beforeEach(() => {
    _resetNavPropCacheForTests();
    global.fetch = jest.fn().mockResolvedValue(NAV_PROPS_RESPONSE) as unknown as typeof fetch;
  });

  it('renders the match reason + entity type for a thread match with no recoverable name (GUID target)', async () => {
    await renderReady(
      <EmailConnectionsReview
        {...baseProps({
          variant: 'reconcile',
          // A thread-continuity match: GUID target, no targetName, no name="…" contributor.
          associationProvenanceJson: JSON.stringify({
            version: 1,
            direction: 'inbound',
            decision: {
              status: '',
              autoFiled: false,
              killSwitchEnabled: false,
              autoFileThreshold: 0.85,
              topDeterministicConfidence: 0,
              topConfidence: 0,
              aiInvolved: false,
              reason: '',
            },
            rungsFired: [],
            candidates: [
              {
                field: 'sprk_regardingmatter',
                targetEntity: 'sprk_matter',
                targetId: GUID,
                reinforcedConfidence: 0.9,
                deterministicConfidence: 0.9,
                written: false,
                conflict: false,
                contributors: [{ rung: 'ThreadContinuity', confidence: 0.9, provenance: 'thread-continuity' }],
              },
            ],
            signals: [],
          }),
        })}
      />
    );

    // The raw GUID is never shown to the reviewer …
    expect(screen.queryByText(new RegExp(GUID, 'i'))).not.toBeInTheDocument();
    // … instead the card shows the plain-English reason as its identity and the entity type.
    expect(screen.getByText(/Matched from email thread/)).toBeInTheDocument();
    expect(screen.getByText(/Matter ·/)).toBeInTheDocument();
  });
});

describe('EmailTrackingPanel', () => {
  function baseTrackingProps(overrides: Partial<EmailTrackingPanelProps> = {}): EmailTrackingPanelProps {
    return {
      monitor: false,
      highPriority: true,
      onMonitorChange: jest.fn(),
      onHighPriorityChange: jest.fn(),
      ...overrides,
    };
  }

  it('reads current monitor/high-priority values from the record', () => {
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps()} />);

    const switches = screen.getAllByRole('switch');
    expect(switches[0]).not.toBeChecked(); // monitor: false
    expect(switches[1]).toBeChecked(); // highPriority: true
  });

  // unified-access-control-r2 task 138 (owner Q6; task 173, owner round 81): a communication's access comes from its
  // parent. Its own sprk_accesspermission is a display copy of the parent's value that enforcement never reads, so the
  // panel offers no access-permission control at all.
  it('renders NO access-permission control — a communication inherits its parent permission (owner Q6)', () => {
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps()} />);

    expect(screen.queryByRole('button', { name: /access/i })).not.toBeInTheDocument();
    expect(screen.queryByText('Standard')).not.toBeInTheDocument();
    expect(screen.queryByText('Limited')).not.toBeInTheDocument();
    expect(screen.queryByText('Restricted')).not.toBeInTheDocument();
  });

  it('a read-only panel disables both switches (no write affordance)', () => {
    const onMonitorChange = jest.fn();
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps({ readOnly: true, onMonitorChange })} />);

    const switches = screen.getAllByRole('switch');
    expect(switches[0]).toBeDisabled();
    expect(switches[1]).toBeDisabled();
  });

  it('writes back a monitor toggle', () => {
    const onMonitorChange = jest.fn();
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps({ onMonitorChange })} />);

    fireEvent.click(screen.getAllByRole('switch')[0]);
    expect(onMonitorChange).toHaveBeenCalledWith(true);
  });

  it('surfaces an inline error when the write callback rejects', async () => {
    const onMonitorChange = jest.fn().mockRejectedValue(new Error('save failed'));
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps({ onMonitorChange })} />);

    fireEvent.click(screen.getAllByRole('switch')[0]);
    await waitFor(() => expect(screen.getByText('save failed')).toBeInTheDocument());
  });

  it('renders correctly under a dark FluentProvider theme (ADR-021) with no console errors', () => {
    const errorSpy = jest.spyOn(console, 'error').mockImplementation(() => {});
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps()} />, webDarkTheme);

    expect(screen.getAllByRole('switch')).toHaveLength(2);
    expect(errorSpy).not.toHaveBeenCalled();
    errorSpy.mockRestore();
  });

  it('compact mode (reading-pane header band placement) hides the "Tracking" label and field captions, but keeps the controls read/write functional', () => {
    const onHighPriorityChange = jest.fn();
    renderWithProvider(<EmailTrackingPanel {...baseTrackingProps({ compact: true, onHighPriorityChange })} />);

    expect(screen.queryByText('Tracking')).not.toBeInTheDocument();
    expect(screen.queryByText('Monitor')).not.toBeInTheDocument();
    expect(screen.getAllByRole('switch')).toHaveLength(2);

    fireEvent.click(screen.getAllByRole('switch')[1]);
    expect(onHighPriorityChange).toHaveBeenCalledWith(false);
  });
});

describe('Negative: production logic, not the stale stub', () => {
  it('imports from the task-020 shared logic/connections extraction, never the CommunicationPage stub', () => {
    const reviewSrc = fs.readFileSync(path.join(__dirname, '../EmailConnectionsReview.tsx'), 'utf8');
    const trackingSrc = fs.readFileSync(path.join(__dirname, '../EmailTrackingPanel.tsx'), 'utf8');

    expect(reviewSrc).toMatch(/from '\.\.\/\.\.\/logic\/connections'/);
    // Neither file IMPORTS from the stale CommunicationPage stub (a doc-comment
    // mentioning it by name, to explain what NOT to use, is fine — an import is not).
    expect(reviewSrc).not.toMatch(/from ['"][^'"]*CommunicationPage[^'"]*['"]/);
    expect(trackingSrc).not.toMatch(/from ['"][^'"]*CommunicationPage[^'"]*['"]/);
    // NFR-05: no PCF-boundary React.ComponentType cast anywhere in this view
    // (an actual cast always parametrizes the type, e.g. `as React.ComponentType<Props>`
    // — matching the generic bracket excludes this file's own prose ABOUT the ban).
    expect(reviewSrc).not.toMatch(/as React\.ComponentType</);
    expect(trackingSrc).not.toMatch(/as React\.ComponentType</);
  });
});

describe('C-9: the record-type picker menus are rendered by the shared RowActionMenu', () => {
  // task 052: the two "Link another record" / "Look up another record" menus moved onto RowActionMenu. Their observable
  // contract is pinned here (it also holds on the previous hand-rolled <Menu>): one item per catalog entry, labelled
  // with the display name, keyed by the entity logical name through the item test id.
  const expectOneItemPerCatalogEntry = async () => {
    fireEvent.click(screen.getByTestId('link-another-record'));
    const items = await screen.findAllByRole('menuitem');
    expect(items).toHaveLength(DEFAULT_LINK_CATALOG.length);
    DEFAULT_LINK_CATALOG.forEach(entry => {
      const item = screen.getByTestId(`link-another-record-item-${entry.logicalName}`);
      expect(item).toHaveTextContent(entry.displayName);
      expect(item).toHaveAttribute('role', 'menuitem');
    });
  };

  it('default variant: the "Link another record" tile opens one item per catalog entry', async () => {
    renderWithProvider(<EmailConnectionsReview {...baseProps()} />);
    await expectOneItemPerCatalogEntry();
  });

  it('reconcile variant: the "Look up another record" field opens one item per catalog entry', async () => {
    renderWithProvider(<EmailConnectionsReview {...baseProps({ variant: 'reconcile' })} />);
    await expectOneItemPerCatalogEntry();
  });

  it('a custom linkAnotherCatalog drives the items (not the default)', async () => {
    const catalog = [
      { ...DEFAULT_LINK_CATALOG[0], logicalName: 'sprk_custom', displayName: 'Custom thing', recordTypeRefId: 'x' },
    ];
    renderWithProvider(<EmailConnectionsReview {...baseProps({ linkAnotherCatalog: catalog })} />);
    fireEvent.click(screen.getByTestId('link-another-record'));
    const items = await screen.findAllByRole('menuitem');
    expect(items).toHaveLength(1);
    expect(screen.getByTestId('link-another-record-item-sprk_custom')).toHaveTextContent('Custom thing');
  });

  it('choosing an item goes to the record picker for THAT entity type (Xrm lookupObjects)', async () => {
    const lookupObjects = jest.fn().mockResolvedValue([]);
    const w = window as unknown as { Xrm?: unknown };
    const prev = w.Xrm;
    w.Xrm = { Utility: { lookupObjects } };
    try {
      renderWithProvider(<EmailConnectionsReview {...baseProps()} />);
      fireEvent.click(screen.getByTestId('link-another-record'));
      const target = DEFAULT_LINK_CATALOG[1] ?? DEFAULT_LINK_CATALOG[0];
      fireEvent.click(await screen.findByTestId(`link-another-record-item-${target.logicalName}`));
      await waitFor(() => expect(lookupObjects).toHaveBeenCalledTimes(1));
      expect(lookupObjects.mock.calls[0][0]).toMatchObject({ entityTypes: [target.logicalName] });
    } finally {
      w.Xrm = prev;
    }
  });
});
