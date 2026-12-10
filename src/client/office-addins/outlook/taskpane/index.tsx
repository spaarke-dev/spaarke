import React from 'react';
import type { AccountInfo } from '@azure/msal-browser';
import { App } from '@shared/taskpane';
import type { SavedTodoContext } from '@shared/taskpane/components/views/CreateTodoView';
import type { IHostAdapter } from '@shared/adapters';
import { OutlookAdapter } from '@shared/adapters/OutlookAdapter';
import { authService } from '@shared/services';
import { readInitialAction, type InitialAction } from '@shared/taskpane/initialAction';
import { startTaskpane, type TaskpaneMount } from '@shared/taskpane/startTaskpane';
import { describeStartupFailure } from '@shared/taskpane/utils/errorMessages';
import { useTheme } from '@shared/taskpane/hooks/useTheme';
import { Button, FluentProvider, MessageBar, MessageBarActions, MessageBarBody } from '@fluentui/react-components';

// The mount (Office.js ready → auth → API client → adapter → React root, version injection) is the shared
// `startTaskpane` (#3102); what is below is what only the Outlook pane does: the "Create To Do" hand-off (the deep-link
// action and the demo saved context), the browser test harness, and following the selected email.

/**
 * Read the `?action=` query param from the taskpane URL. Set by the former Outlook ribbon buttons "Create To Do"
 * (`?action=createTodo`, smart-todo-decoupling-r3 FR-27 / task 070) and "Submit Invoice" (`?action=submitInvoice`,
 * task 133), which package 1.1.4 removed (both are pane tabs); kept for a cached older manifest. The parsing is the
 * shared, tested `readInitialAction`.
 */
function readInitialActionFromUrl(): InitialAction | undefined {
  try {
    return readInitialAction(window.location.search);
  } catch {
    return undefined;
  }
}

/**
 * In the browser test harness (webpack dev mode) supply a demo "filed" context so
 * the inline Create To Do form is fully interactive without a real save — the
 * `demo-` communication id routes the create-To-Do call to a mocked success in App.
 *
 * In production this returns undefined until the SaveView → regarding wiring lands;
 * until then the Create To Do tab shows a "file this email first" prompt (correct
 * behavior — a To Do needs the record the email is filed to as its regarding).
 *
 * `regardingEntity` is the FRIENDLY type ("Matter"/"Project"/"Invoice") the BFF
 * `POST /api/office/todo` expects; App also maps the Dataverse logical name
 * defensively, so the future Save-flow wiring may pass either form.
 */
function buildDemoSavedContext(): SavedTodoContext | undefined {
  if (process.env.NODE_ENV !== 'development') {
    return undefined;
  }
  return {
    communicationId: 'demo-communication-0001',
    regardingEntity: 'Matter',
    regardingRecordId: '00000000-0000-0000-0000-000000000001',
    regardingName: 'Acme Corp — NDA (demo)',
  };
}

/**
 * True inside the browser test harness (`taskpane-test.html` sets the flag before the
 * bundle loads). Never true in a deployed build.
 */
function isBrowserTestMode(): boolean {
  try {
    return (window as unknown as { __SPAARKE_TEST_MODE__?: boolean }).__SPAARKE_TEST_MODE__ === true;
  } catch {
    return false;
  }
}

/**
 * Browser test harness only: replace the auth service methods with mocks so the taskpane
 * renders the authenticated app (Save + Create To Do tabs) without a real Entra sign-in.
 * The deployed build never calls this — the `.env` placeholder tenant/client would 401
 * against Entra otherwise, which is exactly what a UX harness must not require.
 */
function installMockAuth(): void {
  const mockAccount: AccountInfo = {
    homeAccountId: 'test-home-account',
    environment: 'login.microsoftonline.com',
    tenantId: 'test-tenant',
    username: 'test.user@spaarke.com',
    localAccountId: 'test-local-account',
    name: 'Test User',
  };
  const mutableAuth = authService as unknown as {
    isAuthenticated: () => boolean;
    getAccount: () => AccountInfo | null;
    getAccessToken: (scopes?: string[]) => Promise<string | null>;
    signIn: () => Promise<void>;
    signOut: () => Promise<void>;
  };
  mutableAuth.isAuthenticated = () => true;
  mutableAuth.getAccount = () => mockAccount;
  mutableAuth.getAccessToken = async () => 'mock-access-token';
  mutableAuth.signIn = async () => {
    /* no-op */
  };
  mutableAuth.signOut = async () => {
    /* no-op */
  };
}

/** Set once the shared mount has rendered the pane; a later item change renders through it. */
let pane: TaskpaneMount | undefined;

/**
 * Task 139: the pane follows the selected email. `<App>` is mounted under a key that changes on every item change, so a
 * change remounts it and every per-email state (save state, document identity, saved context, To Do seed) starts over
 * exactly as on a fresh open. Sign-in lives in the `authService` singleton, which a remount does not touch.
 */
let appKey = 0;
/** Bumped on every item change; a slower earlier change must not overwrite a later one. */
let itemChangeSequence = 0;
let itemChangedRegistered = false;

/**
 * The element for `<App>` on a host adapter. The URL deep-link action and the browser-harness demo context belong to the
 * pane's first open only; an item change starts the pane without them.
 */
function appElement(hostAdapter: IHostAdapter, mount: TaskpaneMount, firstOpen: boolean): React.ReactNode {
  const initialAction = firstOpen ? readInitialActionFromUrl() : undefined;
  const initialSavedContext = firstOpen ? buildDemoSavedContext() : undefined;
  return (
    <App
      key={appKey}
      hostAdapter={hostAdapter}
      title="Spaarke for Outlook"
      version={mount.version}
      buildDate={mount.buildDate}
      {...(initialAction ? { initialAction } : {})}
      {...(initialSavedContext ? { initialSavedContext } : {})}
    />
  );
}

/**
 * Task 139 (review F4): what the pane shows when it could not be started on the newly selected email. It must NOT leave
 * the previous email's pane up looking live. Retry tries to start the pane on whatever is selected now.
 */
const ItemStartFailure: React.FC<{ message: string; noItemSelected: boolean; onRetry: () => void }> = ({
  message,
  noItemSelected,
  onRetry,
}) => {
  const { theme } = useTheme();
  return (
    <FluentProvider theme={theme}>
      <MessageBar intent={noItemSelected ? 'info' : 'error'} layout="multiline">
        <MessageBarBody>{message}</MessageBarBody>
        <MessageBarActions>
          <Button appearance="primary" size="small" onClick={onRetry}>
            Retry
          </Button>
        </MessageBarActions>
      </MessageBar>
    </FluentProvider>
  );
};

/**
 * The selected email changed (the manifest sets SupportsPinning, so a pinned pane stays open while the user moves
 * between emails). Start the pane fresh on the new item.
 *
 * The adapter caches the item's read/compose mode at `initialize()`, so a NEW adapter is created through the factory
 * for the new item rather than reusing the old one. `mailbox.item` may be null (nothing selected, or several emails
 * selected): the adapter still initializes, and the pane then says to select an email (NO_ITEM_SELECTED) with Retry.
 * No auth call is made here: sign-in state is the `authService` singleton's.
 */
async function handleItemChanged(): Promise<void> {
  const mount = pane;
  if (!mount) return;
  const sequence = ++itemChangeSequence;
  let hostAdapter: IHostAdapter;
  try {
    hostAdapter = await mount.createAdapter();
  } catch (error) {
    console.error('[Spaarke] Could not start the pane on the newly selected item:', error);
    // A later change owns the pane; only the latest one may replace what is on screen.
    if (sequence !== itemChangeSequence) return;
    // Task 139 (review F4): do not leave the previous email's pane up. Remount under a new key as a failure view.
    appKey += 1;
    const failure = describeStartupFailure(error);
    mount.render(
      <ItemStartFailure
        key={appKey}
        message={failure.message}
        noItemSelected={failure.noItemSelected}
        onRetry={() => void handleItemChanged()}
      />
    );
    return;
  }
  if (sequence !== itemChangeSequence) return;
  appKey += 1;
  mount.render(appElement(hostAdapter, mount, false));
}

/**
 * Register the ItemChanged handler, once. If Office cannot register it, say so and carry on: the pane then works as it
 * did before it followed the selection.
 */
function registerItemChangedHandler(): void {
  if (itemChangedRegistered) return;
  itemChangedRegistered = true;
  try {
    const mailbox = Office.context.mailbox;
    if (typeof mailbox?.addHandlerAsync !== 'function') {
      console.warn(
        '[Spaarke] ItemChanged is not available in this Outlook; the pane will not follow the selected email.'
      );
      return;
    }
    mailbox.addHandlerAsync(
      Office.EventType.ItemChanged,
      () => void handleItemChanged(),
      result => {
        if (result?.status === Office.AsyncResultStatus.Failed) {
          console.warn('[Spaarke] Could not register the ItemChanged handler:', result.error);
        }
      }
    );
  } catch (error) {
    console.warn('[Spaarke] Could not register the ItemChanged handler:', error);
  }
}

// Outlook taskpane entry point: the shared mount, with the Outlook adapter and the Outlook-only extras.
startTaskpane({
  hostType: 'outlook',
  adapter: OutlookAdapter,
  officeHost: () => Office.HostType.Outlook,
  // The browser test harness (never a deployed build) replaces auth with mocks instead of a real Entra sign-in.
  stubAuth: () => {
    if (!isBrowserTestMode()) return false;
    console.log('[Spaarke] Browser test mode — mocking auth (no real Entra sign-in).');
    installMockAuth();
    return true;
  },
  renderApp: (hostAdapter, mount) => appElement(hostAdapter, mount, true),
  // Stage 6: follow the selected email (task 139). After the first render, so a handler can never run before there is
  // a root to render into.
  afterMount: mount => {
    pane = mount;
    registerItemChangedHandler();
  },
});
