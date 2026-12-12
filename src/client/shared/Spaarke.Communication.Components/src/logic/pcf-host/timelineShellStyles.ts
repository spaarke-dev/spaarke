/**
 * The frame the Communication* PCFs draw around their content: a full-height column with a notice slot, a content area and
 * a footer that holds the version text. PcfShellFrame is its one consumer (#3096; before that the two timeline PCFs
 * each passed it to `makeStyles` themselves, and before #2866 each copied the block). Hosts use PcfShellFrame, not
 * these styles.
 *
 * Pure objects (no React), so the module is PCF-safe. Colours are tokens and follow the theme.
 */
import { tokens, type GriffelStyle } from '@fluentui/react-components';

export const timelineShellStyles: Record<'root' | 'notice' | 'content' | 'footer' | 'versionText', GriffelStyle> = {
  root: { height: '100%', width: '100%', display: 'flex', flexDirection: 'column', minHeight: 0 },
  notice: { paddingInline: tokens.spacingHorizontalM, paddingBlock: tokens.spacingVerticalXS },
  content: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' },
  footer: {
    flexShrink: 0,
    paddingTop: tokens.spacingVerticalXS,
    paddingBottom: tokens.spacingVerticalXS,
    paddingInline: tokens.spacingHorizontalM,
    display: 'flex',
    justifyContent: 'flex-end',
  },
  versionText: {
    fontSize: tokens.fontSizeBase100,
    color: tokens.colorNeutralForeground4,
    whiteSpace: 'nowrap',
  },
};
