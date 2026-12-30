// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

const pageDir = path.dirname(fileURLToPath(import.meta.url));

export default createCodePageViteConfig(pageDir, {
  // One copy of MSAL for the shared auth library's source.
  aliases: { "@azure/msal-browser": path.resolve(pageDir, "node_modules/@azure/msal-browser") },
});
