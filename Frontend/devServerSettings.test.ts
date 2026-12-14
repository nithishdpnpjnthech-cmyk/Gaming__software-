import { describe, expect, it } from 'vitest';
import { developmentPort, endpointOverrideConflicts, proxyTarget, readEnvText } from './devServerSettings';

describe('development port configuration', () => {
  it('uses the default when unset and accepts valid ports', () => {
    expect(developmentPort(undefined)).toBe(5173);
    expect(developmentPort('')).toBe(5173);
    expect(developmentPort('1')).toBe(1);
    expect(developmentPort('65535')).toBe(65535);
  });

  it.each(['0', '65536', '-1', '5173abc', '3.5', ' 5173', 'NaN'])(
    'rejects invalid port %s', value => {
      expect(() => developmentPort(value)).toThrow('VITE_DEV_PORT');
    });
});

describe('development proxy target', () => {
  it('uses the shared server endpoint and permits remote LAN addresses', () => {
    expect(proxyTarget(undefined, undefined)).toBe('http://localhost:5268');
    expect(proxyTarget(undefined, 'https://172.20.10.3:5022')).toBe('https://172.20.10.3:5022');
    expect(proxyTarget('https://localhost:7071', 'https://server:5022')).toBe('https://localhost:7071');
  });
  it.each(['invalid', 'ftp://example.com', 'https://user:password@example.com', 'https://example.com/api', 'https://example.com/?x=1'])(
    'rejects invalid or unsafe proxy target', value => expect(() => proxyTarget(value, undefined)).toThrow());
});

describe('stale .env.local overrides', () => {
  it('reports an endpoint that .env.local silently changes', () => {
    const conflicts = endpointOverrideConflicts('VITE_DEV_PROXY_TARGET=https://localhost:7071\n', '# old\nVITE_DEV_PROXY_TARGET="https://192.168.29.98:5022"\n');
    expect(conflicts).toHaveLength(1);
    expect(conflicts[0]).toContain('192.168.29.98');
    expect(conflicts[0]).toContain('https://localhost:7071');
  });
  it('allows identical values, extra keys and comment-only files', () => {
    expect(endpointOverrideConflicts('VITE_DEV_PORT=5173', 'VITE_DEV_PORT=5173\nVITE_EXTRA=1')).toEqual([]);
    expect(endpointOverrideConflicts('VITE_DEV_PORT=5173', '# Copy to .env.local\n')).toEqual([]);
    expect(endpointOverrideConflicts(undefined, 'VITE_DEV_PROXY_TARGET=https://x:1')).toEqual([]);
  });
  it('reads quoted values and strips trailing comments', () => {
    expect(readEnvText("A='x # y'\nB=z # comment\n#C=1")).toEqual({ A: 'x # y', B: 'z' });
  });
});
