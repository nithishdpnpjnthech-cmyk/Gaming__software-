import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { afterEach, expect, it, vi } from "vitest";
import { useAuth } from "../../shared-ui/src/store";
import { App } from "./App";
import { seed } from "./test-fixtures/cafe";

const account = vi.hoisted(() => ({ roles: ["STAFF"] }));
vi.mock("../../shared-ui/src/BrandLogo", () => ({ BrandLogo: () => null }));
vi.mock("../../src/contexts/AuthContext", () => ({
  AuthProvider: ({ children }: { children: React.ReactNode }) => children,
  useAuth: () => ({ user: { username: "operator", roles: account.roles }, isLoading: false }),
}));
vi.mock("./services/cafe", async importOriginal => ({
  ...await importOriginal<typeof import("./services/cafe")>(),
  useCafe: () => ({ data: seed(), isError: false }),
}));
vi.mock("./services/live", async importOriginal => ({
  ...await importOriginal<typeof import("./services/live")>(),
  useLiveUpdates: () => "Connected",
}));
vi.mock("../../src/services/notifications-api", async importOriginal => ({
  ...await importOriginal<typeof import("../../src/services/notifications-api")>(),
  getUnreadNotificationCount: async () => 0,
}));
vi.mock("./features/device-operations", () => ({
  DeviceApproval: () => null, RemoteCommands: () => null, usePendingDevices: () => ({ data: [] }),
}));
vi.mock("./features/food/pages/Food", () => ({ Food: () => <h1>Food & POS</h1> }));
vi.mock("../../src/pages/customerPage", () => ({ CustomerPage: () => <h1>Customers</h1> }));

function show(path: string, role?: "Owner" | "Manager" | "Cashier") {
  if (role) {
    account.roles = [role === "Owner" ? "SUPER_ADMIN" : role === "Manager" ? "ADMIN" : "STAFF"];
    useAuth.getState().signIn("operator", role);
    localStorage.setItem("gcms_token", "test-token");
  }
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><App /></MemoryRouter></QueryClientProvider>);
}

afterEach(() => {
  cleanup();
  useAuth.getState().signOut();
  localStorage.removeItem("gcms_token");
});

it.each(["Owner", "Manager", "Cashier"] as const)("opens the Food & POS deep link and sidebar for %s", role => {
  show("/food", role);
  expect(screen.getByRole("heading", { name: "Food & POS" })).toBeInTheDocument();
  const nav = within(screen.getByRole("navigation", { name: "Main navigation" }));
  expect(nav.getByRole("link", { name: "Food & beverage" })).toHaveAttribute("href", "/food");
  expect(nav.getByRole("link", { name: "Billing & POS" })).toHaveAttribute("href", "/billing");
  expect(nav.queryByRole("link", { name: /membership|loyalty|group checkout/i })).toBeNull();
  expect(screen.queryByRole("link", { name: "Backend operations" })).toBeNull();
});

it("routes anonymous Food & POS requests to sign-in", () => {
  show("/food");
  expect(screen.getByText("Staff sign in")).toBeInTheDocument();
  expect(screen.queryByRole("heading", { name: "Food & POS" })).toBeNull();
});

it("keeps the legacy Members link on Customers and rejects a loyalty deep link", () => {
  const legacy = show("/members/old-id", "Cashier");
  expect(screen.getByRole("heading", { name: "Customers" })).toBeInTheDocument();
  legacy.unmount();
  show("/loyalty", "Cashier");
  expect(screen.getByText("Loyalty unavailable")).toBeInTheDocument();
});

it("blocks the reports deep link and hides its sidebar entry for Cashier", () => {
  show("/reports", "Cashier");
  expect(screen.getByText("Access restricted")).toBeInTheDocument();
  const nav = within(screen.getByRole("navigation", { name: "Main navigation" }));
  expect(nav.queryByRole("link", { name: "Reports" })).toBeNull();
});

it.each(["Owner", "Manager", "Cashier"] as const)("blocks a direct loyalty redemption URL for %s", role => {
  show("/loyalty/redeem", role);
  expect(screen.getByText("Loyalty unavailable")).toBeInTheDocument();
  expect(screen.queryByRole("button", { name: /redeem|earn points/i })).toBeNull();
});

it("keeps the loyalty leaderboard off the public display", () => {
  show("/display");
  expect(screen.getByText("Live cafe display")).toBeInTheDocument();
  expect(screen.queryByText("Top players")).toBeNull();
});

it.each([
  ["Owner", "/plans"],
  ["Manager", "/membership"],
  ["Cashier", "/memberships"],
  ["Cashier", "/membership-plans"],
] as const)("blocks direct membership URL %s -> %s with unavailable state for all roles", (role, path) => {
  show(path, role);
  expect(screen.getByText("Membership plans unavailable")).toBeInTheDocument();
  expect(screen.getByText("Membership plans and subscriptions are not approved for production yet.")).toBeInTheDocument();
  expect(screen.queryByText(/Bronze|Silver|Gold/)).toBeNull();
});
