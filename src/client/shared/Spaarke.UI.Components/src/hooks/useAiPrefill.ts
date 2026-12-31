/**
 * useAiPrefill.ts
 * Reusable hook for AI pre-fill in entity creation wizards.
 *
 * Sends uploaded files to a BFF pre-fill endpoint, receives AI-extracted
 * field values, resolves lookup fields via fuzzy matching against Dataverse,
 * and calls onApply with the resolved values.
 *
 * @example Matter wizard usage:
 * ```typescript
 * const prefill = useAiPrefill({
 *   endpoint: '/api/workspace/matters/pre-fill',
 *   uploadedFiles,
 *   authenticatedFetch,
 *   bffBaseUrl: getBffBaseUrl(),
 *   fieldExtractor: (data) => ({
 *     textFields: {
 *       matterName: data.matterName,
 *       summary: data.summary,
 *     },
 *     lookupFields: {
 *       matterTypeName: data.matterTypeName || data.matterType,
 *       practiceAreaName: data.practiceAreaName || data.practiceArea,
 *       assignedAttorneyName: data.assignedAttorneyName,
 *     },
 *   }),
 *   lookupResolvers: {
 *     matterTypeName: (v) => searchMatterTypes(webApi, v),
 *     practiceAreaName: (v) => searchPracticeAreas(webApi, v),
 *     assignedAttorneyName: (v) => searchContactsAsLookup(webApi, v),
 *   },
 *   onApply: (resolved) => dispatch({ type: 'APPLY_AI_PREFILL', fields: resolved }),
 *   skipIfInitialized: hasInitialValues,
 * });
 *
 * // prefill.status: 'idle' | 'loading' | 'success' | 'error'
 * // prefill.prefilledFields: string[] — field names that were pre-filled
 * ```
 */

import * as React from 'react';
import type { IHostStagedFile, IUploadedFile } from '../components/FileUpload/fileUploadTypes';
import type { ILookupItem } from '../types/LookupTypes';
import { findBestLookupMatch } from '../utils/lookupMatching';

// ---------------------------------------------------------------------------
// Types
// ---------------------------------------------------------------------------

export type AiPrefillStatus = 'idle' | 'loading' | 'success' | 'error';

/** Result returned by the useAiPrefill hook. */
export interface IAiPrefillResult {
  /** Current status of the pre-fill operation. */
  status: AiPrefillStatus;
  /** Names of fields that were successfully pre-filled. */
  prefilledFields: string[];
  /** Error message if status is 'error'. */
  error?: string;
}

/**
 * Extracted fields from the AI response, split into text fields (direct values)
 * and lookup fields (need Dataverse resolution).
 */
export interface IExtractedFields {
  /** Fields that map directly to form values (no lookup needed). */
  textFields: Record<string, string | undefined>;
  /** Fields that need Dataverse lookup resolution (display name → GUID). */
  lookupFields: Record<string, string | undefined>;
}

/**
 * Resolved lookup result: the matched Dataverse item (id + name) for a field,
 * or a string for text-only fields.
 */
export interface IResolvedPrefillFields {
  [fieldName: string]: { id: string; name: string } | string;
}

/**
 * What one wizard session remembers about the pre-fill across remounts of its info step (#4272). The wizard holds it in
 * a ref and creates a new one each time it opens.
 */
export interface IAiPrefillSession {
  /** Identifies the files whose pre-fill was last applied; absent until one was. */
  appliedFilesKey?: string;
  /** Pre-fill field names (for a lookup, its name field) the user has changed: a later run leaves them alone. */
  editedFields: Set<string>;
  /** Pre-fill field names the last run that filled any did fill (#4812): a remounted step shows its "AI" marks from these. */
  filledFields?: string[];
}

export function createAiPrefillSession(): IAiPrefillSession {
  return { editedFields: new Set() };
}

/**
 * The form fields a (re)mounted info step marks as AI-filled (#4812): what the last run filled, minus what the user
 * changed since. A lookup is recorded under its name field; its id field is marked too when the form holds an id.
 */
export function getSessionAiFields<TForm extends object>(
  session: IAiPrefillSession | undefined,
  form: TForm
): Set<keyof TForm> {
  const marked = new Set<keyof TForm>();
  for (const field of session?.filledFields ?? []) {
    if (session?.editedFields.has(field)) continue;
    marked.add(field as keyof TForm);
    const idField = field.replace(/Name$/, 'Id') as keyof TForm;
    if (form[idField]) marked.add(idField);
  }
  return marked;
}

/** Configuration for the useAiPrefill hook. */
export interface IAiPrefillConfig {
  /** BFF endpoint path, e.g. '/api/workspace/matters/pre-fill'. */
  endpoint: string;
  /** Files from Step 1 to send for analysis. */
  uploadedFiles: IUploadedFile[];
  /**
   * Files the HOST already holds (spaarkeai-mcp-bff-api-r3 task 030). When non-empty, the pre-fill runs from these
   * instead of `uploadedFiles` and sends NO file bytes: it POSTs JSON `{ "hostFileIds": [...] }` to the same endpoint
   * through `authenticatedFetch`, which the host answers with the endpoint's usual response. Omitted (every Console
   * caller): the multipart upload of `uploadedFiles`, as before.
   */
  hostStagedFiles?: ReadonlyArray<IHostStagedFile>;
  /** Authenticated fetch function (from @spaarke/auth or solution-specific). */
  authenticatedFetch: (url: string, init?: RequestInit) => Promise<Response>;
  /** BFF base URL (e.g. 'https://spe-api-dev-67e2xz.azurewebsites.net/api'). */
  bffBaseUrl: string;
  /**
   * Extract fields from the raw AI response JSON.
   * Split into textFields (direct values) and lookupFields (need resolution).
   */
  fieldExtractor: (data: Record<string, unknown>) => IExtractedFields;
  /**
   * Map of lookup field name → search function.
   * Each search function queries Dataverse and returns candidates for fuzzy matching.
   */
  lookupResolvers: Record<string, (aiValue: string) => Promise<ILookupItem[]>>;
  /**
   * Called with the final resolved fields (text values + lookup {id, name} pairs).
   * The consumer applies these to its form state.
   */
  onApply: (fields: IResolvedPrefillFields, prefilledFieldNames: string[]) => void;
  /** Timeout in ms (default: 60000; {@link HOST_FILES_TIMEOUT_MS} for `hostStagedFiles`). BFF has 45s playbook timeout + extraction time. */
  timeout?: number;
  /** Skip pre-fill if true (e.g., form already has initial values from a prior mount). */
  skipIfInitialized?: boolean;
  /**
   * The wizard session (#4272). With it, the pre-fill does not run again for files it has already applied, and a later
   * run never passes `onApply` a field in `editedFields`. Omitted: every mount runs and applies everything.
   */
  session?: IAiPrefillSession;
  /** Log prefix for console messages (default: 'AiPrefill'). */
  logPrefix?: string;
}

/**
 * The default timeout for files the host holds. The host polls for the answer and gives up by itself, after 90 s at most
 * (`src/client/widgets/shared/mcp/boundedPoll.ts`, #4961); this is the backstop behind it.
 */
export const HOST_FILES_TIMEOUT_MS = 95_000;

// ---------------------------------------------------------------------------
// Hook
// ---------------------------------------------------------------------------

/**
 * Hook that manages AI pre-fill for entity creation wizard forms.
 *
 * On mount (when uploadedFiles or hostStagedFiles is non-empty and not skipped):
 * 1. POSTs files as multipart/form-data to BFF endpoint (host-staged files: their ids as JSON, no bytes)
 * 2. Extracts text and lookup fields from AI response
 * 3. Resolves lookup fields via Dataverse search + fuzzy matching
 * 4. Calls onApply with resolved values
 *
 * Handles: timeout, cancellation, abort on unmount, double-execution guard.
 */
export function useAiPrefill(config: IAiPrefillConfig): IAiPrefillResult {
  const {
    endpoint,
    uploadedFiles,
    hostStagedFiles,
    authenticatedFetch: fetchFn,
    bffBaseUrl,
    fieldExtractor,
    lookupResolvers,
    onApply,
    timeout = hostStagedFiles && hostStagedFiles.length > 0 ? HOST_FILES_TIMEOUT_MS : 60_000,
    skipIfInitialized = false,
    logPrefix = 'AiPrefill',
    session,
  } = config;

  const [status, setStatus] = React.useState<AiPrefillStatus>('idle');
  const [prefilledFields, setPrefilledFields] = React.useState<string[]>([]);
  const [error, setError] = React.useState<string | undefined>();

  // Guard against double-execution (React strict mode or remount). Starts FALSE and
  // is set true only when a run actually STARTS — the skip decision is re-evaluated
  // on each effect run (see the guard below) rather than frozen at mount. This lets a
  // consumer pass a DYNAMIC skipIfInitialized (e.g. "skip only while no file is
  // present") so an async-arriving file (assistant-enhancements-r1 file leg) can still
  // trigger the pre-fill even though the form was seeded at mount. Static-`true`
  // consumers are unaffected — the guard returns before setting this ref.
  const attemptedRef = React.useRef(false);

  // Stable refs for callbacks to avoid re-triggering useEffect
  const onApplyRef = React.useRef(onApply);
  React.useEffect(() => {
    onApplyRef.current = onApply;
  }, [onApply]);
  const fieldExtractorRef = React.useRef(fieldExtractor);
  React.useEffect(() => {
    fieldExtractorRef.current = fieldExtractor;
  }, [fieldExtractor]);
  const lookupResolversRef = React.useRef(lookupResolvers);
  React.useEffect(() => {
    lookupResolversRef.current = lookupResolvers;
  }, [lookupResolvers]);

  // Host-staged files (task 030) take the place of the uploaded ones; none → the uploaded files, as before.
  const hostFiles = hostStagedFiles && hostStagedFiles.length > 0 ? hostStagedFiles : undefined;

  // Stable dependency key: join file names so the effect doesn't re-run on array ref changes
  const prefillKey = hostFiles
    ? `host:${hostFiles.map(f => f.hostFileId).join('|')}`
    : uploadedFiles.map(f => f.name).join('|');
  // Identifies the files for the session: unlike prefillKey (names), it tells two files of the same name apart.
  const filesKey = hostFiles ? prefillKey : uploadedFiles.map(f => f.id).join('|');

  React.useEffect(() => {
    // Re-evaluate the skip decision on each run: no files to analyze, an already-started
    // attempt, these files already applied in this session, or the consumer says skip → do nothing. `skipIfInitialized` is read fresh
    // here (the effect re-creates on prefillKey change), so a dynamic value that flips to
    // false when a file arrives lets the pre-fill run.
    const noFiles = uploadedFiles.length === 0 && !hostFiles;
    if (noFiles || attemptedRef.current || skipIfInitialized || session?.appliedFilesKey === filesKey) {
      return;
    }

    attemptedRef.current = true;
    let cancelled = false;
    let finished = false;
    const abortController = new AbortController();

    const runPrefill = async (): Promise<void> => {
      setStatus('loading');
      setError(undefined);

      const timeoutId = window.setTimeout(() => abortController.abort(), timeout);

      try {
        let request: RequestInit;
        if (hostFiles) {
          // Host-staged files (task 030): their ids only — the host holds the bytes and answers this request.
          request = {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ hostFileIds: hostFiles.map(f => f.hostFileId) }),
            signal: abortController.signal,
          };
        } else {
          // Build multipart/form-data (BFF expects IFormFileCollection)
          const formData = new FormData();
          for (const f of uploadedFiles) {
            formData.append('files', f.file, f.name);
          }
          request = {
            method: 'POST',
            body: formData,
            signal: abortController.signal,
            // Note: do NOT set Content-Type header — browser sets it with boundary
          };
        }

        console.info(`[${logPrefix}] Starting AI pre-fill...`, {
          fileCount: hostFiles ? hostFiles.length : uploadedFiles.length,
        });

        const response = await fetchFn(`${bffBaseUrl}${endpoint}`, request);

        clearTimeout(timeoutId);
        if (cancelled) return;

        if (!response.ok) {
          console.warn(`[${logPrefix}] Pre-fill returned ${response.status}`);
          setStatus('error');
          setError(`HTTP ${response.status}`);
          return;
        }

        const data = await response.json();
        console.info(`[${logPrefix}] Pre-fill response:`, data);
        if (cancelled) return;

        // Extract text and lookup fields from AI response
        const { textFields, lookupFields } = fieldExtractorRef.current(data);

        // Build resolved fields: start with text fields
        const resolved: IResolvedPrefillFields = {};
        const fieldNames: string[] = [];

        for (const [key, value] of Object.entries(textFields)) {
          if (value) {
            resolved[key] = value;
            fieldNames.push(key);
          }
        }

        // Resolve lookup fields via Dataverse search + fuzzy match
        const resolvers = lookupResolversRef.current;
        const resolvePromises: Promise<void>[] = [];

        for (const [fieldName, aiValue] of Object.entries(lookupFields)) {
          if (!aiValue) continue;
          const resolver = resolvers[fieldName];
          if (!resolver) {
            // No resolver — treat as text field
            resolved[fieldName] = aiValue;
            fieldNames.push(fieldName);
            continue;
          }

          resolvePromises.push(
            resolver(aiValue)
              .then(candidates => {
                const best = findBestLookupMatch(aiValue, candidates);
                if (best) {
                  resolved[fieldName] = { id: best.id, name: best.name };
                  fieldNames.push(fieldName);
                } else {
                  // No match — still include as text for display
                  resolved[fieldName] = aiValue;
                  fieldNames.push(fieldName);
                }
              })
              .catch(() => {
                // Lookup failed — keep display name only
                resolved[fieldName] = aiValue;
                fieldNames.push(fieldName);
              })
          );
        }

        await Promise.all(resolvePromises);
        if (cancelled) return;

        // A field the user changed keeps their value (#4272). Read now, not when the run started.
        session?.editedFields.forEach(field => delete resolved[field]);
        const appliedNames = fieldNames.filter(name => name in resolved);

        // Always invoke onApply (even with empty fields) so the consumer gets
        // a definitive completion signal. Without this, an AI response that
        // returns all-null fields leaves the consumer's local loading state
        // stuck because the "success transition" lived only inside onApply.
        onApplyRef.current(resolved, appliedNames);
        // The BFF answers an AI failure (timeout, exception) with 200 and no values: that is not "applied", so Back then
        // Next tries again. Counted before the edited fields were dropped. A host's own answer is final, even an empty one.
        if (session && (hostFiles || fieldNames.length > 0)) {
          session.appliedFilesKey = filesKey;
          if (appliedNames.length > 0) session.filledFields = appliedNames;
        }

        setPrefilledFields(appliedNames);
        setStatus('success');
      } catch (err) {
        clearTimeout(timeoutId);
        if (!cancelled) {
          if (abortController.signal.aborted) {
            console.warn(`[${logPrefix}] Pre-fill timed out after ${timeout}ms`);
            setError('Request timed out');
          } else {
            console.warn(`[${logPrefix}] Pre-fill failed:`, err);
            setError(err instanceof Error ? err.message : 'Unknown error');
          }
          setStatus('error');
        }
      } finally {
        if (!cancelled) finished = true;
      }
    };

    void runPrefill();

    return () => {
      cancelled = true;
      abortController.abort();
      // The files changed while this run was in flight: let the next effect run start over, or the form stays loading.
      if (!finished) attemptedRef.current = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [prefillKey]);

  return { status, prefilledFields, error };
}
