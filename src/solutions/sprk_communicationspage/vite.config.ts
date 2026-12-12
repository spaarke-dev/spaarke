// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// messaging-communication-app-r2 - task 040 (FR-11): the "simple shell" DataGrid Code Page pattern. @spaarke/ui-components is the
// built package in node_modules (its dist/), as the other DataGrid consumers use it (ADR-026).
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), { sharedLibsFromSource: false });
