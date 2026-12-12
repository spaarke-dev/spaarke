# UI Standard — Thin Scrollbars, Hidden Until Hover

> **Created**: 2026-08-26 by `sdap-SPE-admin-app-r2` (UAT round 7)
> **Last Reviewed**: 2026-11-30 — hidden until hover, solution-wide ([ADR-051](../../.claude/adr/ADR-051-infinite-scroll-lists.md) Amendment A1)
> **Canonical implementation**: [`src/client/shared/Spaarke.UI.Components/src/theme/scrollbar.ts`](../../src/client/shared/Spaarke.UI.Components/src/theme/scrollbar.ts) (`thinScrollbarStyle`, `thinScrollbarDescendantStyle`)
> **How-to**: [`.claude/patterns/ui/thin-scrollbar.md`](../../.claude/patterns/ui/thin-scrollbar.md)

---

## The rule

Every scrollable region in a Spaarke surface uses the canonical thin scrollbar, **hidden until
hover**: an 8px bar with a transparent track whose thumb is transparent at rest and appears while
the scroller is hovered or holds keyboard focus (`:focus-within`). Only the colour changes, never
the width, so the bar's space stays reserved and content does not shift when the thumb appears.

Spread `thinScrollbarStyle` on one scroller, or `thinScrollbarDescendantStyle` at a surface root.
Never hand-roll scrollbar CSS. Removing a scrollbar entirely (`scrollbar-width: none`) is an
exception that needs a stated reason in a code comment — for example a horizontal tab or chip strip
that scrolls by its own controls.

## Why this needs a standard at all

**Fluent UI v9 does not style scrollbars.** It leaves them to the platform. A Dataverse-hosted code
page therefore inherits Windows' classic wide bar with stepper arrows, which reads as a decade older
than the Fluent surface around it. Nothing in the design system will fix this for you, and nothing
warns you it is unstyled — you only notice when you look at a screenshot.

Hidden until hover (owner decision, 2026-11-30): an always-visible bar on every pane is visual noise;
the thumb appears as soon as the pointer or keyboard focus is in the region that scrolls.

## The two mechanisms — both are required

They are **not** interchangeable, and shipping only one gives a bar whose appearance depends on the
viewer's browser version:

| Mechanism | Covers |
|---|---|
| `scrollbar-width` / `scrollbar-color` | Firefox; Chromium **121+** |
| `::-webkit-scrollbar-*` pseudo-elements | Safari; Chromium **before 121** |

Chromium 121+ ignores the `::-webkit-scrollbar-*` rules on an element once `scrollbar-width` or
`scrollbar-color` is set on it, so the two declarations must describe the same appearance or the
bar will change between browsers.

## Colours

Use Fluent tokens — `tokens.colorNeutralStroke1` for the revealed thumb (`Stroke1Hover` while the
thumb itself is hovered), `transparent` for the track and the resting thumb. Tokens are CSS custom
properties that `FluentProvider` sets on its root element, so they resolve for any scrollable
descendant **and follow dark mode with no second rule** (ADR-021). Never hard-code a scrollbar
colour; a fixed grey inverts wrongly in dark theme.

A transparent track is deliberate: it lets the bar sit over whatever surface owns it instead of
cutting a grey channel through panes and grids.

## Where each form lives

| Surface | Use |
|---|---|
| React code page, shared component, PCF | `thinScrollbarStyle` / `thinScrollbarDescendantStyle` from `@spaarke/ui-components` |
| `SpeAdminApp` (global, `makeStaticStyles`) | `useThinScrollbars()` in [`scrollbarStyles.ts`](../../src/solutions/SpeAdminApp/src/components/layout/scrollbarStyles.ts), mirrors the canonical values |
| Office add-ins (do not depend on `@spaarke/ui-components`) | the local `thinScrollbarStyle` copies in `AddFirmPanel.tsx` / `FindResultsList.tsx`, mirroring the canonical values exactly |
| Non-React (OOB form dialogs, raw `index.html`) | raw CSS per the pattern doc |

When the canonical values change, update the mirrors in the same PR.

## Related

- [ADR-051 — Infinite lazy-scroll lists + canonical scrollbar](../../.claude/adr/ADR-051-infinite-scroll-lists.md)
- [ADR-021 — Fluent Design System](../../.claude/adr/ADR-021-fluent-design-system.md) — tokens only,
  no hard-coded colours
- [`docs/standards/MODAL-DESIGN-SYSTEM.md`](MODAL-DESIGN-SYSTEM.md) — the comparable
  component-layer standard
