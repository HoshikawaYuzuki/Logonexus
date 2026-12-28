import type { Handle } from '@sveltejs/kit/hooks';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';

const pending = new Map<string, Promise<boolean>>();

function redirectTo(location: string) {
  return new Response(null, {
    status: 303,
    headers: { Location: location, 'Cache-Control': 'private, no-store', 'Referrer-Policy': 'no-referrer' }
  });
}

async function hasVerifiedSession(ticket: string | undefined): Promise<boolean> {
  if (!ticket) return false;
  // Parallel module requests can share a running check, never a cached decision.
  const current = pending.get(ticket);
  if (current) return current;
  const check = verifyTicket(ticket).finally(() => pending.delete(ticket));
  pending.set(ticket, check);
  return check;
}

async function verifyTicket(ticket: string): Promise<boolean> {
  // Never derive the API host from request headers or forward unrelated cookies.
  const origin = process.env.AUTH_API_ORIGIN || 'http://127.0.0.1:5000';
  try {
    const response = await fetch(new URL('/api/auth/me', origin), {
      headers: { cookie: 'Logonexus.Auth=' + encodeURIComponent(ticket) },
      redirect: 'error',
      signal: AbortSignal.timeout(5000)
    });
    if (!response.ok) return false;
    const user = await response.json();
    return Boolean(user?.id) && user.emailConfirmed === true && !user.isDisabled;
  } catch {
    return false;
  }
}

export const handle: Handle = async ({ event, resolve }) => {
  const route = event.route.id;
  const authPage = route === '/login' || route === '/register';
  if (route !== '/verify-email') {
    const verified = await hasVerifiedSession(event.cookies.get('Logonexus.Auth'));
    const asset = event.url.pathname;
    if (asset.startsWith('/_app/immutable/')) {
      if (!verified) return new Response(null, { status: 401, headers: { 'Cache-Control': 'no-store' } });
      if (!/^\/_app\/immutable\/(nodes|chunks|assets)\/[\w.-]+\.(js|css)$/.test(asset)) {
        return new Response(null, { status: 404 });
      }
      const bytes = await readFile(join('build/client', asset)).catch(() => null);
      if (!bytes) return new Response(null, { status: 404 });
      return new Response(bytes, { headers: {
        'Content-Type': asset.endsWith('.js') ? 'text/javascript' : 'text/css',
        'Cache-Control': 'private, no-store',
        'X-Content-Type-Options': 'nosniff'
      } });
    }
    if (authPage && verified) return redirectTo('/');
    if (!authPage && !verified) {
      const params = event.url.searchParams;
      if (event.url.pathname === '/' && params.get('auth') === 'google-phone') {
        return redirectTo('/register?auth=google-phone');
      }
      if (event.url.pathname === '/' && params.has('authError')) {
        return redirectTo(params.get('authError') === 'google-unavailable'
          ? '/login?authError=google-unavailable'
          : '/login?authError=google');
      }
      return redirectTo('/login');
    }
  }
  const response = await resolve(event);
  // Client-side navigation shares one HTML document across auth and workspace routes.
  if (response.headers.get('content-type')?.includes('text/html')) {
    response.headers.set('Cache-Control', 'no-store');
    response.headers.set('Referrer-Policy', 'no-referrer');
    response.headers.set('X-Content-Type-Options', 'nosniff');
    response.headers.set('X-Frame-Options', 'DENY');
  }
  return response;
};
