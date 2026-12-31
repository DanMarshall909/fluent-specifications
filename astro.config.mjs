import { defineConfig } from 'astro/config';
import { satteri } from '@astrojs/markdown-satteri';
import { inlineCodePlugin } from './tools/inline-code-highlighter.mjs';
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
    processor: satteri({ hastPlugins: [inlineCodePlugin()] }),
    shikiConfig: {
      theme: jetbrainsDarkTheme,
      transformers: [parameterHintTransformer()],
    },
  },
});
