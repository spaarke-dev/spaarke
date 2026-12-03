import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteSingleFile } from 'vite-plugin-singlefile';
import { widgetViteConfig } from '../shared/widgetViteConfig';

export default defineConfig(
  widgetViteConfig(import.meta.url, {
    react,
    viteSingleFile,
    sharedUiSource: true,
    nodeModuleAliases: ['@fluentui/react-icons', '@fluentui/react-tabster'],
  })
);
