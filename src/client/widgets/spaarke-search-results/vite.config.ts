import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteSingleFile } from 'vite-plugin-singlefile';
import { widgetViteConfig } from '../shared/widgetViteConfig';

export default defineConfig(
  widgetViteConfig(import.meta.url, {
    react,
    viteSingleFile,
    // The Console's search-results component (props only), consumed as source by a relative import (ADR-012: reused unchanged, not edited).
    // Its folder is a library source root outside this package, so its bare imports are resolved from this package's node_modules.
    sourceRoots: ['../../shared/Spaarke.AI.Widgets/src'],
  })
);
