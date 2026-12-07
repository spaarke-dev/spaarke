// Spaarke DataGrid Code Page — single-file bundle for Dataverse web resource deployment, from the shared code-page
// factory (src/solutions/vite.wizard.shared.ts, #3052). Copy this folder to src/solutions/<your-page-name>/ so the
// relative import below resolves. @spaarke/ui-components is the built package in node_modules, as in
// sprk_invoicespage / sprk_kpiassessmentspage. See docs/guides/DATAGRID-CODE-PAGE-HOST-CONTRACT.md for the contract.
import path from 'path';
import { fileURLToPath } from 'url';
import { createCodePageViteConfig } from '../vite.wizard.shared';

export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), { sharedLibsFromSource: false });
