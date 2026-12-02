/**
 * RecordDecisions code page: hosts RecordDecisionsPanel as a Dataverse `navigateTo` dialog
 * (spaarke-intake-pipeline-r1 task 018, FR-11).
 *
 * Launched by the "Decisions" ribbon button (`Spaarke.RecordDecisions.open` in `sprk_recorddecisions_launcher.js`) with the dialog data
 * `entity=<logical name>&id=<record id>`. A ribbon script has no React host, so `navigateTo` is the sanctioned launch (ADR-050); this
 * page is the minimal host that gives the panel its auth and theme. The panel is rendered directly (no modal envelope): the platform
 * dialog is the modal and its title the only header (see `RecordDecisionsPage.tsx`).
 *
 * Bootstrap reuses the shared `useWizardPageBootstrap` (ADR-028: `@spaarke/auth` -> `authenticatedFetch`; the theme comes from the stored
 * choice only, no `theme=` in the launch data). Reference page: `src/solutions/RecordFamily`.
 *
 * Not a Navigator host: `ensureNavigatorSidePane()` is deliberately NOT called. This is a dialog over a form, like the wizard dialogs and
 * the Record Family dialog; docking an app-level side pane from inside a modal dialog is wrong (see notes/018-record-decisions.md).
 */
import * as React from 'react';
import { createRoot } from 'react-dom/client';
import { useWizardPageBootstrap } from '@spaarke/ui-components/utils/useWizardPageBootstrap';
import { RecordDecisionsPage } from './RecordDecisionsPage';

function App() {
  const b = useWizardPageBootstrap('RecordDecisions');
  return <RecordDecisionsPage b={b} />;
}

const rootElement = document.getElementById('root');
if (rootElement) {
  createRoot(rootElement).render(
    <React.StrictMode>
      <App />
    </React.StrictMode>
  );
} else {
  console.error('[RecordDecisions] Root element not found');
}
