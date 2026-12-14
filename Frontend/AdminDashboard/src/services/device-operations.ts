import { devices } from "../../../src/services/devices";
import { commands } from "../../../src/services/commands";
import { isAxiosError } from "axios";
import type { QueryClient } from "@tanstack/react-query";

export const deviceOperationsKeys = {
  pending: ["device-operations", "pending"],
  devices: ["device-operations", "devices"],
  audit: ["device-operations", "audit"],
  history: ["device-operations", "history"],
};

export function refreshDeviceReview(cache: QueryClient) {
  return Promise.all([
    cache.invalidateQueries({ queryKey: deviceOperationsKeys.pending }),
    cache.invalidateQueries({ queryKey: deviceOperationsKeys.devices }),
    cache.invalidateQueries({ queryKey: ["cafe"] }),
  ]);
}

export function deviceReviewError(error: unknown) {
  const status = isAxiosError(error) ? error.response?.status : undefined;
  if (status === 404) return "This device is no longer available for review. Close this dialog and check the queue.";
  if (status === 409) {
    const serverMessage = isAxiosError(error)
      ? (error.response?.data as { message?: string } | undefined)?.message?.trim()
      : undefined;
    return serverMessage || "This device is no longer available for review. Close this dialog and check the queue.";
  }
  if (status === 401) return "Your session expired. Sign in again.";
  if (status === 403) return "You don't have permission to review devices.";
  return undefined;
}

export function devicePresenceNotice(isError: boolean, hasSnapshot: boolean) {
  if (!isError) return null;
  return hasSnapshot
    ? "Device presence is stale. Showing the last confirmed status and last-seen time."
    : "Device presence is unavailable.";
}

export function shouldPollCommand(status: string, expiresAt: string, now = Date.now()) {
  const expiry = Date.parse(expiresAt);
  return ["PENDING", "DISPATCHED", "ACKNOWLEDGED", "SCHEDULED"].includes(status) && Number.isFinite(expiry) && now < expiry + 30_000;
}

export function commandDispatchNotice(type: string, status?: string | null, message?: string | null) {
  if (status === "FAILED") return message || "Command dispatch failed.";
  if (status === "UNKNOWN") return message || "Command outcome is unknown.";
  if (status === "SCHEDULED") return message || "Command accepted; physical completion is unconfirmed.";
  if (status === "EXPIRED") return message || "Command expired.";
  if (status === "REJECTED") return message || "Command was rejected.";
  if (status === "UNSUPPORTED") return message || "Command is unsupported on this device.";
  if (status === "CANCELLED") return message || "Command was cancelled before it ran.";
  if (status === "PENDING") return "Device offline; command queued until the agent reconnects.";
  if (type === "WAKE" && status === "DISPATCHED") return "Wake packet sent; waiting for the device to reconnect.";
  // Delivered to the PC's connection, but not yet confirmed by the agent: never presented as success.
  if (status === "DISPATCHED") return "Command delivered. Waiting for the agent to confirm it.";
  if (status === "ACKNOWLEDGED") return "The agent received the command and is executing it.";
  if (status === "SUCCEEDED") return "Command completed.";
  return "Command dispatched. Waiting for the agent.";
}

export function formatDeviceLockState(device: {
  isOnline?: boolean;
  isMaintenance?: boolean;
  desiredKioskState?: string;
  observedKioskState?: string;
  lockState?: string;
  latestCompletionLock?: { commandStatus: string; dispatchAttempts: number; errorMessage?: string | null } | null;
}): string {
  const explicit = device.lockState?.toUpperCase();
  if (explicit === "MAINTENANCE" || device.isMaintenance) return "Maintenance mode";
  if (explicit === "RETRY_EXHAUSTED") return "Retry exhausted";
  if (explicit === "LOCK_PENDING") return "Lock pending";
  if (explicit === "LOCK_DISPATCHED") return "Lock dispatched, unconfirmed";
  if (explicit === "LOCK_FAILED") return "Lock execution failed";
  if (explicit === "LOCK_SUPERSEDED") return "Lock superseded";
  if (explicit === "OBSERVED_UNKNOWN") return device.isOnline === false ? "Agent offline; observation unknown" : "Observation unavailable or stale";
  if (explicit === "STATE_MISMATCH") return "Kiosk state mismatch";
  if (explicit === "LOCKED") return device.isOnline === false ? "Agent offline; observation unknown" : "Observed locked";
  if (explicit === "UNLOCKED") return device.isOnline === false ? "Agent offline; observation unknown" : "Unlocked";

  const latest = device.latestCompletionLock;
  if (latest?.commandStatus === "UNKNOWN" || latest?.commandStatus === "FAILED") {
    if (latest.dispatchAttempts >= 5) return "Retry exhausted";
  }
  if (latest?.commandStatus === "CANCELLED") return "Lock superseded";
  if (latest && (device.desiredKioskState ?? "LOCKED") === "LOCKED") {
    if (latest.commandStatus === "PENDING") return "Lock pending";
    if (latest.commandStatus === "DISPATCHED") {
      return latest.dispatchAttempts > 0 && /failed|recoverable/i.test(latest.errorMessage ?? "")
        ? "Lock execution failed"
        : "Lock dispatched, unconfirmed";
    }
    if (latest.commandStatus === "FAILED" || latest.commandStatus === "REJECTED") return "Lock execution failed";
    if (latest.commandStatus === "SUCCEEDED" && device.isOnline !== false && device.observedKioskState === "LOCKED") return "Observed locked";
  }

  if (device.isOnline === false) return "Agent offline; observation unknown";
  if (device.observedKioskState === "LOCKED") {
    return (device.desiredKioskState ?? "LOCKED") === "LOCKED" ? "Observed locked" : "Kiosk state mismatch";
  }
  if (device.observedKioskState === "UNLOCKED") {
    return device.desiredKioskState === "UNLOCKED" ? "Unlocked" : "Kiosk state mismatch";
  }
  return "Observation unavailable or stale";
}

export function formatCompletionCommandProgress(command: {
  commandStatus: string;
  completionSessionId?: string | null;
  completionDispatchAttempts?: number;
  errorMessage?: string | null;
  resultPayload?: string | null;
}): string | undefined {
  if (!command.completionSessionId) return undefined;
  if (command.commandStatus === "PENDING") return "Lock pending.";
  if (command.commandStatus === "DISPATCHED") {
    return (command.completionDispatchAttempts ?? 0) > 0 && /failed|recoverable/i.test(command.errorMessage ?? "")
      ? "Recoverable failure; retry scheduled."
      : "Command dispatched; awaiting observed lock confirmation.";
  }
  if (command.commandStatus === "SUCCEEDED") return "Observed locked.";
  if (command.commandStatus === "FAILED" || command.commandStatus === "REJECTED") return "Lock execution failed.";
  if (command.commandStatus === "UNKNOWN") {
    return (command.completionDispatchAttempts ?? 0) >= 5
      ? "Retry exhausted; lock confirmation timed out."
      : "Observation unavailable or stale.";
  }
  if (command.commandStatus === "CANCELLED") return "Superseded by newer session.";
  return undefined;
}

export const deviceOperations = {
  pending: devices.pending,
  async review(id: string, decision: "approve" | "reject", enrollmentRevision?: number) {
    return devices.review(id, decision, enrollmentRevision);
  },
  async dispatch(deviceIds: string[], commandType: string, reason?: string, payloadJson?: string) {
    const request = { commandType, reason, expirySeconds: 300, ...(payloadJson ? { payloadJson } : {}) };
    if (deviceIds.length > 1) return commands.dispatchBulk({ ...request, deviceIds });

    const result = await commands.dispatch({ ...request, deviceId: deviceIds[0] });
    return [{ ...result, message: result.errorMessage ?? null }];
  },
};
