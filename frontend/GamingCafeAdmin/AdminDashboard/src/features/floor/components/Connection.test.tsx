import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { Connection, since } from "./ArenaDetails";
import type { ArenaStation } from "./arena";

const now = Date.parse("2026-12-03T06:00:30Z");
const station = (connection?: ArenaStation["connection"]) =>
  ({ id: "pc-1", name: "Station 1", type: "PC", status: "Available", remaining: 0, connection }) as ArenaStation;

describe("since", () => {
  it("formats how long ago a heartbeat arrived", () => {
    expect(since(now - 8_000, now)).toBe("8 s ago");
    expect(since(now - 3 * 60_000, now)).toBe("3 min ago");
    expect(since(now - 5 * 3_600_000, now)).toBe("5 h ago");
    expect(since(now - 2 * 86_400_000, now)).toBe("2 d ago");
    expect(since(now + 5_000, now)).toBe("0 s ago");
  });
});

describe("Connection", () => {
  it("shows the last heartbeat and connection details for a live station", () => {
    render(<Connection now={now} item={station({ online: true, lastHeartbeat: now - 12_000, ipAddress: "192.168.1.21", powerState: "ON", agentVersion: "1.4.2" })} />);
    expect(screen.getByText("Agent connected")).toBeTruthy();
    expect(screen.getByText(/12 s ago/)).toBeTruthy();
    expect(screen.getByText("192.168.1.21")).toBeTruthy();
    expect(screen.getByText("1.4.2")).toBeTruthy();
  });

  it("says when a station never sent a heartbeat", () => {
    render(<Connection now={now} item={station({ online: false })} />);
    expect(screen.getByText("Agent disconnected")).toBeTruthy();
    expect(screen.getByText("Never received")).toBeTruthy();
  });

  it("renders nothing for demo stations without a live agent", () => {
    const { container } = render(<Connection now={now} item={station()} />);
    expect(container.innerHTML).toBe("");
  });
});
