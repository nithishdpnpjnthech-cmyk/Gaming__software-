import assert from 'node:assert/strict';
import { createRequire } from 'node:module';
import { mkdtemp, readFile, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { build } from 'esbuild';

const captured = JSON.parse(await readFile(new URL('./device-api-responses.json', import.meta.url), 'utf8'));
const directory = await mkdtemp(path.join(tmpdir(), 'gaming-cafe-adapter-tests-'));
after(() => rm(directory, { recursive: true, force: true }));

const entry = path.join(directory, 'adapters.cjs');
await build({
  stdin: {
    resolveDir: fileURLToPath(new URL('../', import.meta.url)),
    contents: "export { apiClient } from './src/services/api'; export { devices } from './src/services/devices'; export { commands } from './src/services/commands'; export { NotImplementedError } from './src/services/routes'; export { deviceOperations } from './AdminDashboard/src/services/device-operations'; export { readApiError, readLoginError } from './src/services/api-error'; export { subscribeToLiveUpdates } from './AdminDashboard/src/services/live'; export { devicePresenceNotice } from './AdminDashboard/src/services/device-operations'; export { AxiosError } from 'axios';",
  },
  bundle: true,
  platform: 'node',
  format: 'cjs',
  define: { 'import.meta.env': '{}' },
  outfile: entry,
});

globalThis.window = { location: { origin: 'https://console.example' } };
globalThis.localStorage = { getItem: () => 'test-token' };
const { apiClient, devices, commands, NotImplementedError, deviceOperations, readApiError, readLoginError, subscribeToLiveUpdates, devicePresenceNotice, AxiosError } = createRequire(import.meta.url)(entry);

// Mirrors the API controller response projections, with test identifiers and timestamps.
const id = '11111111-1111-1111-1111-111111111111';
const commandId = '22222222-2222-2222-2222-222222222222';
const timestamp = '2026-12-01T12:00:00Z';
const device = {
  id, deviceCode: 'PC-01', displayName: 'Station 01', hostname: null,
  hardwareFingerprintHash: null, agentVersion: '1.0.0',
  registrationStatus: 'APPROVED', approvedBy: null, approvedByUsername: null,
  approvedAt: timestamp, createdAt: timestamp, updatedAt: timestamp, status: null, networkInterfaces: [],
};
const command = {
  id: commandId, deviceId: id, commandType: 'GET_STATUS', commandStatus: 'DISPATCHED',
  reason: null, requestedAt: timestamp, expiresAt: timestamp, dispatchedAt: timestamp,
  completedAt: null, errorMessage: null, requestedByUsername: null,
};
const dispatch = {
  commandId, deviceId: id, commandType: command.commandType,
  commandStatus: command.commandStatus, requestedAt: timestamp, expiresAt: timestamp,
};

async function check(call, method, url, response, { params, data } = {}) {
  apiClient.defaults.adapter = async config => {
    assert.equal(config.method, method);
    assert.equal(config.url, url);
    assert.equal(config.baseURL, 'https://console.example/api');
    assert.equal(config.headers.Authorization, 'Bearer test-token');
    assert.deepEqual(config.params, params);
    assert.equal(config.data, data);
    return { data: response, status: 200, statusText: 'OK', headers: {}, config };
  };
  assert.deepEqual(await call(), response);
}

test('device adapters use the existing route, payload and response contracts', async () => {
  await check(() => devices.list('APPROVED'), 'get', '/devices', [{ ...device, isOnline: false }],
    { params: { status: 'APPROVED' } });
  await check(() => devices.get(id), 'get', '/devices/' + id, { ...device, credentials: [] });
  await check(() => devices.pending(), 'get', '/devices/approvals/pending', [{
    id, deviceCode: device.deviceCode, displayName: device.displayName, hostname: null,
    hardwareFingerprintHash: null, agentVersion: device.agentVersion, createdAt: timestamp,
    thumbprint: null, networkInterfaces: [],
  }]);
  await check(() => devices.review(id, 'approve'), 'post', '/devices/approvals/' + id + '/approve',
    { message: 'Device approved and credential activated.', deviceId: id });
  await check(() => devices.review(id, 'reject'), 'post', '/devices/approvals/' + id + '/reject',
    { message: 'Device rejected.', deviceId: id });
  await check(() => devices.revoke(id), 'post', '/devices/approvals/' + id + '/revoke',
    { message: 'Device credentials revoked.', deviceId: id });
  await check(() => devices.authorizeReenrollment(id), 'post', '/devices/approvals/' + id + '/authorize-reenroll',
    { deviceId: id, deviceCode: device.deviceCode, registrationStatus: 'PENDING', enrollmentRevision: 2, message: 'Controlled re-enrollment unlocked.' });
  await check(() => devices.rename(id, 'Station "A"'), 'patch', '/devices/' + id + '/display-name',
    { id, displayName: 'Station "A"' }, { data: JSON.stringify('Station "A"') });
  await check(() => devices.auditLog(100), 'get', '/devices/logs/audit', [{
    id: 1, userId: null, username: null, action: 'COMMAND_DISPATCHED', targetType: 'DeviceCommand',
    targetId: commandId, details: null, occurredAt: timestamp,
  }], { params: { limit: 100 } });
  await check(() => devices.securityEvents(50), 'get', '/devices/logs/security', [], { params: { limit: 50 } });
  const station = { id: commandId, branchId: id, code: 'S-01', displayName: 'Station 01', isActive: true, deviceId: id };
  await check(() => devices.assignStation(commandId, id), 'put', '/stations/' + commandId + '/device',
    station, { data: JSON.stringify({ deviceId: id }) });
  await check(() => devices.assignStation(commandId, null), 'put', '/stations/' + commandId + '/device',
    { ...station, deviceId: null }, { data: JSON.stringify({ deviceId: null }) });
});

test('command adapters preserve dispatch and history response shapes', async () => {
  const request = { deviceId: id, commandType: 'GET_STATUS', expirySeconds: 300 };
  const bulkRequest = { deviceIds: [id], commandType: 'GET_STATUS', expirySeconds: 300 };
  await check(() => commands.dispatch(request), 'post', '/devices/commands/dispatch',
    dispatch, { data: JSON.stringify(request) });
  await check(() => commands.history(id, 15), 'get', '/devices/commands/' + id, [command],
    { params: { limit: 15 } });
  await check(() => commands.dispatchBulk(bulkRequest), 'post', '/devices/commands/dispatch-bulk',
    [{ deviceId: id, commandId, commandStatus: 'DISPATCHED', message: null }],
    { data: JSON.stringify(bulkRequest) });
});

test('unavailable operations throw a typed error without issuing an HTTP request', async () => {
  apiClient.defaults.adapter = () => assert.fail('Unexpected HTTP request');
  for (const [action, capability] of [
    [devices.delete, 'deleteDevice'], [commands.cancel, 'cancelCommand'],
  ]) {
    await assert.rejects(action, error => error instanceof NotImplementedError && error.capability === capability);
  }
});

test('page operations load pending devices and review them using bodyless requests', async () => {
  await check(() => deviceOperations.pending(), 'get', '/devices/approvals/pending', captured.pending);
  await check(() => deviceOperations.review(id, 'approve', 2), 'post', '/devices/approvals/' + id + '/approve',
    captured.approve, { params: { enrollmentRevision: 2 } });
  await check(() => deviceOperations.review(id, 'reject', 2), 'post', '/devices/approvals/' + id + '/reject',
    captured.reject, { params: { enrollmentRevision: 2 } });
});

test('page dispatch uses the single route and retains each result from a mixed bulk response', async () => {
  const other = '33333333-3333-3333-3333-333333333333';
  const request = { commandType: 'GET_STATUS', reason: 'Inventory check', expirySeconds: 300 };
  apiClient.defaults.adapter = async config => {
    assert.equal(config.url, '/devices/commands/dispatch');
    assert.deepEqual(JSON.parse(config.data), { ...request, deviceId: id });
    return { data: captured.single, status: 200, statusText: 'OK', headers: {}, config };
  };
  assert.deepEqual(await deviceOperations.dispatch([id], request.commandType, request.reason), [{ ...captured.single, message: null }]);
  await check(() => deviceOperations.dispatch([id, other], request.commandType, request.reason), 'post',
    '/devices/commands/dispatch-bulk', captured.bulk, { data: JSON.stringify({ ...request, deviceIds: [id, other] }) });
});

test('page errors preserve correlation IDs and format transport and permission failures', () => {
  const payload = captured.error;
  assert.deepEqual(readApiError(new AxiosError('Server error', undefined, undefined, undefined, { status: 500, data: payload })),
    { message: payload.message, correlationId: payload.correlationId, network: false });
  assert.equal(readApiError(new AxiosError('Forbidden', undefined, undefined, undefined, { status: 403, data: {} })).message,
    "You don't have permission for this action");
  assert.equal(readApiError(new AxiosError('Network Error')).message, "Can't reach the server");
});


test('presence events refresh inventory after one debounce and recover on reconnect', async () => {
  const original = globalThis.window;
  const timers = new Map();
  const handlers = new Map();
  const callbacks = {};
  const invalidated = [];
  const states = [];
  const hub = {
    state: 'Disconnected',
    async start() { this.state = 'Connected'; },
    async stop() { this.state = 'Disconnected'; },
    on: (name, callback) => handlers.set(name, callback),
    off: name => handlers.delete(name),
    onreconnecting: callback => { callbacks.reconnecting = callback; },
    onreconnected: callback => { callbacks.reconnected = callback; },
    onclose: callback => { callbacks.close = callback; },
  };
  globalThis.window = {
    ...original,
    setTimeout(callback, delay) {
      assert.equal(delay, 1000);
      const id = Symbol();
      timers.set(id, callback);
      return id;
    },
    clearTimeout: id => timers.delete(id),
    setInterval(callback, delay) {
      assert.equal(delay, 15000);
      callbacks.retry = callback;
      return 1;
    },
    clearInterval: () => { delete callbacks.retry; },
  };
  const flush = () => {
    assert.equal(timers.size, 1);
    const [id, callback] = timers.entries().next().value;
    timers.delete(id);
    callback();
  };
  const cache = { invalidateQueries: ({ queryKey }) => invalidated.push(queryKey.join('/')) };
  const dispose = subscribeToLiveUpdates(hub, cache, state => states.push(state));
  try {
    await Promise.resolve();
    flush();
    invalidated.length = 0;
    for (const event of ['DeviceConnected', 'DeviceDisconnected', 'HeartbeatReceived', 'DeviceStatusChanged']) {
      handlers.get('CommandAcknowledged')();
      handlers.get(event)();
      handlers.get(event)();
      assert.deepEqual(invalidated, []);
      flush();
      assert.deepEqual(invalidated.splice(0), ['device-operations/devices', 'device-operations/history', 'cafe']);
    }

    callbacks.reconnecting();
    callbacks.reconnected();
    assert.deepEqual(states, ['Connected', 'Reconnecting', 'Connected']);
    assert.deepEqual(invalidated.splice(0), ['session-manager/active', 'device-operations/pending', 'device-operations/devices']);
    flush();
    assert.deepEqual(invalidated.splice(0), ['device-operations/history', 'cafe']);

    handlers.get('DeviceEnrollmentChanged')();
    assert.deepEqual(invalidated.splice(0), ['device-operations/pending', 'device-operations/devices']);
    flush();
    assert.deepEqual(invalidated.splice(0), ['cafe']);

    hub.state = 'Disconnected';
    callbacks.close();
    callbacks.retry();
    await Promise.resolve();
    assert.deepEqual(states.slice(-2), ['Offline', 'Connected']);
    assert.deepEqual(invalidated.splice(0), ['session-manager/active', 'device-operations/pending', 'device-operations/devices']);
    flush();
    assert.deepEqual(invalidated.splice(0), ['device-operations/history', 'cafe']);
  } finally {
    dispose();
    globalThis.window = original;
  }
  assert.equal(timers.size, 0);
  assert.equal(handlers.size, 0);
});

test('device presence distinguishes stale cached data from unavailable data and clears on recovery', () => {
  assert.match(devicePresenceNotice(true, true), /stale.*last confirmed/);
  assert.match(devicePresenceNotice(true, false), /unavailable/);
  assert.equal(devicePresenceNotice(false, true), null);
  assert.equal(devicePresenceNotice(false, false), null);
});


test('login errors explain rejected credentials, permissions, throttling and outages', async () => {
  const cases = [
    [401, /Invalid username or password.*inactive/],
    [403, /permission to sign in/],
    [429, /Too many sign-in attempts/],
    [503, /sign-in server is unavailable/],
    [undefined, /sign-in server is unavailable/],
  ];

  for (const [status, message] of cases) {
    const values = { gcms_token: 'saved-token', gcms_user: 'saved-user' };
    const location = { origin: 'https://console.example', pathname: '/login', hash: '', href: '/login' };
    await withRejectedRequest(status, location, values, async () => {
      await assert.rejects(apiClient.post('/auth/login', {}), error => {
        assert.match(readLoginError(error), message);
        return true;
      });
      assert.equal(location.href, '/login');
      assert.deepEqual(values, { gcms_token: 'saved-token', gcms_user: 'saved-user' });
    });
  }
});

test('only protected 401 clears the session and redirects to the correct sign-in form', async () => {
  for (const [pathname, hash, status, redirect] of [
    ['/devices', '', 401, '/login?reason=session'],
    ['/operations.html', '#/devices', 401, '/operations.html#/login'],
    ['/devices', '', 403, undefined],
    ['/devices', '', 429, undefined],
    ['/devices', '', 503, undefined],
    ['/devices', '', undefined, undefined],
  ]) {
    const values = { gcms_token: 'saved-token', gcms_user: 'saved-user' };
    const location = { origin: 'https://console.example', pathname, hash, href: pathname + hash };
    await withRejectedRequest(status, location, values, async () => {
      await assert.rejects(apiClient.get('/devices'));
      assert.equal(location.href, redirect ?? pathname + hash);
      assert.deepEqual(values, redirect ? {} : { gcms_token: 'saved-token', gcms_user: 'saved-user' });
    });
  }
});

async function withRejectedRequest(status, location, values, run) {
  const originalWindow = globalThis.window;
  const originalStorage = globalThis.localStorage;
  const originalAdapter = apiClient.defaults.adapter;
  globalThis.window = { location };
  globalThis.localStorage = {
    getItem: key => values[key],
    removeItem: key => { delete values[key]; },
  };
  apiClient.defaults.adapter = async config => {
    const response = status === undefined ? undefined : { status, data: {}, headers: {}, config };
    throw new AxiosError('request failed', undefined, config, undefined, response);
  };
  try {
    await run();
  } finally {
    globalThis.window = originalWindow;
    globalThis.localStorage = originalStorage;
    apiClient.defaults.adapter = originalAdapter;
  }
}
