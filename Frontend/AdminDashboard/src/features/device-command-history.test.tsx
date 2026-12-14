import { describe, expect, it } from "vitest";
import { render, screen, within } from "@testing-library/react";
import { HistoryTable } from "./device-operations";
import type { DeviceCommand } from "../../../src/types";

describe("command history", () => {
  it("shows unconfirmed, unsupported and failed results with their actual reasons", () => {
    const statuses = [
      ["UNKNOWN", "Wake effect cannot be verified."],
      ["SCHEDULED", "Physical completion is unconfirmed."],
      ["UNSUPPORTED", "Power state is unavailable."],
      ["FAILED", "Windows rejected the request."],
    ];
    const history: DeviceCommand[] = statuses.map(([status, reason], index) => ({
      id: String(index), deviceId: "device", commandType: `COMMAND-${index}`, commandStatus: status,
      requestedAt: "2026-12-06T12:00:00Z", expiresAt: "2026-12-06T12:05:00Z", errorMessage: reason,
    }));
    render(<HistoryTable history={history} />);
    for (const [index, [status, reason]] of statuses.entries()) {
      const row = screen.getByText(`COMMAND-${index}`).closest("tr");
      expect(row).not.toBeNull();
      expect(within(row!).getByText(status)).toBeTruthy();
      expect(within(row!).getByText(reason)).toBeTruthy();
    }
  });
});
