import { describe, expect, it } from "vitest";
import { commandDispatchNotice, formatCompletionCommandProgress, formatDeviceLockState, shouldPollCommand } from "./device-operations";

describe("command status display", () => {
  it("keeps polling scheduled and dispatched commands briefly past expiry", () => {
    const expiry = "2026-12-06T12:00:00Z";
    const when = Date.parse(expiry);
    expect(shouldPollCommand("SCHEDULED", expiry, when + 1_000)).toBe(true);
    expect(shouldPollCommand("DISPATCHED", expiry, when + 29_000)).toBe(true);
    expect(shouldPollCommand("DISPATCHED", expiry, when + 30_000)).toBe(false);
    expect(shouldPollCommand("UNKNOWN", expiry, when)).toBe(false);
    expect(shouldPollCommand("PENDING", "invalid", when)).toBe(false);
  });

  it("does not claim that a transmitted wake packet woke the device", () => {
    expect(commandDispatchNotice("WAKE", "DISPATCHED")).toMatch(/packet sent.*waiting/i);
    expect(commandDispatchNotice("LOCK", "SUCCEEDED")).toBe("Command completed.");
    expect(commandDispatchNotice("LOCK", "FAILED", "Access denied")).toBe("Access denied");
    expect(commandDispatchNotice("LOCK", "PENDING")).toMatch(/offline.*queued/i);
  });

  it("reports unconfirmed and terminal outcomes without claiming completion", () => {
    expect(commandDispatchNotice("SHUTDOWN", "SCHEDULED")).toMatch(/unconfirmed/i);
    expect(commandDispatchNotice("WAKE", "UNKNOWN", "Device reconnected; effect unverified.")).toMatch(/unverified/i);
    expect(commandDispatchNotice("LOCK", "EXPIRED")).toMatch(/expired/i);
    expect(commandDispatchNotice("LOCK", "REJECTED")).toMatch(/rejected/i);
    expect(commandDispatchNotice("SLEEP", "UNSUPPORTED")).toMatch(/unsupported/i);
  });
});
