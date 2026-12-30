/**
 * Lint CONTROLS for the promise / deprecation rules (issue 3808): `@typescript-eslint/no-floating-promises`,
 * `@typescript-eslint/no-misused-promises`, `@typescript-eslint/no-deprecated`.
 * Never imported, never executed. Marker syntax: see `client-lint.mjs` (`@control must-fire <ruleId>` / `@control must-not-fire`);
 * the marker names the rule that must report on the line AFTER it. Each statement sits on one line so the reported line is the target.
 */
declare function load(): Promise<number>;
declare function handle(e: unknown): void;
declare function onEvent(cb: () => void): void;
declare function onEventAsync(cb: () => Promise<void>): void;
/** @deprecated use `freshApi` */
declare function staleApi(): void;
declare function freshApi(): void;

// ---- no-floating-promises ----

export function floatingCall(): void {
  // @control must-fire @typescript-eslint/no-floating-promises
  load();
}

export function floatingThen(): void {
  // @control must-fire @typescript-eslint/no-floating-promises
  load().then(n => n + 1);
}

export async function awaitedCall(): Promise<void> {
  // @control must-not-fire
  await load();
}

export function explicitVoid(): void {
  // @control must-not-fire
  void load();
}

export function caughtCall(): void {
  // @control must-not-fire
  load().catch(handle);
}

// ---- no-misused-promises ----

export function promiseAsCondition(): void {
  // @control must-fire @typescript-eslint/no-misused-promises
  if (load()) handle(1);
}

export function asyncCallbackForVoid(): void {
  // @control must-fire @typescript-eslint/no-misused-promises
  onEvent(async () => {
    await load();
  });
}

export async function awaitedCondition(): Promise<void> {
  // @control must-not-fire
  if (await load()) handle(1);
}

export function syncCallbackForVoid(): void {
  // @control must-not-fire
  onEvent(() => {
    void load();
  });
}

export function asyncCallbackForPromise(): void {
  // @control must-not-fire
  onEventAsync(async () => {
    await load();
  });
}

// ---- no-deprecated ----

export function callsDeprecated(): void {
  // @control must-fire @typescript-eslint/no-deprecated
  staleApi();
}

export function callsCurrent(): void {
  // @control must-not-fire
  freshApi();
}
