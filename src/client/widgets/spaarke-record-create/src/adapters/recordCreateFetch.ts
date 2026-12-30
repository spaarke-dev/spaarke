/**
 * The Create wizards' `authenticatedFetch` and `navPropFetch` in the record-create widget (spaarkeai-mcp-bff-api-r3 task 029, FR-04,
 * FR-04g, FR-06). No request ever reaches the network: the widget declares no origin and holds no token (ADR-028 A10).
 *
 * `createRecordCreateFetch` answers exactly two wizard requests; every other address gets a refusal status and no tool call:
 *  1. The AI pre-fill read, `POST {bff}/api/workspace/{matters|projects}/pre-fill` with the JSON body `{ "hostFileIds": [...] }`
 *     (task 030 host mode). It is answered HERE, from the draft the widget already polls (`spaarke_get_record_draft`): the request
 *     waits for the pre-fill to reach a terminal stage (or for the widget's bounded poll to give up), then gets 200 with the values
 *     under the wizard's own keys (`prefillAnswer`). A pre-fill that found nothing, is not configured, failed or timed out answers
 *     200 `{}`: the widget's progress line already says so once, and the form stays as it is. The hook's abort signal is honoured.
 *  2. The create, `POST {bff}/api/v1/child-records/{sprk_matter|sprk_project}` with the Web API payload, becomes ONE call of the
 *     app-only `spaarke_commit_record_create { draftId, action: "commit", payload }` (task 026) through the shared `createMcpFetch`,
 *     so a refusal keeps the route's ProblemDetails shape (`detail`, `reasonCode`) the wizard already reads. The result
 *     `{ id, number, title, consoleLink, warnings }` carries the `{ id, warnings }` the wizard reads. A create with a query (the
 *     wizard sends `secure=true` for a Secure Project, or a mapping source) is refused before any call: secure-from-creation and
 *     associations are out of scope in Copilot, and the commit tool takes neither.
 *
 *     A commit that gets NO answer (the host did not answer or timed out: `widget.host_unavailable` / `widget.host_timeout`, no
 *     `structuredContent`) is an UNKNOWN outcome: the record may exist. A create with large files can outlast the host's limit (30 MB took
 *     33 s against about 30 s), so the same commit is asked again for up to `RECHECK.forMs`; the server runs it once per draft and answers
 *     `mcp.idempotency_in_progress` until it is done. With still no final answer the wizard gets a 500 ProblemDetails whose `detail` says so
 *     (`commitUnknownDetail`); pressing Finish again replays the same commit, which is once per draft on the server (no second record).
 *
 * `createNavPropFetch` answers the Finish's navigation-property discovery (UIC `discoverNavProps`, its `EntityDefinitions(...)` read,
 * task 030) from a STATIC list (`NAV_PROPS`) of the lookup columns the two wizards can bind. It must not answer with an empty list:
 * `ProjectService.createProject` resolves each lookup by referenced entity (`findNavProp`) and SKIPS a bind it cannot find, so a project
 * would be created without Project Type or Practice Area while the user saw success. The matter wizard falls back to column names, but
 * it gets the same list. The server matches navigation properties case-insensitively and resolves them against its own metadata
 * (`DataverseWriteItemMapper`), so a wrong name here fails the create with a message, never writes a wrong column.
 */
import type { ResponseFetchFn } from '@spaarke/ui-components/utils/fetchTypes';
import { createMcpFetch, ShimReason, type CallServerTool, type McpRoute } from '../../../shared/mcp/mcpFetch';
import { TransportReason, type WidgetToolResult } from '../../../shared/mcp/widgetMcpTransport';
import { TABLE_OF, parseCommit, type CommitResult, type RecordType } from '../draft/draft';

export const COMMIT_TOOL = 'spaarke_commit_record_create';

/** The server's answer while the first call of the same commit is still running. */
export const IN_PROGRESS_REASON = 'mcp.idempotency_in_progress';
/** The server could not check the draft just now (a cache fault): it says nothing about an earlier call of the same commit. */
export const UNAVAILABLE_REASON = 'mcp.idempotency_unavailable';

/** How a commit with no final answer is asked again: the pause before each ask, and how long after the first answer a new ask may start. */
export const RECHECK = { everyMs: 3_000, forMs: 60_000 } as const;

/** The base URL handed to the wizards. A placeholder: `.invalid` never resolves, and no request is ever sent to it. */
export const BFF_BASE_URL = 'https://bff.widget.invalid';

const PREFILL_PATH: Readonly<Record<RecordType, string>> = {
  matter: '/api/workspace/matters/pre-fill',
  project: '/api/workspace/projects/pre-fill',
};

export const SECURE_REFUSED =
  'A secure project cannot be created from Copilot. Turn off Secure Project and press Finish again, or create the project in Spaarke.';
export const QUERY_REFUSED = 'This create cannot be sent from Copilot. Nothing was created.';

/** Where the pre-fill answer comes from: the widget's single draft poller (`usePrefillProgress`). */
export interface PrefillSource {
  /** Resolves with the pre-fill values under the wizard's keys once the poll ended ({} when there are none). */
  awaitAnswer(signal?: AbortSignal | null): Promise<Record<string, string>>;
}

export interface RecordCreateFetchOptions {
  callTool: CallServerTool;
  draftId: string;
  recordType: RecordType;
  prefill: PrefillSource;
  /** Overrides {@link RECHECK} (tests). */
  recheck?: { everyMs: number; forMs: number };
  /** A commit call started (the widget holds Cancel back until it ends). */
  onCommitStart?: () => void;
  /** The commit created the record (called before the wizard reads the answer). */
  onCommitted?: (result: CommitResult) => void;
  /** The commit call ended, whatever its outcome. */
  onCommitEnd?: () => void;
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function refusal(status: number, reasonCode: string, detail: string): Response {
  return json(status, { title: status === 404 ? 'Not Found' : 'Unprocessable Entity', status, detail, reasonCode });
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

/** What the wizard shows when the commit got no answer: the record may exist, and a second press does not make a second one. */
export function commitUnknownDetail(recordType: RecordType): string {
  const noun = recordType === 'matter' ? 'matter' : 'project';
  return `Spaarke did not confirm the create, so the ${noun} may have been created. Press Finish again to finish it without making a second one, or check in Spaarke.`;
}

/** No tool answer: an error without a tool body (Spaarke's own refusals always have one), whether the bridge rejected or the host sent text. */
function isNoAnswer(result: WidgetToolResult): boolean {
  return result.isError === true && result.structuredContent === undefined;
}

function hasReason(result: WidgetToolResult, reasonCode: string): boolean {
  return (
    result.isError === true && isRecord(result.structuredContent) && result.structuredContent.reasonCode === reasonCode
  );
}

function abortError(): Error {
  const error = new Error('The pre-fill request was aborted.');
  error.name = 'AbortError';
  return error;
}

/** The wizards' `authenticatedFetch` (see the file header). */
export function createRecordCreateFetch(options: RecordCreateFetchOptions): ResponseFetchFn {
  const {
    callTool,
    draftId,
    recordType,
    prefill,
    recheck = RECHECK,
    onCommitStart,
    onCommitted,
    onCommitEnd,
  } = options;
  const table = TABLE_OF[recordType];
  const commitRoute: McpRoute = {
    method: 'POST',
    path: `/api/v1/child-records/${table}`,
    tool: COMMIT_TOOL,
    args: request => {
      if (!isRecord(request.body)) throw new Error('The create has no payload.');
      return { draftId, action: 'commit', payload: request.body };
    },
    result: structured => {
      const committed = parseCommit(structured);
      if (!committed) return undefined; // unreadable (502): the wizard reports it, never success
      onCommitted?.(committed);
      return structured;
    },
  };
  // A commit with no answer is an unknown outcome, not a failure: say so (the shim would show "The host did not answer.").
  const commitCallTool: CallServerTool = async (name, args) => {
    // The caller is the widget transport (`WidgetToolResult`, which carries the transport's `reasonCode`); `McpToolResult` is its base shape.
    let result = (await callTool(name, args)) as WidgetToolResult;
    if (name !== COMMIT_TOOL) return result;
    const unfinished = () => isNoAnswer(result) || hasReason(result, IN_PROGRESS_REASON);
    // Once a call ended without a final answer, a cache fault on a later one settles nothing either.
    const stillUnknown = () => unfinished() || hasReason(result, UNAVAILABLE_REASON);
    if (!unfinished()) return result;
    const until = Date.now() + recheck.forMs;
    while (stillUnknown() && Date.now() < until) {
      await new Promise(resolve => setTimeout(resolve, recheck.everyMs));
      result = (await callTool(name, args)) as WidgetToolResult;
    }
    if (stillUnknown()) {
      return {
        isError: true,
        structuredContent: {
          reasonCode: result.reasonCode ?? TransportReason.HostUnavailable,
          message: commitUnknownDetail(recordType),
          status: 500,
        },
        content: [{ type: 'text', text: commitUnknownDetail(recordType) }],
      };
    }
    return result;
  };
  // The ONE tool route; every unmatched request is the shim's own 404 `widget.route_unmapped`, with no tool call.
  const toolFetch = createMcpFetch(commitCallTool, [commitRoute]);

  return async (address, init) => {
    const method = (init?.method ?? 'GET').toUpperCase();
    let url: URL;
    try {
      url = new URL(address, BFF_BASE_URL);
    } catch {
      return refusal(400, ShimReason.BadRequest, 'The request address is not valid.');
    }

    if (method === 'POST' && url.pathname === PREFILL_PATH[recordType]) {
      const signal = init?.signal ?? null;
      if (signal?.aborted) throw abortError();
      const answer = await new Promise<Record<string, string>>((resolve, reject) => {
        const onAbort = () => reject(abortError());
        signal?.addEventListener('abort', onAbort, { once: true });
        prefill.awaitAnswer(signal).then(
          value => {
            signal?.removeEventListener('abort', onAbort);
            resolve(value);
          },
          error => {
            signal?.removeEventListener('abort', onAbort);
            reject(error);
          }
        );
      });
      return json(200, answer);
    }

    if (method === 'POST' && url.pathname === commitRoute.path) {
      if (url.searchParams.has('secure')) return refusal(422, ShimReason.BadRequest, SECURE_REFUSED);
      if ([...url.searchParams.keys()].length > 0) return refusal(422, ShimReason.BadRequest, QUERY_REFUSED);
      onCommitStart?.();
      try {
        return await toolFetch(url.pathname, init);
      } finally {
        onCommitEnd?.();
      }
    }

    // Anything else (the AI description stream, the other record type's routes, any other BFF route): refused, no tool call.
    return toolFetch(url.pathname + url.search, init);
  };
}

interface StaticRelationship {
  ReferencingAttribute: string;
  ReferencingEntityNavigationPropertyName: string;
  ReferencedEntity: string;
}

const rel = (attribute: string, navigationProperty: string, referencedEntity: string): StaticRelationship => ({
  ReferencingAttribute: attribute,
  ReferencingEntityNavigationPropertyName: navigationProperty,
  ReferencedEntity: referencedEntity,
});

/**
 * The ManyToOne relationships of every lookup column the two wizards can bind, per table (logical names lowercase, as Dataverse returns
 * them; navigation properties are the schema names). Source: `src/dataverse/solutions/SpaarkeMaster/Other/Relationships/*.xml`.
 * `matterService.ts` binds mattertype, practicearea, assignedattorney1, assignedparalegal1, assignedlawfirm1; `projectService.ts` binds
 * projecttype_ref, practicearea and the same three people/firm columns (found by referenced entity and a `attorney` / `paralegal` hint).
 * Only the columns the wizards bind are listed, so a lookup by referenced entity is never ambiguous (a project has two contact columns
 * for each of attorney and paralegal in Dataverse, but the hint picks the right one from the two listed here).
 */
export const NAV_PROPS: Readonly<Record<string, ReadonlyArray<StaticRelationship>>> = {
  sprk_matter: [
    rel('sprk_mattertype', 'sprk_MatterType', 'sprk_mattertype_ref'),
    rel('sprk_practicearea', 'sprk_PracticeArea', 'sprk_practicearea_ref'),
    rel('sprk_assignedattorney1', 'sprk_AssignedAttorney1', 'contact'),
    rel('sprk_assignedparalegal1', 'sprk_AssignedParalegal1', 'contact'),
    rel('sprk_assignedlawfirm1', 'sprk_AssignedLawFirm1', 'sprk_organization'),
  ],
  sprk_project: [
    rel('sprk_projecttype_ref', 'sprk_ProjectType_Ref', 'sprk_projecttype_ref'),
    rel('sprk_practicearea', 'sprk_PracticeArea', 'sprk_practicearea_ref'),
    rel('sprk_assignedattorney1', 'sprk_AssignedAttorney1', 'contact'),
    rel('sprk_assignedparalegal1', 'sprk_AssignedParalegal1', 'contact'),
    rel('sprk_assignedlawfirm1', 'sprk_AssignedLawFirm1', 'sprk_organization'),
  ],
};

const NAV_PROP_DISCOVERY = /^\/api\/data\/v9\.[0-9]+\/EntityDefinitions\(/;
const NAV_PROP_TABLE = /EntityDefinitions\(LogicalName='([^']+)'\)/i;

/** The wizards' `navPropFetch` (see the file header). */
export function createNavPropFetch(): typeof fetch {
  const answer = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const method = (init?.method ?? 'GET').toUpperCase();
    const address = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    let path: string;
    try {
      path = decodeURIComponent(new URL(address, BFF_BASE_URL).pathname);
    } catch {
      return refusal(400, ShimReason.BadRequest, 'The request address is not valid.');
    }
    if (method === 'GET' && NAV_PROP_DISCOVERY.test(path)) {
      const table = NAV_PROP_TABLE.exec(path)?.[1]?.toLowerCase();
      return json(200, { value: (table ? NAV_PROPS[table] : undefined) ?? [] });
    }
    return refusal(404, ShimReason.RouteUnmapped, `No answer is mapped to ${method} ${path}.`);
  };
  return answer as typeof fetch;
}
