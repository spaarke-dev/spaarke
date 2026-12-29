/** @type {import('jest').Config} */

// MSAL_LEG selects which @azure/msal-browser the suite runs against (#3891). Legs and what they resolve to:
//   unset or '3'  the package's own devDependency (3.30.x)
//   '4'           npm alias "@azure/msal-browser-v4"     (4.28.2, the lowest 4.x the peer range declares)
//   '5-min'       npm alias "@azure/msal-browser-v5-min" (5.6.2, the lowest 5.x the peer range declares; DailyBriefing ships it)
//   '5'           npm alias "@azure/msal-browser-v5"     (latest 5.x)
// See package.json and scripts/msal-matrix.mjs; tsconfig.msal-v<leg>.json does the same mapping for tsc.
const MSAL_LEG = process.env.MSAL_LEG || '3';
const MSAL_ALIAS = {
  3: null,
  4: '@azure/msal-browser-v4',
  '5-min': '@azure/msal-browser-v5-min',
  5: '@azure/msal-browser-v5',
};
if (!(MSAL_LEG in MSAL_ALIAS)) {
  throw new Error(`MSAL_LEG must be 3, 4, 5-min or 5 (got "${MSAL_LEG}")`);
}

module.exports = {
  testEnvironment: 'jsdom',
  transform: {
    '^.+\\.tsx?$': [
      'ts-jest',
      { tsconfig: MSAL_ALIAS[MSAL_LEG] ? `tsconfig.msal-v${MSAL_LEG}.json` : 'tsconfig.json' },
    ],
  },
  testMatch: ['**/tests/**/*.test.ts'],
  moduleFileExtensions: ['ts', 'tsx', 'js', 'jsx', 'json'],
  moduleNameMapper: MSAL_ALIAS[MSAL_LEG] ? { '^@azure/msal-browser$': MSAL_ALIAS[MSAL_LEG] } : {},
};
