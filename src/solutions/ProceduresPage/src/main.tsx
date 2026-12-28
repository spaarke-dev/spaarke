/**
 * Procedures Code Page entry point (ebilling-r1 task 196). Copied from RuleReview's `main.tsx`.
 *
 * The page scaffolding is the e-billing pages' shared one (`src/solutions/_ebilling-shared/`, issue 2965): the theme, the async auth bootstrap
 * (`resolveRuntimeConfig` -> `setRuntimeConfig` -> `ensureAuthInitialized`, ADR-028), and the themed surface with its error boundary. The
 * page mounts only after the bootstrap resolves; if it fails the page shows a retry state (fail closed). Every Procedure call goes through
 * `authenticatedFetch` to the BFF; the page never writes Dataverse rows itself (ADR-002). Its only `Xrm.WebApi` use is read only: the
 * Procedure list (owner choice A1) and the firm and contact lookups (`services/lookups.ts`).
 *
 * The Navigator side pane is registered on mount (root CLAUDE.md section 17, docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md).
 *
 * Web resource: sprk_procedurespage (see the build rename in package.json).
 */

import * as React from 'react';
import { createXrmNavigationService, getXrm, parseDataParams, CodePageThemeBarFrame, useCodePageBootstrap } from '@spaarke/ui-components';
import { CodePageMessage, CodePageSpinner, CodePageSurface } from '../../_ebilling-shared/codePageChrome';
import { mountWizardPage } from '@spaarke/ui-components/utils/mountWizardPage';
import { App } from './App';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';
import { createProcedureApi } from './services/procedureApi';
import { createLookups, createReadOnlyDataService } from './services/lookups';
import { parseProcedureLaunch } from './services/launch';
import { browserFileDeps } from './services/fileActions';
import { createRuleReviewOpener, type XrmNavigationLike } from './services/navigation';

function Root() {
  // The Procedure form's "Manage in Procedures page" command passes `procedureId`; read once at launch. Absent or invalid, the list opens.
  const initialProcedureId = React.useMemo(() => parseProcedureLaunch(parseDataParams()), []);
  // The Light/Dark toggle shows at full page only (the sitemap entry carries no launch data; the form command opens a dialog).
  const isFullPage = React.useMemo(
    () => initialProcedureId === undefined && !new URLSearchParams(window.location.search).has('data'),
    [initialProcedureId]
  );
  const { theme, ready, bootstrapError, retry } = useCodePageBootstrap({
    label: 'ProceduresPage',
    registerNavigator: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Built once the runtime config is set (getBffBaseUrl throws before that).
  const services = React.useMemo(() => {
    if (!ready) return null;
    const api = createProcedureApi(authenticatedFetch, getBffBaseUrl());
    const data = createReadOnlyDataService();
    return {
      api,
      listData: data,
      // The pickers open the Dataverse side pane when this frame can reach Xrm.Utility.lookupObjects (as RuleReview's firm picker).
      lookups: createLookups(data, getXrm('lookupObjects')?.Utility?.lookupObjects ? createXrmNavigationService() : undefined),
      fileDeps: browserFileDeps(api),
      // navigateTo is called here, on the getXrm value itself, so the Xrm capability guard can follow it (a returned Navigation is a blind spot).
      openRuleReview: createRuleReviewOpener((): XrmNavigationLike | undefined => {
        const navigation = getXrm('navigation')?.Navigation;
        return navigation ? { navigateTo: (input, options) => navigation.navigateTo(input, options) } : undefined;
      }),
    };
  }, [ready]);

  let body: React.ReactNode;
  if (bootstrapError) {
    body = (
      <CodePageMessage
        testId="procedures-auth-error"
        title="Unable to load Procedures"
        body="Sign-in could not be verified for this session. Retry, or reopen this page from Spaarke navigation."
        onRetry={retry}
        density="roomy"
      />
    );
  } else if (!services) {
    body = <CodePageSpinner testId="procedures-loading" label="Loading Procedures..." density="roomy" />;
  } else {
    body = (
      <App
        api={services.api}
        lookups={services.lookups}
        listData={services.listData}
        fileDeps={services.fileDeps}
        openRuleReview={services.openRuleReview}
        initialProcedureId={initialProcedureId}
      />
    );
  }

  return (
    <CodePageSurface theme={theme} surfaceName="Procedures">
      {isFullPage ? <CodePageThemeBarFrame>{body}</CodePageThemeBarFrame> : body}
    </CodePageSurface>
  );
}

mountWizardPage('ProceduresPage', Root);
