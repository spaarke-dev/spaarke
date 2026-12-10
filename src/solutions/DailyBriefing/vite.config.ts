// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc, SINGLE_COPY_DEDUPE } from "../vite.wizard.shared";

const dailyBriefing = sharedLibSrc("Spaarke.DailyBriefing.Components");

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  extraSourceDirs: [dailyBriefing],
  aliases: { "@spaarke/daily-briefing-components": dailyBriefing },
  dedupe: [...SINGLE_COPY_DEDUPE, "react-window"],
  // Handle CJS modules from shared library dependencies (react-window, etc.)
  commonjsMixedEsModules: true,
});
