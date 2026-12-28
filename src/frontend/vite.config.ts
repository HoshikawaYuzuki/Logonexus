import adapter from '@sveltejs/adapter-node';
import { sveltekit } from '@sveltejs/kit/vite';
import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';
import tailwindcss from '@tailwindcss/vite';
import { defineConfig } from 'vite';
import { protectWorkspaceAssets } from './private-assets.ts';

export default defineConfig({
  plugins: [
    tailwindcss(),
    sveltekit({
      adapter: protectWorkspaceAssets(adapter({ out: 'build' })),
      router: { resolution: 'server' },
      csp: {
        mode: 'nonce',
        directives: {
          'default-src': ['self'],
          'script-src': ['self'],
          // Svelte transitions and existing components set inline styles.
          'style-src': ['self', 'unsafe-inline'],
          'img-src': ['self', 'data:', 'blob:'],
          'object-src': ['none'],
          'base-uri': ['none'],
          'frame-ancestors': ['none'],
          'form-action': ['self']
        }
      },
      preprocess: vitePreprocess()
    })
  ],
  server: {
    proxy: {
      '/api': 'http://localhost:5000'
    }
  }
});
