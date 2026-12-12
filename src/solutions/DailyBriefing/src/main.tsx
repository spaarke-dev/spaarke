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
import { FluentProvider, MessageBar, MessageBarBody, Spinner } from "@fluentui/react-components";
import {
  resolveCodePageTheme,
  setupCodePageThemeListener,
  AppErrorBoundary,
  CodePageThemeBarFrame,
  bootstrapCodePageAuth,
} from "@spaarke/ui-components";
import { parseDataParams } from "@spaarke/ui-components/utils/parseDataParams";
import { DailyBriefingApp } from "@spaarke/daily-briefing-components/components";
import { browsePlaybooks } from "./browsePlaybooks";
import { setRuntimeConfig } from "./config/runtimeConfig";
import { ensureAuthInitialized } from "./services/authInit";

/** How long the page waits for the auth bootstrap before showing the error bar. */
const AUTH_BOOTSTRAP_TIMEOUT_MS = 30_000;

function Root() {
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
    // The shared sequence (config -> telemetry -> auth -> tenant backfill, #3052); this page keeps its own timeout and error state.
    bootstrapCodePageAuth({ setRuntimeConfig, ensureAuthInitialized }).then(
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
          <CodePageThemeBarFrame>{content}</CodePageThemeBarFrame>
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
