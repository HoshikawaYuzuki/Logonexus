import type { Reroute } from '@sveltejs/kit/hooks';

// Public static assets have already been served by adapter-node. Let the server
// hook handle the private bundles instead of returning Kit's reserved-path 404.
export const reroute: Reroute = ({ url }) => {
  if (url.pathname.startsWith('/_app/immutable/')) return '/workspace-asset';
};
