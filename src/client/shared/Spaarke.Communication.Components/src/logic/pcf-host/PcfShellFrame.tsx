/**
 * `PcfShellFrame` — the loading / error / "unavailable" frame the Communication* PCFs' `*App.tsx` shells draw
 * around their own content (#3096; before this each shell carried its own copy of the `MessageBar` / `Spinner`
 * markup, the notice padding and the root column). Each PCF still decides WHEN to show a notice and WHAT its ready
 * state is; only the frame is shared:
 * ```tsx
 * const notice: PcfShellNotice | undefined = authError
 *   ? { kind: 'error', message: authError }
 *   : !authReady ? { kind: 'loading', label: 'Loading conversations…' } : undefined;
 * return <PcfShellFrame notice={notice} version={showVersionFooter ? version : undefined} fillContent>...</PcfShellFrame>;
 * ```
 *
 * React 16-safe (ADR-022): plain function components with an explicit `React.ReactElement` return type (not
 * `React.FC`, whose React 19 return type `ReactNode | Promise<ReactNode>` is not a valid JSX element under a PCF's
 * React 16 types: TS2786), no hooks beyond the Griffel `makeStyles` hook the PCFs already
 * use, no `react/jsx-runtime`, no 18/19-only API. Colours are tokens and follow the theme.
 */
import * as React from 'react';
import { makeStyles, MessageBar, MessageBarBody, Spinner, Text } from '@fluentui/react-components';
import { timelineShellStyles } from './timelineShellStyles';

/** What a shell shows instead of its content (or, for success, beside it: see PcfNotice). */
export type PcfShellNotice =
  | { kind: 'error'; message: React.ReactNode }
  | { kind: 'info'; message: React.ReactNode }
  | { kind: 'success'; message: React.ReactNode }
  | { kind: 'warning'; message: React.ReactNode }
  | { kind: 'loading'; label: string };

export interface IPcfShellFrameProps {
  /** When set, the frame shows this notice and nothing else (the shell decides the priority between notices). */
  notice?: PcfShellNotice;
  /**
   * The version text. When set, a right-aligned `v<version>` footer is drawn under the content; the shell passes
   * `showVersionFooter ? version : undefined`. Leave unset when the content draws its own version text.
   */
  version?: string;
  /** Wrap the content in the full-height, scrolling content area (the two timeline PCFs). Default: no wrapper. */
  fillContent?: boolean;
  children?: React.ReactNode;
}

const useStyles = makeStyles(timelineShellStyles);

/** The `v<version>` text, for a shell that draws it somewhere other than the frame's footer. */
export function PcfVersionText({ version }: { version: string }): React.ReactElement {
  const s = useStyles();
  return <Text className={s.versionText}>v{version}</Text>;
}

/** One notice in the frame's padding. PcfShellFrame draws it in place of the content; a shell can also draw it inline. */
export function PcfNotice({ notice }: { notice: PcfShellNotice }): React.ReactElement {
  const s = useStyles();
  return (
    <div className={s.notice}>
      {notice.kind === 'loading' ? (
        <Spinner size="tiny" label={notice.label} />
      ) : (
        <MessageBar intent={notice.kind}>
          <MessageBarBody>{notice.message}</MessageBarBody>
        </MessageBar>
      )}
    </div>
  );
}

export function PcfShellFrame({ notice, version, fillContent, children }: IPcfShellFrameProps): React.ReactElement {
  const s = useStyles();

  if (notice) return <PcfNotice notice={notice} />;

  return (
    <div className={s.root}>
      {fillContent ? <div className={s.content}>{children}</div> : children}
      {version !== undefined && (
        <div className={s.footer}>
          <Text className={s.versionText}>v{version}</Text>
        </div>
      )}
    </div>
  );
}
