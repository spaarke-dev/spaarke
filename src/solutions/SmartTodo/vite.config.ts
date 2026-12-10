// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig, sharedLibSrc } from "../vite.wizard.shared";

const sharedLibRoot = sharedLibSrc("Spaarke.UI.Components");

// Task 070b added @spaarke/auth for the launch-context wizard host (aliased to source by the factory). The ui-components subpaths
// below point at the files this page uses, not at directories.
export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  pinFluentToPage: false,
  aliases: {
    "@spaarke/ui-components/PanelSplitter": path.resolve(sharedLibRoot, "components/PanelSplitter/index.ts"),
    "@spaarke/ui-components/hooks": path.resolve(sharedLibRoot, "hooks/useTwoPanelLayout.ts"),
    "@spaarke/ui-components/TodoDetail": path.resolve(sharedLibRoot, "components/TodoDetail/index.ts"),
    "@spaarke/ui-components/AssociateToStep": path.resolve(sharedLibRoot, "components/AssociateToStep/index.ts"),
    "@spaarke/ui-components/services": path.resolve(sharedLibRoot, "services/index.ts"),
    "@spaarke/ui-components/utils": path.resolve(sharedLibRoot, "utils/index.ts"),
    "@spaarke/ui-components": path.resolve(sharedLibRoot, "index.ts"),
  },
  // Ensure shared lib imports resolve from SmartTodo's node_modules
  dedupe: ["react", "react-dom", "@fluentui/react-components", "@fluentui/react-icons"],
  // Dev server only: allow Vite to resolve shared lib dependencies from SmartTodo's node_modules
  overrides: {
    optimizeDeps: { include: ["@fluentui/react-components", "@fluentui/react-icons", "react", "react-dom"] },
  },
});
