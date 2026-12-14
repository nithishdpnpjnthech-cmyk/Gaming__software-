import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { ServerArenaPlan } from "./ServerArenaPlan";
import type { ArenaStation } from "./arena";
vi.mock("./ArenaPlan", () => ({ ArenaTile: ({ item }: { item: ArenaStation }) => <span>{item.name}</span> }));

describe("server floor coordinates", () => {
  it("uses the saved coordinates and dimensions and retains unassigned devices", () => {
    const stations = ["a", "b"].map(id => ({ id, name: id, type: "PC", status: "Available", remaining: 0, progress: 0, late: false })) as ArenaStation[];
    const { container } = render(<ServerArenaPlan layout={{ id: "l", name: "Arena", revision: 1, stations: [{ id: "s", name: "Station", x: 3, y: 5, width: 11, height: 12, deviceId: "a" }] }} stations={stations} selected={[]} onPick={vi.fn()} onStop={vi.fn()} />);
    const box = container.querySelector<HTMLElement>(".server-arena-position")!;
    expect(box.style.left).toBe("12px");
    expect(box.style.top).toBe("20px");
    expect(box.style.width).toBe("44px");
    expect(box.style.height).toBe("48px");
    expect(screen.getByText("Unassigned PCs")).toBeTruthy();
    expect(screen.getByText("b")).toBeTruthy();
  });
});
