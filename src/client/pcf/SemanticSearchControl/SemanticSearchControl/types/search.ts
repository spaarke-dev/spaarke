/**
 * TypeScript interfaces for Semantic Search API contract.
 * Matches the BFF API /api/ai/search/semantic endpoint.
 *
 * @see spec.md for API contract details
 */

/**
 * Search scope modes
 * - "all": Search across all documents (standalone search page)
 * - "entity": Auto-detect entity type from form context (resolves to matter/project/invoice/etc.)
 * - "matter", "project", "invoice", "account", "contact": Explicit entity-scoped search
 * - "custom": Custom scope using documentIds (future)
 */
export type SearchScope =
  | 'all'
  | 'entity'
  | 'matter'
  | 'project'
  | 'invoice'
  | 'account'
  | 'contact'
  | 'document'
  | 'custom'
  | (string & {});

/**
 * Search mode for controlling how vector and keyword search are combined.
 * - "hybrid": Reciprocal Rank Fusion of vector + keyword (default)
 * - "vectorOnly": Pure semantic/concept search
 * - "keywordOnly": Pure BM25 keyword search
 */
export type SearchMode = 'hybrid' | 'vectorOnly' | 'keywordOnly';

/**
 * Date range filter
 */
export interface DateRange {
  from: string | null;
  to: string | null;
}

/**
 * Filters applied to semantic search
 */
export interface SearchFilters {
  documentTypes: string[];
  matterTypes: string[];
  dateRange: DateRange | null;
  fileTypes: string[];
  /** Minimum relevance score threshold (0-100). 0 = show all results. */
  threshold: number;
  /** Search mode: hybrid (default), vectorOnly, or keywordOnly */
  searchMode: SearchMode;
  /** When true, only show documents directly associated to the parent record (not semantic matches). */
  associatedOnly?: boolean;
}

/**
 * Pagination and result options
 */
export interface SearchOptions {
  limit: number;
  offset: number;
  includeHighlights: boolean;
  /**
   * Opaque cursor from a previous response's `metadata.nextCursor` (an all-records search, #3422).
   * Sent back unchanged, with offset 0, to get the next page. Omit for the first page and for any
   * search within a record, which pages by `offset`.
   */
  cursor?: string;
}

/**
 * Request body for semantic search API
 */
export interface SearchRequest {
  query: string;
  scope: SearchScope;
  scopeId: string | null;
  filters: SearchFilters;
  options: SearchOptions;
}

/**
 * Single search result from the API
 */
export interface SearchResult {
  documentId: string;
  name: string;
  fileType: string;
  documentType: string;
  matterName: string | null;
  matterId: string | null;
  createdAt: string | null;
  combinedScore: number;
  highlights: string[];
  fileUrl: string;
  recordUrl: string;
  entityLogicalName?: string;
  recordId?: string;
  createdBy: string | null;
  /**
   * Document last-modified timestamp. Populated by FR-BFF-01 (task 050) post-search
   * projection from Dataverse `modifiedon`; falls back to AI Search `updatedAt` upstream.
   * Consumed by the Documents PCF list view for default sort (`modifiedAt DESC`).
   */
  modifiedAt: string | null;
  /**
   * Name of the person who last changed the document (GitHub #3677): the `modifiedby` user when
   * that is a person, else the person in `sprk_modifiedbyperson` (stamped by the BFF on changes a
   * person made), else null — never the BFF application user. Null for a caller who is not an
   * internal user. A person's form edit followed by a system write shows the earlier stamped person
   * (or none). Consumed by the list view "Modified by" column.
   */
  modifiedBy: string | null;
  /**
   * File size in bytes (from BFF SearchResult `fileSize` — `sprk_filesize` via post-search
   * Dataverse enrichment). Plumbed into the DocumentEmailWizard via
   * `IDocumentEmailWizardItem.fileSizeBytes` so the 25 MB attachment-cap warning fires.
   * Null/undefined when the underlying Dataverse field is unset.
   */
  fileSize?: number | null;
  summary: string | null;
  tldr: string | null;
  // NOTE (unified-access-control-r2, task 070): `speFileId` / `driveId` were
  // REMOVED from this contract. `POST /api/ai/search` no longer returns raw
  // SharePoint Embedded pointers to any client — under the broker-only
  // decision, file and AI access go through document-id-keyed BFF routes that
  // carry the standard authorization gate. Do NOT re-add these fields; AI
  // analysis is invoked with `documentId` alone (see DocumentEmailWizard's
  // `runCombinedSummary` → `POST /api/ai/analysis/execute { documentIds }`).
  /**
   * v1.1.50 — Relationship origin tag, used to drive the list-view
   * Relationship + Similarity pill styling (Items 3 + 5).
   *
   * - `'associated'`: result came ONLY from the direct-association
   *   (Dataverse-direct) path — i.e. parent record FK match. Pill label
   *   "Same Matter", green tint badge, similarity column shows no
   *   percentage (the BFF returns 0 score on this path).
   * - `'semantic'`: result came ONLY from the Azure AI Search semantic
   *   path. Pill label "Semantic", brand-colored tint badge, similarity
   *   column shows the combinedScore percentage in a light-yellow pill.
   * - `'both'` (v1.1.51, Item 2): result appeared in BOTH paths during
   *   the client-side `searchUnion` merge — same `documentId` was returned
   *   by the direct-association query AND the semantic AI search.
   *   Relationship pill renders "Same Matter" (canonical, stronger
   *   signal), but the Similarity column STILL surfaces the semantic %
   *   so the user sees the semantic match strength they expected.
   *   Without this tag (the v1.1.50 behavior), the row got tagged
   *   `'associated'` and the semantic % was hidden — which is what UAT
   *   round 6 flagged ("Search documents only return 'Same matter' not
   *   Semantic related").
   *
   * Tagged client-side by `SemanticSearchApiService.searchUnion` after
   * merging both paths; on dedupe (same docId in both), the row is tagged
   * `'both'` (v1.1.51 — was `'associated'` in v1.1.50).
   *
   * When undefined (legacy single-path requests), the UI falls back to
   * inferring from `combinedScore` (zero → associated, >0 → semantic).
   */
  relationship?: 'associated' | 'semantic' | 'both';
}

/**
 * A warning from the search (`metadata.warnings`). Read defensively: the field may be absent, and an entry may be a
 * plain code string.
 */
export interface SearchWarning {
  code: string;
  message?: string;
}

/**
 * Metadata about the search execution
 */
export interface SearchMetadata {
  searchTimeMs: number;
  query: string;
  /**
   * Warnings from the server. `ACCESS_CHECK_UNAVAILABLE` (the check of which documents the caller can open could not
   * run, so rows were withheld) and `PARTIAL_RESULTS` (some rows were withheld) are shown to the user (#3528).
   */
  warnings?: SearchWarning[];
  /**
   * Where the next page starts for a search within a record (send as `options.offset`). Null or
   * absent when there is nothing more to load. Always absent for an all-records search, which
   * returns `nextCursor` instead (#3422).
   */
  nextOffset?: number | null;
  /** All-records search only: send as `options.cursor` (with offset 0) for the next page. Null or absent at the end. */
  nextCursor?: string | null;
  /** True when the server stopped checking for readable results; the client should stop loading (#3422). */
  stoppedEarly?: boolean;
}

/**
 * Response from semantic search API
 */
export interface SearchResponse {
  results: SearchResult[];
  totalCount: number;
  metadata: SearchMetadata;
}

/**
 * Search state for hook management
 */
export type SearchState = 'idle' | 'loading' | 'loadingMore' | 'error' | 'success';

/**
 * Error information
 */
export interface SearchError {
  message: string;
  code?: string;
  retryable: boolean;
}
