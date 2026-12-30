// Code Page build config from the shared factory - see ../vite.wizard.shared.ts
// Spaarke DataGrid Framework R1 - task 023: the "simple shell" Code Page pattern. @spaarke/ui-components is the built package in
// node_modules (its dist/), the same resolution path EventsPage uses (ADR-026).
import path from "path";
import { fileURLToPath } from "url";
import { createCodePageViteConfig } from "../vite.wizard.shared";

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), { sharedLibsFromSource: false });
