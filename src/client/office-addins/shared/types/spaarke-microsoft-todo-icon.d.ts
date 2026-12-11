/**
 * Ambient TYPE shim for `@spaarke/ui-components/microsoft-todo-icon` (#3102).
 *
 * RUNTIME: the specifier resolves to the REAL shared source,
 * `src/client/shared/Spaarke.UI.Components/src/icons/MicrosoftToDoIcon.tsx` (the Microsoft To Do blue-check mark the
 * Smart To Do surfaces use; Fluent tokens and an inline SVG — no Xrm, no host), through exact aliases in
 * `webpack.config.js` (bundle) and `jest.config.js` (tests). Never the `@spaarke/ui-components` barrel (ADR-012 as
 * amended 2026-10-05: reuse by exact path). It replaces this package's former local copy.
 *
 * TYPES ONLY, for the same reason as `spaarke-lookup-field.d.ts`: a `tsconfig` path to the source would compile it
 * with this package's compiler options and resolve its `react` / Fluent imports from the shared library's own
 * (absent in CI) node_modules. `MicrosoftToDoIcon.alias.test.tsx` renders the REAL icon through the alias, so a prop
 * named here that the icon no longer honours fails a test.
 */
declare module '@spaarke/ui-components/microsoft-todo-icon' {
  import type * as React from 'react';

  /** `icons/MicrosoftToDoIcon.tsx` — `IMicrosoftToDoIconProps`. */
  export interface IMicrosoftToDoIconProps {
    /** Icon size in pixels (default 20). */
    size?: number;
    /** When true, renders in Microsoft To Do brand blue; otherwise uses currentColor. */
    active?: boolean;
    /** Optional className for additional styling. */
    className?: string;
  }

  export const MicrosoftToDoIcon: React.FC<IMicrosoftToDoIconProps>;
}
