/**
 * Jest setup for the Invoice Review page. Mirrors src/solutions/NavigatorPane/jest.setup.cjs: the jsdom gaps Fluent v9 queries on
 * construction (matchMedia, ResizeObserver).
 */

require('@testing-library/jest-dom');

// After a dialog closes, Tabster gives the page back (clears its aria-hidden) on its next 250 ms pass, which a loaded run delays past
// testing-library's 1 s default for findBy / waitFor (measured up to 1.2 s; quality alert #1906). As in RecordProcedures' setup, a test that
// waits for something that never comes still ends at jest's testTimeout.
require('@testing-library/react').configure({ asyncUtilTimeout: 5000 });

Object.defineProperty(window, 'matchMedia', {
  writable: true,
  value: jest.fn().mockImplementation(query => ({
    matches: false,
    media: query,
    onchange: null,
    addListener: jest.fn(),
    removeListener: jest.fn(),
    addEventListener: jest.fn(),
    removeEventListener: jest.fn(),
    dispatchEvent: jest.fn(),
  })),
});

if (typeof globalThis.ResizeObserver === 'undefined') {
  globalThis.ResizeObserver = class {
    observe() {}
    unobserve() {}
    disconnect() {}
  };
}
