/**
 * The Vite config every MCP App widget builds with (each widget's `vite.config.ts` calls this and passes what is its own).
 * One place for the single-file build, the shared-source resolution and the React dedupe.
 *
 * No bare runtime import here: this folder has no `node_modules`, and Vite bundles a widget's config with esbuild, so a bare import
 * in this file would fail to resolve. A widget's config imports `@vitejs/plugin-react` and `vite-plugin-singlefile` from its own
 * `node_modules` and passes the factories in. Only Node built-ins belong here. The widget `tsconfig`s include this folder, so keep
 * it free of `vite` types too (the types would not resolve from here).
 */
import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';

/** The shared library SOURCE, by deep path (ADR-012, design 9.1): the barrel would pull pdfjs-dist, mammoth and App Insights into the bundle. Relative to a widget's folder. */
export const SHARED_UI_SRC = '../../shared/Spaarke.UI.Components/src';

/** Packages every widget maps to its own copy in node_modules (the widget's `sharedFluentMappings` guard reads this). */
export const BUILT_IN_NODE_MODULE_ALIASES = ['@fluentui/react-components'];

/** One `resolve.alias` entry (the shape Vite takes). */
export interface WidgetAliasEntry {
  find: string | RegExp;
  replacement: string;
}

export interface WidgetViteConfigOptions {
  /** `@vitejs/plugin-react`'s default export, from the widget's own node_modules. Called with the `include` list. */
  react: (options: { include: string[] }) => unknown;
  /** `vite-plugin-singlefile`'s `viteSingleFile`, from the widget's own node_modules. */
  viteSingleFile: () => unknown;
  /** Library source roots outside the widget (paths relative to the widget folder) that it consumes as source. Their bare imports resolve from the widget's node_modules and they go through the React plugin. */
  sourceRoots?: string[];
  /** Alias `@spaarke/ui-components` (and its deep paths) to {@link SHARED_UI_SRC}, and take it as a source root. */
  sharedUiSource?: boolean;
  /** Packages mapped to the widget's own copy in `node_modules` (see {@link BUILT_IN_NODE_MODULE_ALIASES} for what is always mapped). SprkModal (shared source) imports react-tabster; mapping it keeps the ONE copy react-components already uses. */
  nodeModuleAliases?: string[];
  /** Further aliases, after the built-in ones. `at(relativePath)` resolves a path against the widget's folder. */
  alias?: (at: (relativePath: string) => string) => WidgetAliasEntry[];
}

/** The widget's config object. Wrap it in Vite's `defineConfig` in the widget's `vite.config.ts`. */
export function widgetViteConfig(configUrl: string, options: WidgetViteConfigOptions) {
  const dirname = path.dirname(fileURLToPath(configUrl));
  const at = (relativePath: string) => path.resolve(dirname, relativePath);

  // The shared widget MCP transport (spaarkeai-mcp-bff-api-r2 task 021, FR-16): a source folder imported by relative path, not a package.
  const sharedWidgetSrc = at('../shared');
  const sourceRoots = [...(options.sharedUiSource ? [SHARED_UI_SRC] : []), ...(options.sourceRoots ?? [])].map(at);
  // Every library source root outside the package, the shared widget folder last.
  const libraryRoots = [...sourceRoots, sharedWidgetSrc];

  const nodeModuleAliases = [...BUILT_IN_NODE_MODULE_ALIASES, ...(options.nodeModuleAliases ?? [])].map(name => ({
    find: new RegExp(`^${name}$`),
    replacement: at(`node_modules/${name}`),
  }));

  return {
    plugins: [
      resolveSharedLibDeps(dirname, libraryRoots),
      options.react({
        include: ['src/**/*.tsx', 'src/**/*.ts', ...libraryRoots.map(root => path.join(root, '**/*.{ts,tsx}'))],
      }),
      // All JS and CSS inline: the BFF serves ONE html file as the MCP resource (FR-12).
      options.viteSingleFile(),
    ],
    resolve: {
      // Order matters where patterns overlap, so a widget's own aliases keep their order.
      alias: [
        { find: /^@\//, replacement: at('./src') + '/' },
        ...(options.sharedUiSource ? [{ find: '@spaarke/ui-components', replacement: at(SHARED_UI_SRC) }] : []),
        ...nodeModuleAliases,
        ...(options.alias?.(at) ?? []),
      ] as WidgetAliasEntry[],
      // One React for the widget and the shared source (react-versioning constraint).
      dedupe: ['react', 'react-dom'],
    },
    build: {
      outDir: 'dist',
      sourcemap: false,
      assetsInlineLimit: 100000000,
      minify: true,
      // No modulepreload polyfill: it carries a fetch() call, and a single-file page has no preload links to fetch.
      modulePreload: false,
      rollupOptions: { output: { manualChunks: undefined } },
    },
    base: './',
  };
}

/** What the plugin sees of Rollup's plugin context (Vite's own type is not importable from here). */
interface ResolveContext {
  resolve(source: string, importer: string, options: Record<string, unknown>): Promise<unknown>;
}

/**
 * Resolves the bare imports of the shared sources (for example "@fluentui/react-components", "@modelcontextprotocol/ext-apps/react-with-deps")
 * from THIS package's node_modules, because that source lives outside the package root.
 */
function resolveSharedLibDeps(dirname: string, libraryRoots: string[]) {
  const sharedPaths = libraryRoots.map(p => p.replace(/\\/g, '/') + '/');
  const nodeModulesDir = path.resolve(dirname, 'node_modules');

  return {
    name: 'resolve-shared-lib-deps',
    enforce: 'pre' as const,
    async resolveId(
      this: ResolveContext,
      source: string,
      importer: string | undefined,
      options: Record<string, unknown>
    ) {
      if (!importer) return null;
      const from = importer.replace(/\\/g, '/');
      if (!sharedPaths.some(p => from.startsWith(p))) return null;
      if (source.startsWith('.') || source.startsWith('/') || source.startsWith('@spaarke/')) return null;

      const pkgName = source.startsWith('@') ? source.split('/').slice(0, 2).join('/') : source.split('/')[0];
      if (!fs.existsSync(path.join(nodeModulesDir, pkgName))) return null;

      return this.resolve(source, path.join(dirname, '__virtual_importer__.ts'), { ...options, skipSelf: true });
    },
  };
}
