// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// @spaarke/ui-components and @spaarke/auth are the built packages in node_modules (their dist/), as the other DataGrid consumers use them (ADR-026).
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), { sharedLibsFromSource: false });
