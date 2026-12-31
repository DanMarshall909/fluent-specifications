import { defineConfig } from 'astro/config';
import { jetbrainsDarkTheme } from './tools/jetbrains-dark-theme.mjs';
import { parameterHintTransformer } from './tools/parameter-hint-transformer.mjs';

export default defineConfig({
  site: 'https://fluent-specifications.danmarshall.dev',
  outDir: './docs',
  trailingSlash: 'always',
  build: {
    assets: '_astro',
  },
  markdown: {
    shikiConfig: {
      theme: jetbrainsDarkTheme,
      transformers: [parameterHintTransformer()],
    },
  },
});
