import * as React from 'react';
import { makeStyles, tokens } from '@fluentui/react-components';
import { ThemeToggle } from './ThemeToggle';

// FR-19 (spaarke-mda-darkmode-theme-r3): a slim right-aligned strip holds the Light/Dark toggle at full page.
const useStyles = makeStyles({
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

export interface CodePageThemeBarFrameProps {
  children: React.ReactNode;
}

/**
 * The full-page frame of a code page that offers the Light/Dark toggle (FR-19, spaarke-mda-darkmode-theme-r3): a slim right-aligned strip
 * with the {@link ThemeToggle} above the page content, which fills the rest of the height and clips its own overflow.
 *
 * EmailPage, CommunicationReconciliation, RuleReview and DailyBriefing each carried this markup and its three styles (#3052). A page that
 * shows the toggle only at full page (not in a dialog or a record launch) renders its content inside this frame when it is a full page
 * and bare otherwise. Must sit inside the page's `FluentProvider`.
 */
export const CodePageThemeBarFrame: React.FC<CodePageThemeBarFrameProps> = ({ children }) => {
  const s = useStyles();
  return (
    <div className={s.page}>
      <div className={s.themeBar}>
        <ThemeToggle />
      </div>
      <div className={s.pageContent}>{children}</div>
    </div>
  );
};
