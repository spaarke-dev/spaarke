/**
 * CommunicationConnectionsApp v1.6.0 card tests — RegardingResolver parity (task 131 / UAT R5).
 *
 * Locks the reworked on-form COLLAPSED CARD against the RegardingResolver design:
 *   - Row 2 renders the Regarding Number (Link) + Regarding Name (Text) from the
 *     DENORMALIZED primary regarding (context.webAPI.retrieveRecord on the host
 *     communication), with the OOB field labels; empty cells hide (no em-dash).
 *   - Row 1 title is NOT clickable (no modal-open on the title/header row) — the W11
 *     "card header opens modal" behavior is reverted.
 *   - The LOOKUP icon (right of refresh) is now the ONLY way to open the review modal.
 *   - The REFRESH icon saves + refreshes the form (defensive).
 *   - Both refresh + lookup are hidden in read-only.
 *
 * The rich review modal + its provenance-read / task-042 additive write contract are
 * UNCHANGED — those are covered by grouping.test / provenance.test / ConnectionsWriteHandler.test.
 */

import * as React from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';

// -----------------------------------------------------------------------------
// Mock @spaarke/ui-components — the App + ConnectionsEditor + write handler all
// import from it. We only need the catalog, cleanGuid, the display-name resolver,
// and applyResolverFields (never actually invoked by these card-only tests).
// -----------------------------------------------------------------------------

jest.mock('@spaarke/ui-components', () => {
  const TODO_REGARDING_CATALOG = [
    {
      entityType: 'sprk_matter',
      entitySet: 'sprk_matters',
      lookupAttribute: 'sprk_regardingmatter',
      navPropHint: 'matter',
    },
    { entityType: 'contact', entitySet: 'contacts', lookupAttribute: 'sprk_regardingcontact', navPropHint: 'contact' },
  ];
  return {
    __esModule: true,
    TODO_REGARDING_CATALOG,
    cleanGuid: (id: string) => String(id).replace(/[{}]/g, '').toLowerCase(),
    // The ONE regarding-record-URL rule (task 045f): real implementation, from TS source.
    ...jest.requireActual('../../../shared/Spaarke.UI.Components/src/utils/safeRegardingRecordUrl'),
    // Candidate display values (the shared resolver): the catalog names `test_name` / `test_number` for every table.
    resolveRecordDisplayNameFieldName: jest.fn().mockResolvedValue('test_name'),
    resolveRecordNumberFieldName: jest.fn().mockResolvedValue('test_number'),
    normalizeRecordRef: jest.requireActual('../../../shared/Spaarke.UI.Components/src/utils/guid').normalizeRecordRef,
    // task 081 (C-8): the App resolves Xrm through the shared cross-frame
    // walker. Pass the REAL implementation through (from TS source) — the
    // walker is not what these tests are about, and mocking it would hide a
    // frame-walk regression.
    getXrm: jest.requireActual('../../../shared/Spaarke.UI.Components/src/utils/xrmContext').getXrm,
    applyResolverFields: jest.fn().mockResolvedValue({ recordNumber: null, displayName: null }),
    // The confirm path's write handler (applyRegardingSelection) — stubbed so a confirm reaches applyResolverFields.
    discoverNavProps: jest.fn().mockResolvedValue([
      { columnName: 'sprk_regardingmatter', navPropName: 'sprk_RegardingMatter', referencedEntity: 'sprk_matter' },
      { columnName: 'sprk_regardingperson', navPropName: 'sprk_RegardingPerson', referencedEntity: 'contact' },
    ]),
    findHostRegardingLookup: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/services/PolymorphicResolverService'
    ).findHostRegardingLookup,
    findRegardingCatalogEntry: (catalog: { entityType: string }[], entityType: string) =>
      catalog.find(c => c.entityType === entityType),
    nullRecordNumberWhenTargetHasNone: jest.fn(),
    updateChildRecordViaBff: jest.fn().mockResolvedValue(undefined),
    // Task 158 fix round 1 (finding 3): the status change the Confirm goes through, and the real 409 refile_unfinished
    // test and error type (from TS source).
    changeCommunicationStatusViaBff: jest.fn().mockResolvedValue({ documentsLeftBehind: 0 }),
    isRefileUnfinished: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/utils/adapters/bffChildWriteAdapter'
    ).isRefileUnfinished,
    ChildRecordWriteError: jest.requireActual(
      '../../../shared/Spaarke.UI.Components/src/utils/adapters/bffChildWriteAdapter'
    ).ChildRecordWriteError,
    // spaarke-modal-system P7 task 090 (FR-11/FR-18): CommunicationConnectionsApp.tsx
    // imports OOB_MODAL_SIZES from `@spaarke/ui-components` for its
    // navigateTo calls (handleCreateType / handleRecordNumberClick). Mirror
    // the real module's values exactly — see utils/adapters/oobModalSizes.ts.
    OOB_MODAL_SIZES: {
      record: {
        width: { value: 85, unit: '%' as const },
        height: { value: 85, unit: '%' as const },
      },
      createForm: {
        width: { value: 70, unit: '%' as const },
        height: { value: 80, unit: '%' as const },
      },
      wizard: {
        width: { value: 60, unit: '%' as const },
        height: { value: 70, unit: '%' as const },
      },
    },
  };
});

import {
  applyResolverFields,
  changeCommunicationStatusViaBff,
  ChildRecordWriteError,
  discoverNavProps,
  updateChildRecordViaBff,
} from '@spaarke/ui-components';
import { CommunicationConnectionsApp } from '../CommunicationConnections/CommunicationConnectionsApp';

// -----------------------------------------------------------------------------
// Context stub
// -----------------------------------------------------------------------------

type AnyContext = ComponentFramework.Context<never>;

const HOST_ID = '22222222-2222-2222-2222-222222222222'; // matches jest.setup Xrm.Page getId

const MINIMAL_PROVENANCE = JSON.stringify({ version: 1, candidates: [], signals: [] });

function buildContext(overrides?: {
  denorm?: {
    number?: string | null;
    name?: string | null;
    url?: string | null;
    /** The regarding pair the URL is derived from: the record id and the record-type row id. */
    pairId?: string | null;
    pairTypeId?: string | null;
  };
  /** Table logical name the record-type row `pairTypeId` stands for (sprk_recordtype_ref lookup). */
  pairTable?: string | null;
  provenance?: string | null;
  showVersionFooter?: boolean | null;
  titleText?: string | null;
  /** Populated typed regarding lookups (a "filed" association) added to the host communication record. */
  filed?: { field: string; entityLogicalName: string; id: string; formattedName: string }[];
  /**
   * Records the READER can read, by id, as `retrieveMultipleRecords` returns them (the catalog names `test_name` and
   * `test_number`). Candidate names are resolved through the reader's own access; a record not listed is unreadable.
   */
  readable?: Record<string, { test_name?: string; test_number?: string }>;
}): { context: AnyContext; retrieveRecord: jest.Mock } {
  const denorm = overrides?.denorm ?? {
    number: 'MTR-2025-0001',
    name: 'Acme v. Beta',
    // What the shared client writer stores today: an absolute URL on the org's own origin.
    url: `${window.location.origin}/main.aspx?appid=11111111-1111-1111-1111-111111111111&pagetype=entityrecord&etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`,
  };

  // The denorm effect retrieves the host communication WITHOUT $select (opts === undefined);
  // the display-name effect passes a `?$select=` third arg. Branch on that.
  const denormRecord: Record<string, unknown> = {
    sprk_regardingrecordnumber: denorm.number ?? undefined,
    sprk_regardingrecordname: denorm.name ?? undefined,
    sprk_regardingrecordurl: denorm.url ?? undefined,
    sprk_regardingrecordid: denorm.pairId ?? undefined,
    _sprk_regardingrecordtype_value: denorm.pairTypeId ?? undefined,
  };
  // Add any filed typed lookups (bound-value + OData formatted-value pair) the App reads to build
  // the authoritative filed-association list.
  for (const f of overrides?.filed ?? []) {
    denormRecord[`_${f.field}_value`] = f.id;
    denormRecord[`_${f.field}_value@OData.Community.Display.V1.FormattedValue`] = f.formattedName;
  }
  const retrieveRecord = jest.fn((entity: string, _id: string, opts?: string) => {
    if (entity === 'sprk_communication' && opts === undefined) return Promise.resolve(denormRecord);
    if (entity === 'sprk_recordtype_ref') {
      return overrides?.pairTable
        ? Promise.resolve({ sprk_recordlogicalname: overrides.pairTable })
        : Promise.reject(new Error('record type not readable'));
    }
    return Promise.resolve({});
  });

  const ctx = {
    parameters: {
      entity: { raw: 'sprk_communication' },
      associationProvenance: { raw: overrides?.provenance === undefined ? MINIMAL_PROVENANCE : overrides.provenance },
      associationStatus: { raw: null },
      showVersionFooter: { raw: overrides?.showVersionFooter === undefined ? true : overrides.showVersionFooter },
      titleText: { raw: overrides?.titleText === undefined ? null : overrides.titleText },
      readOnly: { raw: false },
    },
    webAPI: {
      retrieveRecord,
      retrieveMultipleRecords: jest.fn(async (entity: string, query: string) => {
        if (entity === 'sprk_recordtype_ref') {
          return {
            entities: [{ sprk_recorddisplaynamefield: 'test_name', sprk_regardingrecordnumberfield: 'test_number' }],
          };
        }
        const readable = overrides?.readable ?? {};
        const ids = Array.from(query.matchAll(/eq ([0-9a-f-]{36})/g)).map(m => m[1]);
        return { entities: ids.filter(id => readable[id]).map(id => ({ [`${entity}id`]: id, ...readable[id] })) };
      }),
      updateRecord: jest.fn().mockResolvedValue({ id: 'ok' }),
    },
    mode: { isControlDisabled: false },
  } as unknown as AnyContext;

  return { context: ctx, retrieveRecord };
}

function renderApp(context: AnyContext, readOnly = false): void {
  render(
    <FluentProvider theme={webLightTheme}>
      <CommunicationConnectionsApp context={context} readOnly={readOnly} version="1.6.1" />
    </FluentProvider>
  );
}

describe('CommunicationConnectionsApp — RegardingResolver card parity (task 131)', () => {
  const origXrm = (global as { Xrm?: unknown }).Xrm;
  afterEach(() => {
    (global as { Xrm?: unknown }).Xrm = origXrm;
    jest.clearAllMocks();
  });

  it('renders Row 2 number Link + name Text from the denormalized primary regarding, with OOB labels', async () => {
    const { context } = buildContext();
    renderApp(context);

    await waitFor(() => expect(screen.getByTestId('cc-record-number')).toHaveTextContent('MTR-2025-0001'));
    expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Acme v. Beta');
    expect(screen.getByText('Regarding Number')).toBeInTheDocument();
    expect(screen.getByText('Regarding Name')).toBeInTheDocument();

    // The number is a Link (role="link"); the name is plain text (not a link).
    expect(screen.getByTestId('cc-record-number').getAttribute('role')).toBe('link');
    expect(screen.getByTestId('cc-record-name').getAttribute('role')).toBeNull();
  });

  it('hides empty Row 2 cells entirely when the denorm fields are blank (no em-dash)', async () => {
    const { context } = buildContext({ denorm: { number: null, name: null, url: null } });
    renderApp(context);

    // Wait for the denorm effect to settle, then assert both cells are absent.
    await waitFor(() => expect(screen.getByTestId('cc-title')).toBeInTheDocument());
    expect(screen.queryByTestId('cc-number-cell')).toBeNull();
    expect(screen.queryByTestId('cc-name-cell')).toBeNull();
    expect(screen.queryByText('—')).toBeNull();
  });

  it('does NOT open the review modal when the title/header row is clicked (title is not clickable)', async () => {
    const { context } = buildContext();
    renderApp(context);

    const title = await screen.findByTestId('cc-title');
    // Title is plain Text — no button role, not a button element.
    expect(title.getAttribute('role')).toBeNull();
    expect(title.tagName).not.toBe('BUTTON');

    fireEvent.click(title);
    // Modal content (EditorBody subtitle) must NOT appear.
    expect(screen.queryByText(/What this email is linked to\./i)).toBeNull();
  });

  it('opens the review modal from the LOOKUP icon (the only opener)', async () => {
    const { context } = buildContext();
    renderApp(context);

    const lookup = await screen.findByTestId('cc-lookup');
    fireEvent.click(lookup);

    await waitFor(() => expect(screen.getByText(/What this email is linked to\./i)).toBeInTheDocument());
  });

  it('must fire: the review modal shows no name=/number= token value for a candidate the reader cannot read', async () => {
    const MATTER_ID = 'cccccccc-cccc-4ccc-8ccc-cccccccccccc';
    const provenance = JSON.stringify({
      version: 1,
      direction: 'incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: MATTER_ID,
          targetName: 'Recorded Target Name',
          reinforcedConfidence: 0.9,
          deterministicConfidence: 0.9,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.9,
              provenance:
                'record-name-match:sprk_matter:where=subject:matched=name:name="Token Matter Name":number="TOK-000002":reason="x"',
            },
          ],
        },
      ],
      signals: [],
    });
    // Nothing is readable: the reader's own read returns no row.
    const { context } = buildContext({ provenance, readable: {} });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-lookup'));
    await waitFor(() => expect(screen.getByText(/What this email is linked to./i)).toBeInTheDocument());

    const html = document.body.innerHTML;
    expect(html).not.toContain('Token Matter Name');
    expect(html).not.toContain('TOK-000002');
    expect(html).not.toContain('Recorded Target Name');
    expect(html).not.toContain(MATTER_ID);
  });

  it('the review modal shows the name and number the reader can read for a candidate', async () => {
    const MATTER_ID = 'cccccccc-cccc-4ccc-8ccc-cccccccccccd';
    const provenance = JSON.stringify({
      version: 1,
      direction: 'incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: MATTER_ID,
          reinforcedConfidence: 0.9,
          deterministicConfidence: 0.9,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.9,
              provenance:
                'record-name-match:sprk_matter:where=subject:matched=name:name="Token Matter Name":number="TOK-000003":reason="x"',
            },
          ],
        },
      ],
      signals: [],
    });
    const { context } = buildContext({
      provenance,
      readable: { [MATTER_ID]: { test_name: 'Readable Matter', test_number: 'MAT-READ-3' } },
    });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-lookup'));
    await waitFor(() => expect(screen.getAllByText(/Readable Matter/).length).toBeGreaterThan(0));
    expect(screen.getAllByText(/MAT-READ-3/).length).toBeGreaterThan(0);
    expect(document.body.innerHTML).not.toContain('TOK-000003');
  });

  /** A suggested (unfiled) matter candidate: the review modal renders it with a Confirm button. */
  function suggestedMatterProvenance(matterId: string): string {
    return JSON.stringify({
      version: 2,
      direction: 'incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: matterId,
          reinforcedConfidence: 0.6,
          deterministicConfidence: 0.6,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.6,
              provenance: 'record-name-match:sprk_matter:where=subject:matched=name',
            },
          ],
        },
      ],
      signals: [],
    });
  }

  /** The recordName the confirm handed to applyResolverFields (its 7th argument). */
  async function confirmAndReadRecordName(): Promise<unknown> {
    const apply = applyResolverFields as unknown as jest.Mock;
    apply.mockClear();
    fireEvent.click(await screen.findByTestId('cc-lookup'));
    fireEvent.click(await screen.findByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));
    return apply.mock.calls[0][6];
  }

  it('must fire: confirming a candidate whose name the reader cannot read passes an empty name, never the id', async () => {
    const MATTER_ID = 'cccccccc-cccc-4ccc-8ccc-ccccccccccce';
    const { context } = buildContext({ provenance: suggestedMatterProvenance(MATTER_ID), readable: {} });
    renderApp(context);

    const recordName = await confirmAndReadRecordName();

    expect(recordName).toBe('');
    expect(recordName).not.toBe(MATTER_ID);
  });

  it('confirming a candidate passes the name the reader can read', async () => {
    const MATTER_ID = 'cccccccc-cccc-4ccc-8ccc-cccccccccccf';
    const { context } = buildContext({
      provenance: suggestedMatterProvenance(MATTER_ID),
      readable: { [MATTER_ID]: { test_name: 'Readable Confirm Matter', test_number: 'MAT-READ-4' } },
    });
    renderApp(context);
    // Wait for the reader's own read to resolve the name before confirming.
    fireEvent.click(await screen.findByTestId('cc-lookup'));
    await waitFor(() => expect(screen.getAllByText(/Readable Confirm Matter/).length).toBeGreaterThan(0));
    const apply = applyResolverFields as unknown as jest.Mock;
    apply.mockClear();
    fireEvent.click(screen.getByRole('button', { name: 'Confirm' }));
    await waitFor(() => expect(apply).toHaveBeenCalledTimes(1));

    expect(apply.mock.calls[0][6]).toBe('Readable Confirm Matter');
  });

  it('refresh icon saves + refreshes the form (defensive)', async () => {
    const save = jest.fn().mockResolvedValue(undefined);
    const refresh = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo: jest.fn().mockResolvedValue(undefined) },
      Page: { data: { entity: { getId: () => HOST_ID, save }, refresh } },
    };

    const { context } = buildContext();
    renderApp(context);

    const refreshBtn = await screen.findByTestId('cc-refresh');
    fireEvent.click(refreshBtn);

    await waitFor(() => expect(save).toHaveBeenCalled());
    expect(refresh).toHaveBeenCalledWith(true);
  });

  it('number Link opens the primary regarding record via navigateTo (modal, target 2) from the denorm URL', async () => {
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };

    const { context } = buildContext();
    renderApp(context);

    const numberLink = await screen.findByTestId('cc-record-number');
    fireEvent.click(numberLink);

    await waitFor(() => expect(navigateTo).toHaveBeenCalled());
    const [pageInput, navOptions] = navigateTo.mock.calls[0];
    expect(pageInput).toMatchObject({
      pageType: 'entityrecord',
      entityName: 'sprk_matter',
      entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    });
    expect(navOptions).toMatchObject({ target: 2 });
  });

  it('number Link opens a relative record URL from the denorm field', async () => {
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };

    const { context } = buildContext({
      denorm: {
        number: 'MTR-2025-0001',
        name: 'Acme v. Beta',
        url: '/main.aspx?pagetype=entityrecord&etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
      },
    });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-record-number'));
    await waitFor(() => expect(navigateTo).toHaveBeenCalled());
    expect(navigateTo.mock.calls[0][0]).toMatchObject({
      entityName: 'sprk_matter',
      entityId: 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    });
  });

  it('number Link builds from the row pair when the stored URL is on another origin and names another record (nothing filed)', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
    const PROJECT_ID = 'cccccccc-cccc-cccc-cccc-cccccccccccc';
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };

    const { context } = buildContext({
      denorm: {
        number: 'P-1',
        name: 'Acme',
        // Another org alias, naming the project ...
        url: `https://other-alias.crm.dynamics.com/main.aspx?etn=sprk_project&id=${PROJECT_ID}`,
        // ... while the row's pair is the matter.
        pairId: MATTER_ID,
        pairTypeId: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
      },
      pairTable: 'sprk_matter',
    });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-record-number'));
    await waitFor(() => expect(navigateTo).toHaveBeenCalledTimes(1));
    expect(navigateTo.mock.calls[0][0]).toMatchObject({ entityName: 'sprk_matter', entityId: MATTER_ID });
  });

  it('number Link: a same-origin stored URL that names another record than the row pair — the pair wins', async () => {
    const PAIR_ID = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };
    const { context } = buildContext({
      denorm: {
        number: 'M-1',
        name: 'Acme',
        url: `${window.location.origin}/main.aspx?etn=sprk_project&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`,
        pairId: PAIR_ID,
        pairTypeId: 'dddddddd-dddd-dddd-dddd-dddddddddddd',
      },
      pairTable: 'sprk_matter',
    });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-record-number'));
    await waitFor(() => expect(navigateTo).toHaveBeenCalledTimes(1));
    expect(navigateTo.mock.calls[0][0]).toMatchObject({ entityName: 'sprk_matter', entityId: PAIR_ID });
  });

  it.each([
    [
      'an absolute URL on another host',
      'https://evil.example/main.aspx?etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    ],
    [
      'an absolute URL on another origin (https host vs the page origin)',
      'https://test.crm.dynamics.com/main.aspx?etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
    ],
    [
      'the page host over the other scheme',
      `${window.location.origin.startsWith('https') ? 'http' : 'https'}://${window.location.host}/main.aspx?etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa`,
    ],
    ['a javascript scheme', 'javascript:alert(1)'],
    ['a protocol-relative URL', '//evil.example/main.aspx?etn=sprk_matter&id=aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa'],
  ])('number Link never opens a denorm URL that is %s (nothing filed: no navigation)', async (_label, url) => {
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };

    const { context } = buildContext({ denorm: { number: 'MTR-2025-0001', name: 'Acme v. Beta', url } });
    renderApp(context);

    fireEvent.click(await screen.findByTestId('cc-record-number'));
    await new Promise(resolve => setTimeout(resolve, 50));
    expect(navigateTo).not.toHaveBeenCalled();
  });

  it('hides refresh + lookup icons in read-only mode (title + Row 2 still render)', async () => {
    const { context } = buildContext();
    renderApp(context, /* readOnly */ true);

    await waitFor(() => expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Acme v. Beta'));
    expect(screen.queryByTestId('cc-refresh')).toBeNull();
    expect(screen.queryByTestId('cc-lookup')).toBeNull();
    expect(screen.getByTestId('cc-title')).toBeInTheDocument();
  });

  it('renders the version footer', async () => {
    const { context } = buildContext();
    renderApp(context);
    expect(await screen.findByTestId('cc-footer')).toHaveTextContent('v1.6.1');
  });

  // ── FIX A (task 132 / UAT R5): card sources Number + Name from the primary FILED
  // association, NOT the denorm fields (which the inbound path writes backwards). ──
  it('sources Row 2 Number + Name from the primary filed association when the denorm fields are backwards (inbound)', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
    // Inbound-style bad denorm: the record NUMBER sits in the NAME field, number field null.
    const denorm = { number: null, name: 'LITG-000001', url: null };
    // A filed matter lookup whose formatted value is the REAL matter name.
    const filed = [
      {
        field: 'sprk_regardingmatter',
        entityLogicalName: 'sprk_matter',
        id: MATTER_ID,
        formattedName: 'Synthetic Biotech v Example Inc',
      },
    ];
    // Provenance carries the matter candidate with a RecordNameMatch contributor supplying the NUMBER.
    const provenance = JSON.stringify({
      version: 1,
      direction: 'incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: MATTER_ID,
          reinforcedConfidence: 0.95,
          deterministicConfidence: 0.95,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.95,
              provenance:
                'record-name-match:sprk_matter:where=subject:matched=number:' +
                'name="Token Name":number="TOK-000001":reason="reference number in subject"',
            },
          ],
        },
      ],
      signals: [],
    });

    const { context } = buildContext({
      denorm,
      filed,
      provenance,
      readable: { [MATTER_ID]: { test_name: 'Synthetic Biotech v Example Inc', test_number: 'LITG-000001' } },
    });
    renderApp(context);

    // Name cell = the filed association's real record name (NOT the denorm "LITG-000001").
    await waitFor(() =>
      expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Synthetic Biotech v Example Inc')
    );
    // Number cell = the number the reader's own read returned (never the provenance token's).
    await waitFor(() => expect(screen.getByTestId('cc-record-number')).toHaveTextContent('LITG-000001'));
    expect(document.body.innerHTML).not.toContain('TOK-000001');
    expect(document.body.innerHTML).not.toContain('Token Name');
    // The name field's mislabeled number must NOT appear as the record name.
    expect(screen.getByTestId('cc-record-name')).not.toHaveTextContent('LITG-000001');
  });

  // A filed lookup read without its formatted value carries the GUID as its name. Names are resolved through the reader's
  // own access; when the reader cannot read the record the card shows the written denormalised name, else the type.
  it('a GUID-looking filed name is no name: the card falls back to the denormalised name of the same record', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb1';
    const { context } = buildContext({
      denorm: { number: null, name: 'Written Regarding Name', url: null, pairId: MATTER_ID },
      filed: [{ field: 'sprk_regardingmatter', entityLogicalName: 'sprk_matter', id: MATTER_ID, formattedName: '' }],
      readable: {},
    });
    renderApp(context);

    await waitFor(() => expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Written Regarding Name'));
    expect(screen.getByTestId('cc-card').innerHTML).not.toContain(MATTER_ID);
  });

  it('a GUID-looking filed name with no denormalised name shows the record type, never the GUID', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb2';
    const { context } = buildContext({
      denorm: { number: null, name: null, url: null },
      filed: [{ field: 'sprk_regardingmatter', entityLogicalName: 'sprk_matter', id: MATTER_ID, formattedName: '' }],
      readable: {},
    });
    renderApp(context);

    await waitFor(() => expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Matter'));
    expect(screen.getByTestId('cc-card').innerHTML).not.toContain(MATTER_ID);
  });

  it('a denormalised name of another record than the filed primary is not used: the type label is', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb3';
    const { context } = buildContext({
      denorm: {
        number: null,
        name: 'Other Record Name',
        url: null,
        pairId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbb9',
      },
      filed: [{ field: 'sprk_regardingmatter', entityLogicalName: 'sprk_matter', id: MATTER_ID, formattedName: '' }],
      readable: {},
    });
    renderApp(context);

    await waitFor(() => expect(screen.getByTestId('cc-record-name')).toHaveTextContent('Matter'));
    expect(screen.getByTestId('cc-card').innerHTML).not.toContain('Other Record Name');
    expect(screen.getByTestId('cc-card').innerHTML).not.toContain(MATTER_ID);
  });

  it('number Link opens the filed matter record (filed association entity + id) via navigateTo', async () => {
    const MATTER_ID = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
    const navigateTo = jest.fn().mockResolvedValue(undefined);
    (global as { Xrm?: unknown }).Xrm = {
      WebApi: { retrieveRecord: jest.fn(), retrieveMultipleRecords: jest.fn() },
      Navigation: { navigateTo },
      Page: { data: { entity: { getId: () => HOST_ID } } },
    };

    const denorm = { number: null, name: 'LITG-000001', url: null };
    const filed = [
      {
        field: 'sprk_regardingmatter',
        entityLogicalName: 'sprk_matter',
        id: MATTER_ID,
        formattedName: 'Synthetic Biotech v Example Inc',
      },
    ];
    const provenance = JSON.stringify({
      version: 1,
      direction: 'incoming',
      decision: { status: 'Suggested', autoFiled: false },
      rungsFired: ['RecordNameMatch'],
      candidates: [
        {
          field: 'sprk_regardingmatter',
          targetEntity: 'sprk_matter',
          targetId: MATTER_ID,
          reinforcedConfidence: 0.95,
          deterministicConfidence: 0.95,
          written: false,
          conflict: false,
          contributors: [
            {
              rung: 'RecordNameMatch',
              confidence: 0.95,
              provenance:
                'record-name-match:sprk_matter:where=subject:matched=number:' +
                'name="Token Name":number="TOK-000001":reason="x"',
            },
          ],
        },
      ],
      signals: [],
    });

    const { context } = buildContext({
      denorm,
      filed,
      provenance,
      readable: { [MATTER_ID]: { test_name: 'Synthetic Biotech v Example Inc', test_number: 'LITG-000001' } },
    });
    renderApp(context);

    await waitFor(() => expect(screen.getByTestId('cc-record-number')).toHaveTextContent('LITG-000001'));
    const numberLink = screen.getByTestId('cc-record-number');
    fireEvent.click(numberLink);

    await waitFor(() => expect(navigateTo).toHaveBeenCalled());
    const [pageInput, navOptions] = navigateTo.mock.calls[0];
    expect(pageInput).toMatchObject({
      pageType: 'entityrecord',
      entityName: 'sprk_matter',
      entityId: MATTER_ID,
    });
    expect(navOptions).toMatchObject({ target: 2 });
  });

  // ---------------------------------------------------------------------------
  // spaarkeai-word-add-in-r1 task 158 fix round 1 (finding 3): the Confirm's status change, as the review panel has it.
  // ---------------------------------------------------------------------------
  describe("the Confirm's status change (task 158 fix round 1, finding 3)", () => {
    const statusChange = changeCommunicationStatusViaBff as unknown as jest.Mock;

    async function confirmTheSuggestedMatter(matterId: string): Promise<void> {
      const { context } = buildContext({ provenance: suggestedMatterProvenance(matterId), readable: {} });
      renderApp(context);
      fireEvent.click(await screen.findByTestId('cc-lookup'));
      fireEvent.click(await screen.findByRole('button', { name: 'Confirm' }));
      await waitFor(() => expect(statusChange).toHaveBeenCalledTimes(1));
    }

    beforeEach(() => {
      statusChange.mockReset();
    });

    it("shows the documents the Confirm left behind, in the review panel's words", async () => {
      statusChange.mockResolvedValue({ documentsLeftBehind: 2 });

      await confirmTheSuggestedMatter('dddddddd-dddd-4ddd-8ddd-ddddddddddd1');

      expect(await screen.findByTestId('cc-left-behind-notice')).toHaveTextContent(
        'Confirmed. 2 documents from this email stayed where they were, because you cannot change them.'
      );
      expect(statusChange.mock.calls[0][3]).toBe(100000000);
    });

    it('a 409 refile_unfinished is no refusal: the slot stands confirmed, with the still-filing warning', async () => {
      statusChange.mockResolvedValue({ documentsLeftBehind: null, documentsStillFiling: true });

      await confirmTheSuggestedMatter('dddddddd-dddd-4ddd-8ddd-ddddddddddd2');

      expect(await screen.findByTestId('cc-still-filing-warning')).toHaveTextContent(
        'Confirmed. Some documents from this email are still being filed.'
      );
      await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull());
    });

    it.each([
      [403, 'child_record.denied', 'dddddddd-dddd-4ddd-8ddd-ddddddddd403'],
      [409, 'record_owner.unsettled', 'dddddddd-dddd-4ddd-8ddd-ddddddddd409'],
    ])('a refusal (%i %s) shows the error and rolls the slot back to unconfirmed', async (status, reasonCode, id) => {
      statusChange.mockRejectedValue(new ChildRecordWriteError('The status was refused.', status, reasonCode));

      await confirmTheSuggestedMatter(id);

      expect(await screen.findByText('The status was refused.')).toBeTruthy();
      expect(screen.getByRole('button', { name: 'Confirm' })).toBeTruthy();
      expect(screen.queryByTestId('cc-still-filing-warning')).toBeNull();
    });

    // Task 158 fix round 3 (item 3): the filing written before the refused status stands, so the form and the panel re-read
    // it — as the review panel's onAssociationsChanged does on the same path.
    it('a refused status still refreshes the form and re-reads the record (the filing written before it stands)', async () => {
      statusChange.mockRejectedValue(new ChildRecordWriteError('The status was refused.', 403, 'child_record.denied'));
      // eslint-disable-next-line @typescript-eslint/no-explicit-any
      const pageData = (window as any).Xrm.Page.data;
      const formRefresh = jest.fn().mockResolvedValue(undefined);
      pageData.refresh = formRefresh;
      try {
        const { context, retrieveRecord } = buildContext({
          provenance: suggestedMatterProvenance('dddddddd-dddd-4ddd-8ddd-ddddddddd3a1'),
          readable: {},
        });
        const hostReads = () => retrieveRecord.mock.calls.filter(c => c[0] === 'sprk_communication').length;
        renderApp(context);
        fireEvent.click(await screen.findByTestId('cc-lookup'));
        const confirm = await screen.findByRole('button', { name: 'Confirm' });
        await waitFor(() => expect(hostReads()).toBeGreaterThan(0));
        const readsBefore = hostReads();
        fireEvent.click(confirm);

        expect(await screen.findByText('The status was refused.')).toBeTruthy();
        await waitFor(() => expect(formRefresh).toHaveBeenCalledWith(true));
        await waitFor(() => expect(hostReads()).toBeGreaterThan(readsBefore));
        // Still refused: the slot stays unconfirmed.
        expect(screen.getByRole('button', { name: 'Confirm' })).toBeTruthy();
      } finally {
        delete pageData.refresh;
      }
    });
  });
  // ---------------------------------------------------------------------------
  // spaarkeai-word-add-in-r1 task 158 fix round 3 (item 4): the BFF's 409 refile_unfinished on a FILING write (the
  // Confirm's filing, an Unlink) is no refusal — the change was saved and some of the email's documents are still being
  // filed. The slot stands confirmed (or unlinked), with the warning; a real refusal stays an error.
  // ---------------------------------------------------------------------------
  describe('a filing write the BFF saved with documents still being filed (task 158 fix round 3, item 4)', () => {
    const refile = updateChildRecordViaBff as unknown as jest.Mock;
    const statusChange = changeCommunicationStatusViaBff as unknown as jest.Mock;
    const navProps = discoverNavProps as unknown as jest.Mock;
    const unfinished = () => new ChildRecordWriteError('saved, documents not filed yet', 409, 'refile_unfinished');

    beforeEach(() => {
      refile.mockReset();
      statusChange.mockReset();
      statusChange.mockResolvedValue({ documentsLeftBehind: 0 });
    });

    afterEach(() => {
      refile.mockReset();
      refile.mockResolvedValue(undefined);
      navProps.mockReset();
      navProps.mockResolvedValue([
        { columnName: 'sprk_regardingmatter', navPropName: 'sprk_RegardingMatter', referencedEntity: 'sprk_matter' },
      ]);
    });

    it("the Confirm's filing answered 409 refile_unfinished: the status is advanced and the slot stands confirmed, with the warning", async () => {
      refile.mockRejectedValue(unfinished());
      const { context } = buildContext({
        provenance: suggestedMatterProvenance('dddddddd-dddd-4ddd-8ddd-ddddddddd4a1'),
        readable: {},
      });
      renderApp(context);
      fireEvent.click(await screen.findByTestId('cc-lookup'));
      fireEvent.click(await screen.findByRole('button', { name: 'Confirm' }));

      expect(await screen.findByTestId('cc-still-filing-warning')).toHaveTextContent(
        'Confirmed. Some documents from this email are still being filed.'
      );
      await waitFor(() => expect(statusChange).toHaveBeenCalledTimes(1));
      expect(statusChange.mock.calls[0][3]).toBe(100000000);
      expect(screen.queryByText('saved, documents not filed yet')).toBeNull();
      await waitFor(() => expect(screen.queryByRole('button', { name: 'Confirm' })).toBeNull());
    });

    it("a real refusal of the Confirm's filing (409 record_owner.unsettled) stays an error: no status change, no warning", async () => {
      refile.mockRejectedValue(new ChildRecordWriteError('The filing was refused.', 409, 'record_owner.unsettled'));
      const { context } = buildContext({
        provenance: suggestedMatterProvenance('dddddddd-dddd-4ddd-8ddd-ddddddddd4a2'),
        readable: {},
      });
      renderApp(context);
      fireEvent.click(await screen.findByTestId('cc-lookup'));
      fireEvent.click(await screen.findByRole('button', { name: 'Confirm' }));

      expect(await screen.findByText('The filing was refused.')).toBeTruthy();
      expect(statusChange).not.toHaveBeenCalled();
      expect(screen.queryByTestId('cc-still-filing-warning')).toBeNull();
      expect(screen.getByRole('button', { name: 'Confirm' })).toBeTruthy();
    });

    it('an Unlink answered 409 refile_unfinished is saved, with the warning', async () => {
      refile.mockRejectedValue(unfinished());
      navProps.mockResolvedValue([
        { navPropName: 'sprk_RegardingPerson', columnName: 'sprk_regardingperson', referencedEntity: 'contact' },
      ]);
      const MATTER_ID = 'dddddddd-dddd-4ddd-8ddd-ddddddddd4a3';
      const CONTACT_ID = 'dddddddd-dddd-4ddd-8ddd-ddddddddd4a4';
      const { context } = buildContext({
        denorm: { number: null, name: 'Acme v. Beta', url: null, pairId: MATTER_ID },
        filed: [
          {
            field: 'sprk_regardingmatter',
            entityLogicalName: 'sprk_matter',
            id: MATTER_ID,
            formattedName: 'Acme v. Beta',
          },
          { field: 'sprk_regardingperson', entityLogicalName: 'contact', id: CONTACT_ID, formattedName: 'Pat Doe' },
        ],
        readable: {},
      });
      renderApp(context);
      fireEvent.click(await screen.findByTestId('cc-lookup'));
      await screen.findByRole('dialog');
      fireEvent.click(await screen.findByRole('button', { name: 'Unlink' }));

      expect(await screen.findByTestId('cc-still-filing-warning')).toHaveTextContent(
        'Unlinked. Some documents from this email are still being filed.'
      );
      expect(refile).toHaveBeenCalledWith(expect.anything(), expect.anything(), 'sprk_communication', HOST_ID, {
        'sprk_RegardingPerson@odata.bind': null,
      });
      expect(screen.queryByText('saved, documents not filed yet')).toBeNull();
    });
  });
});
