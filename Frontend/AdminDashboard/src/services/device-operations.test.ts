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
    // Each lifecycle state is distinct, and delivery alone is never worded as completion.
    expect(commandDispatchNotice("RESTART", "DISPATCHED")).toMatch(/delivered.*waiting/i);
    expect(commandDispatchNotice("RESTART", "DISPATCHED")).not.toMatch(/completed/i);
    expect(commandDispatchNotice("RESTART", "ACKNOWLEDGED")).toMatch(/received.*executing/i);
    expect(commandDispatchNotice("LOCK", "CANCELLED")).toMatch(/cancelled/i);
    expect(commandDispatchNotice("LOCK", "REJECTED")).toMatch(/rejected/i);
    expect(commandDispatchNotice("SLEEP", "UNSUPPORTED")).toMatch(/unsupported/i);
  });

  it("distinguishes all required Task 7 device lock and completion states", () => {
    expect(formatDeviceLockState({ isOnline: true, lockState: "LOCK_PENDING" })).toBe("Lock pending");
    expect(formatDeviceLockState({ isOnline: true, lockState: "LOCK_DISPATCHED" })).toBe("Lock dispatched, unconfirmed");
    expect(formatDeviceLockState({ isOnline: true, lockState: "LOCK_FAILED" })).toBe("Lock execution failed");
    expect(formatDeviceLockState({ isOnline: true, lockState: "RETRY_EXHAUSTED" })).toBe("Retry exhausted");
    expect(formatDeviceLockState({ isOnline: true, lockState: "LOCK_SUPERSEDED" })).toBe("Lock superseded");
    expect(formatDeviceLockState({ isOnline: true, lockState: "LOCKED" })).toBe("Observed locked");
    expect(formatDeviceLockState({ isOnline: true, lockState: "UNLOCKED" })).toBe("Unlocked");
    expect(formatDeviceLockState({ isOnline: true, lockState: "OBSERVED_UNKNOWN" })).toBe("Observation unavailable or stale");
    expect(formatDeviceLockState({ isOnline: true, lockState: "STATE_MISMATCH" })).toBe("Kiosk state mismatch");
    expect(formatDeviceLockState({ isOnline: false, observedKioskState: "LOCKED", lockState: "LOCKED" })).toBe("Agent offline; observation unknown");
    expect(formatDeviceLockState({ isOnline: true, isMaintenance: true })).toBe("Maintenance mode");

    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "PENDING" })).toBe("Lock pending.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "DISPATCHED", completionDispatchAttempts: 1, errorMessage: "Awaiting Agent acknowledgement" }))
      .toBe("Command dispatched; awaiting observed lock confirmation.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "DISPATCHED", completionDispatchAttempts: 1, errorMessage: "Recoverable lock failure on attempt 1" }))
      .toBe("Recoverable failure; retry scheduled.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "SUCCEEDED" })).toBe("Observed locked.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "FAILED" })).toBe("Lock execution failed.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "UNKNOWN", completionDispatchAttempts: 5 }))
      .toBe("Retry exhausted; lock confirmation timed out.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "UNKNOWN", completionDispatchAttempts: 1 }))
      .toBe("Observation unavailable or stale.");
    expect(formatCompletionCommandProgress({ completionSessionId: "s1", commandStatus: "CANCELLED" }))
      .toBe("Superseded by newer session.");
  });
});
