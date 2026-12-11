import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteSingleFile } from 'vite-plugin-singlefile';
import { SHARED_UI_SRC, widgetViteConfig } from '../shared/widgetViteConfig';

// The Console's Daily Briefing component package (task 010's seam), consumed as source.
const BRIEFING_SRC = '../../shared/Spaarke.DailyBriefing.Components/src';

export default defineConfig(
  widgetViteConfig(import.meta.url, {
    react,
    viteSingleFile,
    sourceRoots: [SHARED_UI_SRC, BRIEFING_SRC],
    nodeModuleAliases: ['@fluentui/react-tabster'],
    // The build-time stand-ins for the two packages the briefing package imports by name (see the files for why).
    alias: at => [
      { find: /^@spaarke\/auth$/, replacement: at('src/shims/spaarkeAuth.ts') },
      { find: /^@spaarke\/ui-components$/, replacement: at('src/shims/uiComponents.ts') },
      { find: /^@spaarke\/ui-components\/services$/, replacement: at('src/shims/uiServices.ts') },
      { find: /^@spaarke\/ui-components\/(.*)$/, replacement: `${at(SHARED_UI_SRC)}/$1` },
      { find: /^@spaarke\/daily-briefing-components$/, replacement: at(`${BRIEFING_SRC}/index.ts`) },
      { find: /^@spaarke\/daily-briefing-components\/(.*)$/, replacement: `${at(BRIEFING_SRC)}/$1` },
    ],
  })
);
