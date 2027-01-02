const staffAreaRoles = new Set(['staff', 'admin']);

/** Resolve an internal post-login destination without allowing open redirects or role jumps. */
export function safeReturnUrl(
  value: string | null | undefined,
  role: string | null,
): string | null {
  if (!value || !value.startsWith('/')) return null;
  if (value.startsWith('//') || value.includes('\\') || /[\r\n]/.test(value)) return null;
  const path = value.split(/[?#]/, 1)[0];
  if (path === '/login' || path === '/signup') return null;
  if (role && staffAreaRoles.has(role) && !path.startsWith('/staff')) return null;
  if (role === 'patient' && path.startsWith('/staff')) return null;
  return value;
}

export function landingForRole(role: string | null): string {
  return role && staffAreaRoles.has(role) ? '/staff/schedule' : '/find-care';
}

export function postLoginDestination(
  value: string | null | undefined,
  role: string | null,
): string {
  return safeReturnUrl(value, role) ?? landingForRole(role);
}
