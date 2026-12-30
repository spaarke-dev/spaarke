# Fluent v9 Theming

> **Last Reviewed**: 2026-12-08
> **Status**: Current

> **Rules**: [`.claude/constraints/theme-consistency.md`](../../constraints/theme-consistency.md) is the single theme rule statement: which theme a surface shows, where it comes from, and where the switch appears. This file covers theme construction (tokens, providers) only; if it seems to disagree, the constraint wins.

## When

Wiring `FluentProvider` for a new surface; styling with tokens; checking a surface in both themes.

## Read These Files

1. `src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts` — the shared theme module (resolution, listeners, sync)
2. `src/client/shared/Spaarke.UI.Components/src/hooks/useTheme.ts` (code pages) and `hooks/usePcfTheme.ts` (PCF React hosts)
3. `knowledge/fluent-ui-v9/samples/fluentui_react-v9/Theme/ThemeColors.stories.tsx` — the full token grid
4. Drill-down only if needed: `knowledge/fluent-ui-v9/docs/theming.md` (token reference)

## Constraints

- **ADR-021**: Fluent v9; colours from tokens only; the themes are stock `webLightTheme` and `webDarkTheme` (constraint T8).

## Key Rules

- ✅ Get the theme object from the shared module (`useTheme`, `usePcfTheme`, `PcfThemeHost`, `resolveCodePageTheme`); never build a theme or a brand palette per surface.
- ✅ One `FluentProvider` at the surface root. Portals do not inherit it: see `fluent-v9-portal-gotcha.md`.
- ✅ Read tokens through the imported `tokens` object (`tokens.colorNeutralForeground1`). Never reference `var(--...)` directly: token names may change without notice.
- ✅ Check every new surface in both themes.

## Code Pattern (code page root)

```tsx
import { FluentProvider } from '@fluentui/react-components';
import { useTheme } from '@spaarke/ui-components';

export const App: React.FC = () => {
  const { theme } = useTheme();
  return <FluentProvider theme={theme}>{/* page */}</FluentProvider>;
};
```

PCF hosts: see [`../pcf/theme-management.md`](../pcf/theme-management.md).

## See Also

- [`fluent-v9-portal-gotcha.md`](./fluent-v9-portal-gotcha.md) — portals don't inherit FluentProvider styles
- [`../pcf/fluent-v9-modern-theming.md`](../pcf/fluent-v9-modern-theming.md) — PCF integration approaches
- [`fluent-v9-host-visual-fit.md`](./fluent-v9-host-visual-fit.md) — visual standards per host (input appearance, density); for the theme source, the constraint above wins
