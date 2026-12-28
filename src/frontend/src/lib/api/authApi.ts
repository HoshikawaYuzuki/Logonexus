import { API_BASE, apiFetch, fetchWithAntiforgery, readApiError } from './http';
import type { AuthUser } from './types';

export function getLoginUrl(returnUrl?: string): string {
  const target = returnUrl ?? (typeof window !== 'undefined' ? window.location.href : '/');
  return `${API_BASE}/auth/login?returnUrl=${encodeURIComponent(target)}`;
}

export async function getMe(): Promise<AuthUser | null> {
  const res = await fetch(`${API_BASE}/auth/me`, {
    credentials: 'include'
  });

  if (res.status === 401) {
    return null;
  }

  if (!res.ok) {
    const errText = await readApiError(res, `HTTP ${res.status}`);
    throw new Error(errText);
  }

  return (await res.json()) as AuthUser;
}

export async function logout(): Promise<void> {
  const res = await fetchWithAntiforgery('/auth/logout', 'POST');
  if (!res.ok) {
    const errText = await readApiError(res, `HTTP ${res.status}`);
    throw new Error(errText);
  }
}

export async function refreshAuth(): Promise<AuthUser | null> {
  return apiFetch<AuthUser | null>('/auth/me');
}
