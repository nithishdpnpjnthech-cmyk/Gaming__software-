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
  if (status === 404 || status === 409) return "This device is no longer available for review. Close this dialog and check the queue.";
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
  return ["PENDING", "DISPATCHED", "SCHEDULED"].includes(status) && Number.isFinite(expiry) && now < expiry + 30_000;
}

export function commandDispatchNotice(type: string, status?: string | null, message?: string | null) {
  if (status === "FAILED") return message || "Command dispatch failed.";
  if (status === "UNKNOWN") return message || "Command outcome is unknown.";
  if (status === "SCHEDULED") return message || "Command accepted; physical completion is unconfirmed.";
  if (status === "EXPIRED") return message || "Command expired.";
  if (status === "REJECTED") return message || "Command was rejected.";
  if (status === "UNSUPPORTED") return message || "Command is unsupported on this device.";
  if (status === "PENDING") return "Device offline; command queued until the agent reconnects.";
  if (type === "WAKE" && status === "DISPATCHED") return "Wake packet sent; waiting for the device to reconnect.";
  if (status === "SUCCEEDED") return "Command completed.";
  return "Command dispatched. Waiting for the agent.";
}

export const deviceOperations = {
  pending: devices.pending,
  async review(id: string, decision: "approve" | "reject", enrollmentRevision?: number) {
    return devices.review(id, decision, enrollmentRevision);
  },
  async dispatch(deviceIds: string[], commandType: string, reason?: string) {
    const request = { commandType, reason, expirySeconds: 300 };
    if (deviceIds.length > 1) return commands.dispatchBulk({ ...request, deviceIds });

    const result = await commands.dispatch({ ...request, deviceId: deviceIds[0] });
    return [{ ...result, message: result.errorMessage ?? null }];
  },
};
