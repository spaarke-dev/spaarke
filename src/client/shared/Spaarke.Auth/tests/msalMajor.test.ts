/**
 * Guards the MSAL test matrix (#3891): `npm run test:msal-matrix` sets MSAL_LEG and jest.config.js must then
 * resolve '@azure/msal-browser' to that leg. Without this, a broken alias mapping would silently run every leg
 * against 3.x and report a vacuous green.
 */
const EXPECTED_VERSION: Record<string, RegExp> = {
  '3': /^3\./,
  '4': /^4\./,
  '5-min': /^5\.6\.2$/,
  '5': /^5\./,
};

describe('MSAL matrix wiring', () => {
  it('resolves @azure/msal-browser to the version selected by MSAL_LEG (default 3)', () => {
    const leg = process.env.MSAL_LEG || '3';
    const { version } = jest.requireActual<{ version: string }>('@azure/msal-browser');
    expect(version).toMatch(EXPECTED_VERSION[leg]);
  });
});
