// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// SpaarkeAi (the Console) bundles several other source trees. `extraSourceDirs` is every one of them: their bare imports resolve to
// THIS project's node_modules and their JSX goes through the React plugin. Keep it in step with the path filter of
// .github/workflows/deploy-spaarke-ai.yml: a folder missing there means a merged change to it is not built with the Console (ISS-006).
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

const pageDir = path.dirname(fileURLToPath(import.meta.url));
const solutionSrc = (solution: string) => path.resolve(pageDir, "..", solution, "src");

const aiWidgets = sharedLibSrc("Spaarke.AI.Widgets");
// Task 114 (2026-05-22): @spaarke/events-components hosts the CalendarSection/GridSection/filter components consumed by both the
// standalone EventsPage code page AND the Calendar workspace widget (task 115).
const events = sharedLibSrc("Spaarke.Events.Components");
// messaging-communication-app-r2 task 030 (2026-07-19): @spaarke/communication-components hosts the rich Pattern D
// CommunicationsWorkspaceWidget, consumed here transitively via the aliased LegalWorkspace section shim
// (communications.registration.ts) - DUAL-DEPLOY consumer (NFR-07).
const communication = sharedLibSrc("Spaarke.Communication.Components");
// R4 task 020 (2026-06-10): @spaarke/smart-todo-components hoist for the LegalWorkspace todo section + future SpaarkeAi Direct
// widget (Pattern D).
const smartTodo = sharedLibSrc("Spaarke.SmartTodo.Components");
// spaarkeai-compose-r1 task 042 (2026-06-29): @spaarke/compose-components hosts the TipTap-based ComposeEditor widget (task 045).
// The ComposeWorkspace orchestrator (lives in this solution) imports the editor from this shared lib per W4 architectural lock
// (shared lib = reusable editor; solution = workspace-specific surfaces).
const compose = sharedLibSrc("Spaarke.Compose.Components");
// spaarkeai-assistant-enhancements-r1 task 050 (2026-07-22): @spaarke/notifications (notification-spine client lib) is consumed by
// SpaarkeAi's notificationsBootstrap.ts and the R3 communications widget arrival badge/toast; source-aliased like the rest.
const notifications = sharedLibSrc("Spaarke.Notifications");
// R2.1 hotfix (2026-06-19): @spaarke/daily-briefing-components hosts the full DailyBriefingApp + the createDailyBriefingRegistration
// factory. Not in `extraSourceDirs`: it is reached through aliases only, as before.
const dailyBriefing = sharedLibSrc("Spaarke.DailyBriefing.Components");

export default createCodePageViteConfig(pageDir, {
  pinFluentToPage: false,
  extraSourceDirs: [
    aiWidgets,
    events,
    communication,
    smartTodo,
    compose,
    notifications,
    // The LegalWorkspace solution is a file: dependency ("legal-workspace": "file:../LegalWorkspace", exports ./src/index.ts). Its
    // source is bundled here, so its bare imports resolve to THIS project's node_modules. (Until 2026-11-13 a shared
    // legal-workspace facade package re-exported it - reuse-governance-tightening-r1 task 032 retired the facade.) There is no
    // alias for it: it resolves through the node_modules symlink to that solution's `exports` entry.
    solutionSrc("LegalWorkspace"),
    // spaarke-ontology-platform-r1 task 113 (D-26): the Console hosts these code-page wizards in-app
    // (components/shell/inAppWizardRenderers.tsx), so their sources are bundled here.
    solutionSrc("DocumentUploadWizard"),
    solutionSrc("FindSimilarCodePage"),
    solutionSrc("WorkspaceLayoutWizard"),
  ],
  // Map shared libraries to their source directories for direct source transpilation. This avoids the need for a pre-built dist/
  // and ensures tree-shaking works correctly. The `/src` deep-import keys come first so they do not become `src/src/...`.
  aliases: {
    "@spaarke/ui-components/src": sharedLibSrc("Spaarke.UI.Components"),
    "@spaarke/ai-widgets/src": aiWidgets,
    "@spaarke/ai-widgets": aiWidgets,
    "@spaarke/events-components/src": events,
    "@spaarke/events-components": events,
    "@spaarke/notifications/src": notifications,
    "@spaarke/notifications": notifications,
    "@spaarke/communication-components/src": communication,
    "@spaarke/communication-components": communication,
    "@spaarke/smart-todo-components/src": smartTodo,
    "@spaarke/smart-todo-components": smartTodo,
    "@spaarke/compose-components/src": compose,
    "@spaarke/compose-components": compose,
    // Both the root and the subpath aliases are needed because consumers import via the subpath specifier.
    "@spaarke/daily-briefing-components/widgets": path.resolve(dailyBriefing, "widgets"),
    "@spaarke/daily-briefing-components/components": path.resolve(dailyBriefing, "components"),
    "@spaarke/daily-briefing-components/hooks": path.resolve(dailyBriefing, "hooks"),
    "@spaarke/daily-briefing-components/services": path.resolve(dailyBriefing, "services"),
    "@spaarke/daily-briefing-components/types": path.resolve(dailyBriefing, "types"),
    "@spaarke/daily-briefing-components/utils": path.resolve(dailyBriefing, "utils"),
    "@spaarke/daily-briefing-components/src": dailyBriefing,
    "@spaarke/daily-briefing-components": dailyBriefing,
  },
  // Prefer .ts/.tsx over .js so stale tsc-emit siblings (if any escape .gitignore) never silently shadow source (Task 112).
  preferTsExtensions: true,
  dedupe: [
    ...SINGLE_COPY_DEDUPE,
    "@fluentui/react-context-selector",
    "@lexical/react",
    "lexical",
    // task 050 (2026-07-22): @spaarke/notifications is aliased to SOURCE, so its `@microsoft/signalr` peer import must resolve from
    // THIS app's node_modules (where it's installed), not the shared package's own (empty) node_modules chain.
    "@microsoft/signalr",
  ],
});
