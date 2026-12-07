/**
 * ConnectionsWriteHandler — the SOLE write path inside the CommunicationConnections PCF.
 *
 * Wraps `PolymorphicResolverService.applyResolverFields` from `@spaarke/ui-components`
 * exactly as the RegardingResolver PCF's `ResolverWriteHandler` does. The PCF NEVER
 * reimplements the ADR-024 / FR-13 mutual-exclusivity or field-write logic — this
 * module is a thin coordinator that discovers nav-props, looks up the catalog entry,
 * and delegates the SET path to `applyResolverFields` (§11 reuse; no new regarding
 * mechanism).
 *
 * FR-22: zero entity-specific code branches. The host entity is a parameter
 * (`hostEntity`, from the manifest `entity` input, default `sprk_communication`);
 * every Dataverse logical name comes from the shared `TODO_REGARDING_CATALOG`.
 *
 * Beyond the shared regarding write, this handler adds two host-record field
 * updates that are NOT regarding logic:
 *   - `advanceAssociationStatus` → set `sprk_associationstatus` to Resolved once
 *     all review slots are confirmed. Task 158 part 3c (owner ruling 2): through the
 *     BFF's filing route with a status-only body ({@link bffAssociationStatus}), never
 *     `webApi.updateRecord` — Resolved files the email's documents with it.
 *   - `persistOverrideReason` → write a reviewer's override reason back into the
 *     `sprk_associationprovenance` JSON as a feedback signal (NO learning loop).
 *
 * @see .claude/adr/ADR-024-polymorphic-resolver-pattern.md
 * @see src/client/pcf/RegardingResolver/RegardingResolver/handlers/ResolverWriteHandler.ts (parent pattern)
 */

import {
  applyResolverFields,
  cleanGuid,
  discoverNavProps,
  findRegardingCatalogEntry,
  updateChildRecordViaBff,
  changeCommunicationStatusViaBff,
  nullRecordNumberWhenTargetHasNone,
  TODO_REGARDING_CATALOG,
  _resetNavPropCacheForTests as _resetSharedNavPropCacheForTests,
  type INavPropEntry,
  type IPolymorphicWebApi,
  type IRegardingSelection,
  type ITodoRegardingTargetCatalogEntry,
} from '@spaarke/ui-components';
import type { AuthenticatedFetchFn } from '@spaarke/auth';

// `sprk_associationstatus` = Resolved (task 002 verified integer).
const ASSOCIATION_STATUS_RESOLVED = 100000000;

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

// The selection shape is shared with the RegardingResolver handler (one definition, in ui-components).
export type { IRegardingSelection };

export interface IResolverWriteContext {
  /** WebApi instance (Xrm.WebApi-compatible — context.webAPI from PCF). */
  webApi: IPolymorphicWebApi & {
    updateRecord: (entityLogicalName: string, id: string, data: Record<string, unknown>) => Promise<unknown>;
  };
  /** Host entity logical name from the manifest `entity` input property. FR-22 lever. */
  hostEntity: string;
  /** Host record GUID. Empty / undefined when the form is creating a new record. */
  hostRecordId?: string;
  /**
   * FR-A4 affinity learning (email-communication-intelligence-r2, R-1). Optional host-injected
   * fire-and-forget hook, called AFTER a human successfully confirms an association (never on the
   * clear/unlink paths). The host wires it to the BFF `POST /api/communications/{id}/confirm-affinity`
   * so the deterministic AffinityRung learns "sender/participants/subject-of THIS email → this record"
   * for future untagged messages. Host-agnostic (ADR-012): the regarding write stays client-side
   * `Xrm.WebApi` (ADR-024) and this is a separate, additive learning signal. Best-effort: the impl must
   * swallow its own errors — it MUST NOT block or fail the confirmation. Undefined → affinity is simply
   * not recorded (unchanged behavior).
   */
  recordAffinity?: (targetEntityType: string, targetRecordId: string) => void;
  /**
   * UAC-r2 task 147 r1 (owner round 28 item 1): a communication's REGARDING writes (set, unlink, clear-primary) are a
   * re-file — they move the communication into or out of a record, so its owner follows (the Secure Record Owners team
   * under a secure record; F3 on a move out of one). They go to the communications family's
   * `PATCH /api/communications/{id}/filing` through this function — the caller's own update, the owner re-derived and
   * assigned. Without it a regarding write is REFUSED (never sent through `webApi.updateRecord`, which would leave the
   * owner wrong). Build it with {@link bffRefile}. The override reason stays on `webApi.updateRecord`; the association
   * status goes through {@link associationStatusThroughBff}.
   */
  refileThroughBff?: (hostEntity: string, hostRecordId: string, payload: Record<string, unknown>) => Promise<void>;
  /**
   * spaarkeai-word-add-in-r1 task 158 part 3c (owner ruling 2): the review panel's Confirm (Resolved) and Undo (the prior
   * status) — `PATCH /api/communications/{id}/filing` with a body whose only key is `sprk_associationstatus`, the caller's
   * own update. Resolved files the email's documents with the communication; the answer counts those the caller could
   * not change. Without it a status change is REFUSED (never sent through `webApi.updateRecord`). Build it with
   * {@link bffAssociationStatus}, from the same fetch as {@link refileThroughBff}.
   */
  associationStatusThroughBff?: (
    hostEntity: string,
    hostRecordId: string,
    status: number | null
  ) => Promise<IAssociationStatusChange>;
}

/** Task 158 part 3c: the BFF's answer to a status change — see `ICommunicationStatusChange` in `@spaarke/ui-components`. */
export interface IAssociationStatusChange {
  /** The email's documents the caller could not change, which stayed where they were; `null` when the answer did not say. */
  documentsLeftBehind: number | null;
}

/**
 * Task 147 r1: the {@link IResolverWriteContext.refileThroughBff} for a host holding a BFF-authenticated fetch (`bffBaseUrl`
 * may be `''` for a fetch that resolves relative `/api` paths).
 *
 * `bffBaseUrl` may be a getter, read at write time. A host whose runtime config is set after its first render passes
 * its config getter here: reading it while building the refile throws before the config exists, which blanked the
 * Reconciliation code page (owner UAT 2026-10-11).
 */
export function bffRefile(
  authenticatedFetch: AuthenticatedFetchFn,
  bffBaseUrl: string | (() => string)
): (hostEntity: string, hostRecordId: string, payload: Record<string, unknown>) => Promise<void> {
  return (hostEntity, hostRecordId, payload) =>
    updateChildRecordViaBff(
      authenticatedFetch,
      typeof bffBaseUrl === 'function' ? bffBaseUrl() : bffBaseUrl,
      hostEntity,
      hostRecordId,
      payload
    );
}

/**
 * Task 158 part 3c: the {@link IResolverWriteContext.associationStatusThroughBff} for a host holding a BFF-authenticated
 * fetch — the same `authenticatedFetch` and `bffBaseUrl` (value or getter, read at write time) as {@link bffRefile}. Only
 * a communication's status goes through the BFF; any other host table is refused, nothing written.
 */
export function bffAssociationStatus(
  authenticatedFetch: AuthenticatedFetchFn,
  bffBaseUrl: string | (() => string)
): (hostEntity: string, hostRecordId: string, status: number | null) => Promise<IAssociationStatusChange> {
  return async (hostEntity, hostRecordId, status) => {
    if ((hostEntity ?? '').toLowerCase() !== 'sprk_communication') {
      throw new Error(`The review status was not saved: '${hostEntity}' records have no review status.`);
    }
    return changeCommunicationStatusViaBff(
      authenticatedFetch,
      typeof bffBaseUrl === 'function' ? bffBaseUrl() : bffBaseUrl,
      hostRecordId,
      status
    );
  };
}

/** Task 158 part 3c: the host's association status — through the BFF (fail closed when it is not wired). */
async function writeAssociationStatus(
  ctx: IResolverWriteContext,
  hostId: string,
  status: number | null
): Promise<IAssociationStatusChange> {
  if (!ctx.associationStatusThroughBff) {
    throw new Error(
      'The review status was not saved: this view is not connected to the Spaarke service, which must save it.'
    );
  }
  return ctx.associationStatusThroughBff(ctx.hostEntity, hostId, status);
}

/** Task 147 r1: a regarding write of the host — through the BFF re-file (fail closed when it is not wired). */
async function writeRegarding(
  ctx: IResolverWriteContext,
  hostId: string,
  payload: Record<string, unknown>
): Promise<void> {
  if (!ctx.refileThroughBff) {
    throw new Error(
      'The association was not saved: this view is not connected to the Spaarke service, which must save it.'
    );
  }
  await ctx.refileThroughBff(ctx.hostEntity, hostId, payload);
}

export interface IResolverWriteResult {
  success: boolean;
  catalogEntry?: ITodoRegardingTargetCatalogEntry;
  payload?: Record<string, unknown>;
  recordNumber?: string | null;
  error?: string;
  /**
   * Task 158 part 3c: after a status change, the email's documents the caller could not change (they stayed where they
   * were); `null` when the BFF did not say. Absent for every other write.
   */
  documentsLeftBehind?: number | null;
}

// ---------------------------------------------------------------------------
// Nav-prop discovery — the shared `discoverNavProps` (ui-components): one metadata query + cache for every writer.
// ---------------------------------------------------------------------------

/**
 * The host's REGARDING lookup to `targetEntity` (its column named `sprk_regarding…`) — never another lookup that happens
 * to reference the same table (a sender, a participant). UAC-r2 task 147 r1c (owner round 36): the communications
 * family's re-file route takes only the filing, so an unlink must name the regarding lookup itself.
 */
function regardingNavPropFor(navProps: INavPropEntry[], targetEntity: string): INavPropEntry | undefined {
  return navProps.find(
    n =>
      n.referencedEntity?.toLowerCase() === targetEntity &&
      (n.columnName ?? '').toLowerCase().startsWith('sprk_regarding')
  );
}

/** Reset the shared nav-prop cache (the cache is the shared one, not a private copy). Test-only. @internal */
export function _resetNavPropCacheForTests(): void {
  _resetSharedNavPropCacheForTests();
}

// ---------------------------------------------------------------------------
// Public: apply a selection (delegates the SET path to the shared service)
// ---------------------------------------------------------------------------

/**
 * File a regarding-target selection ADDITIVELY on the host communication record.
 *
 * ⚠️ DELIBERATE DEVIATION FROM THE RegardingResolver PATTERN (and from task 042's
 * POML wording, which said "write via applyResolverFields ... set status Resolved
 * when all review slots are confirmed"). RegardingResolver is a SINGLE-parent
 * picker (`sprk_todo` is regarding exactly one record) so it CLEAR-AND-SETs — it
 * nulls every other typed regarding lookup before setting the chosen one (FR-13
 * mutual exclusivity). `sprk_communication` is the OPPOSITE: an email is regarding
 * MANY records at once (Matter + Organization + Contact + Invoice …), and the
 * task-015 engine proves it — `IncomingAssociationResolver.PopulateResolverFieldsAsync`
 * writes MULTIPLE `sprk_regarding*` typed lookups in one `UpdateAsync`
 * (`RegardingFieldMap.All`) and picks ONE *primary* only for the denormalized
 * display fields. Clear-and-set here would silently discard every association but
 * the last one confirmed — the exact failure code-review flagged (C1).
 *
 * So this method mirrors the ENGINE, not RegardingResolver:
 *   1. Resolve the catalog entry (reject unknown types).
 *   2. Discover the host nav-props.
 *   3. Delegate the chosen lookup + the denormalized resolver fields to the
 *      SHARED `applyResolverFields` — with NO pre-clear of sibling lookups, so
 *      previously-filed associations survive (additive multi-lookup write).
 *   4. Persist via `webApi.updateRecord` when a host GUID exists.
 *
 * This is ADR-024-COMPLIANT (the engine's own multi-lookup write is ADR-024) and
 * reuses the shared service — it is NOT a new regarding mechanism (§11). The
 * denormalized primary (`sprk_regardingrecordid/name/url/recordtype`) follows the
 * most-recently-filed selection; callers that file several should file the
 * highest-priority one LAST so it owns the primary (see App handleAcceptAll).
 */
export async function applyRegardingSelection(
  ctx: IResolverWriteContext,
  selection: IRegardingSelection,
  catalog: readonly ITodoRegardingTargetCatalogEntry[] = TODO_REGARDING_CATALOG,
  fetchImpl: typeof fetch = globalThis.fetch
): Promise<IResolverWriteResult> {
  const catalogEntry = findRegardingCatalogEntry(catalog, selection.entityType);
  if (!catalogEntry) {
    return {
      success: false,
      error:
        `[CommunicationConnections] Unknown entity type "${selection.entityType}". ` +
        `Allowed: ${catalog.map(c => c.entityType).join(', ')}.`,
    };
  }

  const navProps = await discoverNavProps(ctx.hostEntity, fetchImpl);

  // ADDITIVE: start with an EMPTY payload — do NOT null sibling typed lookups.
  // `applyResolverFields` adds only the chosen `@odata.bind` + the 4 denormalized
  // resolver fields, so any regarding lookup already filed on this communication
  // stays filed (multi-association model — see the docstring above).
  const payload: Record<string, unknown> = {};

  // Delegate the SET path to the shared service — THE SOLE regarding write logic.
  const applyResult = await applyResolverFields(
    ctx.webApi,
    payload,
    navProps,
    catalogEntry.entityType,
    catalogEntry.entitySet,
    selection.recordId,
    selection.recordName,
    catalogEntry.navPropHint
  );

  const hasHostGuid = Boolean(ctx.hostRecordId && cleanGuid(ctx.hostRecordId).length === 36);
  if (hasHostGuid) {
    // The primary's display values follow the selection; the filing route writes only what it is sent (it does not
    // re-derive or clear the number on a change of primary, ChildRecordEndpoints.UpdateAsync filingOnly), so a target
    // with no number nulls the previous primary's number here (045c).
    nullRecordNumberWhenTargetHasNone(payload, navProps);
    try {
      await writeRegarding(ctx, cleanGuid(ctx.hostRecordId as string), payload);
    } catch (err) {
      return {
        success: false,
        catalogEntry,
        payload,
        recordNumber: applyResult.recordNumber,
        error: err instanceof Error ? err.message : 'updateRecord failed',
      };
    }
  }

  return { success: true, catalogEntry, payload, recordNumber: applyResult.recordNumber };
}

// ---------------------------------------------------------------------------
// Public: unlink ONE filed regarding association (user-initiated removal)
// ---------------------------------------------------------------------------

/**
 * Remove a SINGLE filed regarding association from the host communication.
 *
 * This is NOT a "clear-and-set" (which the additive multi-association model
 * forbids — see `applyRegardingSelection`). It is the reviewer explicitly
 * unlinking ONE record via the "Unlink" affordance in the Filed section: it nulls
 * exactly that entity's typed regarding lookup and leaves every sibling
 * association untouched. The additive write invariant is preserved — this is the
 * inverse of an additive add, never a bulk wipe.
 *
 * The typed lookup is nulled by PATCHing `"<NavigationProperty>@odata.bind": null`
 * (the Web API single-valued-nav disassociate form), using the live-metadata
 * nav-prop the shared write path also discovers. Denormalized primary fields are
 * intentionally left alone — if the unlinked record was the primary, the reviewer
 * designates a new primary via "Set as primary"/"Make primary", which repoints the
 * denorm fields. Returns success (no-op) in CREATE mode (no host GUID).
 */
export async function unlinkRegarding(
  ctx: IResolverWriteContext,
  entityType: string,
  fetchImpl: typeof fetch = globalThis.fetch
): Promise<IResolverWriteResult> {
  const cleanId = ctx.hostRecordId ? cleanGuid(ctx.hostRecordId) : undefined;
  if (!cleanId || cleanId.length !== 36) {
    return { success: true }; // Nothing filed to unlink without a persisted record.
  }

  const navProps = await discoverNavProps(ctx.hostEntity, fetchImpl);
  const target = entityType.toLowerCase();
  const navProp = regardingNavPropFor(navProps, target);
  if (!navProp) {
    return {
      success: false,
      error: `[CommunicationConnections] No regarding lookup found for "${entityType}" on ${ctx.hostEntity} — cannot unlink.`,
    };
  }

  try {
    // UAC-r2 task 147 r1: an unlink is a re-file OUT of that record — through the BFF (F3 on a move out of a secure one).
    await writeRegarding(ctx, cleanId, {
      [`${navProp.navPropName}@odata.bind`]: null,
    });
    return { success: true };
  } catch (err) {
    return { success: false, error: err instanceof Error ? err.message : 'unlink failed' };
  }
}

/**
 * REMOVE the single primary regarding association from the reading-pane confirmed
 * chip (owner UAT 2026-07-31 item 2). Unlike `unlinkRegarding` (which only nulls a
 * typed lookup and deliberately preserves the denorm primary for the additive
 * multi-lookup model), this fully clears the primary because the single-primary
 * reading-pane model has exactly ONE:
 *   - nulls the typed regarding lookup (when the primary carries a real `entityType`;
 *     a denorm-only primary has none, which is why plain `unlinkRegarding` silently
 *     no-ops and the chip could not be deleted),
 *   - clears the 5 denormalized `sprk_regardingrecord*` fields (id / name / number /
 *     url + the `sprk_RegardingRecordType` lookup),
 *   - resets `sprk_associationstatus` so the section returns to the
 *     requires-review / needs-confirmation state derived from provenance, letting the
 *     reviewer re-pick. Task 158 part 3c (uac-r2 condition b): to `priorStatus`, the
 *     status the caller knew before the Confirm (Suggested, Pending Review), or null
 *     only when the caller does not know it — through the BFF's filing route
 *     ({@link IResolverWriteContext.associationStatusThroughBff}). An unconfirmed status
 *     moves no document: the email's documents are not moved back.
 * No-op success in CREATE mode (no host GUID).
 */
export async function clearPrimaryRegarding(
  ctx: IResolverWriteContext,
  entityType: string,
  fetchImpl: typeof fetch = globalThis.fetch,
  priorStatus: number | null = null
): Promise<IResolverWriteResult> {
  const cleanId = ctx.hostRecordId ? cleanGuid(ctx.hostRecordId) : undefined;
  if (!cleanId || cleanId.length !== 36) {
    return { success: true }; // Nothing to clear without a persisted record.
  }

  // The filing (through the BFF re-file) — the communications family's route takes ONLY the regarding lookups and the
  // resolver fields (UAC-r2 task 147 r1c, owner round 36). The association status follows, ALONE, through the same route
  // (task 158 part 3c): the caller's own update, after the filing is cleared.
  const payload: Record<string, unknown> = {
    sprk_regardingrecordid: null,
    sprk_regardingrecordname: null,
    sprk_regardingrecordnumber: null,
    sprk_regardingrecordurl: null,
    'sprk_RegardingRecordType@odata.bind': null,
  };

  // Also null the entity-specific typed lookup when the primary is a real typed
  // association (a denorm-only primary has entityType '' → nothing to null).
  const target = entityType.trim().toLowerCase();
  if (target) {
    const navProps = await discoverNavProps(ctx.hostEntity, fetchImpl);
    const navProp = regardingNavPropFor(navProps, target);
    if (navProp) {
      payload[`${navProp.navPropName}@odata.bind`] = null;
    }
  }

  try {
    // UAC-r2 task 147 r1: clearing the primary is a re-file OUT of it — through the BFF. A refusal writes nothing.
    await writeRegarding(ctx, cleanId, payload);
  } catch (err) {
    return { success: false, error: err instanceof Error ? err.message : 'clear primary failed' };
  }

  try {
    const change = await writeAssociationStatus(ctx, cleanId, priorStatus);
    return { success: true, documentsLeftBehind: change.documentsLeftBehind };
  } catch (err) {
    return {
      success: false,
      error:
        'The primary association was removed, but the review status could not be reset: ' +
        (err instanceof Error ? err.message : 'status update failed'),
    };
  }
}

// ---------------------------------------------------------------------------
// Public: advance association status (plain host-field write — NOT regarding logic)
// ---------------------------------------------------------------------------

/**
 * Advance `sprk_associationstatus` to Resolved on the host communication record.
 * Called once all review slots are confirmed. No-op (returns success) when there
 * is no host GUID (CREATE mode — not a review scenario).
 *
 * Task 158 part 3c (owner ruling 2): through the BFF's filing route with a status-only
 * body — the caller's own update; Resolved files the email's documents with the
 * communication. A refusal (403, 404, 409) is `success: false` with the server's words,
 * nothing written; a host without {@link IResolverWriteContext.associationStatusThroughBff}
 * is refused, never written from the client. `documentsLeftBehind` counts the documents
 * the caller could not change.
 */
export async function advanceAssociationStatus(ctx: IResolverWriteContext): Promise<IResolverWriteResult> {
  const cleanId = ctx.hostRecordId ? cleanGuid(ctx.hostRecordId) : undefined;
  if (!cleanId || cleanId.length !== 36) {
    return { success: true }; // Nothing to advance without a persisted record.
  }
  try {
    const change = await writeAssociationStatus(ctx, cleanId, ASSOCIATION_STATUS_RESOLVED);
    return { success: true, documentsLeftBehind: change.documentsLeftBehind };
  } catch (err) {
    return { success: false, error: err instanceof Error ? err.message : 'status update failed' };
  }
}

// ---------------------------------------------------------------------------
// Public: persist an override reason as a feedback signal (NO learning loop)
// ---------------------------------------------------------------------------

// Older (v1) provenance display tokens. Names are resolved through the reader's own access, so the stored provenance
// keeps no display values; the server rewrites older documents with these same rules. A `name="…"` value ends at the
// next known token or the end of the string (lazy), so a raw quote inside a name written before values were escaped is
// handled.
const V1_NAME_TOKEN = /:name="[\s\S]*?"(?=:(?:number|reason|link|target)=|$)/g;
const V1_NUMBER_TOKEN = /:number="[\s\S]*?"(?=:(?:name|reason|link|target)=|$)/g;
const V1_SEMANTIC_TAIL = /^(semantic:[^:]*:score=[^:]*):[\s\S]*$/;
const SEMANTIC_GENERIC_REASON = 'hybrid record-index match';
/** The provenance version whose documents store ids, not display values (the server's AssociationProvenance.CurrentVersion). */
const ID_ONLY_PROVENANCE_VERSION = 2;

/**
 * One contributor or signal provenance string without its v1 display tokens: `name="…"` and `number="…"` on
 * record-name-match / contact-name-match, `name="…"` on attachment-document, and a semantic match's free-text reasons
 * (replaced by the generic reason). Every other string, and every other token, is returned unchanged.
 */
function stripV1DisplayTokens(provenance: string): string {
  if (provenance.startsWith('record-name-match:') || provenance.startsWith('contact-name-match:')) {
    return provenance.replace(V1_NAME_TOKEN, '').replace(V1_NUMBER_TOKEN, '');
  }
  if (provenance.startsWith('attachment-document:')) {
    return provenance.replace(V1_NAME_TOKEN, '');
  }
  return provenance.replace(V1_SEMANTIC_TAIL, `$1:${SEMANTIC_GENERIC_REASON}`);
}

/**
 * Apply {@link stripV1DisplayTokens} to every candidate contributor and signal of a parsed provenance document, and
 * remove each candidate's stored `targetName`. Returns whether anything was removed.
 */
function stripV1DisplayTokensFromDoc(doc: Record<string, unknown>): boolean {
  let changed = false;
  const strip = (entry: unknown): void => {
    if (entry && typeof entry === 'object') {
      const e = entry as { provenance?: unknown };
      if (typeof e.provenance === 'string') {
        const stripped = stripV1DisplayTokens(e.provenance);
        if (stripped !== e.provenance) changed = true;
        e.provenance = stripped;
      }
    }
  };
  if (Array.isArray(doc.candidates)) {
    for (const candidate of doc.candidates as unknown[]) {
      if (!candidate || typeof candidate !== 'object') continue;
      const c = candidate as { contributors?: unknown; targetName?: unknown };
      if ('targetName' in c) {
        delete c.targetName;
        changed = true;
      }
      if (Array.isArray(c.contributors)) c.contributors.forEach(strip);
    }
  }
  if (Array.isArray(doc.signals)) (doc.signals as unknown[]).forEach(strip);
  return changed;
}

/**
 * Persist a reviewer's override reason back into the `sprk_associationprovenance`
 * JSON as a feedback signal. This mutates only the decision block's override
 * fields and rewrites the column — nothing downstream consumes it (no learning
 * loop; out of R4 scope per task 042 constraint).
 *
 * The column is written back whole from the copy the form loaded. A form loaded before the server rewrote an older
 * (v1) document would write its display tokens and candidate `targetName`s back, so they are removed first
 * ({@link stripV1DisplayTokensFromDoc}) and the row is marked version 2; names are resolved through the reader's own
 * access. No `If-Match`: the host bridge (`Xrm.WebApi.updateRecord`, the PCF's
 * `context.webAPI`) takes no request headers, so it cannot send the row's etag.
 *
 * `nowIso` is injected so callers (and tests) control the timestamp; the App
 * passes `new Date().toISOString()`.
 */
export async function persistOverrideReason(
  ctx: IResolverWriteContext,
  provenanceJson: string,
  overriddenField: string,
  reason: string,
  nowIso: string
): Promise<IResolverWriteResult> {
  const cleanId = ctx.hostRecordId ? cleanGuid(ctx.hostRecordId) : undefined;
  if (!cleanId || cleanId.length !== 36) {
    return { success: true };
  }

  let doc: Record<string, unknown>;
  try {
    doc = JSON.parse(provenanceJson) as Record<string, unknown>;
  } catch {
    return { success: false, error: 'provenance JSON was unparseable — override reason not persisted' };
  }

  // A row this cleans is now the id-only form (provenance version 2). It gains no `targetid=` on attachment tokens: the
  // client has no reliable target for them. A row with nothing to remove keeps its version.
  if (stripV1DisplayTokensFromDoc(doc)) doc.version = ID_ONLY_PROVENANCE_VERSION;
  const decision = (doc.decision as Record<string, unknown> | undefined) ?? {};
  decision.overrideReason = reason;
  decision.overriddenField = overriddenField;
  decision.overriddenAt = nowIso;
  doc.decision = decision;

  try {
    await ctx.webApi.updateRecord(ctx.hostEntity, cleanId, {
      sprk_associationprovenance: JSON.stringify(doc),
    });
    return { success: true };
  } catch (err) {
    return { success: false, error: err instanceof Error ? err.message : 'override-reason update failed' };
  }
}
