/**
 * RECORD_TEMPLATES — the per-type record template configs (spaarke-SPA-external-access-platform-r4 task 003, FR-01).
 *
 * Left, right and full are the spec FR-01 table, with D-25 (owner decision 2026-12-11) moving Events out of the narrow right
 * column into a Full-width row below both columns, so its list keeps every column. The actions are FR-01's, placed per the
 * owner's E2E directive (2026-11-12, task 009): each create action lives in its own section's header; the header toolbar
 * keeps the record-level actions.
 *
 * | Type             | Left (66%)                       | Right (34%)              | Full width (below)  | Toolbar                                  | Section actions                                           |
 * |------------------|----------------------------------|--------------------------|---------------------|------------------------------------------|-----------------------------------------------------------|
 * | Matter           | Information, Documents, Invoices | Messages                 | Events              | Refresh, Copy link                       | Documents: Upload; Invoices: Submit invoice; Messages: New message; Events: Add event |
 * | Project (D-53)   | Information, Documents, Invoices, Contacts | Messages       | Events              | Refresh, Copy link                       | As a Matter, plus Contacts: Invite user (Collaborate and Full Access only) |
 * | Work assignment  | Information, Documents           | Messages                 | Events              | Refresh, Submit invoice, Copy link       | Documents: Upload; Messages: New message; Events: Add event |
 * | Invoice          | Information, Outcome, Files      | Messages                 | —                   | Refresh, Copy link                       | Messages: New message (Files is read-only)                |
 * | Service request  | Information, Documents           | Messages                 | —                   | Refresh, Copy link, Delete request       | Documents: Upload; Messages: New message                  |
 * | Document         | Information, Preview             | —                        | —                   | Refresh, Download, Copy link             | —                                                         |
 * | Event (task 015) | Information                      | —                        | —                   | Refresh, Edit, Change status, Copy link, Delete | —                                                  |
 *
 * Submit invoice (task 010, owner 2026-11-12) sits in the Invoices section's header (`sectionActions.invoices`) and opens
 * as a modal over the record. A Work assignment has no Invoices section (`sprk_invoice` has no work-assignment lookup), so it
 * keeps the action in the header toolbar; the action host and the modal are the same either way.
 *
 * HEADER FACTS come only from the entity's existing read fields (`RECORD_DETAIL_ENTITIES`), so they add no column and no
 * read. The prototype's other facts have no data source today and are left out (POML escalation 2, FR-18 / task 031 owns
 * new columns): Matter "Responsible attorney" and "Last modified" (not in the matter read), Project "Project lead".
 *
 * Tabs are off for every type (owner 2026-11-08).
 */
import { EMPTY_VALUE, formatDetailValue, type DetailRecord } from '../detail/RecordDetailFields';
import { reviewDetailSecondaryLine } from './reviewDetail';
import type { RecordTemplateConfig, RecordToolbarActionId } from './recordTemplate.types';

/**
 * Matter, Project and Work assignment offer the same section actions (FR-01, task 009) and the same Submit invoice (task
 * 010). A Matter and a Project show Submit invoice in their Invoices section; a Work assignment has no such section, so
 * its toolbar lists it.
 */
const ROOT_SECTION_ACTIONS: NonNullable<RecordTemplateConfig['sectionActions']> = {
  documents: ['upload'],
  messages: ['newMessage'],
  tasksEvents: ['addEvent'],
};
const INVOICING_ROOT_TOOLBAR: readonly RecordToolbarActionId[] = ['refresh', 'copyLink'];
const INVOICING_ROOT_SECTION_ACTIONS: NonNullable<RecordTemplateConfig['sectionActions']> = {
  ...ROOT_SECTION_ACTIONS,
  invoices: ['submitInvoice'],
};
const WORK_ASSIGNMENT_TOOLBAR: readonly RecordToolbarActionId[] = ['refresh', 'submitInvoice', 'copyLink'];

export const RECORD_TEMPLATES: Readonly<Record<string, RecordTemplateConfig>> = {
  sprk_project: {
    entity: 'sprk_project',
    label: 'Project',
    titleNumberAttribute: 'sprk_projectnumber',
    nameAttribute: 'sprk_projectname',
    headerFacts: [
      { attribute: 'statuscode', label: 'Status' },
      { attribute: 'modifiedon', label: 'Last modified', kind: 'date' },
    ],
    // D-53 (#3469): Contacts replaces the retired Project page's Contacts tab (contacts, the access the caller issued, Invite user).
    left: ['information', 'documents', 'invoices', 'contacts'],
    right: ['messages'],
    // D-25 (owner decision 2026-12-11): the Events list sits in a full-width row below both columns, with every column.
    full: ['tasksEvents'],
    toolbar: INVOICING_ROOT_TOOLBAR,
    sectionActions: { ...INVOICING_ROOT_SECTION_ACTIONS, contacts: ['invite'] },
  },
  sprk_matter: {
    entity: 'sprk_matter',
    label: 'Matter',
    titleNumberAttribute: 'sprk_matternumber',
    nameAttribute: 'sprk_mattername',
    headerFacts: [{ attribute: 'statuscode', label: 'Status' }],
    left: ['information', 'documents', 'invoices'],
    right: ['messages'],
    // D-25 (owner decision 2026-12-11): the Events list sits in a full-width row below both columns, with every column.
    full: ['tasksEvents'],
    toolbar: INVOICING_ROOT_TOOLBAR,
    sectionActions: INVOICING_ROOT_SECTION_ACTIONS,
  },
  sprk_workassignment: {
    entity: 'sprk_workassignment',
    label: 'Work assignment',
    titleNumberAttribute: 'sprk_workassignmentnumber',
    nameAttribute: 'sprk_name',
    headerFacts: [
      { attribute: 'statuscode', label: 'Status' },
      { attribute: 'sprk_priority', label: 'Priority' },
      { attribute: 'sprk_responseduedate', label: 'Response due', kind: 'date' },
    ],
    left: ['information', 'documents'],
    right: ['messages'],
    // D-25 (owner decision 2026-12-11): the Events list sits in a full-width row below both columns, with every column.
    full: ['tasksEvents'],
    toolbar: WORK_ASSIGNMENT_TOOLBAR,
    sectionActions: ROOT_SECTION_ACTIONS,
  },
  sprk_invoice: {
    entity: 'sprk_invoice',
    label: 'Invoice',
    titleNumberAttribute: 'sprk_invoicenumber',
    nameAttribute: 'sprk_name',
    headerFacts: [
      // R4 task 020 (FR-11): the status fact's secondary line is the Review detail, only while the invoice is In Review.
      { attribute: 'statuscode', label: 'Status', secondary: reviewDetailSecondaryLine },
      { attribute: 'sprk_totalamount', label: 'Total amount', kind: 'money' },
      { attribute: 'sprk_invoicedate', label: 'Invoice date', kind: 'date' },
    ],
    left: ['information', 'outcome', 'files'],
    right: ['messages'],
    toolbar: ['refresh', 'copyLink'],
    sectionActions: { messages: ['newMessage'] },
  },
  sprk_servicerequest: {
    entity: 'sprk_servicerequest',
    label: 'Service request',
    titleNumberAttribute: 'sprk_servicerequestnumber',
    nameAttribute: 'sprk_name',
    headerFacts: [
      { attribute: 'statuscode', label: 'Status' },
      { attribute: 'sprk_requestedby', label: 'Requested by', kind: 'lookup' },
      { attribute: 'createdon', label: 'Created', kind: 'date' },
    ],
    left: ['information', 'documents'],
    right: ['messages'],
    // `delete` is "Delete request", shown to the requester only (task 005/006 wire it; R3 `ServiceRequestActions`).
    toolbar: ['refresh', 'copyLink', 'delete'],
    sectionActions: { documents: ['upload'], messages: ['newMessage'] },
  },
  sprk_document: {
    entity: 'sprk_document',
    label: 'Document',
    // A document has no number column: the title is "Document {name}".
    titleNumberAttribute: null,
    nameAttribute: 'sprk_documentname',
    headerFacts: [
      { attribute: 'sprk_documenttype', label: 'Type' },
      { attribute: 'createdon', label: 'Created', kind: 'date' },
    ],
    left: ['information', 'preview'],
    right: [],
    toolbar: ['refresh', 'download', 'copyLink'],
  },
  // R4 task 015 (FR-36, owner Q-5 to Q-7): an event opens from an Events row (a child record over the record it is listed on)
  // and from `?record=event:{id}`. No number column: the title is "Event {name}". Edit and Change status are action hosts
  // (`actions/EventEditAction.tsx`, `EventStatusAction.tsx`), each offered only on the BFF's own per-event answers; Delete is the
  // event delete host (creator only).
  sprk_event: {
    entity: 'sprk_event',
    label: 'Event',
    titleNumberAttribute: null,
    nameAttribute: 'sprk_name',
    headerFacts: [
      { attribute: 'sprk_eventtype', label: 'Type' },
      { attribute: 'statuscode', label: 'Status' },
      { attribute: 'sprk_duedate', label: 'Due date', kind: 'date' },
    ],
    left: ['information'],
    right: [],
    toolbar: ['refresh', 'edit', 'changeStatus', 'copyLink', 'delete'],
  },
};

/** Every action id a config lists: its toolbar's, then its sections' (task 009). */
export function recordActionIdsOf(config: RecordTemplateConfig): RecordToolbarActionId[] {
  const sectionIds = Object.values(config.sectionActions ?? {}).flatMap(ids => [...(ids ?? [])]);
  return [...config.toolbar, ...sectionIds];
}

/**
 * The secondary toolbar actions (task 048, FR-32): at phone width they move into the RecordCommandBar's "More actions"
 * menu, and the rest (Refresh and the type's own primary action: Download, Submit invoice, Edit) stay inline. Wider
 * layouts show every action inline, as before. Keyed by action id, never by entity.
 */
export const PHONE_OVERFLOW_ACTIONS: ReadonlySet<RecordToolbarActionId> = new Set<RecordToolbarActionId>([
  'copyLink',
  'changeStatus',
  'delete',
  'history',
]);

/**
 * The visible label and the tooltip (= accessible name) of each record action (toolbar or section header). The tooltip contains the label (WCAG 2.5.3
 * label in name). Keyed by action id, never by entity.
 */
export const RECORD_ACTION_TEXT: Readonly<Record<RecordToolbarActionId, { label: string; tooltip: string }>> = {
  refresh: { label: 'Refresh', tooltip: 'Refresh' },
  upload: { label: 'Upload', tooltip: 'Upload documents' },
  newMessage: { label: 'New message', tooltip: 'New message' },
  addEvent: { label: 'Add event', tooltip: 'Add event' },
  submitInvoice: { label: 'Submit invoice', tooltip: 'Submit invoice' },
  copyLink: { label: 'Copy link', tooltip: 'Copy link' },
  expandSection: { label: 'Expand', tooltip: 'Expand section' },
  download: { label: 'Download', tooltip: 'Download file' },
  delete: { label: 'Delete', tooltip: 'Delete request' },
  history: { label: 'History', tooltip: 'Version history' },
  send: { label: 'Send', tooltip: 'Send' },
  edit: { label: 'Edit', tooltip: 'Edit event' },
  changeStatus: { label: 'Change status', tooltip: 'Change status' },
  // R4 D-53 (#3469): the project's Contacts section header (Collaborate and Full Access callers only).
  invite: { label: 'Invite user', tooltip: 'Invite user' },
};

/**
 * The modal title for a read row (owner 2026-11-08: title = type + number): "{label} {number}"; with no number,
 * "{label} {name}"; with neither (or no row yet), "{label}".
 */
export function recordTemplateTitle(config: RecordTemplateConfig, record: DetailRecord | null): string {
  if (record) {
    for (const attribute of [config.titleNumberAttribute, config.nameAttribute]) {
      if (!attribute) continue;
      const text = recordText(record, attribute);
      if (text) return `${config.label} ${text}`;
    }
  }
  return config.label;
}

/** A column's display text, trimmed; `null` when it is empty or only whitespace (so it never makes a blank title). */
export function recordText(record: DetailRecord, attribute: string): string | null {
  const text = formatDetailValue(record, { attribute }).trim();
  return text && text !== EMPTY_VALUE ? text : null;
}

/** The template for an entity, or `undefined` when the entity has none (no own-property lookups through the prototype). */
export function getRecordTemplate(entityName: string | undefined): RecordTemplateConfig | undefined {
  if (!entityName) return undefined;
  return Object.prototype.hasOwnProperty.call(RECORD_TEMPLATES, entityName) ? RECORD_TEMPLATES[entityName] : undefined;
}
