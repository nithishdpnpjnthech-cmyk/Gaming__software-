import { AxiosError, AxiosHeaders } from 'axios';
import { describe, expect, it } from 'vitest';
import { readApiError, sessionActionError } from './api-error';

const failed = (status?: number, data?: object) => new AxiosError('failed', 'ERR', undefined, undefined, status === undefined ? undefined : {
  status, statusText: '', data: data ?? {}, headers: {}, config: { headers: new AxiosHeaders() },
});

describe('session update errors', () => {
  it('a down API behind a proxy or gateway reads as unreachable, not as a server error', () => {
    expect(readApiError(failed())).toMatchObject({ message: "Can't reach the server", network: true });
    for (const status of [502, 503, 504]) {
      expect(readApiError(failed(status))).toMatchObject({ message: "Can't reach the server", network: true });
    }
    expect(readApiError(failed(503, { message: 'Database is restarting.' })).message).toBe('Database is restarting.');
    expect(readApiError(failed(500)).message).toBe('The server returned an error.');
  });

  it('names the session action that failed', () => {
    expect(sessionActionError('/sessions/s-1/pause', "Can't reach the server")).toBe("Could not pause the session. Can't reach the server.");
    expect(sessionActionError('/sessions/s-1/resume', 'Cannot resume a session in COMPLETED state.'))
      .toBe('Could not resume the session. Cannot resume a session in COMPLETED state.');
    expect(sessionActionError('/sessions/s-1/extend', 'x')).toBe('Could not extend the session. x.');
    expect(sessionActionError('/sessions/s-1/end', 'x')).toMatch(/^Could not end the session/);
    expect(sessionActionError('/sessions/extension-requests/r-1/review', 'x')).toMatch(/^Could not review the extension request/);
  });
});
