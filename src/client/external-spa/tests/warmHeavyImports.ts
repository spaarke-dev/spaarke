// Takes the cold load of the heavy third-party packages out of the first test's time budget (#2964).
//
// Why. These test files call `vi.resetModules()` and then `await import(...)` the app (`../src/main`, a page, the auth
// gate) INSIDE a test. The first such test pays the whole cold load of the packages the app imports: Fluent UI v9's
// barrel (@fluentui/react-components) and the icon set (@fluentui/react-icons) are thousands of small native-ESM files,
// and each test file runs in its own process, so every file loads them again from disk. Measured on the shared dev
// machine, one import of the Fluent barrel took 4-6 s on a quiet run and 35-42 s on a busy one; the first test of
// teams-real-msal took 89 s of its 100 s file time (the other eleven took 1 s together). A full run starts many such files
// at once, so the first test blew its 30/60 s budget, and the file failed "after ~86 s" (the budget plus the time the
// blocked event loop took to report it). The same files passed alone, because nothing else competed for the disk and CPU.
//
// What. Import those packages once, in a `beforeAll`, under an explicit 180 s hook budget: the cost is the same but it no
// longer sits inside a 30/60 s test. `vi.resetModules()` clears vite-node's module registry, not Node's own module cache.
// The externalised packages (@fluentui/react-components, react-dom/client, react-router-dom) live in Node's cache, so the
// tests' later imports of them are cheap. @fluentui/react-icons is NOT externalised: vite-node executes it, a reset
// re-executes it, and warming it saves only vite's transform cache. The Fluent barrel is the large cost. Only packages
// are warmed: nothing from `../src` is evaluated here, so no test's mocks, hoisted state or module-level side effects see
// an extra import (tests/no-mock-identity.test.tsx warms the app graph itself, with its mocks in place).
//
// A file whose tests never load Fluent does not need this. The setup file does not call it for every file on purpose:
// 70 of the 84 files would pay several seconds each for nothing.
import { beforeAll } from 'vitest';

/** The hook budget: well above the worst cold load measured (about 50 s for all four on a starved machine). */
export const WARM_HEAVY_IMPORTS_TIMEOUT_MS = 180000;

export async function warmHeavyImports(): Promise<void> {
  await Promise.all([
    import('@fluentui/react-components'),
    import('@fluentui/react-icons'),
    import('react-dom/client'),
    import('react-router-dom'),
  ]);
}

/** Call once at the top level of a test file. */
export function warmHeavyImportsBeforeAll(): void {
  beforeAll(warmHeavyImports, WARM_HEAVY_IMPORTS_TIMEOUT_MS);
}
