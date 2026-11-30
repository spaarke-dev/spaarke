/**
 * App — Root shell component for SmartTodo Code Page.
 *
 * Wraps the application in FluentProvider with theme detection via the
 * 3-level cascade (localStorage > URL flags > navbar DOM), and listens
 * for theme changes to stay in sync with the Spaarke theme system.
 *
 * Renders SmartTodoApp: the Header and the shared Smart To Do Kanban board
 * (`@spaarke/smart-todo-components`, fed by `hooks/useSmartTodoBridge`).
 */

import * as React from "react";
import { FluentProvider, makeStyles, tokens } from "@fluentui/react-components";
import {
  resolveCodePageTheme,
  setupCodePageThemeListener,
} from "@spaarke/ui-components/utils";
import { ThemeToggle } from "@spaarke/ui-components";
import { SmartTodoApp } from "./SmartTodoApp";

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

/**
 * FR-19: full page = the sitemap launch, which passes no data (`PassParams="false"`). Every dialog launch
 * carries a `data` envelope: the workspace and widget launchers pass `mode=dialog`, and record, chart and
 * add-in launchers pass their launch data. So any `data` envelope hides the toggle.
 */
function isSmartTodoFullPage(search: string): boolean {
  return !new URLSearchParams(search).has("data");
}

export function App() {
  const s = useStyles();
  const [theme, setTheme] = React.useState(resolveCodePageTheme);
  const isFullPage = React.useMemo(() => isSmartTodoFullPage(window.location.search), []);

  React.useEffect(() => {
    const cleanup = setupCodePageThemeListener(setTheme);
    return cleanup;
  }, []);

  return (
    <FluentProvider theme={theme} style={{ height: "100%" }}>
      {isFullPage ? (
        <div className={s.page}>
          <div className={s.themeBar}>
            <ThemeToggle />
          </div>
          <div className={s.pageContent}>
            <SmartTodoApp />
          </div>
        </div>
      ) : (
        <SmartTodoApp />
      )}
    </FluentProvider>
  );
}
