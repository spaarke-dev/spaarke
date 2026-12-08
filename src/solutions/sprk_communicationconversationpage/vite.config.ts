import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteSingleFile } from 'vite-plugin-singlefile';
import path from 'path';
import fs from 'fs';

// messaging-communication-app-r3 — task 032 (FR-14b)
// Mirrors the sprk_communicationspage Vite config (canonical "simple shell"
// Code Page pattern) — @spaarke/ui-components AND @spaarke/auth are resolved
// from their prebuilt dist/ via node_modules (file: dependency), same
// resolution path sprk_communicationspage/sprk_invoicespage/sprk_kpiassessmentspage
// already use. No custom src-aliasing plugin needed (contrast with
// DailyBriefing/LegalWorkspace, which alias straight to shared-lib src/ for
// their heavier lexical/pdf dependency graphs).
//
// messaging-communication-app-r4 — task 013: the one exception is
// @spaarke/communication-components (message-attachment open: the
// `useConversationAttachmentOpen` hook + `AttachmentApiService`). That package
// has no dist (its package.json `main` is `./src/index.ts`; EmailPage,
// LegalWorkspace and SpaarkeAi alias it to source the same way), so it is
// aliased to its source directory. Its bare imports (including
// @spaarke/auth, which must stay the SAME module instance as the page's
// auth bootstrap) are resolved from THIS page's node_modules so exactly one
// copy of auth / ui-components / Fluent / React is bundled.
const communicationComponentsSrc = path
  .resolve(__dirname, '../../client/shared/Spaarke.Communication.Components/src')
  .replace(/\\/g, '/');

function resolveCommunicationComponentsDeps(): import('vite').Plugin {
  const nodeModulesDir = path.resolve(__dirname, 'node_modules');
  return {
    name: 'resolve-communication-components-deps',
    enforce: 'pre',
    async resolveId(source, importer, options) {
      if (!importer) return null;
      // Case-insensitive: Windows paths can differ in drive-letter / folder case between __dirname and the importer.
      if (!importer.replace(/\\/g, '/').toLowerCase().startsWith(communicationComponentsSrc.toLowerCase())) return null;
      if (source.startsWith('.') || source.startsWith('/') || path.isAbsolute(source)) return null;
      // The package's own alias is handled by `resolve.alias` below.
      if (source.startsWith('@spaarke/communication-components')) return null;

      const pkgName = source.startsWith('@') ? source.split('/').slice(0, 2).join('/') : source.split('/')[0];
      if (!fs.existsSync(path.join(nodeModulesDir, pkgName))) return null;

      return this.resolve(source, path.join(__dirname, '__virtual_importer__.ts'), {
        ...options,
        skipSelf: true,
      });
    },
  };
}

// https://vitejs.dev/config/
export default defineConfig({
  plugins: [
    resolveCommunicationComponentsDeps(),
    react(),
    // Inline all JS/CSS into HTML for simple Dataverse web resource deployment
    viteSingleFile(),
  ],
  resolve: {
    alias: {
      '@': path.resolve(__dirname, './src'),
      '@spaarke/communication-components': communicationComponentsSrc,
    },
    // One copy of React / Fluent across the page and the aliased shared source.
    dedupe: ['react', 'react-dom', 'scheduler', '@fluentui/react-components', '@fluentui/react-icons'],
  },
  build: {
    // Output to dist folder for deployment
    outDir: 'dist',
    // Disable sourcemaps for inline build (not useful when inlined)
    sourcemap: false,
    // Increase inline limit to ensure everything is inlined
    assetsInlineLimit: 100000000,
    rollupOptions: {
      output: {
        // Single bundle for Custom Page deployment
        manualChunks: undefined,
      },
    },
  },
  // Base path for Dataverse webresource deployment
  base: './',
});
