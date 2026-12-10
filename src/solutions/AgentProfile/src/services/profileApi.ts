/**
 * Agent profile API client (specialist-legal-agents-contracts-r2 task 031, FR-26): every call the page makes to the BFF routes under
 * `/api/agent-profile` (task 030), through `authenticatedFetch` (ADR-028). The page never writes Dataverse rows itself (ADR-002), and it
 * never re-implements the server's checks: schema, ratchet, version and access decisions are the BFF's, and a refusal is only carried here
 * and shown (`services/refusals.ts`).
 *
 * The wire shapes mirror `AgentProfileView`, `AgentProfileEditableLayer`, `CompiledProfileView` and the write answer of
 * `AgentProfileEndpoints` (camelCase; layers lowercase; tiers by name). `bffBaseUrl` is HOST ONLY; the route is added per call.
 *
 * `authenticatedFetch` THROWS on any non-2xx (`ApiError`, with the parsed ProblemDetails) and on an exhausted 401 (`AuthError`), so every
 * outcome is decided in the `catch` below, through the `@spaarke/auth` guards.
 */

import { isApiError, isAuthFailure, problemOf, type AuthenticatedFetchFn } from '@spaarke/auth';

// ─────────────────────────────────────────────────────────────────────────────
// Wire types
// ─────────────────────────────────────────────────────────────────────────────

export type LayerKind = 'firm' | 'role' | 'person' | 'matter';
/** The two layers a user can write. */
export type EditableKind = 'person' | 'matter';

export interface ProfilePosition {
  topicId: string;
  onBehalfOf: string;
  text: string;
  locked: boolean;
  source: string;
}

/** One layer body (the agent-positions schema). A member the layer does not state is absent. */
export interface LayerBody {
  layer: LayerKind;
  gateFloor?: string;
  allowedTools?: string[];
  allowedModelTiers?: string[];
  defaultModelTier?: string;
  /** Null is tolerated and read as empty. */
  positions: ProfilePosition[] | null;
}

export type FirmChange = 'added' | 'overrides-firm' | 'blocked-by-lock' | 'same-as-firm' | string;

export interface FirmDiffPosition {
  topicId: string;
  onBehalfOf: string;
  change: FirmChange;
}

export interface FirmDiffSet {
  removedFromFirm: string[];
  notInFirmIgnored: string[];
}

export interface FirmDiff {
  /** Null is tolerated and read as empty. */
  positions: FirmDiffPosition[] | null;
  firmGateFloor: string;
  layerGateFloor: string | null;
  /** `not-stated`, `same`, `raises` or `below-firm-ignored`. */
  gateFloorEffect: string;
  tools: FirmDiffSet;
  modelTiers: FirmDiffSet;
  firmDefaultModelTier: string;
  layerDefaultModelTier: string | null;
}

export interface LayerView {
  layer: LayerKind;
  profileId: string;
  versionId: string;
  versionNumber: number;
  editable: boolean;
  body: LayerBody;
  /** Null for the firm layer. */
  diffFromFirm: FirmDiff | null;
}

export interface PositionOverride {
  topicId: string;
  onBehalfOf: string;
  layer: LayerKind;
  replacedLayer: LayerKind;
}

export interface CompiledProfile {
  positions: ProfilePosition[];
  gateFloor: string;
  allowedTools: string[];
  allowedModelTiers: string[];
  defaultModelTier: string;
  layers: LayerKind[];
  overrides: PositionOverride[];
  versionHash: string;
}

export interface VersionSummary {
  versionId: string;
  versionNumber: number;
  active: boolean;
  createdOn: string | null;
  modelTier: string | null;
}

export interface EditableLayer {
  layer: EditableKind;
  /** Null when the layer has never been written. */
  profileId: string | null;
  activeVersionNumber: number | null;
  versions: VersionSummary[];
  versionsTruncated: boolean;
  editable: boolean;
}

export interface ProfileView {
  compiled: CompiledProfile;
  layers: LayerView[];
  editable: EditableLayer[];
}

/** What an import read; set on a written import and on a refusal that came after the file was read. */
export interface ImportInfo {
  positionsRead: number;
  unmappedCount: number;
  unmapped: string[];
  duplicateTopics?: string[];
  sectionFound?: boolean;
}

export interface WriteResult {
  profileId: string;
  versionId: string;
  versionNumber: number;
  compiled: CompiledProfile;
  import: ImportInfo | null;
}

/** One thing the ratchet refused: ids only, never position text. */
export interface RatchetViolation {
  kind: string;
  layer: string;
  subject: string;
  detail?: string;
}

// ─────────────────────────────────────────────────────────────────────────────
// Failures
// ─────────────────────────────────────────────────────────────────────────────

/** Everything the page needs of a failed call, whatever raised it. */
export interface ApiFailure {
  /** HTTP status; 0 when no response arrived. */
  status: number;
  /** The stable `errorCode` of the ProblemDetails (ADR-019), when there is one. */
  errorCode: string | null;
  /** The server's id-only explanation. */
  detail: string | null;
  correlationId: string | null;
  violations: RatchetViolation[];
  importInfo: ImportInfo | null;
  /** True when sign-in failed (an exhausted 401 or no token). */
  signInFailed: boolean;
}

export type ApiResult<T> = { ok: true; value: T } | { ok: false; failure: ApiFailure };

const str = (value: unknown): string | null => (typeof value === 'string' && value.length > 0 ? value : null);

/** Turn whatever `authenticatedFetch` threw into an {@link ApiFailure}. Exported for the tests. */
export function toFailure(err: unknown): ApiFailure {
  if (isApiError(err)) {
    const p = (problemOf(err) ?? {}) as Record<string, unknown>;
    return {
      status: err.status,
      errorCode: str(p.errorCode),
      detail: str(p.detail) ?? str(err.message),
      correlationId: str(p.correlationId),
      violations: Array.isArray(p.violations) ? (p.violations as RatchetViolation[]) : [],
      importInfo: p.import && typeof p.import === 'object' ? (p.import as ImportInfo) : null,
      signInFailed: isAuthFailure(err),
    };
  }
  return {
    status: 0,
    errorCode: null,
    detail: err instanceof Error ? err.message : null,
    correlationId: null,
    violations: [],
    importInfo: null,
    signInFailed: isAuthFailure(err),
  };
}

// ─────────────────────────────────────────────────────────────────────────────
// Client
// ─────────────────────────────────────────────────────────────────────────────

export interface ProfileApi {
  /** The caller's profile, for a matter when one is given. */
  get(matterId?: string): Promise<ApiResult<ProfileView>>;
  /**
   * Writes the person layer, or the matter layer when `matterId` is given. `baseVersion` is the version number the edit was made on, always sent;
   * 0 means the layer had no version yet, so a first write that lost a race to another first write is refused as a conflict.
   */
  put(kind: EditableKind, layer: LayerBody, baseVersion: number, matterId?: string): Promise<ApiResult<WriteResult>>;
  /** A new version copying one of the layer's earlier versions, if the layer is still at `baseVersion`. */
  rollback(kind: EditableKind, versionId: string, baseVersion: number, matterId?: string): Promise<ApiResult<WriteResult>>;
  /** One-way import of the `## House positions` of a legal-profile.md into the person layer, for one side, if the layer is still at `baseVersion`. */
  importPerson(markdown: string, side: string, baseVersion: number): Promise<ApiResult<WriteResult>>;
}

const ROUTE = '/api/agent-profile';

export function createProfileApi(fetchFn: AuthenticatedFetchFn, bffBaseUrl: string): ProfileApi {
  const base = `${bffBaseUrl.replace(/\/+$/, '')}${ROUTE}`;
  const enc = encodeURIComponent;

  async function call<T>(url: string, init?: RequestInit): Promise<ApiResult<T>> {
    try {
      const res = await fetchFn(url, init);
      return { ok: true, value: (await res.json()) as T };
    } catch (err) {
      return { ok: false, failure: toFailure(err) };
    }
  }

  const json = (method: string, body: unknown): RequestInit => ({
    method,
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
  });

  const layerUrl = (kind: EditableKind, matterId: string | undefined, suffix = ''): string =>
    kind === 'matter' && matterId ? `${base}/matter/${enc(matterId)}${suffix}` : `${base}/person${suffix}`;

  return {
    get: matterId => call<ProfileView>(matterId ? `${base}/matter/${enc(matterId)}` : base),
    put: (kind, layer, baseVersion, matterId) =>
      call<WriteResult>(layerUrl(kind, matterId), json('PUT', { layer, baseVersion })),
    rollback: (kind, versionId, baseVersion, matterId) =>
      call<WriteResult>(layerUrl(kind, matterId, '/rollback'), json('POST', { versionId, baseVersion })),
    importPerson: (markdown, side, baseVersion) => call<WriteResult>(`${base}/person/import`, json('POST', { markdown, side, baseVersion })),
  };
}
