// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

// R4 task 055 (B-6 Option B, 2026-05-26): @spaarke/events-components is consumed as source (a file: dependency), so Vite
// transpiles and bundles it directly (no pre-built dist/). Mirrors EventsPage / SpaarkeAi. @spaarke/ui-components stays the
// built package in node_modules (`sharedLibsFromSource: false`).
const events = sharedLibSrc("Spaarke.Events.Components");

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  sharedLibsFromSource: false,
  extraSourceDirs: [events],
  aliases: {
    "@spaarke/events-components/src": events,
    "@spaarke/events-components": events,
  },
  preferTsExtensions: true,
  dedupe: [...SINGLE_COPY_DEDUPE, "@fluentui/react-context-selector"],
});
