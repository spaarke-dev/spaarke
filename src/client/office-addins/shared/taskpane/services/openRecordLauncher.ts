/**
 * openRecordLauncher.ts
 *
 * spaarkeai-word-add-in-r1 task 027 (FR-10): opens a Dataverse record from the pane via
 * `Office.context.ui.openBrowserWindow` (`OpenBrowserWindowApi` 1.1) — the mechanism Spike-2
 * (`projects/spaarkeai-word-add-in-r1/notes/spikes/spike-2-dialog-api.md`) recommended: Option 3,
 * read-only detail in-pane (task 026's `RelatedRecordCard`) plus a browser-tab escape hatch. Full
 * rationale + the branch-taken record: `projects/spaarkeai-word-add-in-r1/notes/027-record-open-mechanism.md`.
 *
 * Deliberately NOT the Office Dialog API. Spike-2 found the plain-browser-tab route has zero
 * remaining platform risk; both Dialog-API options ((1) an MDA form directly in the dialog, (2) a
 * Spaarke-hosted code page in the dialog) carry unresolved AMBER items the spike explicitly
 * declined to build against. This is not re-litigated here (spec.md ADR Tensions / ADR-050 Path C).
 *
 * No auth token travels with this call. The opened tab authenticates against Dataverse using the
 * browser's own AAD session (or prompts interactively) — exactly as it does when a user opens a
 * Dataverse link today, independent of `@spaarke/auth`'s BFF-scoped token entirely (Spike-2 §b,
 * item 2). ADR-028 / the `spaarke-sso-binding` invariants govern that BFF-scoped token; it is
 * NEVER read or passed here — no URL param, no window message, no MSAL construction in this file.
 *
 * URL shape reuses the existing "Quick Create" precedent (`App.tsx` `onQuickCreate`,
 * email-communication-solution-r4 task 072 / FR-25): config-driven `ORG_URL`, unset → a safe
 * no-op with a stated reason, never a broken window open. This does not invent a second
 * URL-building shape — it extends the SAME `main.aspx?etn=...&pagetype=entityrecord` pattern with
 * `id=` to open an EXISTING record rather than a blank create form (matches Spike-2's own probe
 * URL, `notes/spikes/spike-2-dialog-api.md` Probe 1).
 *
 * Every record GUID is canonicalized via `cleanGuid` (ADR-044) before it reaches the URL,
 * regardless of whether the caller's id was already clean — this is the point-of-use guarantee
 * ADR-044 requires for anything that builds a link.
 *
 * Shape follows the existing `createTodoLauncher.ts` precedent (pure URL builder + a thin,
 * injectable side-effecting wrapper) — see that file's header for the shared discipline. It is a
 * SEPARATE service, not an extension of `createTodoLauncher`: that launcher owns a create-form
 * payload and a `window.open` popup lifecycle; this one owns an EXISTING-record deep link and the
 * `OpenBrowserWindowApi` lifecycle Spike-2 selected. They share no state.
 *
 * **Task 150 (FR-10 amended 2026-12-03)**: the opened record is the full Spaarke app page (task 086's focused
 * `navbar=off` page is withdrawn) — see {@link buildOpenRecordUrl}'s doc comment. (Task 086 also added a generic
 * `openUrlInBrowserWindow` for its Word Send Email choice; task 096 replaced that choice with the Email tab and
 * removed the then-unused helper.)
 *
 * **Task 088 (UAT-1, `notes/042-uat-round3-2026-10-03.md` §3a)**: a link that names no app opens in the
 * user's DEFAULT model-driven app, which may not be Spaarke's. Every record link therefore names the Spaarke
 * user app by its UNIQUE name (`appname=`) — stable across environments, unlike the app GUID — taken from the
 * `SPAARKE_APP_NAME` build setting ({@link configuredSpaarkeAppName}; injected by `webpack.config.js` exactly
 * like `ORG_URL`, default `sprk_MatterManagement`). Empty → the link is built WITHOUT `appname` (the
 * behaviour before task 088), never with a guessed value.
 *
 * @see projects/spaarkeai-word-add-in-r1/spec.md FR-10
 * @see projects/spaarkeai-word-add-in-r1/notes/spikes/spike-2-dialog-api.md
 * @see projects/spaarkeai-word-add-in-r1/notes/027-record-open-mechanism.md
 * @see projects/spaarkeai-word-add-in-r1/notes/086-word-send-email-and-focused-open.md
 * @see projects/spaarkeai-word-add-in-r1/notes/088-save-tab-after-save.md
 */

import { cleanGuid } from '@spaarke/ui-components/guid';

/**
 * The Spaarke model-driven app's unique name, from the `SPAARKE_APP_NAME` build setting (task 088). An unset
 * or blank setting yields `''`, which {@link buildOpenRecordUrl} treats as "name no app". The default
 * (`sprk_MatterManagement`) lives in the build setting, not here — this function never invents one.
 */
export function configuredSpaarkeAppName(): string {
  return (process.env.SPAARKE_APP_NAME ?? '').trim();
}

/** Inputs for opening an existing Dataverse record from the pane. */
export interface OpenRecordInput {
  /**
   * Dataverse org URL (`ORG_URL` env, e.g. `https://contoso.crm.dynamics.com`). `undefined` or
   * empty degrades to a safe no-op — see {@link OpenRecordResult.reason}. Mirrors the Quick Create
   * precedent exactly: leaving `ORG_URL` unset disables the deep link rather than opening a
   * broken window.
   */
  orgUrl: string | undefined;
  /** Dataverse logical entity name, e.g. `sprk_matter`, `sprk_document`. */
  entityType: string;
  /** Record id in any form (braced, mixed-case) — canonicalized via `cleanGuid` before use. */
  recordId: string;
  /**
   * Task 088: the model-driven app to open the record in (its unique name). Omitted → the
   * `SPAARKE_APP_NAME` build setting ({@link configuredSpaarkeAppName}), so every caller names the Spaarke
   * app without having to thread it. `''` → no `appname` (the user's default app).
   */
  appName?: string;
}

/**
 * Outcome of an {@link openRecord} call — always a defined result, never a thrown exception for
 * an expected "not configured" / "no id" condition.
 */
export interface OpenRecordResult {
  /** `true` when a browser window/tab was actually opened. */
  opened: boolean;
  /** Present when `opened` is `false` — a human-readable reason. Also logged via `console.warn`. */
  reason?: string;
}

/**
 * Build the `main.aspx` deep-link URL for an existing record. Exported for tests; callers should
 * normally use {@link openRecord}, which also handles the unset-`orgUrl` / missing-id no-op cases
 * and performs the `cleanGuid` canonicalization.
 *
 * No `navbar` parameter (task 150, owner 2026-12-03: "it would be better if the link just opened the record in
 * the full app. this should be for all -- so view Document, view Record, copy Link"): the record opens in the
 * full Spaarke app, with its navigation and command bar. This withdraws task 086's focused page (`navbar=off`).
 * Every open-record link in the add-in comes from this builder. The Quick Create URL in `App.tsx`
 * (`onQuickCreate`, `cmdbar=false&navbar=off`) opens a blank create popup, not an existing record, and is a
 * separate builder.
 *
 * `appname=` (task 088): names the model-driven app the record opens in, by its unique name, URL-encoded.
 * A blank `appName` builds the link WITHOUT `appname` — the record then opens in the user's default app,
 * exactly as before task 088. Callers pass {@link configuredSpaarkeAppName} (or let {@link openRecord}
 * default to it).
 */
export function buildOpenRecordUrl(
  orgUrl: string,
  entityType: string,
  canonicalRecordId: string,
  appName = ''
): string {
  const app = appName.trim();
  const appParam = app ? `appname=${encodeURIComponent(app)}&` : '';
  return `${orgUrl}/main.aspx?${appParam}etn=${entityType}&id=${canonicalRecordId}&pagetype=entityrecord`;
}

/** The Console's web resource — Matter Management's "Work → Workspace" page (`notes/042-uat-round3-2026-10-03.md` §3a). */
export const SPAARKE_CONSOLE_WEB_RESOURCE = 'sprk_spaarkeai';

/**
 * Task 089 (UAT-10): the URL the Word ribbon's "Open Spaarke" opens — the Spaarke app at its Workspace (the
 * Console): `{orgUrl}/main.aspx?appname={appName}&pagetype=webresource&webresourceName=sprk_spaarkeai`.
 *
 * Built from the build settings only (`ORG_URL`, `SPAARKE_APP_NAME` — the same reader every record link uses,
 * {@link configuredSpaarkeAppName}); every query value is URL-encoded; no token, secret or BFF URL is ever part
 * of it. `null` when either setting is blank or `orgUrl` is not an absolute https URL — the command then says it
 * is not set up rather than opening a guessed or broken link (the pane's own ORG_URL rule, and §3a: "never a guess").
 */
export function buildOpenSpaarkeUrl(orgUrl: string | undefined, appName: string): string | null {
  const org = (orgUrl ?? '').trim().replace(/\/+$/, '');
  const app = appName.trim();
  if (!org || !app) {
    return null;
  }
  try {
    if (new URL(org).protocol !== 'https:') {
      return null;
    }
  } catch {
    return null;
  }
  return (
    `${org}/main.aspx?appname=${encodeURIComponent(app)}` +
    `&pagetype=webresource&webresourceName=${encodeURIComponent(SPAARKE_CONSOLE_WEB_RESOURCE)}`
  );
}

/**
 * `Office.context.ui.openBrowserWindow` — the mechanism Spike-2 selected for hosts that have it. Used by
 * {@link openFileUrl} when the host supports `OpenBrowserWindowApi` 1.1.
 */
function browserWindowOpener(url: string): void {
  Office.context.ui.openBrowserWindow(url);
}

/**
 * Task 120: whether `OpenBrowserWindowApi` 1.1 is supported right now — the same runtime check the adapters make for
 * `HostCapabilities.canOpenBrowserWindow` (never a manifest requirement). `false` outside Office or when the check
 * throws. Office on the web reports `false` (task 119).
 */
export function isOpenBrowserWindowSupported(): boolean {
  try {
    return Office.context.requirements.isSetSupported('OpenBrowserWindowApi', '1.1');
  } catch {
    return false;
  }
}

/**
 * Task 120: opens an https URL in a normal browser tab by whichever mechanism this host has —
 * `Office.context.ui.openBrowserWindow` where `OpenBrowserWindowApi` 1.1 is supported (desktop Word/Outlook), else
 * `window.open(url, '_blank')` from the click (Office on the web, where B2B guests work). The second is
 * {@link openFileUrl}'s existing fallback, reused: it detects a blocked pop-up and detaches `opener` itself, which the
 * `noopener` window feature would make impossible (with `noopener` `window.open` always returns `null`).
 */
export function openInBrowserTab(
  url: string,
  openers: {
    browserWindow?: (url: string) => void;
    windowOpen?: (url: string, target: string) => Window | null;
  } = {}
): OpenRecordResult {
  return openFileUrl(url, isOpenBrowserWindowSupported(), openers);
}

/**
 * Task 120: THE gate for every "Open in Spaarke" affordance in the pane (Save's View Document / Open Document / the
 * "Filed to" card, Find's rows, To Do's and Email's "Open in Spaarke"): `ORG_URL` is set AND the pane can open a tab
 * SOMEHOW — `canOpenBrowserWindow`, or a browser `window.open` (Office on the web). Before task 120 the affordances
 * were gated on `canOpenBrowserWindow` alone, so none of them showed on the web (task 119's finding) — where guests
 * work. Decided from capabilities, never `hostType` (NFR-10). `App` and `SaveView` pass its result as `canOpenRecord`.
 */
export function canOpenSpaarkeRecords(
  capabilities: { canOpenBrowserWindow: boolean },
  orgUrl: string | undefined = process.env.ORG_URL
): boolean {
  if (!orgUrl) {
    return false;
  }
  if (capabilities.canOpenBrowserWindow) {
    return true;
  }
  return typeof window !== 'undefined' && typeof window.open === 'function';
}

/**
 * Task 088 (UAT-5): opens an https file URL — the colliding document's `webUrl` from
 * `GET /api/documents/{id}/open-links` — by whichever of the two supported mechanisms the host has
 * (NFR-10: decided by capability, never `hostType`):
 *
 * - `canOpenBrowserWindow` → `Office.context.ui.openBrowserWindow` (desktop Word/Outlook), the same opener
 *   {@link openRecord} uses;
 * - otherwise → `window.open(url, '_blank')` (Office on the web, where `OpenBrowserWindowApi` is not
 *   supported). A `null` return means the browser blocked the window; that is reported, never swallowed.
 *
 * Only https: `openBrowserWindow` is documented to accept http/https only (Microsoft Learn, Office.UI;
 * OfficeDev/office-js#2820 closed "by design" for Office URI schemes), which is why the open-links
 * `desktopUrl` (`ms-word:…`) is not launched from the pane — see `notes/088-save-tab-after-save.md` §3.
 */
export function openFileUrl(
  url: string,
  canOpenBrowserWindow: boolean,
  openers: {
    browserWindow?: (url: string) => void;
    windowOpen?: (url: string, target: string) => Window | null;
  } = {}
): OpenRecordResult {
  if (canOpenBrowserWindow) {
    (openers.browserWindow ?? browserWindowOpener)(url);
    return { opened: true };
  }

  const opened = (openers.windowOpen ?? ((u: string, t: string) => window.open(u, t)))(url, '_blank');
  if (!opened) {
    const reason = 'Your browser blocked the new window. Allow pop-ups for this add-in and try again.';
    console.warn(`[Spaarke] Open file: ${reason}`);
    return { opened: false, reason };
  }
  // The opened page must not be able to script this pane (the noopener feature would hide the null check above).
  opened.opener = null;
  return { opened: true };
}

/**
 * Task 094 (UAT round 4 trial): launches `ms-word:` by a synthetic anchor click — the one mechanism
 * community evidence (OfficeDev/office-js#6926, Win Word 2608) showed launching desktop Word from a
 * task pane. **No SUPPORTED Office.js call can do this**: `openBrowserWindow` only accepts http/https
 * (Microsoft Learn, Office.UI; OfficeDev/office-js#2820 closed "by design" for Office URI schemes),
 * and a bare `window.open('ms-word:...')` from a task pane is undocumented. This is the owner-accepted
 * trial of that unsupported mechanism (2026-10-04: *"if this is just something to test, then fine"*).
 *
 * Nothing can detect a failed launch (no event, no promise rejection for a scheme the OS declines to
 * open) — this always reports `{ opened: true }`. "Open in browser" ({@link openFileUrl}) is the real
 * fallback button, never a retry of this one. Callers MUST gate the "Open in Word" affordance on
 * {@link HostCapabilities.canOpenDesktopWord} themselves (NFR-10) — this function does not re-check it.
 */
export function openDesktopUrl(
  url: string,
  click: (anchor: HTMLAnchorElement) => void = anchor => anchor.click()
): OpenRecordResult {
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.style.display = 'none';
  document.body.appendChild(anchor);
  try {
    click(anchor);
  } finally {
    document.body.removeChild(anchor);
  }
  return { opened: true };
}

/**
 * Opens an existing Dataverse record in a new browser tab, following Spike-2's Option 3.
 *
 * Safe no-op (never throws, never opens a broken/blank window) when:
 * - `orgUrl` is unset — mirrors the Quick Create precedent exactly (`App.tsx` `onQuickCreate`).
 * - `recordId` is empty once canonicalized.
 *
 * Callers MUST gate the affordance itself on {@link canOpenSpaarkeRecords} (NFR-10).
 *
 * Task 120: the default opener is {@link openInBrowserTab} — `openBrowserWindow` where supported, else `window.open`
 * (Office on the web). A blocked pop-up comes back as `{ opened: false, reason }`. An injected `opener` that returns
 * nothing is taken as opened.
 */
export function openRecord(
  input: OpenRecordInput,
  opener: (url: string) => OpenRecordResult | void = url => openInBrowserTab(url)
): OpenRecordResult {
  if (!input.orgUrl) {
    const reason = 'ORG_URL is not configured.';
    console.warn(`[Spaarke] Open record disabled: ${reason}`);
    return { opened: false, reason };
  }

  const id = cleanGuid(input.recordId);
  if (!id) {
    const reason = 'No record id was available to open.';
    console.warn(`[Spaarke] Open record disabled: ${reason}`);
    return { opened: false, reason };
  }

  const url = buildOpenRecordUrl(input.orgUrl, input.entityType, id, input.appName ?? configuredSpaarkeAppName());
  return opener(url) ?? { opened: true };
}
