import { defineConfig } from 'astro/config';

// The site lives at https://shadiul.github.io/open-download-manager/
export default defineConfig({
  site: 'https://shadiul.github.io',
  base: '/open-download-manager',
  trailingSlash: 'always',
  devToolbar: { enabled: false },
});
