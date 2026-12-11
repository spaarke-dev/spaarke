/**
 * Shared Vite config for the standalone Code Pages (wizards, e-billing pages, the Console, the workspace and the other
 * single-file web-resource pages). #3052 widened the wizard factory to cover every code page's single-file build.
 *
 * Each page's `vite.config.ts` is a few lines:
 *
 *   import path from "path";
 *   import { fileURLToPath } from "url";
 *   import { createCodePageViteConfig } from "../vite.wizard.shared";
 *   export default createCodePageViteConfig(path.dirname(fileURLToPath(import.meta.url)), { ...options });
 *
 * (the wizard pages call the older name `createWizardViteConfig(__dirname)`, the same function).
 *
 * Output shape: a single-file HTML (`dist/index.html`, JS/CSS inlined) for Dataverse web-resource deployment. With no options the
 * config is the wizards' config, exactly as it was before the options existed. The e-billing pages use the factory through
 * `src/solutions/vite.ebilling.shared.ts` (#2965).
 *
 * The file keeps its name because the wizard pages' `tsconfig.node.json` files and the deploy workflows' path filters name it.
 *
 * @param pageDir absolute path of the page folder (its `node_modules` and `src` are used).
 * @param options optional extras; see {@link CodePageViteOptions}.
 */
import { defineConfig, mergeConfig, type UserConfig } from "vite";
import react from "@vitejs/plugin-react";
import { viteSingleFile } from "vite-plugin-singlefile";
import path from "path";
import fs from "fs";

const sharedRoot = path.resolve(__dirname, "../client/shared");

/** `src` folder of a shared library under `src/client/shared`, e.g. `sharedLibSrc("Spaarke.Events.Components")`. */
export function sharedLibSrc(folder: string): string {
  return path.resolve(sharedRoot, folder, "src");
}

/**
 * `resolve.dedupe` for the pages that force one copy of React and Fluent across the bundle (ADR-022: no duplicate React).
 * Pages add what else they need: `[...SINGLE_COPY_DEDUPE, "lexical"]`.
 */
export const SINGLE_COPY_DEDUPE = ["react", "react-dom", "scheduler", "@fluentui/react-components", "@fluentui/react-icons"];

/** Optional extras for the pages that differ from a plain wizard. Each one is a real difference between the configs this replaced. */
export interface CodePageViteOptions {
  /**
   * Absolute folders of source shared by a family of pages, outside the page itself. Their bare imports resolve from the page's
   * `node_modules` (like the shared libraries) and their JSX goes through the React plugin.
   */
  extraSourceDirs?: string[];
  /** `resolve.dedupe`: packages forced onto the page's single copy. */
  dedupe?: string[];
  /** Transform CommonJS modules that also use ES module syntax (`build.commonjsOptions`). */
  commonjsMixedEsModules?: boolean;
  /**
   * `false`: the page uses `@spaarke/ui-components` and `@spaarke/auth` as the built packages in its `node_modules` (their `dist/`), not
   * as source, so the factory adds no alias, resolver or React include for them and no Fluent pinning. `extraSourceDirs` still apply.
   * Default `true`: both libraries are bundled from source.
   */
  sharedLibsFromSource?: boolean;
  /**
   * Extra `resolve.alias` entries, placed before the factory's own so a more specific key (`@spaarke/x/src`) wins over its prefix.
   * An entry whose key is also one of the factory's own replaces it.
   */
  aliases?: Record<string, string>;
  /** `false`: do not alias `@fluentui/react-components` and `@fluentui/react-icons` to the page's `node_modules`. Default `true`. */
  pinFluentToPage?: boolean;
  /** Prefer `.ts`/`.tsx` over `.js` so a stale tsc-emit sibling never shadows source (`resolve.extensions`). */
  preferTsExtensions?: boolean;
  /**
   * Escape hatch for something one page needs and no other does: merged over the generated config with Vite's `mergeConfig`.
   * Prefer a typed option above when two pages need the same thing.
   */
  overrides?: UserConfig;
}

/**
 * Resolves bare module imports from shared library source files to THIS page's
 * node_modules. Required because @spaarke/auth and @spaarke/ui-components are
 * aliased to source directories outside the page root, so their bare imports
 * (e.g. "@azure/msal-browser") must be resolved from the page's node_modules.
 */
function resolveSharedLibDeps(pageDir: string, sourceDirs: string[]): import("vite").Plugin {
  const sharedLibPaths = sourceDirs.map((p) => p.replace(/\\/g, "/"));

  const nodeModulesDir = path.resolve(pageDir, "node_modules");

  return {
    name: "resolve-shared-lib-deps",
    enforce: "pre",
    async resolveId(source: string, importer: string | undefined, options: object) {
      if (!importer) return null;
      const normalizedImporter = importer.replace(/\\/g, "/");
      const isSharedLib = sharedLibPaths.some((p) => normalizedImporter.startsWith(p));
      if (!isSharedLib) return null;
      if (source.startsWith(".") || source.startsWith("/")) return null;
      if (source.startsWith("@spaarke/")) return null;

      let pkgName: string;
      if (source.startsWith("@")) {
        const parts = source.split("/");
        pkgName = parts.slice(0, 2).join("/");
      } else {
        pkgName = source.split("/")[0];
      }

      const pkgDir = path.join(nodeModulesDir, pkgName);
      if (!fs.existsSync(pkgDir)) return null;

      const fakeImporter = path.join(pageDir, "__virtual_importer__.ts");
      return this.resolve(source, fakeImporter, { ...options, skipSelf: true });
    },
  };
}

export function createCodePageViteConfig(pageDir: string, options: CodePageViteOptions = {}) {
  const fromSource = options.sharedLibsFromSource ?? true;
  const extraSourceDirs = options.extraSourceDirs ?? [];
  // Library source the page bundles, in resolver order: the two shared libraries (unless they come from dist), then the extras.
  const sourceDirs = [...(fromSource ? [sharedLibSrc("Spaarke.UI.Components"), sharedLibSrc("Spaarke.Auth")] : []), ...extraSourceDirs];

  // The factory's own aliases for the shared libraries; a page's `aliases` entry with the same key replaces one.
  const ownAliases: Record<string, string> = fromSource
    ? {
        "@spaarke/ui-components": path.resolve(sharedRoot, "Spaarke.UI.Components/src"),
        "@spaarke/auth": path.resolve(sharedRoot, "Spaarke.Auth/src"),
        ...(options.pinFluentToPage === false
          ? {}
          : {
              "@fluentui/react-components": path.resolve(pageDir, "node_modules/@fluentui/react-components"),
              "@fluentui/react-icons": path.resolve(pageDir, "node_modules/@fluentui/react-icons"),
            }),
      }
    : {};
  const pageAliases = options.aliases ?? {};

  const config: UserConfig = {
    plugins: [
      ...(sourceDirs.length > 0 ? [resolveSharedLibDeps(pageDir, sourceDirs)] : []),
      react(
        sourceDirs.length > 0
          ? {
              include: [
                "src/**/*.tsx",
                "src/**/*.ts",
                ...extraSourceDirs.flatMap((dir: string) => [path.resolve(dir, "**/*.tsx"), path.resolve(dir, "**/*.ts")]),
                ...(fromSource
                  ? [
                      path.resolve(sharedRoot, "Spaarke.UI.Components/src/**/*.tsx"),
                      path.resolve(sharedRoot, "Spaarke.UI.Components/src/**/*.ts"),
                      path.resolve(sharedRoot, "Spaarke.Auth/src/**/*.tsx"),
                      path.resolve(sharedRoot, "Spaarke.Auth/src/**/*.ts"),
                    ]
                  : []),
              ],
            }
          : undefined
      ),
      // Inline all JS/CSS into HTML for simple Dataverse web resource deployment
      viteSingleFile(),
    ],
    resolve: {
      alias: {
        "@": path.resolve(pageDir, "./src"),
        ...pageAliases,
        ...Object.fromEntries(Object.entries(ownAliases).filter(([key]) => !(key in pageAliases))),
      },
      ...(options.preferTsExtensions
        ? { extensions: [".ts", ".tsx", ".mts", ".cts", ".js", ".mjs", ".cjs", ".jsx", ".json"] }
        : {}),
      ...(options.dedupe ? { dedupe: options.dedupe } : {}),
    },
    build: {
      ...(options.commonjsMixedEsModules
        ? { commonjsOptions: { include: [/node_modules/], transformMixedEsModules: true } }
        : {}),
      outDir: "dist",
      // Disable sourcemaps for inline build (not useful when inlined)
      sourcemap: false,
      // Increase inline limit to ensure everything is inlined
      assetsInlineLimit: 100000000,
      minify: true,
      rollupOptions: {
        output: {
          // Single bundle for web resource deployment
          manualChunks: undefined,
        },
      },
    },
    // Base path for Dataverse webresource deployment
    base: "./",
  };
  return defineConfig(options.overrides ? mergeConfig(config, options.overrides) : config);
}

/** The wizard pages' name for {@link createCodePageViteConfig}; the same function. */
export const createWizardViteConfig = createCodePageViteConfig;
