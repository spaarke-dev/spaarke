// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), {
  sharedLibsFromSource: false,
  preferTsExtensions: true,
});
