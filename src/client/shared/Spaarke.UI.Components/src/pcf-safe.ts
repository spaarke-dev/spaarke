/**
 * PCF-Safe Barrel Export
 *
 * This entry point exports ONLY components, hooks, services, and types that are
 * verified compatible with React 16/17 (the PCF platform-provided version).
 *
 * PCF controls import the COMPILED build of this entry point (or deep dist/ paths, ADR-012) —
 * never a src/ path, which pulls React-19 types into the PCF (ADR-022, TS2786):
 *   import { RelationshipCountCard } from '@spaarke/ui-components/dist/pcf-safe';
 *
 * Code pages should import from the main barrel:
 *   import { SprkChat, WizardShell } from '@spaarke/ui-components';
 *
 * RULES FOR THIS FILE:
 * - NEVER export components that use React 18+ APIs (useId, useDeferredValue,
 *   useSyncExternalStore, use(), createRoot, etc.)
 * - NEVER export components that depend on Lexical (requires React 18+)
 * - NEVER export components that use Fluent UI v9 Portals with React 18 features
 * - All exports here must work with React.createElement / ReactDOM.render patterns
 *
 * @see ADR-022 — PCF controls use platform-provided React 16/17
 */

// ─── Components (PCF-safe) ─────────────────────────────────────────────────
// SprkModal + ModalWindowControls (spaarke-modal-system P5, task 070): the
// canonical modal shell is structurally React-16/17-safe (useState/useEffect/
// useCallback only — NO useId; the aria-labelledby id comes from a module
// counter for exactly this reason) and is added here per the P0 decision that
// "a specific preset can be added to pcf-safe later at low cost if a PCF ever
// needs one" — CommunicationConversationPanel's ConversationModal is that
// consumer. ModalWindowControls was already PCF-consumed via the MAIN barrel
// (a pre-existing deviation this export retires).
export { SprkModal } from './components/SprkModal/SprkModal';
export type {
  SprkModalProps,
  SprkModalDismiss,
  SprkModalBodyScroll,
  SprkModalNav,
} from './components/SprkModal/SprkModal';
export { ModalWindowControls } from './components/ModalWindowControls/ModalWindowControls';
export type { IModalWindowControlsProps } from './components/ModalWindowControls/ModalWindowControls';
export { RelationshipCountCard } from './components/RelationshipCountCard';
export { MiniGraph } from './components/MiniGraph';
export { AiSummaryPopover } from './components/AiSummaryPopover';
// DocumentRelationshipViewer + SemanticSearch shared pieces (#3093): hooks use useState/useMemo/
// useCallback/useEffect only; the filters use Fluent's useId (its own React 16 fallback), not React's.
export * from './components/DocumentRelationshipGraph';
export * from './components/SearchFilters';

// ─── Hooks (PCF-safe — React 16 compatible) ────────────────────────────────
export { useAiSummary } from './hooks';
export type { DocumentSummaryState, SummaryStatus, SummaryDocument, ExtractedEntities } from './hooks';
// Synchronous d3-force layout (useMemo only) — the DocumentRelationshipViewer PCF graph uses it (#3093).
export { useForceSimulation } from './hooks/useForceSimulation';
export type {
  ForceNode,
  ForceEdge,
  ForceSimulationOptions,
  ForceLayoutResult,
  PositionedNode,
  PositionedEdge,
} from './hooks/useForceSimulation';
// Live PCF theme (FR-16): useState/useEffect only — React 16-safe (ADR-022).
export { usePcfTheme } from './hooks/usePcfTheme';
export type { UsePcfThemeResult } from './hooks/usePcfTheme';
export { useResolvedPcfTheme } from './hooks/useResolvedPcfTheme';
// Note: useSseStream is React 18+ only (uses SprkChat internals) — NOT pcf-safe

// ─── Services (no React dependency) ────────────────────────────────────────
// BFF public feature flags (messaging-communication-app-r4 FR-11): `usePublicFeatureFlag` uses useState/useEffect
// only — React 16-safe. A PCF can also deep-import dist/services/publicFeatureFlags.
export {
  fetchPublicFeatureFlags,
  usePublicFeatureFlag,
  MESSAGE_ATTACHMENTS_FEATURE_FLAG,
} from './services/publicFeatureFlags';
export {
  FileUploadService,
  DocumentRecordService,
  MultiFileUploadService,
  NavMapClient,
} from './services/document-upload';
// `SdapApiClient` + `SdapApiClientOptions` + `OnUnauthorizedCallback` were REMOVED from this
// surface 2026-09-03. They belonged to this package's parallel upload client, which is deleted —
// `FileUploadService` now takes the shared SDAP client. Since 2026-11-24 (DEF-001) that client lives
// in this package (`services/sdap`, formerly `@spaarke/sdap-client`) and is exported from the MAIN
// barrel only — not from this PCF-safe entry, because no PCF uses it. Consumers construct it as:
//
//     import { SdapApiClient } from '@spaarke/ui-components';
//     new FileUploadService(new SdapApiClient({ baseUrl, authenticatedFetch }), logger);

// ─── Types (no React dependency) ────────────────────────────────────────────
export type { MiniGraphNode, MiniGraphEdge } from './types/MiniGraphTypes';
export type { ILookupItem } from './types/LookupTypes';
// Minimal Web API types (#3100): import-free; the one copy LegalWorkspace and daily-briefing-components re-export.
export type { WebApiEntity, WebApiRetrieveMultipleResult, IWebApi } from './types/WebApiLike';
// DrillInteraction moved to @spaarke/visuals (VHVU-042). Import it from there:
//   import type { DrillInteraction } from '@spaarke/visuals/types';

// ─── Utilities (no React dependency) ────────────────────────────────────────
export { createLogger } from './utils/logger';
// Result pattern (#3100): import-free; the one copy LegalWorkspace and daily-briefing-components re-export.
export { ok, fail, tryCatch } from './utils/result';
export type { IResult, IResultError, ISuccessResult, IFailureResult } from './utils/result';
// OpenAI function-schema + Binding JSON validators (#3094): import-free; the one client copy for
// PlaybookBuilder and ScopeConfigEditor. The server `OpenAiFunctionSchemaValidator` is the source of truth.
export {
  findFirstSchemaError,
  validateSchemaForAuthoring,
  validateChipTransitionsJson,
  validateOnEventBindingsJson,
  validateMatchConditionsJson,
} from './utils/openAiSchemaValidator';
// "Open in desktop" (ISS-004): import-free, so PCFs can use it — or deep-import dist/utils/openInDesktopApp.
export {
  openInDesktopApp,
  saveBlobAsFile,
  documentContentUrl,
  OPEN_IN_DESKTOP_FAILED_MESSAGE,
} from './utils/openInDesktopApp';
export type { IDesktopOpenLinks, IOpenInDesktopAppOptions, DesktopOpenResult } from './utils/openInDesktopApp';
