/**
 * Rules Browser Code Page entry point (spaarke-rules-engine-r1 task 606, FR-39).
 *
 * A read-only browser of the applied docketing rules release: filters (jurisdiction, IP type, stage, rule family), each rule in controlled
 * English with its sources and assurance tier, and the open Tasks each version created. Data comes only from the BFF's rules store reads
 * (`GET /api/rules/releases/current/rules`, `GET /api/rules/releases/{releaseId}/rules/{ruleKey}`, task 606a) and the by-version report
 * (`GET /api/rules/reports/by-version`, task 419), through `authenticatedFetch`. The page makes no write call and never reads or writes
 * Dataverse itself (ADR-002; docs/standards/DATA-ACCESS-DECISION-CRITERIA.md: a BFF-served reference read).
 *
 * The page scaffolding is the e-billing pages' shared one (`src/solutions/_ebilling-shared/`, issue 2965): the theme, the async auth
 * bootstrap (`resolveRuntimeConfig` -> `setRuntimeConfig` -> `ensureAuthInitialized`, ADR-028) that the page waits on before it mounts, a
 * retry state when it fails (fail closed), and the themed surface with its error boundary.
 *
 * The Navigator side pane is registered on mount (root CLAUDE.md section 17, docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md):
 * `registerNavigator: true` makes `useCodePageBootstrap` call `ensureNavigatorSidePane()`.
 *
 * Web resource: sprk_rulesbrowser (see the build rename in package.json). Deployment is task 703's.
 */

import * as React from 'react';
import { useCodePageBootstrap } from '@spaarke/ui-components';
import { CodePageMessage, CodePageSpinner, CodePageSurface } from '../../_ebilling-shared/codePageChrome';
import { mountWizardPage } from '@spaarke/ui-components/utils/mountWizardPage';
import { App } from './App';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';
import { createRulesBrowserApi } from './services/rulesBrowserApi';

function Root() {
  const { theme, ready, bootstrapError, retry } = useCodePageBootstrap({
    label: 'RulesBrowser',
    registerNavigator: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Built once the runtime config is set (getBffBaseUrl throws before that).
  const api = React.useMemo(() => (ready ? createRulesBrowserApi(authenticatedFetch, getBffBaseUrl()) : null), [ready]);

  let body: React.ReactNode;
  if (bootstrapError) {
    body = (
      <CodePageMessage
        testId="rulesbrowser-auth-error"
        title="Unable to load the Rules browser"
        body="Sign-in could not be verified for this session. Retry, or reopen this page from Spaarke navigation."
        onRetry={retry}
        density="roomy"
      />
    );
  } else if (!api) {
    body = <CodePageSpinner testId="rulesbrowser-loading" label="Loading the Rules browser..." density="roomy" />;
  } else {
    body = <App api={api} />;
  }

  return (
    <CodePageSurface theme={theme} surfaceName="Rules Browser">
      {body}
    </CodePageSurface>
  );
}

mountWizardPage('RulesBrowser', Root);
