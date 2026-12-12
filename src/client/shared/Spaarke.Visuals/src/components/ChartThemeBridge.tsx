/**
 * ChartThemeBridge — makes `@fluentui/react-charting` follow the Fluent v9 theme.
 *
 * Why it exists: react-charting (v5) is styled through Fluent **v8** theming.
 * Every chart is wrapped in v8 `styled()`, which reads `theme` from the v8
 * `CustomizerContext` (falling back to the global `Customizations` singleton,
 * where `@fluentui/style-utilities` loads the default LIGHT theme). The v9
 * `FluentProvider` the hosts render in is invisible to it, so under a dark or
 * high-contrast v9 theme the axis text, gridlines and tooltip keep v8 light
 * hex values.
 *
 * What it does: provides a v8 theme through the v8 `ThemeProvider` (which sets
 * both `ThemeContext` and the `CustomizerContext` that `styled()` reads). The
 * theme's palette and semantic colours are Fluent v9 token CSS variables
 * (`var(--colorNeutralForeground1)`, ...), so they resolve against whatever v9
 * theme is active above — light, dark or high contrast — with no theme
 * detection. `as={React.Fragment}` + `applyTo="none"`: no extra DOM, no body
 * styling.
 *
 * Opt-in: `BarChart` and the other charts are unchanged; a host wraps a chart
 * in this bridge when it wants the chart chrome to follow the v9 theme.
 *
 * Imports come from `@fluentui/react/lib/Theme` (the v8 package react-charting
 * itself imports from), so the provider and the charts share ONE
 * `CustomizerContext` instance. `createTheme` there is the `@fluentui/theme`
 * function, re-exported.
 *
 * Note: `theme.isInverted` stays false (no detection), so react-charting's
 * built-in default/gradient colour sets keep their light variants. `BarChart`
 * always passes explicit token colours, so it does not use them.
 */

import * as React from 'react';
import { createTheme, ThemeProvider } from '@fluentui/react/lib/Theme';
import type { Theme } from '@fluentui/react/lib/Theme';
import { tokens } from '@fluentui/react-components';

export interface IChartThemeBridgeProps {
  children?: React.ReactNode;
}

let bridgeTheme: Theme | undefined;

/**
 * The v8 theme the bridge provides: palette + semantic colours mapped to
 * Fluent v9 token CSS variables. Built once, on first use (not at import, so
 * consumers that never render the bridge pay nothing at load).
 */
export function getChartBridgeTheme(): Theme {
  if (!bridgeTheme) {
    bridgeTheme = createTheme({
      palette: {
        themePrimary: tokens.colorBrandBackground,
        themeLighterAlt: tokens.colorBrandBackground2,
        themeLighter: tokens.colorBrandBackground2,
        themeLight: tokens.colorBrandStroke2,
        themeTertiary: tokens.colorBrandForeground2,
        themeSecondary: tokens.colorBrandForeground1,
        themeDarkAlt: tokens.colorBrandBackgroundHover,
        themeDark: tokens.colorBrandBackgroundPressed,
        themeDarker: tokens.colorBrandBackgroundPressed,
        neutralLighterAlt: tokens.colorNeutralBackground2,
        neutralLighter: tokens.colorNeutralBackground3,
        neutralLight: tokens.colorNeutralBackground4,
        neutralQuaternaryAlt: tokens.colorNeutralStroke2,
        neutralQuaternary: tokens.colorNeutralStroke1,
        neutralTertiaryAlt: tokens.colorNeutralStroke1,
        neutralTertiary: tokens.colorNeutralForeground4,
        neutralSecondaryAlt: tokens.colorNeutralForeground3,
        neutralSecondary: tokens.colorNeutralForeground2,
        neutralPrimaryAlt: tokens.colorNeutralForeground2,
        neutralPrimary: tokens.colorNeutralForeground1,
        neutralDark: tokens.colorNeutralForeground1,
        black: tokens.colorNeutralForeground1,
        white: tokens.colorNeutralBackground1,
      },
      semanticColors: {
        bodyBackground: tokens.colorNeutralBackground1,
        bodyFrameBackground: tokens.colorNeutralBackground1,
        bodyStandoutBackground: tokens.colorNeutralBackground2,
        bodyText: tokens.colorNeutralForeground1,
        bodySubtext: tokens.colorNeutralForeground2,
        bodyDivider: tokens.colorNeutralStroke2,
        disabledText: tokens.colorNeutralForegroundDisabled,
        disabledBackground: tokens.colorNeutralBackgroundDisabled,
        focusBorder: tokens.colorStrokeFocus2,
        variantBorder: tokens.colorNeutralStroke2,
        menuBackground: tokens.colorNeutralBackground1,
        menuDivider: tokens.colorNeutralStroke2,
        menuItemText: tokens.colorNeutralForeground1,
        menuItemBackgroundHovered: tokens.colorNeutralBackground1Hover,
        link: tokens.colorBrandForegroundLink,
        linkHovered: tokens.colorBrandForegroundLinkHover,
        buttonBackground: tokens.colorNeutralBackground1,
        buttonBorder: tokens.colorNeutralStroke1,
        buttonText: tokens.colorNeutralForeground1,
        inputBackground: tokens.colorNeutralBackground1,
        inputBorder: tokens.colorNeutralStrokeAccessible,
        inputText: tokens.colorNeutralForeground1,
        primaryButtonBackground: tokens.colorBrandBackground,
        primaryButtonText: tokens.colorNeutralForegroundOnBrand,
        errorText: tokens.colorPaletteRedForeground1,
      },
    });
  }
  return bridgeTheme;
}

/**
 * Wrap a `@fluentui/react-charting`-based chart so its v8-styled chrome (axis
 * text, gridlines, tooltip/callout, legends) follows the active Fluent v9 theme.
 */
export const ChartThemeBridge: React.FC<IChartThemeBridgeProps> = ({ children }) => (
  <ThemeProvider theme={getChartBridgeTheme()} as={React.Fragment} applyTo="none">
    {children}
  </ThemeProvider>
);
