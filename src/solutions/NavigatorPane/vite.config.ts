// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

const pageDir = path.dirname(fileURLToPath(import.meta.url));

export default createCodePageViteConfig(pageDir, {
  sharedLibsFromSource: false,
  aliases: {
    "@spaarke/ui-components/services": path.resolve(pageDir, "../../client/shared/Spaarke.UI.Components/dist/services"),
  },
});
