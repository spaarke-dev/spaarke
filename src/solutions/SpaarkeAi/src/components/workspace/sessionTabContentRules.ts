/**
 * sessionTabContentRules — what a copy of an open tab may hold: the general title and the permitted members per widget type.
 *
 * The browser's own copies (the tab snapshot and the Compose run state in localStorage) hold only what this table permits. The
 * table is the same as the server's (`Services/Ai/Sessions/SessionTabContentRules.cs`); `sessionTabContentRules.test.ts` reads
 * that file and fails when the two differ. The forms are data, not functions, so that test can compare them.
 *
 * The text of an unsaved Compose draft (`compose.draft.html`) is not in the table. Callers that hold the only copy of a draft
 * keep it with {@link unsavedDraftHtmlOf} and {@link withDraftHtml}.
 */

// ---------------------------------------------------------------------------
// Forms
// ---------------------------------------------------------------------------

/** Text that must match a pattern. The names and patterns are the server's. */
export const PATTERN_FORMS = {
  DriveItemId: /^[A-Z0-9]{20,64}$/,
  DriveId: /^b![A-Za-z0-9_-]{20,200}$/,
  LedgerRef: /^(loop|[0-9a-fA-F-]{32,36})@t[0-9]{1,6}$/,
  RegistryKey: /^[a-z0-9]{1,24}([-_][a-z0-9]{1,24}){0,3}$/,
} as const;

export const MAX_SEARCH_TEXT_LENGTH = 500;
export const MAX_LABEL_LENGTH = 100;
export const MAX_LIST_ITEMS = 50;

export type MemberForm =
  | keyof typeof PATTERN_FORMS
  | 'Id'
  | 'SearchText'
  | 'SearchLabel'
  | 'Day'
  | 'Instant'
  | 'Flag'
  | { oneOf: readonly string[] }
  | { listOf: MemberForm }
  | { wholeNumber: readonly [min: number, max: number] }
  | { members: Readonly<Record<string, MemberForm>> };

export interface TabRow {
  /** The title shown for every tab of the type until its content has loaded. */
  title: string;
  members: Readonly<Record<string, MemberForm>>;
  /** The tab holds a generated result, which is not kept. */
  generated?: true;
}

const KIND: MemberForm = { oneOf: ['Summary', 'DocumentViewer', 'Dashboard', 'Table', 'Email'] };

const WIZARD_ID: MemberForm = {
  oneOf: [
    'create-matter',
    'create-project',
    'create-analysis',
    'document-upload',
    'search-select',
    'find-similar',
    'email-compose',
    'meeting-schedule',
  ],
};

const RECORD_TYPE: MemberForm = {
  oneOf: [
    'sprk_matter',
    'sprk_project',
    'sprk_invoice',
    'sprk_workassignment',
    'sprk_document',
    'sprk_event',
    'sprk_communication',
    'sprk_analysis',
    'sprk_organization',
    'account',
    'contact',
    'systemuser',
  ],
};

const COMPOSE: MemberForm = {
  members: {
    sprkDocumentId: 'Id',
    speDriveItemId: 'DriveItemId',
    speDriveId: 'DriveId',
    upload: { members: { sessionId: 'Id', sessionFileId: 'Id' } },
    draft: { members: { ledgerRef: 'LedgerRef', sessionId: 'Id' } },
    activeWorkType: { oneOf: ['agreement-analysis', 'legal-research'] },
    subDomain: 'RegistryKey',
    composeSessionId: 'Id',
    analysisId: 'Id',
    autoRunReview: 'Flag',
    reviewDepth: { oneOf: ['quick', 'thorough'] },
  },
};

// ---------------------------------------------------------------------------
// The table
// ---------------------------------------------------------------------------

const row = (title: string, members: Record<string, MemberForm> = {}): TabRow => ({
  title,
  members: { ...members, kind: KIND },
});

const generated = (title: string, members: Record<string, MemberForm> = {}): TabRow => ({
  ...row(title, members),
  generated: true,
});

const list = (title: string): TabRow =>
  row(title, { configId: 'Id', pageSize: { wholeNumber: [1, 5000] }, availableViews: { listOf: 'Id' } });

const wizard = (title: string, members: Record<string, MemberForm> = {}): TabRow =>
  row(title, { wizardId: WIZARD_ID, initialStepIndex: { wholeNumber: [0, 50] }, sessionId: 'Id', ...members });

export const SESSION_TAB_ROWS: Readonly<Record<string, TabRow>> = {
  workspace: row('Workspace', { layoutId: 'Id', compose: COMPOSE }),
  compose: row('Compose', { compose: COMPOSE }),

  'document-viewer': row('Document Viewer', {
    documentId: 'Id',
    fileId: 'Id',
    sessionId: 'Id',
    documentIds: { listOf: 'Id' },
  }),
  'redline-viewer': row('Document Comparison', { documentId1: 'Id', documentId2: 'Id' }),
  email: row('Email', { emlDocumentId: 'Id', threadId: 'Id' }),

  'documents-list': list('Documents'),
  'matters-list': list('Matters'),
  'projects-list': list('Projects'),
  'invoices-list': list('Invoices'),
  'work-assignments-list': list('Work Assignments'),
  'my-tasks-list': list('My Tasks'),
  'analysis-hub': list('Analysis'),
  'matters-dashboard': row('Matters Report', { dashboardId: { oneOf: ['matters-dashboard'] } }),
  docketing: row('Docketing'),
  'docket-review-queue': row('Docket review queue'),
  'docket-timeline': row('Docket timeline', { rightId: 'Id', familyId: 'Id' }),
  'communications-list': row('Messages'),
  'communications-reconciliation': row('Reconciliation'),
  worklist: row('Worklist'),
  'ontology-admin': row('Ontology admin'),

  'create-matter-wizard': wizard('Create Matter Wizard'),
  'create-project-wizard': wizard('Create New Project'),
  'create-analysis-wizard': row('Create Analysis', { wizardId: WIZARD_ID }),
  'document-upload-wizard': wizard('Upload Documents'),
  'search-select-wizard': wizard('Search & Select', { entityType: RECORD_TYPE }),
  'find-similar-wizard': wizard('Find Similar Documents', { documentId: 'Id', containerId: 'DriveId' }),
  'email-compose': wizard('Send Email'),
  'meeting-schedule': wizard('Schedule Meeting'),

  'search-criteria-result': row('Search Criteria', {
    query: 'SearchText',
    domain: { oneOf: ['documents', 'matters', 'projects', 'invoices'] },
    documentTypes: { listOf: 'SearchLabel' },
    fileTypes: { listOf: 'SearchLabel' },
    matterTypes: { listOf: 'SearchLabel' },
    documentType: 'SearchLabel',
    fileType: 'SearchLabel',
    matterType: 'SearchLabel',
    dateFrom: 'Day',
    dateTo: 'Day',
    dateRange: { oneOf: ['off', 'last7', 'last30', 'last90', 'custom'] },
    capturedAt: 'Instant',
  }),

  SearchResults: generated('Search Results', { query: 'SearchText' }),
  'structured-output-stream': generated('Structured AI Output'),
  BudgetDashboard: generated('Budget Dashboard'),
  AnalysisEditor: generated('Analysis Editor'),
  ContractComparison: generated('Contract Comparison'),
  StatusSummary: generated('Status Summary'),
  Recommendation: generated('Recommendations'),
  ActionPlan: generated('Action Plan'),
};

const rowOf = (widgetType: string): TabRow | undefined =>
  Object.prototype.hasOwnProperty.call(SESSION_TAB_ROWS, widgetType) ? SESSION_TAB_ROWS[widgetType] : undefined;

/** The general title of a widget type, or undefined for a type without a row. */
export function generalTitleOf(widgetType: string): string | undefined {
  return rowOf(widgetType)?.title;
}

/** The tab holds a generated result, which is not kept. */
export function isGeneratedType(widgetType: string): boolean {
  return rowOf(widgetType)?.generated === true;
}

// ---------------------------------------------------------------------------
// Applying a row
// ---------------------------------------------------------------------------

type JsonObject = Record<string, unknown>;

const GUID = /^(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|\{[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\}|\([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\))$/i;
const INSTANT = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/;

const asObject = (value: unknown): JsonObject | undefined =>
  value !== null && typeof value === 'object' && !Array.isArray(value) ? (value as JsonObject) : undefined;

const isDay = (value: string): boolean => {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const parsed = new Date(`${value}T00:00:00Z`);
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().startsWith(value);
};

function textHasForm(value: string, form: string): boolean {
  switch (form) {
    case 'Id':
      return GUID.test(value) && /[1-9a-f]/i.test(value);
    case 'SearchText':
      return value.length <= MAX_SEARCH_TEXT_LENGTH;
    case 'SearchLabel':
      return value.length <= MAX_LABEL_LENGTH;
    case 'Day':
      return isDay(value);
    case 'Instant':
      return value.length <= 40 && INSTANT.test(value) && !Number.isNaN(Date.parse(value));
    default:
      return form in PATTERN_FORMS && PATTERN_FORMS[form as keyof typeof PATTERN_FORMS].test(value);
  }
}

/** `value` in its permitted form, or undefined when it does not have that form. */
function applyForm(value: unknown, form: MemberForm): unknown {
  if (form === 'Flag') return typeof value === 'boolean' ? value : undefined;
  if (typeof form === 'string') {
    return typeof value === 'string' && value.length > 0 && textHasForm(value, form) ? value : undefined;
  }
  if ('oneOf' in form) return typeof value === 'string' && form.oneOf.includes(value) ? value : undefined;
  if ('listOf' in form) {
    if (!Array.isArray(value)) return undefined;
    const kept = value
      .slice(0, MAX_LIST_ITEMS)
      .map((item) => applyForm(item, form.listOf))
      .filter((item) => item !== undefined);
    return kept.length > 0 ? kept : undefined;
  }
  if ('wholeNumber' in form) {
    const [min, max] = form.wholeNumber;
    return Number.isInteger(value) && (value as number) >= min && (value as number) <= max ? value : undefined;
  }
  const element = asObject(value);
  return element ? keepMembers(element, form.members) : undefined;
}

function keepMembers(element: JsonObject, members: Readonly<Record<string, MemberForm>>): JsonObject | undefined {
  const kept: JsonObject = {};
  for (const [name, form] of Object.entries(members)) {
    const value = applyForm(element[name], form);
    if (value !== undefined) kept[name] = value;
  }
  return Object.keys(kept).length > 0 ? kept : undefined;
}

/**
 * The permitted members of a tab's data, or null when none is left or the type has no row. A type without members of its own
 * keeps an empty object: its widget opens without data.
 */
export function reduceTabData(widgetType: string, widgetData: unknown): JsonObject | null {
  const data = asObject(widgetData);
  const row = rowOf(widgetType);
  if (!data || !row) return null;
  const hasOwnMembers = row.generated === true || Object.keys(row.members).some((name) => name !== 'kind');
  return keepMembers(data, row.members) ?? (hasOwnMembers ? null : {});
}

// ---------------------------------------------------------------------------
// The unsaved Compose draft
// ---------------------------------------------------------------------------

const isPresent = (value: unknown): boolean =>
  value !== undefined && value !== null && !(typeof value === 'string' && value.trim().length === 0);

/**
 * The text of an unsaved Compose draft in a tab's data, or null. A draft that names a document, storage ids or a session ledger
 * entry is loaded from there, so its text is not an unsaved one. A document named by something that is not an id cannot be loaded.
 */
export function unsavedDraftHtmlOf(widgetType: string, widgetData: unknown): string | null {
  if (!rowOf(widgetType)?.members.compose) return null;
  const compose = asObject(asObject(widgetData)?.compose);
  const draft = asObject(compose?.draft);
  if (!compose || !draft || typeof draft.html !== 'string' || draft.html.length === 0) return null;
  const isSavedElsewhere =
    applyForm(compose.sprkDocumentId, 'Id') !== undefined ||
    [compose.speDriveItemId, compose.speDriveId, draft.ledgerRef].some(isPresent);
  return isSavedElsewhere ? null : draft.html;
}

/** The session whose ledger holds the drafted text a tab was opened with, or null. */
export function ledgerSessionOf(widgetData: unknown): string | null {
  const draft = asObject(asObject(asObject(widgetData)?.compose)?.draft);
  return isPresent(draft?.ledgerRef) && typeof draft?.sessionId === 'string' ? draft.sessionId : null;
}

/** The session of the upload a tab was opened with, or null. */
export function uploadSessionOf(widgetData: unknown): string | null {
  const upload = asObject(asObject(asObject(widgetData)?.compose)?.upload);
  return typeof upload?.sessionId === 'string' ? upload.sessionId : null;
}

/** The tab was opened with a drafted text or an upload of session `sessionId`. */
export function isOpenedFrom(widgetData: unknown, sessionId: string): boolean {
  return ledgerSessionOf(widgetData) === sessionId || uploadSessionOf(widgetData) === sessionId;
}

/** A tab's data with `html` as its unsaved draft text. */
export function withDraftHtml(widgetData: JsonObject | null, html: string): JsonObject {
  const compose = asObject(widgetData?.compose);
  return { ...widgetData, compose: { ...compose, draft: { ...asObject(compose?.draft), html } } };
}
