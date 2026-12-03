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
