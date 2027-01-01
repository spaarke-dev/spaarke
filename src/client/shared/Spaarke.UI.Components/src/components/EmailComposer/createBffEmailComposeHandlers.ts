/**
 * createBffEmailComposeHandlers.ts — the composer's template list, template render and AI draft over the BFF only
 * (ontology task 189, issue #3806; D-220).
 *
 * PURE: no `Xrm`, no `@spaarke/auth`, no token. The host injects its `authenticatedFetch` (ADR-028: the token never
 * reaches the shared engine) and the BFF base URL. So a host without `Xrm.WebApi` — the Office add-ins' Email tab —
 * gets the template picker and the AI sparkle through the SAME routes every other host uses, with its own token and
 * no client branching:
 *   - list   → `GET  /api/communications/templates`        (read AS the caller; capped at 500, `truncated` says so)
 *   - render → `POST /api/communications/template/render`
 *   - draft  → `POST /api/communications/draft`
 *
 * `createXrmEmailComposeHandlers` reuses render and draft from here (one copy of the fetch code); it keeps its own
 * `Xrm.WebApi` template listing.
 */
import type { AuthenticatedFetchFn } from '../../services/EntityCreationService';
import type {
  IEmailTemplateList,
  IEmailTemplateSummary,
  IEmailTemplateRenderResult,
  IEmailAiDraftRequest,
  IEmailAiDraftResult,
} from './EmailComposer.types';

export interface BffEmailComposeHandlersOptions {
  /** Auth-aware fetch (ADR-028) — the host's, carrying its own token. */
  authenticatedFetch: AuthenticatedFetchFn;
  /** BFF base URL, host only (no `/api` suffix). */
  bffBaseUrl: string;
}

export interface BffEmailComposeHandlers {
  /**
   * The templates the signed-in user can read. A 403 whose problem code is `CALLER_NOT_RESOLVED` or
   * `TEMPLATE_LIST_FORBIDDEN` (a caller Spaarke cannot resolve, or a guest without template access; a missing or
   * unreadable body counts too) is an EMPTY list, not an error: the picker shows "No templates available" and Send is
   * unaffected. Any other failure (another 403, a 503 `TEMPLATE_LIST_UNAVAILABLE`, any other non-OK status) rejects, and
   * the composer shows "Could not load templates."
   */
  onListEmailTemplates: () => Promise<IEmailTemplateList>;
  /** Render a chosen template, merging field codes from the regarding record. Rejects on a non-2xx. */
  onRenderEmailTemplate: (args: {
    templateId: string;
    regardingEntityType?: string;
    regardingRecordId?: string;
  }) => Promise<IEmailTemplateRenderResult>;
  /** Generate or refine the body via AI. Rejects on a non-2xx. */
  onDraftWithAi: (req: IEmailAiDraftRequest) => Promise<IEmailAiDraftResult>;
}

/** The empty list a caller without template access gets. */
const NO_TEMPLATES: IEmailTemplateList = { templates: [], truncated: false };

/** Maps the BFF list body (`{ templates: [ { id, name } ], truncated }`) to the composer's list; drops id-less rows. */
function toTemplateList(data: unknown): IEmailTemplateList {
  const body = (data ?? {}) as { templates?: unknown; truncated?: unknown };
  const rows = Array.isArray(body.templates) ? body.templates : [];
  const templates: IEmailTemplateSummary[] = rows
    .map((row: unknown) => {
      const r = (row ?? {}) as { id?: unknown; name?: unknown };
      const name = typeof r.name === 'string' ? r.name.trim() : '';
      return { id: typeof r.id === 'string' ? r.id : '', name: name || '(untitled)' };
    })
    .filter(t => t.id.length > 0);
  return { templates, truncated: body.truncated === true };
}

/**
 * The problem codes of a 403 that really means "this caller has no templates": the BFF could not resolve the caller to a
 * Dataverse user (a guest, an external contact) or Dataverse refused the caller's read of templates. Any OTHER 403 (a
 * gateway, a policy, a code this client does not know) is a failure, not "no templates".
 */
const NO_TEMPLATE_ACCESS_CODES: ReadonlySet<string> = new Set(['CALLER_NOT_RESOLVED', 'TEMPLATE_LIST_FORBIDDEN']);

/**
 * Whether a 403 list response is one of the two refusals above. Reads the problem body defensively: a body that is
 * missing or not JSON (the route's own 403s always carry one, so this is an unusual reply) counts as a refusal, so a guest
 * is never shown an error; a readable problem body whose code is any other (or absent) does not.
 */
async function isTemplateAccessRefusal(resp: Response): Promise<boolean> {
  let body: unknown;
  try {
    body = await resp.json();
  } catch {
    return true;
  }
  if (body === null || typeof body !== 'object') {
    return true;
  }
  const problem = body as { code?: unknown; extensions?: { code?: unknown } | null };
  const code = problem.extensions?.code ?? problem.code;
  return typeof code === 'string' && NO_TEMPLATE_ACCESS_CODES.has(code);
}

export function createBffEmailComposeHandlers(options: BffEmailComposeHandlersOptions): BffEmailComposeHandlers {
  const { authenticatedFetch } = options;
  const base = options.bffBaseUrl.replace(/\/+$/, '');

  const onListEmailTemplates = async (): Promise<IEmailTemplateList> => {
    const resp = await authenticatedFetch(`${base}/api/communications/templates`, { method: 'GET' });
    if (resp.status === 403 && (await isTemplateAccessRefusal(resp))) {
      return NO_TEMPLATES;
    }
    if (!resp.ok) {
      throw new Error(`Template list failed (${resp.status})`);
    }
    return toTemplateList(await resp.json());
  };

  const onRenderEmailTemplate = async (args: {
    templateId: string;
    regardingEntityType?: string;
    regardingRecordId?: string;
  }): Promise<IEmailTemplateRenderResult> => {
    const resp = await authenticatedFetch(`${base}/api/communications/template/render`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        templateId: args.templateId,
        regardingEntityType: args.regardingEntityType,
        regardingRecordId: args.regardingRecordId,
      }),
    });
    if (!resp.ok) {
      throw new Error(`Template render failed (${resp.status})`);
    }
    const data = (await resp.json()) as Partial<IEmailTemplateRenderResult>;
    return { subject: data.subject ?? '', body: data.body ?? '', isHtml: !!data.isHtml };
  };

  // AI "sparkle" draft (Wave E): POST the intent + current body/subject to the BFF, which owns the prompt text
  // (admin-editable growth path) and calls Azure OpenAI.
  const onDraftWithAi = async (req: IEmailAiDraftRequest): Promise<IEmailAiDraftResult> => {
    const resp = await authenticatedFetch(`${base}/api/communications/draft`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        intent: req.intent,
        userInstruction: req.userInstruction,
        currentBody: req.currentBody,
        isHtml: req.isHtml,
        subject: req.subject,
      }),
    });
    if (!resp.ok) {
      throw new Error(`AI draft failed (${resp.status})`);
    }
    const data = (await resp.json()) as Partial<IEmailAiDraftResult>;
    return { text: data.text ?? '', isHtml: data.isHtml, formattingLeftOut: data.formattingLeftOut };
  };

  return { onListEmailTemplates, onRenderEmailTemplate, onDraftWithAi };
}
