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
    contents: "export { apiClient } from './src/services/api'; export { devices } from './src/services/devices'; export { commands } from './src/services/commands'; export { NotImplementedError } from './src/services/routes'; export { deviceOperations } from './AdminDashboard/src/services/device-operations'; export { readApiError } from './src/services/api-error'; export { AxiosError } from 'axios';",
  },
  bundle: true,
  platform: 'node',
  format: 'cjs',
  define: { 'import.meta.env': '{}' },
  outfile: entry,
});

globalThis.window = { location: { origin: 'https://console.example' } };
globalThis.localStorage = { getItem: () => 'test-token' };
const { apiClient, devices, commands, NotImplementedError, deviceOperations, readApiError, AxiosError } = createRequire(import.meta.url)(entry);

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
  await check(() => devices.rename(id, 'Station "A"'), 'patch', '/devices/' + id + '/display-name',
    { id, displayName: 'Station "A"' }, { data: JSON.stringify('Station "A"') });
  await check(() => devices.auditLog(100), 'get', '/devices/logs/audit', [{
    id: 1, userId: null, username: null, action: 'COMMAND_DISPATCHED', targetType: 'DeviceCommand',
    targetId: commandId, details: null, occurredAt: timestamp,
  }], { params: { limit: 100 } });
  await check(() => devices.securityEvents(50), 'get', '/devices/logs/security', [], { params: { limit: 50 } });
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
    [devices.assignStation, 'assignStation'], [devices.delete, 'deleteDevice'], [commands.cancel, 'cancelCommand'],
  ]) {
    await assert.rejects(action, error => error instanceof NotImplementedError && error.capability === capability);
  }
});

test('page operations load pending devices and review them using bodyless requests', async () => {
  await check(() => deviceOperations.pending(), 'get', '/devices/approvals/pending', captured.pending);
  await check(() => deviceOperations.review(id, 'approve'), 'post', '/devices/approvals/' + id + '/approve',
    captured.approve);
  await check(() => deviceOperations.review(id, 'reject'), 'post', '/devices/approvals/' + id + '/reject',
    captured.reject);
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
