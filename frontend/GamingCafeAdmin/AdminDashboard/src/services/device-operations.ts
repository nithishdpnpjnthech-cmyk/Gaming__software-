import { devices } from "../../../src/services/devices";
import { commands } from "../../../src/services/commands";

export const deviceOperations = {
  pending: devices.pending,
  async review(id: string, decision: "approve" | "reject") {
    return devices.review(id, decision);
  },
  async dispatch(deviceIds: string[], commandType: string, reason?: string) {
    const request = { commandType, reason, expirySeconds: 300 };
    if (deviceIds.length > 1) return commands.dispatchBulk({ ...request, deviceIds });

    const result = await commands.dispatch({ ...request, deviceId: deviceIds[0] });
    return [{ ...result, message: result.errorMessage ?? null }];
  },
};
