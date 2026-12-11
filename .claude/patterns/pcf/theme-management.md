# Theme Management Pattern

> **Last Reviewed**: 2026-12-10
> **Reviewed By**: spaarke-mda-darkmode-theme-r3 (task 051; task 046 D-046)
> **Status**: Verified

> **Rules**: [`.claude/constraints/theme-consistency.md`](../../constraints/theme-consistency.md) is the single theme rule statement (Light/Dark only, the one resolution rule, sync, placement). This file holds how-to code only; if it seems to disagree, the constraint wins.

## When
Implementing dark mode support or theme-aware styling in PCF controls.

## Read These Files
1. `src/client/shared/Spaarke.UI.Components/src/hooks/usePcfTheme.ts` — the live theme hook for a PCF control's React host (`@spaarke/ui-components/dist/pcf-safe`)
2. `src/client/shared/Spaarke.UI.Components/src/utils/pcfThemeHost.ts` — `PcfThemeHost` / `resolvePcfHostTheme` for a class-based `ReactControl` host (#3095; it replaced the per-control ThemeService.ts wrappers)
3. `src/client/pcf/VisualHost/control/providers/ThemeProvider.ts` and `src/client/pcf/VisualHost/control/index.ts` — a control wiring the shared module into its lifecycle

## Key Rules
- Resolve the theme with `usePcfTheme(context)` (React host) or `PcfThemeHost` (class host); never read the theme from `context.fluentDesignLanguage`, the navbar or the URL (constraint T2). `PcfThemeHost` keeps a high-contrast `tokenTheme` from the context (constraint T9).
- Wrap the control in one `FluentProvider` with the resolved theme and `className={colorSchemeClassName}` from `usePcfTheme`. Never set `colorScheme` as an inline `style`: Fluent copies the provider's classes, not its style, to the dialogs, menus and popovers it portals to `<body>`, and on a form the page root is the platform's, so native controls in those portals would draw light in Dark (task 046, D-046-1). A class-based host (`PcfThemeHost`, `ReactDOM.render` in `updateView`) passes `className: getColorSchemeClassName()` (`@spaarke/ui-components/dist/utils/themeStorage`) in the provider props. The theme guard rule `pcf-color-scheme` fails the build for a PCF provider without it.
- Dispose the listener: `PcfThemeHost.dispose()` in `destroy()`; the hook cleans up itself.
- CSS: use Fluent tokens (`tokens.colorNeutralBackground1`), never `#fff` or `rgb()` literals.
- Test both themes: set `localStorage['spaarke-theme']` to `dark` and to `light`; the control follows a change from another tab without a reload.

## Code Pattern

```tsx
import { usePcfTheme } from '@spaarke/ui-components/dist/pcf-safe';
import { FluentProvider } from '@fluentui/react-components';

export const MyControlHost: React.FC<{ context: unknown }> = ({ context }) => {
  const { theme, colorSchemeClassName } = usePcfTheme(context);
  return (
    <FluentProvider theme={theme} className={colorSchemeClassName}>
      <MyComponent />
    </FluentProvider>
  );
};
```
