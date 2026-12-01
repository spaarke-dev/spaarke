/**
 * DailyBriefing Code Page entry point.
 *
 * The theme and a loading state render immediately. `DailyBriefingApp` mounts only
 * once the auth bootstrap has resolved (#3491): its briefing request is sent from a
 * mount effect, and React runs a child's effects before its parent's, so mounting it
 * any earlier sends that request before `initAuth()`. The request is then refused
 * client-side, and the page has no event that would retry it.
 */

import * as React from "react";
import { createRoot } from "react-dom/client";
import { FluentProvider, MessageBar, MessageBarBody, Spinner, makeStyles, tokens } from "@fluentui/react-components";
import {
  resolveCodePageTheme,
  setupCodePageThemeListener,
  AppErrorBoundary,
  AppInsightsService,
  ThemeToggle,
} from "@spaarke/ui-components";
import { parseDataParams } from "@spaarke/ui-components/utils/parseDataParams";
import { resolveRuntimeConfig, getAuthProvider, getTelemetryConnectionString } from "@spaarke/auth";
import { DailyBriefingApp } from "@spaarke/daily-briefing-components/components";
import { browsePlaybooks } from "./browsePlaybooks";
import { setRuntimeConfig } from "./config/runtimeConfig";
import { ensureAuthInitialized } from "./services/authInit";

/** How long the page waits for the auth bootstrap before showing the error bar. */
const AUTH_BOOTSTRAP_TIMEOUT_MS = 30_000;

/**
 * Bootstrap auth (config + MSAL + tenant ID). Called from inside the component
 * tree; `Root` mounts the app only after it resolves.
 */
async function bootstrapAuth(): Promise<void> {
  const config = await resolveRuntimeConfig();
  // Application Insights, so AppErrorBoundary.componentDidCatch routes errors to the
  // "Failures" pane via reportClientError(). #1537: the connection string is THIS
  // environment's, from the BFF at runtime (cached) — never a build-time key. Not
  // awaited and never rejects: a failed lookup means telemetry off, not a broken page.
  void AppInsightsService.initializeFromRuntime(() => getTelemetryConnectionString(config.bffBaseUrl));
  setRuntimeConfig(config);
  await ensureAuthInitialized();

  if (!config.tenantId) {
    const tenantId = await getAuthProvider().getTenantId();
    if (tenantId) {
      setRuntimeConfig({ ...config, tenantId });
    }
  }
}

// spaarke-mda-darkmode-theme-r3 FR-19: a slim right-aligned strip holds the Light/Dark toggle at full page.
const useStyles = makeStyles({
  page: { display: "flex", flexDirection: "column", height: "100%" },
  themeBar: {
    display: "flex",
    justifyContent: "flex-end",
    alignItems: "center",
    flexShrink: 0,
    paddingInline: tokens.spacingHorizontalS,
    paddingBlock: tokens.spacingVerticalXXS,
  },
  pageContent: { flexGrow: 1, minHeight: 0, overflow: "hidden" },
});

function Root() {
  const s = useStyles();
  const [theme, setTheme] = React.useState(resolveCodePageTheme);
  const params = React.useMemo(() => parseDataParams(), []);
  // FR-19: the sitemap entry passes no data (`PassParams="false"`). The workspace auto-popup passes
  // `mode=dialog`, so any `data` envelope means a dialog run and hides the toggle.
  const isFullPage = React.useMemo(() => !new URLSearchParams(window.location.search).has("data"), []);

  React.useEffect(() => {
    return setupCodePageThemeListener(() => setTheme(resolveCodePageTheme()));
  }, []);

  // #3491: the app mounts only after the bootstrap settles, so no BFF call can run before initAuth().
  const [authState, setAuthState] = React.useState<"pending" | "ready" | "failed">("pending");
  React.useEffect(() => {
    let cancelled = false;
    // A bootstrap that never settles must not leave the spinner up for good; a late success still recovers.
    const timer = window.setTimeout(() => {
      console.error(`[DailyBriefing] Auth bootstrap has not finished after ${AUTH_BOOTSTRAP_TIMEOUT_MS} ms.`);
      if (!cancelled) setAuthState((s) => (s === "pending" ? "failed" : s));
    }, AUTH_BOOTSTRAP_TIMEOUT_MS);
    bootstrapAuth().then(
      () => {
        window.clearTimeout(timer);
        if (!cancelled) setAuthState("ready");
      },
      (err) => {
        window.clearTimeout(timer);
        console.error("[DailyBriefing] Auth bootstrap failed; the briefing cannot load:", err);
        if (!cancelled) setAuthState("failed");
      }
    );
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, []);

  // "Browse Playbooks": see ./browsePlaybooks.ts (R7 task 095 / FR-18).
  const content =
    authState === "ready" ? (
      <DailyBriefingApp params={params} onBrowsePlaybooks={browsePlaybooks} />
    ) : authState === "pending" ? (
      <Spinner label="Loading your daily briefing..." style={{ marginTop: 48 }} />
    ) : (
      <MessageBar intent="error">
        <MessageBarBody>The daily briefing could not start. Refresh the page to try again.</MessageBarBody>
      </MessageBar>
    );

  return (
    <FluentProvider theme={theme} style={{ height: "100%" }}>
      <AppErrorBoundary surfaceName="Daily Briefing">
        {isFullPage ? (
          <div className={s.page}>
            <div className={s.themeBar}>
              <ThemeToggle />
            </div>
            <div className={s.pageContent}>{content}</div>
          </div>
        ) : (
          content
        )}
      </AppErrorBoundary>
    </FluentProvider>
  );
}

const rootElement = document.getElementById("root");
if (rootElement) {
  createRoot(rootElement).render(
    <React.StrictMode>
      <Root />
    </React.StrictMode>
  );
}
