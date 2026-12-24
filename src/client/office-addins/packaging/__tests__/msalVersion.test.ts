/**
 * #3891 guard: the add-in bundle ships the MSAL this package pins, not whatever `@spaarke/auth` has installed.
 *
 * `@spaarke/auth` is a `file:` link, so webpack resolves its `import('@azure/msal-browser')` from the library's own
 * node_modules unless webpack.config.js aliases it. Without the alias, raising the library's MSAL changes the major
 * the add-ins ship, and `public/auth-callback.html` (a passive page) does not work with msal-browser 5.
 */
import * as fs from 'fs';
import * as path from 'path';

// webpack.config.js requires the dev-certificate helper at load time; it is only CALLED for a dev server, and its
// ESM-only dependency chain does not load under jest.
jest.mock('office-addin-dev-certs', () => ({}));

const root = path.resolve(__dirname, '..', '..');
const readJson = (file: string) => JSON.parse(fs.readFileSync(file, 'utf8'));

async function loadAliases(): Promise<Record<string, string>> {
  const saved = { ...process.env };
  Object.assign(process.env, {
    NODE_ENV: 'production', // webpack.config.js reads it at load, like `npm run build` does
    ADDIN_CLIENT_ID: 'x',
    TENANT_ID: 'x',
    BFF_API_CLIENT_ID: 'x',
    BFF_API_BASE_URL: 'https://bff.example.test',
  });
  try {
    // eslint-disable-next-line @typescript-eslint/no-var-requires
    const factory = require(path.join(root, 'webpack.config.js'));
    return (await factory({}, { mode: 'production' })).resolve.alias;
  } finally {
    process.env = saved;
  }
}

describe('MSAL version in the add-in bundle (#3891)', () => {
  it("resolves @azure/msal-browser to this package's own copy", async () => {
    const alias = await loadAliases();
    expect(alias['@azure/msal-browser$']).toBe(path.join(root, 'node_modules', '@azure', 'msal-browser'));
  });

  it('pins that copy to an exact 3.x version, and the installed copy matches', () => {
    const pinned: string = readJson(path.join(root, 'package.json')).dependencies['@azure/msal-browser'];
    expect(pinned).toMatch(/^3\.\d+\.\d+$/);
    const installed = readJson(path.join(root, 'node_modules', '@azure', 'msal-browser', 'package.json'));
    expect(installed.version).toBe(pinned);
  });
});
