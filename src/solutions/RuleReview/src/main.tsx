/**
 * Rule Review Code Page entry point (ebilling-r1 task 077, FR-28).
 *
 * The page scaffolding is the e-billing pages' shared one (`src/solutions/_ebilling-shared/`, issue 2965): the theme, the async auth bootstrap
 * (`resolveRuntimeConfig` -> `setRuntimeConfig` -> `ensureAuthInitialized`, ADR-028), and the themed surface with its error boundary. The
 * page mounts only after the bootstrap resolves; if it fails the page shows a retry state (fail closed). Every rule set call goes through
 * `authenticatedFetch` to the BFF; the page never writes Dataverse rows itself (ADR-002). The only `Xrm.WebApi` use is the read-only firm
 * lookup (`services/firmLookup.ts`).
 *
 * The Navigator side pane is registered on mount (root CLAUDE.md section 17, docs/architecture/SPAARKE-SIDE-PANE-NAVIGATION.md).
 *
 * Web resource: sprk_rulereviewpage (see the build rename in package.json). Deployment is task 079's.
 */

import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import { createXrmNavigationService, getXrm, parseDataParams, ThemeToggle } from '@spaarke/ui-components';
import { useCodePageBootstrap } from '../../_ebilling-shared/codePageBootstrap';
import { CodePageMessage, CodePageSpinner, CodePageSurface } from '../../_ebilling-shared/codePageChrome';
import { mountWizardPage } from '@spaarke/ui-components/utils/mountWizardPage';
import { App } from './App';
import { setRuntimeConfig, getBffBaseUrl } from './config/runtimeConfig';
import { ensureAuthInitialized, authenticatedFetch } from './services/authInit';
import { createRuleSetApi } from './services/ruleSetApi';
import { createFirmLookup } from './services/firmLookup';
import { parseRuleSetLaunch } from './services/launch';

const useStyles = makeStyles({
  // FR-19 (spaarke-mda-darkmode-theme-r3): full page only. A slim right-aligned strip holds the Light/Dark toggle.
  page: {
    display: 'flex',
    flexDirection: 'column',
    height: '100%',
  },
  themeBar: {
    display: 'flex',
    justifyContent: 'flex-end',
    alignItems: 'center',
    flexShrink: 0,
    paddingInline: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalXXS,
  },
  pageContent: {
    flexGrow: 1,
    minHeight: 0,
    overflow: 'hidden',
  },
});

function Root() {
  const s = useStyles();
  // DEF-069: the rule set form's "Rule Review" command passes `ruleSetId`; read once at launch. Absent or invalid, the list opens as before.
  const initialRuleSetId = React.useMemo(() => parseRuleSetLaunch(parseDataParams()), []);
  // FR-19: the Light/Dark toggle shows at full page only. The sitemap entry carries no launch data; the rule set form's
  // command opens the page in a dialog with `data=ruleSetId=...`, so a rule set id or any `data` envelope hides it.
  const isFullPage = React.useMemo(
    () => initialRuleSetId === undefined && !new URLSearchParams(window.location.search).has('data'),
    [initialRuleSetId]
  );
  const { theme, ready, bootstrapError, retry } = useCodePageBootstrap({
    label: 'RuleReview',
    registerNavigator: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Built once the runtime config is set (getBffBaseUrl throws before that).
  const services = React.useMemo(
    () =>
      ready
        ? {
            api: createRuleSetApi(authenticatedFetch, getBffBaseUrl()),
            // D-219 Q5: the Firm picker opens the Dataverse side pane when this frame can reach Xrm.Utility.lookupObjects.
            firmLookup: createFirmLookup(undefined, getXrm('lookupObjects')?.Utility?.lookupObjects ? createXrmNavigationService() : undefined),
          }
        : null,
    [ready]
  );

  let body: React.ReactNode;
  if (bootstrapError) {
    body = (
      <CodePageMessage
        testId="rulereview-auth-error"
        title="Unable to load Rule Review"
        body="Sign-in could not be verified for this session. Retry, or reopen this page from Spaarke navigation."
        onRetry={retry}
        density="roomy"
      />
    );
  } else if (!services) {
    body = <CodePageSpinner testId="rulereview-loading" label="Loading Rule Review..." density="roomy" />;
  } else {
    body = <App api={services.api} firmLookup={services.firmLookup} initialRuleSetId={initialRuleSetId} />;
  }

  return (
    <CodePageSurface theme={theme} surfaceName="Rule Review">
      {isFullPage ? (
        <div className={s.page}>
          <div className={s.themeBar}>
            <ThemeToggle />
          </div>
          <div className={s.pageContent}>{body}</div>
        </div>
      ) : (
        body
      )}
    </CodePageSurface>
  );
}

mountWizardPage('RuleReview', Root);
