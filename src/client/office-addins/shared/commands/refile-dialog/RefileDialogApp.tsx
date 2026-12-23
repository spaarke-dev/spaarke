import React, { useEffect, useState } from 'react';
import {
  FluentProvider,
  Spinner,
  Text,
  makeStyles,
  teamsHighContrastTheme,
  tokens,
  webDarkTheme,
  webLightTheme,
  type Theme,
} from '@fluentui/react-components';
import type { RefileDialogInit } from '../refileDialogProtocol';
import type { RefileDialogBridge } from './refileDialogBridge';
import { RefileDialogPage } from './RefileDialogPage';

/**
 * The Change / Clear filing dialog's React root (task 157b): the FluentProvider with the HOST theme the opener passed in
 * the URL (`?theme=light|dark|high-contrast`, `readHostThemeKind()`; a dialog page cannot read the Office theme), then the
 * page once the pane has answered `init`. No theme parameter → the system's `prefers-color-scheme`.
 */

/** The Fluent theme for the dialog's `?theme=` value (task 148's rule, as the Quick Save page). */
export function dialogThemeFor(param: string | null, prefersDark: boolean): Theme {
  switch (param) {
    case 'dark':
      return webDarkTheme;
    case 'high-contrast':
      return teamsHighContrastTheme;
    case 'light':
      return webLightTheme;
    default:
      return prefersDark ? webDarkTheme : webLightTheme;
  }
}

const useStyles = makeStyles({
  provider: { minHeight: '100vh', backgroundColor: tokens.colorNeutralBackground1 },
  waiting: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    minHeight: '100vh',
    padding: tokens.spacingHorizontalL,
    boxSizing: 'border-box',
  },
});

type Connection = { init: RefileDialogInit; bridge: RefileDialogBridge };

const Body: React.FC<{ connect: () => Promise<Connection> }> = ({ connect }) => {
  const styles = useStyles();
  const [state, setState] = useState<{ connection: Connection } | { failed: string } | null>(null);

  useEffect(() => {
    let live = true;
    connect().then(
      connection => live && setState({ connection }),
      (error: unknown) =>
        live &&
        setState({
          failed: error instanceof Error && error.message ? error.message : 'This window could not connect to Outlook.',
        })
    );
    return () => {
      live = false;
    };
  }, [connect]);

  if (!state) {
    return (
      <div className={styles.waiting}>
        <Spinner size="small" label="Loading…" />
      </div>
    );
  }
  if ('failed' in state) {
    return (
      <div className={styles.waiting}>
        <Text role="alert">{`${state.failed} Close this window and try again.`}</Text>
      </div>
    );
  }
  return <RefileDialogPage init={state.connection.init} bridge={state.connection.bridge} />;
};

export interface RefileDialogAppProps {
  theme: Theme;
  /** Connects to the pane (`connectRefileDialog`). */
  connect: () => Promise<Connection>;
}

export const RefileDialogApp: React.FC<RefileDialogAppProps> = ({ theme, connect }) => {
  const styles = useStyles();
  return (
    <FluentProvider theme={theme} className={styles.provider}>
      <Body connect={connect} />
    </FluentProvider>
  );
};
