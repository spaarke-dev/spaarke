/**
 * Which search a record form gets (#3635).
 *
 * A search within one record works only for the record types the BFF can check access on: matter, project,
 * work assignment and invoice (`AuthorizableEntitySets` in `SemanticSearchAuthorizationFilter.cs`). The BFF
 * refuses every other type with 403 `ENTITY_TYPE_NOT_AUTHORIZABLE`, so on any other form the control must not
 * send that search: it shows "not available" instead of a permission error the user cannot act on.
 *
 * Keep this map in step with the BFF list. A type added there and not here is a search the control does not
 * offer; a type added here and not there is refused by the BFF and shown as "not available".
 *
 * The "not available" state also hides Add Document and "Open in Semantic Search". On the unsupported forms that
 * host the control today (Budget, Event) the upload wizard does not support the record either; on a form it does
 * support (account, contact, communication), placing the control would offer no upload.
 */
import { SearchScope } from '../types';

/**
 * What the control says on a record type search does not support, both when it skips the search and when the BFF
 * refuses one with `ENTITY_TYPE_NOT_AUTHORIZABLE` (the two lists drifted apart).
 */
export const UNSUPPORTED_RECORD_TYPE_MESSAGE = "Document search isn't available for this record type.";

/** The BFF's ProblemDetails `code` for a search within a record type it does not support. */
export const ENTITY_TYPE_NOT_AUTHORIZABLE = 'ENTITY_TYPE_NOT_AUTHORIZABLE';

/**
 * Dataverse table → the search scope the control sends for it. A work assignment keeps the table name as its scope:
 * the BFF accepts it under that name, and Add Document passes the scope on as the parent table.
 */
const SEARCHABLE_RECORD_TABLES: Readonly<Record<string, SearchScope>> = {
  sprk_matter: 'matter',
  sprk_project: 'project',
  sprk_invoice: 'invoice',
  sprk_workassignment: 'sprk_workassignment',
};

/** The search scope for a record of this table, or null when search within that record type is not supported. */
export function searchScopeForRecordTable(logicalName: string | null | undefined): SearchScope | null {
  if (!logicalName) return null;
  return SEARCHABLE_RECORD_TABLES[logicalName.toLowerCase()] ?? null;
}

export interface RecordSearchScope {
  /** The scope the control searches with. */
  scope: SearchScope;
  /**
   * The record the scope is about: the form's record when searching within it, otherwise the configured scope id.
   * Add Document and the full-page viewer use it as the parent record.
   */
  scopeId: string | null;
  /**
   * True on a record form whose table search does not support: the control shows "not available" and sends no
   * search.
   */
  unsupportedRecordType: boolean;
}

/**
 * The scope for the control's host:
 * - on a record form of a supported table: a search within that record, whatever scope is configured;
 * - on a record form of any other table: an all-records search if that is the configured scope (it does not
 *   depend on the record, so the form's record is not passed on as if it were the parent), otherwise not available;
 * - not on a record form: the configured scope and scope id, as before.
 */
export function resolveRecordSearchScope(
  pageEntityTypeName: string | null | undefined,
  pageEntityId: string | null | undefined,
  configuredScope: SearchScope,
  configuredScopeId: string | null = null
): RecordSearchScope {
  if (!pageEntityId) {
    return { scope: configuredScope, scopeId: configuredScopeId, unsupportedRecordType: false };
  }

  const recordScope = searchScopeForRecordTable(pageEntityTypeName);
  if (recordScope) {
    return { scope: recordScope, scopeId: pageEntityId, unsupportedRecordType: false };
  }

  if (configuredScope === 'all') {
    return { scope: 'all', scopeId: configuredScopeId, unsupportedRecordType: false };
  }

  return { scope: configuredScope, scopeId: pageEntityId, unsupportedRecordType: true };
}
