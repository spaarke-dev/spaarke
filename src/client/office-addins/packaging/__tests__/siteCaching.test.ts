/**
 * Task 152 guard: a deploy of the add-in site must take effect at once.
 *
 * The contract is two halves that only work together:
 *   - the PRODUCTION build names every script and stylesheet by its content and puts them under `js/` and `css/`
 *     (webpack.config.js), so a changed file is a new URL and an unchanged one never has to be fetched again;
 *   - the site (staticwebapp.config.json) serves those two folders as cacheable forever and EVERYTHING ELSE — the HTML
 *     pages, the manifests, auth-callback.html, icons — with `no-cache`, so the browser revalidates the pages that name
 *     the hashed files on every load.
 * If either half drifts (a fixed script name, or a page cached for an hour) a client can run old code after a deploy
 * or pair a new page with an old chunk. These tests fail when either half drifts.
 */
import * as fs from 'fs';
import * as path from 'path';

// webpack.config.js requires the dev-certificate helper at load time; it is only CALLED for a dev server, and its
// ESM-only dependency chain does not load under jest.
jest.mock('office-addin-dev-certs', () => ({}));

const root = path.resolve(__dirname, '..', '..');

interface SiteRoute {
  route: string;
  headers?: Record<string, string>;
}
interface SiteConfig {
  globalHeaders: Record<string, string>;
  routes: SiteRoute[];
}

const siteConfig: SiteConfig = JSON.parse(fs.readFileSync(path.join(root, 'staticwebapp.config.json'), 'utf8'));

async function loadWebpackConfig(mode: 'production' | 'development') {
  const saved = { ...process.env };
  Object.assign(process.env, {
    NODE_ENV: mode, // webpack.config.js reads it at load, like `npm run build` does
    ADDIN_CLIENT_ID: 'x',
    TENANT_ID: 'x',
    BFF_API_CLIENT_ID: 'x',
    BFF_API_BASE_URL: 'https://bff.example.test',
  });
  try {
    let factory: (env: unknown, options: { mode: string }) => Promise<any>;
    jest.isolateModules(() => {
      // eslint-disable-next-line @typescript-eslint/no-var-requires
      factory = require(path.join(root, 'webpack.config.js'));
    });
    return await factory!({}, { mode });
  } finally {
    process.env = saved;
  }
}

describe('add-in site caching (task 152)', () => {
  describe('production build output names', () => {
    let config: any;
    beforeAll(async () => {
      config = await loadWebpackConfig('production');
    });

    it('names every JS file (entry bundles and split chunks) by content hash under js/', () => {
      expect(config.output.filename).toMatch(/^js\/.*\[contenthash(:\d+)?\]/);
      // chunkFilename is left to default to `filename`; if someone sets it, it must be hashed and under js/ too.
      if (config.output.chunkFilename !== undefined) {
        expect(config.output.chunkFilename).toMatch(/^js\/.*\[contenthash(:\d+)?\]/);
      }
    });

    it('names every extracted CSS file by content hash under css/', () => {
      const extract = config.plugins.find((p: any) => p.constructor?.name === 'MiniCssExtractPlugin');
      expect(extract).toBeDefined();
      expect(extract.options.filename).toMatch(/^css\/.*\[contenthash(:\d+)?\]/);
      expect(extract.options.chunkFilename).toMatch(/^css\/.*\[contenthash(:\d+)?\]/);
    });

    it('does not hash the HTML pages (their names are in the manifests)', () => {
      const pages = config.plugins
        .filter((p: any) => p.constructor?.name === 'HtmlWebpackPlugin')
        .map((p: any) => p.userOptions.filename as string);
      expect(pages.length).toBeGreaterThan(0);
      for (const page of pages) {
        expect(page).toMatch(/^(outlook|word)\/[a-z-]+\.html$/);
      }
    });
  });

  describe('site headers (staticwebapp.config.json)', () => {
    it('serves everything revalidated by default (pages, manifests, auth-callback, icons)', () => {
      expect(siteConfig.globalHeaders['Cache-Control']).toBe('no-cache');
    });

    it('serves only the hashed js/ and css/ folders as cacheable forever', () => {
      const cacheable = siteConfig.routes.filter(r => r.headers?.['Cache-Control']);
      expect(cacheable.map(r => r.route).sort()).toEqual(['/css/*', '/js/*']);
      for (const r of cacheable) {
        expect(r.headers!['Cache-Control']).toBe('public, max-age=31536000, immutable');
      }
    });

    it('keeps the global CORS headers', () => {
      expect(siteConfig.globalHeaders['Access-Control-Allow-Origin']).toBe('*');
      expect(siteConfig.globalHeaders['Access-Control-Allow-Methods']).toBeDefined();
      expect(siteConfig.globalHeaders['Access-Control-Allow-Headers']).toBeDefined();
    });

    it('uses only documented route forms (a trailing /* prefix wildcard, no mid-path wildcard)', () => {
      for (const r of siteConfig.routes) {
        expect(r.route).toMatch(/^\/[a-z0-9/_-]*\*?$/i);
      }
    });
  });
});
