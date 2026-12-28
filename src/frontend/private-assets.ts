import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import type { Adapter } from '@sveltejs/kit';
import type { Manifest } from 'vite';

// adapter-node normally serves every client file before SvelteKit's handle hook.
// Only publish the entry points and dependencies used by public pages as static
// assets. The remaining JS and CSS must go through the session check.
export function protectWorkspaceAssets(adapter: Adapter): Adapter {
  return {
    ...adapter,
    async adapt(builder) {
      const manifest: Manifest = JSON.parse(
        readFileSync(join(builder.getClientDirectory(), '.vite/manifest.json'), 'utf8')
      );
      const shared = new Set<string>();
      function include(key: string) {
        const chunk = manifest[key];
        if (shared.has(chunk.file)) return;
        shared.add(chunk.file);
        for (const css of chunk.css ?? []) shared.add(css);
        for (const dependency of chunk.imports ?? []) include(dependency);
      }
      let protectedNodes = 0;
      for (const [key, chunk] of Object.entries(manifest)) {
        if (!chunk.isEntry && !chunk.isDynamicEntry) continue;
        if (/\/nodes\/\d+\.js$/.test(key)) {
          const source = readFileSync(key, 'utf8').replaceAll('\\', '/');
          if (source.includes('src/routes/(app)/')) {
            protectedNodes++;
            continue;
          }
        }
        include(key);
      }
      if (!protectedNodes) throw new Error('No protected SvelteKit routes found in the client build');
      await adapter.adapt({
        ...builder,
        writeClient(destination) {
          return builder.writeClient(destination).filter(file =>
            !file.startsWith('_app/immutable/') || !/\.(js|css)$/.test(file) || shared.has(file)
          );
        }
      });
    }
  };
}
