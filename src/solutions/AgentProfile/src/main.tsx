/**
 * Agent Profile Code Page entry point (specialist-legal-agents-contracts-r2 task 031, FR-26).
 *
 * Bootstrap is the shared one, as on the other BFF-calling code pages (`RuleReview`, `EmailPage`): `useCodePageBootstrap` sequences the theme,
 * the runtime config, the Navigator side pane (`registerNavigator`, i.e. `ensureNavigatorSidePane()`, root CLAUDE.md section 17) and the fail-closed
 * `@spaarke/auth` sign-in (ADR-028). The page mounts its content only after the bootstrap resolves; if it fails the page shows a retry state, never an
 * unauthenticated page. Every profile call goes through `authenticatedFetch` to the BFF host (HOST ONLY, no `/api` suffix; the client adds the route);
 * the page never writes Dataverse itself (ADR-002).
 *
 * Opened on a matter (`matterId`, or `id` + `typename=sprk_matter`, from the Xrm `data` envelope or the query string) it adds that matter's layer.
 *
 * Web resource: sprk_agentprofile (see the build rename in package.json). Deployment is task 042's.
 */

import * as React from 'react';
import { Button, FluentProvider, Spinner, Text, makeStyles, tokens } from '@fluentui/react-components';
import { AppErrorBoundary, CodePageThemeBarFrame, parseDataParams, useCodePageBootstrap } from '@spaarke/ui-components';
import { mountWizardPage } from '@spaarke/ui-components/utils/mountWizardPage';
import { App } from './App';
import { getBffBaseUrl, setRuntimeConfig } from './config/runtimeConfig';
import { authenticatedFetch, ensureAuthInitialized } from './services/authInit';
import { parseMatterLaunch } from './services/launch';
import { createProfileApi } from './services/profileApi';

const useStyles = makeStyles({
  surface: { height: '100%', backgroundColor: tokens.colorNeutralBackground1, color: tokens.colorNeutralForeground1 },
  centered: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    height: '100%',
    gap: tokens.spacingVerticalM,
    padding: tokens.spacingHorizontalXXL,
  },
});

function Root() {
  const s = useStyles();
  const matterId = React.useMemo(() => parseMatterLaunch(parseDataParams()), []);
  // The Light/Dark toggle shows at full page only: a launch from a matter (a `data` envelope or an id) is a dialog.
  const isFullPage = React.useMemo(() => matterId === undefined && !new URLSearchParams(window.location.search).has('data'), [matterId]);
  const { theme, ready, bootstrapError, retry } = useCodePageBootstrap({
    label: 'AgentProfile',
    registerNavigator: true,
    setRuntimeConfig,
    ensureAuthInitialized,
  });

  // Built once the runtime config is set (getBffBaseUrl throws before that).
  const api = React.useMemo(() => (ready ? createProfileApi(authenticatedFetch, getBffBaseUrl()) : null), [ready]);

  let body: React.ReactNode;
  if (bootstrapError) {
    body = (
      <div className={s.centered} data-testid="agentprofile-auth-error" role="alert">
        <Text size={500} weight="semibold">
          Unable to load Agent Profile
        </Text>
        <Text>Sign-in could not be verified for this session. Retry, or reopen this page from Spaarke navigation.</Text>
        <Button appearance="primary" onClick={retry}>
          Retry
        </Button>
      </div>
    );
  } else if (!api) {
    body = (
      <div className={s.centered} data-testid="agentprofile-loading">
        <Spinner label="Loading Agent Profile..." />
      </div>
    );
  } else {
    body = <App api={api} matterId={matterId} />;
  }

  return (
    <FluentProvider theme={theme} style={{ height: '100%' }}>
      <div className={s.surface}>
        <AppErrorBoundary surfaceName="Agent Profile">{isFullPage ? <CodePageThemeBarFrame>{body}</CodePageThemeBarFrame> : body}</AppErrorBoundary>
      </div>
    </FluentProvider>
  );
}

mountWizardPage('AgentProfile', Root);
