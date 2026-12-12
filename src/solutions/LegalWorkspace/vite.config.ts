// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// LegalWorkspace bundles several shared libraries from source (the Console's widgets and sections). SpaarkeAi bundles this page's
// source too; its own config lists the same libraries.
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

const events = sharedLibSrc("Spaarke.Events.Components");
const communication = sharedLibSrc("Spaarke.Communication.Components");
const aiWidgets = sharedLibSrc("Spaarke.AI.Widgets");
const dailyBriefing = sharedLibSrc("Spaarke.DailyBriefing.Components");
const compose = sharedLibSrc("Spaarke.Compose.Components");

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  pinFluentToPage: false,
  extraSourceDirs: [events, communication, aiWidgets, dailyBriefing, compose],
  aliases: {
    "@spaarke/events-components/src": events,
    "@spaarke/events-components": events,
    "@spaarke/communication-components/src": communication,
    "@spaarke/communication-components": communication,
    "@spaarke/ai-widgets": aiWidgets,
    "@spaarke/daily-briefing-components": dailyBriefing,
    "@spaarke/compose-components": compose,
  },
  // Prefer .ts/.tsx over .js so stale tsc-emit siblings never silently shadow source.
  preferTsExtensions: true,
  dedupe: [...SINGLE_COPY_DEDUPE, "@fluentui/react-context-selector", "@lexical/react", "lexical"],
});
