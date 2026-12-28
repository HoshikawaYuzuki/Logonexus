export function normalizePhoneNumber(value: string): string | null {
  if (value.length > 32) return null;
  const normalized = value.trim().replace(/[ .\-]/g, '');
  return /^\+?[0-9]{8,15}$/.test(normalized) ? normalized : null;
}
