/**
 * Event Service - Load and update Event records from Dataverse
 *
 * Provides WebAPI operations for Event records in the EventDetailSidePane.
 * Uses the global Xrm.WebApi available in Custom Pages.
 *
 * @see design.md - Event Detail Side Pane specification
 */

import { cleanGuid, getXrm } from '@spaarke/ui-components';
import { splitFilingPayload } from "@spaarke/ui-components";
import { refileEventThroughBff } from "./childRecordWrites";
import {
  IEventRecord,
  EVENT_HEADER_SELECT_FIELDS,
  EVENT_FULL_SELECT_FIELDS,
} from "../types/EventRecord";

/**
 * Event entity logical name
 */
const EVENT_ENTITY = "sprk_event";

/**
 * Xrm.WebApi type definition (subset needed for this service)
 */
interface IXrmWebApi {
  retrieveRecord(
    entityType: string,
    id: string,
    options?: string
  ): Promise<Record<string, unknown>>;
  updateRecord(
    entityType: string,
    id: string,
    data: Record<string, unknown>
  ): Promise<{ entityType: string; id: string }>;
}

/**
 * Get the Xrm.WebApi object via the shared cross-frame walker (task 081 / C-8).
 */
function getXrmWebApi(): IXrmWebApi | null {
  const webApi = getXrm()?.WebApi;
  if (webApi) {
    return webApi as unknown as IXrmWebApi;
  }

  console.warn("[EventService] Xrm.WebApi not available");
  return null;
}

/**
 * Result of loadEvent operation
 */
export interface ILoadEventResult {
  success: boolean;
  event: IEventRecord | null;
  error?: string;
}

/**
 * Load Event record header fields by ID
 *
 * Loads minimal fields needed for the header section:
 * - Event name, status, Event Type, parent record info
 *
 * @param eventId - Event record GUID
 * @returns Promise with event data or error
 */
export async function loadEventHeader(eventId: string): Promise<ILoadEventResult> {
  if (!eventId) {
    return {
      success: false,
      event: null,
      error: "Event ID is required",
    };
  }

  const webApi = getXrmWebApi();
  if (!webApi) {
    return {
      success: false,
      event: null,
      error: "Xrm.WebApi not available - ensure running in Dataverse context",
    };
  }

  try {
    // Normalize GUID (remove braces if present)
    const normalizedId = cleanGuid(eventId);

    const record = await webApi.retrieveRecord(
      EVENT_ENTITY,
      normalizedId,
      `?$select=${EVENT_HEADER_SELECT_FIELDS}`
    );

    return {
      success: true,
      event: record as unknown as IEventRecord,
    };
  } catch (error) {
    const errorMessage = error instanceof Error ? error.message : String(error);
    console.error("[EventService] Failed to load event header:", errorMessage);

    return {
      success: false,
      event: null,
      error: errorMessage,
    };
  }
}

/**
 * Load full Event record by ID
 *
 * Loads all fields needed for the side pane form.
 *
 * @param eventId - Event record GUID
 * @returns Promise with event data or error
 */
export async function loadEventFull(eventId: string): Promise<ILoadEventResult> {
  if (!eventId) {
    return {
      success: false,
      event: null,
      error: "Event ID is required",
    };
  }

  const webApi = getXrmWebApi();
  if (!webApi) {
    return {
      success: false,
      event: null,
      error: "Xrm.WebApi not available - ensure running in Dataverse context",
    };
  }

  try {
    const normalizedId = cleanGuid(eventId);

    const record = await webApi.retrieveRecord(
      EVENT_ENTITY,
      normalizedId,
      `?$select=${EVENT_FULL_SELECT_FIELDS}`
    );

    return {
      success: true,
      event: record as unknown as IEventRecord,
    };
  } catch (error) {
    const errorMessage = error instanceof Error ? error.message : String(error);
    console.error("[EventService] Failed to load event:", errorMessage);

    return {
      success: false,
      event: null,
      error: errorMessage,
    };
  }
}

/**
 * Update Event record field
 *
 * @param eventId - Event record GUID
 * @param fieldName - Field schema name to update
 * @param value - New value for the field
 * @returns Promise with success status
 */
export async function updateEventField(
  eventId: string,
  fieldName: string,
  value: unknown
): Promise<{ success: boolean; error?: string }> {
  if (!eventId) {
    return { success: false, error: "Event ID is required" };
  }

  const webApi = getXrmWebApi();
  if (!webApi) {
    return {
      success: false,
      error: "Xrm.WebApi not available - ensure running in Dataverse context",
    };
  }

  try {
    const normalizedId = cleanGuid(eventId);

    await webApi.updateRecord(EVENT_ENTITY, normalizedId, {
      [fieldName]: value,
    });

    return { success: true };
  } catch (error) {
    const errorMessage = error instanceof Error ? error.message : String(error);
    console.error(`[EventService] Failed to update ${fieldName}:`, errorMessage);

    return { success: false, error: errorMessage };
  }
}

/**
 * Update Event name field
 *
 * @param eventId - Event record GUID
 * @param newName - New event name
 * @returns Promise with success status
 */
export async function updateEventName(
  eventId: string,
  newName: string
): Promise<{ success: boolean; error?: string }> {
  return updateEventField(eventId, "sprk_eventname", newName);
}

// ─────────────────────────────────────────────────────────────────────────────
// Dirty Field Tracking and Save Operations
// ─────────────────────────────────────────────────────────────────────────────

/**
 * Map of field names to their dirty (changed) values.
 * Only fields that have been modified are included.
 * Uses generic Record to support dynamic form fields from Approach A config.
 */
export type DirtyFields = Record<string, unknown>;

/**
 * Result of saveEvent operation
 */
export interface ISaveEventResult {
  success: boolean;
  error?: string;
  /** True when `error` is already worded for the person: the pane shows it as it is (`saveFailureMessage`). */
  showErrorAsIs?: boolean;
  /** Fields that were saved */
  savedFields?: string[];
}

/**
 * The event's two type columns. A changed type goes with the filing through the BFF's event filing route, which takes
 * them beside the filing columns or alone (spaarke-rules-engine-r1 task 405ag). A lookup is sent under its navigation
 * name, whose casing is the schema name's, so the comparison ignores case.
 */
const EVENT_TYPE_COLUMNS: readonly string[] = ["sprk_eventtypecode", "sprk_eventtype_ref"];

function isEventTypeKey(key: string): boolean {
  return EVENT_TYPE_COLUMNS.includes(key.replace(/@odata\.bind$/, "").toLowerCase());
}

/**
 * Compares original and current values to determine which fields are dirty.
 * Returns a map of only the changed fields.
 *
 * @param original - Original event record from load
 * @param current - Current event values after edits
 * @returns DirtyFields object with only changed fields
 */
export function getDirtyFields(
  original: IEventRecord,
  current: Partial<IEventRecord>
): DirtyFields {
  const dirty: DirtyFields = {};

  // List of editable fields to check
  const editableFields: (keyof IEventRecord)[] = [
    "sprk_eventname",
    "sprk_description",
    "sprk_duedate",
    "sprk_basedate",
    "sprk_finalduedate",
    "sprk_completeddate",
    "scheduledstart",
    "scheduledend",
    "sprk_location",
    "sprk_remindat",
    "statuscode",
    "sprk_priority",
    "sprk_source",
  ];

  for (const field of editableFields) {
    if (field in current) {
      const originalValue = original[field];
      const currentValue = current[field];

      // Compare values - handle null/undefined equivalence
      const originalNormalized = originalValue === null ? undefined : originalValue;
      const currentNormalized = currentValue === null ? undefined : currentValue;

      if (originalNormalized !== currentNormalized) {
        dirty[field] = currentValue;
      }
    }
  }

  return dirty;
}

/**
 * Check if there are any dirty (changed) fields
 *
 * @param dirtyFields - DirtyFields object to check
 * @returns true if there are unsaved changes
 */
export function hasDirtyFields(dirtyFields: DirtyFields): boolean {
  return Object.keys(dirtyFields).length > 0;
}

/**
 * Save Event record with only the changed (dirty) fields.
 * Uses PATCH request to update only modified fields.
 *
 * @param eventId - Event record GUID
 * @param dirtyFields - Only the fields that have changed
 * @returns Promise with save result
 */
export async function saveEvent(
  eventId: string,
  dirtyFields: DirtyFields
): Promise<ISaveEventResult> {
  // Validate inputs
  if (!eventId) {
    return {
      success: false,
      error: "Event ID is required",
    };
  }

  // Check if there are any changes to save
  if (!hasDirtyFields(dirtyFields)) {
    return {
      success: true,
      savedFields: [],
    };
  }

  const webApi = getXrmWebApi();
  if (!webApi) {
    return {
      success: false,
      error: "Xrm.WebApi not available - ensure running in Dataverse context",
    };
  }

  const normalizedId = cleanGuid(eventId);

  // A field cleared in the pane arrives as `undefined`; Dataverse clears it on `null`.
  const payload: Record<string, unknown> = {};
  for (const [field, value] of Object.entries(dirtyFields)) {
    payload[field] = value === undefined ? null : value;
  }

  // Split the payload into the event's FILING (its `sprk_regarding…` lookups and regarding fields), its TYPE and
  // everything else. UAC-r2 task 147 r1c (owner round 36) and rules-engine task 405ag: the filing and the type go through
  // the BFF's ONE event re-file route, which takes nothing else; every other field — scalars and the other lookups
  // (completed by, approved by, …) — stays the caller's own Xrm.WebApi update. ONE rule for which key is filing: the
  // seam's `splitFilingPayload` (the server's IsFilingColumn).
  const { filing, rest: notFiling } = splitFilingPayload(payload);
  const type: Record<string, unknown> = {};
  const rest: Record<string, unknown> = {};
  for (const [key, value] of Object.entries(notFiling)) {
    (isEventTypeKey(key) ? type : rest)[key] = value;
  }
  const routed = { ...filing, ...type };
  const routedFields = Object.keys(routed);
  const restFields = Object.keys(rest);

  console.log(`[EventService] Saving ${routedFields.length + restFields.length} field(s):`, [...routedFields, ...restFields]);

  // The FILING AND TYPE FIRST, through the BFF (UAC-r2 task 147, owner rounds 28 and 36): a change to what the event is
  // filed under is a re-file — its owner is re-derived (the Secure Record Owners team under a secure record), F3 applies
  // to a move out of one, and what is filed under the event follows it. The server also decides whether the type may
  // change (task 405ag). Task 147 r1c-v1 (verifier item 6): the seam's order (`updateFilingThenRest`) — a refused or
  // failed request writes NOTHING, so the pane never leaves the other fields saved around a change the server refused.
  if (routedFields.length > 0) {
    try {
      await refileEventThroughBff(normalizedId, routed);
      console.log("[EventService] Filing and type saved");
    } catch (routeError) {
      const routeMsg = messageOf(routeError);
      console.error("[EventService] Filing or type save failed; nothing was saved:", routeMsg);
      return {
        success: false,
        error: routeMsg,
        ...(isServerAnswer(routeError) && { showErrorAsIs: true }),
        savedFields: [],
      };
    }
  }

  // Then every other field — the caller's own update.
  if (restFields.length > 0) {
    try {
      await webApi.updateRecord(EVENT_ENTITY, normalizedId, rest);
      console.log("[EventService] Fields saved");
    } catch (restError) {
      const restMsg = messageOf(restError);
      console.error("[EventService] Failed to save event fields:", restMsg);
      if (routedFields.length === 0) {
        return { success: false, error: restMsg, savedFields: [] };
      }
      const saved =
        Object.keys(type).length === 0
          ? "What the event is filed under was saved"
          : Object.keys(filing).length === 0
            ? "The event's type was saved"
            : "What the event is filed under and its type were saved";
      return {
        success: false,
        // Worded here, so that the pane's rewording of a Dataverse error never replaces what was saved.
        error: `${saved}, but the other changes were not: ${parseWebApiError(new Error(restMsg))}`,
        showErrorAsIs: true,
        savedFields: routedFields,
      };
    }
  }

  console.log("[EventService] Save successful");

  return {
    success: true,
    savedFields: [...routedFields, ...restFields],
  };
}

/** Whether the BFF answered with a refusal or failure, whose message is the server's own sentence (read by shape). */
function isServerAnswer(error: unknown): boolean {
  const { name, status } = (error ?? {}) as { name?: unknown; status?: unknown };
  return name === "ChildRecordWriteError" && typeof status === "number" && status > 0;
}

/** What the pane shows for a failed save: a sentence already worded for the person as it is, any other reworded. */
export function saveFailureMessage(result: ISaveEventResult): string {
  return result.showErrorAsIs && result.error ? result.error : parseWebApiError(new Error(result.error));
}

/** The message of a failed write: the server's (or Dataverse's) own words when there are any. */
function messageOf(error: unknown): string {
  return error instanceof Error
    ? error.message
    : (typeof error === "object" ? JSON.stringify(error) : String(error));
}

/**
 * Parse Dataverse WebAPI error response to get user-friendly message
 *
 * @param error - Error from WebAPI call
 * @returns User-friendly error message
 */
export function parseWebApiError(error: unknown): string {
  if (error instanceof Error) {
    // Try to extract message from Dataverse error structure
    const message = error.message;

    // Common Dataverse error patterns
    if (message.includes("privilege")) {
      return "You do not have permission to save this record.";
    }
    if (message.includes("validation") || message.includes("required")) {
      return "Validation failed. Please check required fields.";
    }
    if (message.includes("locked") || message.includes("conflict")) {
      return "Record is locked by another user. Please try again later.";
    }
    if (message.includes("network") || message.includes("fetch")) {
      return "Network error. Please check your connection and try again.";
    }

    return message;
  }

  return "An unexpected error occurred while saving.";
}
