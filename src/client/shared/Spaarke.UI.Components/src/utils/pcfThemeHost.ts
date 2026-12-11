/**
 * PCF theme host (#3095): the theme wiring the class-based `ReactControl` hosts share, so each control
 * does not carry its own copy (RelatedDocumentCount and SemanticSearchControl did).
 *
 * No React import and no `ComponentFramework` type (ADR-012, ADR-022): `context` is typed `unknown` and is
 * only read structurally. Fluent is imported for the theme objects only (plain data), as `themeStorage` does.
 *
 * Resolution is `themeStorage`'s (the stored `spaarke-theme` value, ADR-021, no OS fallback) with one addition
 * these hosts always had: a high-contrast `fluentDesignLanguage.tokenTheme` on the PCF context wins on
 * `resolvePcfHostTheme`. The live listener (`PcfThemeHost`) reports light or dark only, as the hosts always did;
 * the next `refresh` (the control's `updateView`) re-applies high contrast.
 *
 * @example
 *   // init():       this.themeHost = new PcfThemeHost(context, notifyOutputChanged);
 *   // updateView(): React.createElement(FluentProvider, { theme: this.themeHost.refresh(context), className: getColorSchemeClassName(), style: PCF_HOST_PROVIDER_STYLE }, content)
 *   // destroy():    this.themeHost.dispose();
 */

import { Theme, teamsHighContrastTheme, webDarkTheme, webLightTheme } from '@fluentui/react-components';
import { resolveThemeWithUserPreference, setupThemeListener } from './themeStorage';

/** Style that makes the `FluentProvider` fill the container the PCF platform allocates. */
export const PCF_HOST_PROVIDER_STYLE = {
  width: '100%',
  height: '100%',
  display: 'flex',
  flexDirection: 'column',
} as const;

/** The `fluentDesignLanguage.tokenTheme` values that mean high contrast. */
const HIGH_CONTRAST_TOKEN_THEMES: readonly string[] = ['TeamsHighContrast', 'HighContrastWhite', 'HighContrastBlack'];

/**
 * Resolve the Fluent theme for a PCF host: high contrast when the PCF context says so, else the stored
 * light/dark choice. Never throws on a missing or partial context.
 */
export function resolvePcfHostTheme(context?: unknown): Theme {
  const tokenTheme = (context as { fluentDesignLanguage?: { tokenTheme?: unknown } } | undefined)?.fluentDesignLanguage
    ?.tokenTheme;
  if (tokenTheme && HIGH_CONTRAST_TOKEN_THEMES.indexOf(String(tokenTheme)) !== -1) {
    return teamsHighContrastTheme;
  }
  return resolveThemeWithUserPreference(context);
}

/**
 * Holds a PCF control's current theme: resolves it on construction, follows live theme changes (same-tab
 * event and cross-tab `storage`) and tells the control to re-render through `onChange`.
 */
export class PcfThemeHost {
  private _theme: Theme;
  private readonly _cleanup: () => void;

  /**
   * @param context - The PCF context (read structurally, see `resolvePcfHostTheme`)
   * @param onChange - Called after a live theme change (the control's `notifyOutputChanged`)
   */
  constructor(context: unknown, onChange: () => void) {
    this._theme = resolvePcfHostTheme(context);
    this._cleanup = setupThemeListener(isDark => {
      this._theme = isDark ? webDarkTheme : webLightTheme;
      onChange();
    }, context);
  }

  /** The current theme. */
  get theme(): Theme {
    return this._theme;
  }

  /** True when the current theme is the dark theme (for the control component's `isDarkMode` prop). */
  get isDark(): boolean {
    return this._theme === webDarkTheme;
  }

  /** Re-resolve the theme from the (possibly new) PCF context; call from `updateView`. Returns the theme. */
  refresh(context: unknown): Theme {
    this._theme = resolvePcfHostTheme(context);
    return this._theme;
  }

  /** Remove the live listeners; call from `destroy`. */
  dispose(): void {
    this._cleanup();
  }
}
