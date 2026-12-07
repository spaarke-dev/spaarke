/**
 * documentsGridHarness — what a test needs to run the REAL shared grid under the record Documents list
 * (spaarke-SPA-external-access-platform-r4 task 023c).
 *
 * `DocumentLibrary` mounts `<ExternalDataGrid configId={RECORD_DOCUMENTS_GRID} rowSource=… rowActions=…>`. The grid loads its
 * configuration and entity metadata through `gridDataverseClient`, so a test substitutes that module with
 * `gridClientModule` (the seam, as every SPA grid test does). The configuration it serves is the COMMITTED file
 * `config/external-record-documents.gridconfiguration.json` (the one task 028 writes live), so a column, label, width or
 * `truncateWithTooltip` change in that file shows up in these tests. The client has no row query: `retrieveMultipleRecords`
 * records the query and throws, because the list's rows come from the host's `rowSource` (the record route), never from FetchXML.
 *
 *   vi.mock('../src/services/gridDataverseClient', async () => (await import('./documentsGridHarness')).gridClientModule());
 *
 * A test that already replaces `<ExternalDataGrid>` with a stand-in (the widget grids that open a record) lets the Documents
 * grid through to the real one with `realExternalDataGrid`.
 */
import { readFileSync } from 'node:fs';
import * as path from 'node:path';
import type { ComponentType } from 'react';
import { vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import { hostGridMetadataFor } from '../src/api/hostGridMetadata';

/** The grid configuration id of the Documents list (the same value `DocumentLibrary` names; a test pins the two together). */
export const DOCUMENTS_GRID_ID = '286be8b4-f96f-4d5a-b1d5-82fd83ca9693';

/** The committed configuration file (repo root `config/`), exactly as task 028 writes it live. */
export const DOCUMENTS_GRID_FILE = JSON.parse(
  readFileSync(path.resolve(__dirname, '../../../../config/external-record-documents.gridconfiguration.json'), 'utf8')
) as { id: string; entity: string; configJson: Record<string, unknown> };

/**
 * The grid configuration id of the record Invoices list (D-25, #2960; the same value `InvoicesSection` names, a test pins the
 * two together) and its committed file. The record Invoices list is a host-row-source grid like the Documents list, so this
 * harness serves it the same way (the name of the file stays: the Documents list came first).
 */
export const INVOICES_GRID_ID = '5697ed77-9be7-431d-b786-ee03d2040e7d';
export const INVOICES_GRID_FILE = JSON.parse(
  readFileSync(path.resolve(__dirname, '../../../../config/external-record-invoices.gridconfiguration.json'), 'utf8')
) as { id: string; entity: string; configJson: Record<string, unknown> };

/**
 * The record Events list's and the invoice Files list's grid configurations (D-25, #2960; the same values `EventsCalendar` and
 * `InvoiceFilesList` name, a test pins them together) and their committed files. Their column metadata is the host's, so this
 * harness answers it from the REAL `hostGridMetadataFor` (what `gridDataverseClient` answers in the app).
 */
export const EVENTS_GRID_ID = '2783b41c-d54c-43e2-82f4-52d2d18ca5fa';
export const EVENTS_GRID_FILE = JSON.parse(
  readFileSync(path.resolve(__dirname, '../../../../config/external-record-events.gridconfiguration.json'), 'utf8')
) as { id: string; entity: string; configJson: Record<string, unknown> };
export const FILES_GRID_ID = '885658af-2ab9-4bd2-be7b-df002ca214b8';
export const FILES_GRID_FILE = JSON.parse(
  readFileSync(path.resolve(__dirname, '../../../../config/external-invoice-files.gridconfiguration.json'), 'utf8')
) as { id: string; entity: string; configJson: Record<string, unknown> };

/**
 * The record Events list's WIDE layout: all eight members of the events DTO as columns (Event, Type, Status, Priority, Due,
 * Assigned to, Description, Added), as the list's configuration was before the owner decision of 2026-12-06 cut the default to
 * Event, Status and Due. A test of the SPA's own cell drawing (type badge, priority, added date, truncation of those cells) serves
 * this with `serveEventsConfig`, because the shared grid has no column chooser to bring those columns back and the committed
 * default does not carry them. It is test data, never a deployed configuration.
 */
const WIDE_EVENT_COLUMNS: ReadonlyArray<readonly [string, string, number]> = [
  ['sprk_name', 'Event', 240],
  ['eventTypeName', 'Type', 140],
  ['sprk_status', 'Status', 120],
  ['sprk_priority', 'Priority', 100],
  ['sprk_duedate', 'Due', 120],
  ['assignedToName', 'Assigned to', 160],
  ['sprk_description', 'Description', 260],
  ['createdon', 'Added', 120],
];
/** The committed Events configuration with its layout replaced by `columns` ([attribute, label, width]); test data, never deployed. */
export function eventsConfigOf(columns: ReadonlyArray<readonly [string, string, number]>): Record<string, unknown> {
  const base = EVENTS_GRID_FILE.configJson as { source: Record<string, unknown>; columns: Record<string, unknown> };
  const cells = columns.map(([name, , width]) => `<cell name="${name}" width="${width}" />`).join('');
  return {
    ...base,
    source: {
      ...base.source,
      layoutXml: `<grid name="result" object="1" jump="sprk_name" select="1" icon="1" preview="1"><row name="result" id="sprk_eventid">${cells}</row></grid>`,
    },
    columns: Object.fromEntries(columns.map(([name, label, width]) => [name, { label, width }])),
  };
}
export const WIDE_EVENTS_CONFIG: Record<string, unknown> = eventsConfigOf(WIDE_EVENT_COLUMNS);

/** The configuration the harness serves for the Events grid id: the committed file's, or a test's own (null = the committed one). */
let eventsConfigOverride: Record<string, unknown> | null = null;
export function serveEventsConfig(config: Record<string, unknown> | null): void {
  eventsConfigOverride = config;
}

/** FetchXML queries the grid ran: none on a host-row-source grid. */
export const gridQueries: string[] = [];

/** Every configuration this harness serves, by id. */
const GRID_FILES = [DOCUMENTS_GRID_FILE, INVOICES_GRID_FILE, EVENTS_GRID_FILE, FILES_GRID_FILE];

/** A stand-in for the Dataverse client behind the grid: configuration + metadata, and no row query. */
export const documentsGridClient = {
  async retrieveRecord(entity: string, id: string): Promise<Record<string, unknown>> {
    const file = entity === 'sprk_gridconfiguration' ? GRID_FILES.find(f => f.id === id) : undefined;
    if (file)
      return {
        sprk_configjson: JSON.stringify(
          file.id === EVENTS_GRID_ID && eventsConfigOverride ? eventsConfigOverride : file.configJson
        ),
      };
    throw new Error(`unexpected retrieveRecord ${entity} ${id}`);
  },
  async retrieveSavedQuery(): Promise<never> {
    throw new Error('the documents grid has no saved query');
  },
  async retrieveSavedQueriesForEntity(): Promise<never[]> {
    return [];
  },
  async retrieveEntityMetadata(entity: string) {
    const hosted = hostGridMetadataFor(entity);
    if (hosted) return hosted;
    if (entity === 'sprk_invoice') {
      // The primary name is `sprk_name`, as live; the list's first layout cell is `sprk_invoicenumber`, which the grid draws as
      // the name link whatever the metadata says (the host sets it to the number, or the name when the number is blank).
      return {
        primaryIdAttribute: 'sprk_invoiceid',
        primaryNameAttribute: 'sprk_name',
        attributes: {
          sprk_invoiceid: { attributeType: 'Uniqueidentifier', isPrimaryId: true },
          sprk_name: { attributeType: 'String', isPrimaryName: true, displayName: 'Name' },
          sprk_invoicenumber: { attributeType: 'String', displayName: 'Invoice Number' },
          sprk_invoicedate: { attributeType: 'DateTime', displayName: 'Invoice Date' },
          statuscode: { attributeType: 'Status', displayName: 'Status Reason' },
          sprk_reviewdetail: { attributeType: 'Picklist', displayName: 'Review Detail' },
          sprk_totalamount: { attributeType: 'Money', displayName: 'Total Amount' },
        },
      };
    }
    if (entity !== 'sprk_document') throw new Error(`unexpected entity metadata ${entity}`);
    return {
      primaryIdAttribute: 'sprk_documentid',
      primaryNameAttribute: 'sprk_documentname',
      attributes: {
        sprk_documentid: { attributeType: 'Uniqueidentifier', isPrimaryId: true },
        sprk_documentname: { attributeType: 'String', isPrimaryName: true, displayName: 'Document Name' },
        sprk_documenttype: { attributeType: 'String', displayName: 'Document Type' },
        createdon: { attributeType: 'DateTime', displayName: 'Created On' },
        // No `sprk_summary`: live sprk_document metadata has none (the real column is `sprk_filesummary`). The AI Summary
        // column is a layout cell only; its values come from the host's rows (the record route's DTO).
      },
    };
  },
  async retrieveMultipleRecords(_entity: string, fetchXml: string): Promise<never> {
    gridQueries.push(fetchXml);
    throw new Error('the documents grid must not run FetchXML: its rows come from the host row source');
  },
};

/** The module a test substitutes for `../src/services/gridDataverseClient`. */
export function gridClientModule(): { gridDataverseClient: typeof documentsGridClient } {
  return { gridDataverseClient: documentsGridClient };
}

/** The real `<ExternalDataGrid>` (for a stand-in that lets the Documents grid through). */
export async function realExternalDataGrid(): Promise<ComponentType<Record<string, unknown>>> {
  const actual = await vi.importActual<{ ExternalDataGrid: ComponentType<Record<string, unknown>> }>(
    '../src/widgets/ExternalDataGrid'
  );
  return actual.ExternalDataGrid;
}

/**
 * A stand-in for <ExternalDataGrid> that lets the Documents list's grid through to the real one and gives every other grid
 * (the widget grids that open a record) the stand-in. For vi.mock('../src/widgets/ExternalDataGrid', ...) factories:
 *   ExternalDataGrid: await documentsGridOr(props => ...stand-in...)
 */
export async function documentsGridOr<P extends { configId: string }>(
  Standin: ComponentType<P>
): Promise<ComponentType<P>> {
  const Real = await realExternalDataGrid();
  const R = await import('react');
  const Grid = (props: P) =>
    props.configId === DOCUMENTS_GRID_ID ||
    props.configId === INVOICES_GRID_ID ||
    props.configId === EVENTS_GRID_ID ||
    props.configId === FILES_GRID_ID
      ? R.createElement(Real, props as unknown as Record<string, unknown>)
      : R.createElement(Standin, props);
  return Grid;
}

/**
 * The grid body row of a document, by the name shown in its Name cell (waits for the grid to load and the row to draw). The
 * same lookup finds an invoice by the label in its Invoice cell (its number, or its name when it has no number).
 */
export async function documentRow(name: string): Promise<HTMLElement> {
  const link = await screen.findByRole('button', { name }, { timeout: 15000 });
  const row = link.closest('[role="row"]');
  if (!row) throw new Error(`"${name}" is not inside a grid row`);
  return row as HTMLElement;
}

/**
 * What each Documents row action's accessible name looks like: the grid names it for its row (D-26, #2961), so no two rows
 * have identical buttons. The tooltip is still the short label.
 */
const ROW_ACTION_NAME: Record<string, RegExp> = {
  Download: /^Download(\s|$)/,
  'Version history': /^View version history(\s|$)/,
  Delete: /^Delete(\s|$)/,
};

/** A row action by its short label: `Download`, `Version history`, `Delete` (matched by its per-row accessible name). */
export const rowAction = (row: HTMLElement, label: string): HTMLElement | null =>
  within(row).queryByRole('button', { name: ROW_ACTION_NAME[label] ?? label });

/**
 * jsdom has no layout: makes `el` report content wider than its box, so the grid's truncated cell (`TruncatedCellText`) counts it
 * as cut off and shows its tooltip. A cell that is not given this fits, and shows none.
 */
export function reportCutOff(el: HTMLElement): void {
  Object.defineProperty(el, 'scrollWidth', { configurable: true, value: 500 });
  Object.defineProperty(el, 'clientWidth', { configurable: true, value: 100 });
}
