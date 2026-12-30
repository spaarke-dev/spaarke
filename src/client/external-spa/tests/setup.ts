// Test setup for the external SPA's vitest suite (unified-access-control-r2 task 140).
import { afterEach } from 'vitest';
import { cleanup, configure } from '@testing-library/react';
import { forgetCallerContext } from '../src/auth/recentCallerContext';

// A wait or findBy* with no timeout of its own gets 10 s, not Testing Library's 1 s. Role queries over a Fluent dialog
// run several times slower on a busy CI runner than on a developer machine, and a 1 s wait then fails a test whose
// behaviour is fine (client-tests alert, 2026-11-27). A wait returns as soon as its condition holds, so this costs a
// passing test nothing; it is kept under the 30 s test timeout (vitest.config.ts) so a stuck wait still fails on its
// own line.
configure({ asyncUtilTimeout: 10000 });

// jsdom has no ResizeObserver; Fluent v9's MessageBar measures itself with one. A no-op is enough — nothing here
// asserts layout reflow.
class NoopResizeObserver {
  observe(): void {}
  unobserve(): void {}
  disconnect(): void {}
}

if (typeof window !== 'undefined' && !('ResizeObserver' in window)) {
  (window as unknown as { ResizeObserver: unknown }).ResizeObserver = NoopResizeObserver;
  (globalThis as unknown as { ResizeObserver: unknown }).ResizeObserver = NoopResizeObserver;
}

// Unmount every rendered tree between tests (the suite does not enable vitest globals, so RTL cannot register this).
afterEach(() => cleanup());

// The kept /me answer (#4817) lives in module state: a test never sees the one before it.
afterEach(() => forgetCallerContext());
