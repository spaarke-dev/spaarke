import * as React from 'react';
import { FluentProvider, makeStyles, tokens, Text, webDarkTheme } from '@fluentui/react-components';
import type { Theme } from '@fluentui/react-components';
import { useMsal } from '@azure/msal-react';
import { InteractionStatus } from '@azure/msal-browser';
import { BrowserRouter, Routes, Route, useNavigate } from 'react-router-dom';
import {
  resolveCodePageTheme,
  setupCodePageThemeListener,
  setUserThemePreference,
} from '@spaarke/ui-components/utils/themeStorage';
import { DataGridExternalHostProvider } from '@spaarke/ui-components/components/DataGrid/DataGridExternalHost';
import { APP_VERSION } from './config';
import { isDevMockEnabled } from './dev-mock';
import { clearStoredRealm } from './auth/realm';
import { clearInviteCode } from './auth/invite-code';
import { clearActiveBackend } from './auth/backend-selection';
import { clearGridClientCache } from './services/gridDataverseClient';
import { accountsForActivePlane, isWorkforceHomePlaneActive } from './auth/msal-auth';
import { AppHeader, portalTitleFor } from './components/AppHeader';
import { AuthGuard } from './components/AuthGuard';
import { ErrorBoundary } from './components/ErrorBoundary';
import { NotificationBell } from './components/shell/NotificationBell';
import { usePhoneTouchTargetStyles } from './components/phoneLayout';
import { RecordOpenerProvider } from './components/detail/RecordOpener';
import { RecordDeepLink } from './components/detail/RecordDeepLink';
import { ProjectLinkRedirect } from './components/detail/ProjectLinkRedirect';
import { NotFoundView } from './components/NotFoundView';
import { WorkspaceHomePage } from './pages/WorkspaceHomePage';
import { DocumentUploadPage } from './pages/DocumentUploadPage';
import { InvoiceSubmitPage } from './pages/InvoiceSubmitPage';
import { INVOICE_SUBMIT_PATH } from './pages/invoiceSubmitLink';
import { SettingsPage } from './pages/SettingsPage';
import { TeamsHostProvider } from './components/auth/TeamsHostContext';
import { WorkforceHomeGate, isHomeGateActive } from './components/auth/WorkforceHomeGate';
import type { PortalUser } from './types';

const useStyles = makeStyles({
  root: {
    display: 'flex',
    flexDirection: 'column',
    // Use 100dvh to guarantee full viewport height regardless of parent container
    // height in the SWA hosting context (parent may be height: auto)
    height: '100dvh',
    backgroundColor: tokens.colorNeutralBackground1,
    color: tokens.colorNeutralForeground1,
    overflow: 'hidden',
  },
  content: {
    flex: '1 1 auto',
    display: 'flex',
    flexDirection: 'column',
    overflow: 'auto',
    // Hide scrollbar track but preserve mouse-wheel scrolling
    scrollbarWidth: 'none',
    msOverflowStyle: 'none',
  },
  footer: {
    padding: `${tokens.spacingVerticalS} ${tokens.spacingHorizontalL}`,
    borderTopWidth: '1px',
    borderTopStyle: 'solid',
    borderTopColor: tokens.colorNeutralStroke2,
    backgroundColor: tokens.colorNeutralBackground2,
    display: 'flex',
    justifyContent: 'flex-end',
    flexShrink: 0,
  },
});

/**
 * Map an MSAL account to the PortalUser shape used by AppHeader and pages.
 */
function accountToPortalUser(account: ReturnType<typeof useMsal>['accounts'][0] | undefined): PortalUser | null {
  if (!account) return null;
  const nameParts = (account.name ?? '').split(' ');
  return {
    userName: account.username,
    firstName: nameParts[0] ?? '',
    lastName: nameParts.slice(1).join(' '),
    displayName: account.name ?? account.username,
    tenantId: account.tenantId,
  };
}

/**
 * Inner shell — needs to be inside BrowserRouter to use useNavigate.
 */
const AppShell: React.FC<{
  isDark: boolean;
  onToggleDark: () => void;
  portalUser: PortalUser | null;
  teamsHost: boolean;
  onSignOut: () => void;
}> = ({ isDark, onToggleDark, portalUser, teamsHost, onSignOut }) => {
  const styles = useStyles();
  // At phone width every Fluent control in the app, portalled dialogs and menus included, is a 44px target (task 048).
  usePhoneTouchTargetStyles();
  const navigate = useNavigate();
  const { inProgress } = useMsal();
  // The workforce home plane holds the workspace back until the contact is registered or linked (A9, task 058); every
  // other plane is ready at once.
  const [homeReady, setHomeReady] = React.useState(() => !isHomeGateActive());

  return (
    <div className={styles.root}>
      <AppHeader
        isDark={isDark}
        portalUser={portalUser}
        onSettingsClick={() => navigate('/settings')}
        onSignOut={onSignOut}
        teamsHost={teamsHost}
        // Partner (CIAM) vs internal contact (workforce home plane, in a browser or Teams) — the same plane rule as
        // me-client's fallback plane. The plane is mounted before the app renders (standalone-plane.ts / TeamsHostAdapter).
        title={portalTitleFor(teamsHost || isWorkforceHomePlaneActive())}
        // Only for a signed-in user with no MSAL interaction running: the bell reads the BFF as soon as it mounts, which
        // must neither precede sign-in nor compete with a redirect or token renewal that is still in progress. On the
        // workforce home plane it also waits for the registration gate (an unregistered contact is refused by the BFF).
        bell={portalUser && inProgress === InteractionStatus.None && homeReady ? <NotificationBell /> : null}
      />

      <main className={styles.content}>
        <AuthGuard teamsHost={teamsHost}>
          <ErrorBoundary>
            {/* Sign out on the email-missing screen (R4 task 042): the browser only; Teams has no account of ours. */}
            <WorkforceHomeGate onReady={setHomeReady} onSignOut={teamsHost ? undefined : onSignOut}>
              {/* Opens the record a `?record={type}:{id}` link names, once signed in (task 055, FR-07). */}
              <RecordDeepLink teamsHost={teamsHost} />
              <Routes>
                <Route path="/" element={<WorkspaceHomePage teamsHost={teamsHost} onNavigate={navigate} />} />
                {/* The standalone Project page is retired (D-53): an old `/project/{id}` link opens the record view on the workspace. */}
                <Route path="/project/:id" element={<ProjectLinkRedirect />} />
                <Route path="/upload" element={<DocumentUploadPage teamsHost={teamsHost} />} />
                <Route path={INVOICE_SUBMIT_PATH} element={<InvoiceSubmitPage />} />
                <Route
                  path="/settings"
                  element={<SettingsPage isDark={isDark} onToggleDark={onToggleDark} portalUser={portalUser} />}
                />
                {/* Unknown paths render an explicit in-app 404 (not a silent redirect home). */}
                <Route path="*" element={<NotFoundView />} />
              </Routes>
            </WorkforceHomeGate>
          </ErrorBoundary>
        </AuthGuard>
      </main>

      <footer className={styles.footer}>
        <Text size={100} style={{ color: tokens.colorNeutralForeground4 }}>
          v{APP_VERSION}
        </Text>
      </footer>
    </div>
  );
};

/**
 * Root App component for the Secure External Workspace SPA.
 *
 * Provides:
 * - FluentProvider with Fluent UI v9 light/dark theming via shared 4-level cascade (ADR-021)
 * - Dark mode toggle persisted to localStorage and synced across tabs
 * - BrowserRouter (clean URLs) — deep links resolve via the SWA navigationFallback rewrite
 *   (staticwebapp.config.json, task 010); unknown paths render an in-app 404 view
 * - AuthGuard: redirects unauthenticated users to Entra login via MSAL
 * - Routes for WorkspaceHomePage (/), the /project/:id redirect to the record view (D-53), SettingsPage (/settings)
 * - ErrorBoundary wrapping all route content
 * - AppHeader with Spaarke logo, user settings link, and theme toggle
 * - DataGridExternalHostProvider ABOVE every route (unified-access-control-r2 task 157): every shared Spaarke
 *   grid in this app renders with no view picker and never requests the entity's saved-query list, whatever
 *   props reach it. A security setting: the BFF's external column allow-lists admit only each grid's own
 *   columns. ExternalSpaGridViewSelectorGuardTests asserts this mount.
 */
export const App: React.FC<{ teamsHost?: boolean }> = ({ teamsHost = false }) => {
  // Use shared 4-level theme cascade: localStorage > URL flags > navbar DOM > system preference.
  // resolveCodePageTheme() handles all levels including system preference fallback when
  // Dataverse context is unavailable (which is always the case for this external SPA).
  const [theme, setTheme] = React.useState<Theme>(resolveCodePageTheme);

  const { accounts, instance } = useMsal();
  const portalUser = isDevMockEnabled()
    ? {
        userName: 'jane.smith@externalfirm.com',
        firstName: 'Jane',
        lastName: 'Smith',
        displayName: 'Jane Smith (Mock)',
        tenantId: 'mock',
      }
    : accountToPortalUser(accountsForActivePlane(accounts)[0]);

  const isDark = theme === webDarkTheme;

  // Listen for theme changes: localStorage (cross-tab), custom events (same-tab), system preference
  React.useEffect(() => {
    const cleanup = setupCodePageThemeListener(setTheme);
    return cleanup;
  }, []);

  // Toggle persists to localStorage and dispatches custom event so all listeners (including
  // other tabs and shared components) pick up the change via setupCodePageThemeListener.
  const handleToggleDark = React.useCallback(() => {
    const newPreference = isDark ? 'light' : 'dark';
    setUserThemePreference(newPreference);
    // setUserThemePreference dispatches THEME_CHANGE_EVENT which setupCodePageThemeListener
    // handles, but we also set state directly for immediate UI response.
    setTheme(resolveCodePageTheme());
  }, [isDark]);

  // Sign out via MSAL logout (standard redirect). MSAL auth-config/cache storage untouched (NFR-05).
  // Also clears the per-tab home-realm choice (task 013) so the next sign-in re-shows the "My
  // organization / Partner" chooser and the user can switch planes; no-op for Teams (no stored realm)
  // and for dev mock mode (no live MSAL instance to log out of).
  const handleSignOut = React.useCallback(() => {
    if (isDevMockEnabled()) return;
    clearStoredRealm();
    clearInviteCode(); // task 185: the invite code is per tab and per sign-in
    // The tab's active customer key goes with the realm, so the next sign-in re-selects the customer (task 041).
    clearActiveBackend();
    clearGridClientCache(); // D-59: the grid configuration / metadata session cache ends with the session
    void instance.logoutRedirect();
  }, [instance]);

  return (
    <DataGridExternalHostProvider>
      <TeamsHostProvider teamsHost={teamsHost}>
        <FluentProvider theme={theme} style={{ height: '100%' }}>
          <BrowserRouter>
            {/* One record opener for the shell: the notification bell and a `?record=` deep link open the same detail view. */}
            <RecordOpenerProvider>
              <AppShell
                isDark={isDark}
                onToggleDark={handleToggleDark}
                portalUser={portalUser}
                teamsHost={teamsHost}
                onSignOut={handleSignOut}
              />
            </RecordOpenerProvider>
          </BrowserRouter>
        </FluentProvider>
      </TeamsHostProvider>
    </DataGridExternalHostProvider>
  );
};

export default App;
