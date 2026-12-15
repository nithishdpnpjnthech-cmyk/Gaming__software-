/** Parse the public development port without accepting partial numbers or invalid TCP ports. */
export function developmentPort(value: string | undefined): number {
  if (value === undefined || value === '') return 5173;
  if (!/^\d+$/.test(value)) throw new Error('VITE_DEV_PORT must be an integer between 1 and 65535.');
  const port = Number(value);
  if (!Number.isSafeInteger(port) || port < 1 || port > 65535)
    throw new Error('VITE_DEV_PORT must be an integer between 1 and 65535.');
  return port;
}

/** A remote LAN backend is valid; validate the target's syntax, never its local adapter membership. */
export function proxyTarget(override: string | undefined, sharedApiUrl: string | undefined): string {
  const target = override || sharedApiUrl || 'http://localhost:5268';
  let url: URL;
  try { url = new URL(target); }
  catch { throw new Error('Set VITE_DEV_PROXY_TARGET or GCMS_API_URL to an HTTP(S) origin.'); }
  if (!['http:', 'https:'].includes(url.protocol) || !url.hostname || url.username || url.password ||
      url.pathname !== '/' || url.search || url.hash)
    throw new Error('The development proxy target must be an HTTP(S) origin without credentials, path, query or fragment.');
  return url.origin;
}

/** Endpoint settings that Frontend/.env owns (written by Configure-GCMS.ps1). */
export const ENDPOINT_KEYS = ['VITE_DEV_PROXY_TARGET', 'VITE_DEV_PORT', 'VITE_API_BASE_URL'] as const;

/** Minimal KEY=value reader for conflict detection (comments, blank lines, optional quotes). */
export function readEnvText(text: string | undefined): Record<string, string> {
  const values: Record<string, string> = {};
  for (const raw of (text ?? '').split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const split = line.indexOf('=');
    if (split < 1) continue;
    let value = line.slice(split + 1).trim();
    if (value.length >= 2 && (value[0] === '"' || value[0] === "'") && value.endsWith(value[0])) value = value.slice(1, -1);
    else value = value.replace(/\s+#.*$/, '');
    values[line.slice(0, split).trim()] = value;
  }
  return values;
}

/**
 * Vite lets Frontend/.env.local silently override Frontend/.env. That is how a stale LAN IP survived a network change, so
 * an endpoint setting in .env.local that contradicts .env is an error naming both values. .env.local may still add keys.
 */
export function endpointOverrideConflicts(dotEnv: string | undefined, dotEnvLocal: string | undefined): string[] {
  const base = readEnvText(dotEnv);
  const local = readEnvText(dotEnvLocal);
  return ENDPOINT_KEYS.filter(key => key in local && key in base && local[key] !== base[key])
    .map(key => `${key} is '${local[key]}' in Frontend/.env.local but '${base[key]}' in Frontend/.env`);
}
