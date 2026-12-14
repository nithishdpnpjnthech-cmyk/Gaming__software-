import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { heartbeatLate, HEARTBEAT_LATE_MS, type ArenaStation } from "./arena";
import { Connection } from "./ArenaDetails";

const now = Date.parse("2026-12-03T10:00:00Z");
const station = (status: ArenaStation["status"], online: boolean, ageMs?: number) =>
  ({ id: "pc", name: "Station 1", type: "PC", status, remaining: 0, progress: 0,
     connection: { online, lastHeartbeat: ageMs === undefined ? undefined : now - ageMs } }) as ArenaStation;

describe("heartbeatLate", () => {
  it("is false while heartbeats are on time", () => {
    expect(heartbeatLate(station("Available", true, 4_000), now)).toBe(false);
    expect(heartbeatLate(station("Available", true, HEARTBEAT_LATE_MS), now)).toBe(false);
  });

  it("is true once two heartbeats are missed on an online PC", () => {
    expect(heartbeatLate(station("Available", true, 12_000), now)).toBe(true);
    expect(heartbeatLate(station("In Use", true, 12_000), now)).toBe(true);
  });

  it("stays false for offline PCs, PCs without a heartbeat, and demo stations", () => {
    expect(heartbeatLate(station("Offline", false, 60_000), now)).toBe(false);
    expect(heartbeatLate(station("Available", true), now)).toBe(false);
    expect(heartbeatLate({ ...station("Available", true, 60_000), connection: undefined }, now)).toBe(false);
  });
});

describe("Connection panel", () => {
  it("switches from connected to heartbeat late", () => {
    const { rerender } = render(<Connection item={station("Available", true, 3_000)} now={now} />);
    expect(screen.getByText("Agent connected")).toBeTruthy();
    rerender(<Connection item={station("Available", true, 12_000)} now={now} />);
    expect(screen.getByText("Heartbeat late")).toBeTruthy();
    expect(screen.getByText(/12 s ago/)).toBeTruthy();
  });
});
