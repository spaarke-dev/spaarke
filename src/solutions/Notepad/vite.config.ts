// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc } from "../vite.wizard.shared";

const sharedLibRoot = sharedLibSrc("Spaarke.UI.Components");

// DEF-10 (2026-07-04): alias the subpath prefixes to DIRECTORIES rather than to barrel `index.ts` files. This lets deep-path
// imports such as `@spaarke/ui-components/services/PolymorphicResolverService` resolve through Vite's default file lookup,
// skipping the barrel and its transitive re-exports (services barrel pulls in EntityCreationService -> `mammoth` docx parser,
// ~300 KB; utils barrel pulls in top-level barrel; top-level barrel pulls in Lexical + PDF.js + App Insights). Barrel behavior is
// preserved because Vite still resolves the bare subpath (e.g. `@spaarke/ui-components/utils`) to `utils/index.ts` by default
// file-lookup, matching the previous alias exactly.
// UAC-r2 task 147 r1: the memo create goes through the BFF, authenticated by @spaarke/auth (aliased to source by the factory,
// as the SmartTodo code page does).
export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  pinFluentToPage: false,
  aliases: {
    "@spaarke/ui-components/PanelSplitter": path.resolve(sharedLibRoot, "components/PanelSplitter/index.ts"),
    "@spaarke/ui-components/hooks": path.resolve(sharedLibRoot, "hooks"),
    "@spaarke/ui-components/services": path.resolve(sharedLibRoot, "services"),
    "@spaarke/ui-components/utils": path.resolve(sharedLibRoot, "utils"),
    "@spaarke/ui-components": path.resolve(sharedLibRoot, "index.ts"),
  },
  // Ensure shared lib imports resolve from Notepad's node_modules
  dedupe: ["react", "react-dom", "@fluentui/react-components", "@fluentui/react-icons"],
  // Dev server only: allow Vite to resolve shared lib dependencies from Notepad's node_modules
  overrides: {
    optimizeDeps: { include: ["@fluentui/react-components", "@fluentui/react-icons", "react", "react-dom"] },
  },
});
