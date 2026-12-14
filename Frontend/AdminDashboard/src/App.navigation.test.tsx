// T06 / J01: one primary Admin app. These tests mount the real App shell, router,
// route table, role guards and account check. Only the page bodies and the network
// are replaced, so a wrong route, a wrong role rule or a broken redirect fails here.
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter, useLocation } from "react-router-dom";
import { App } from "./App";
import { getUnreadNotificationCount } from "../../src/services/notifications-api";
import { emptyCafe } from "./services/cafe";
import { useAuth } from "../../shared-ui/src/store";
import indexHtml from "../../index.html?raw";
import operationsHtml from "../../operations.html?raw";

const state = vi.hoisted(() => ({
  // What the server's /auth/me answers. "fail" simulates an expired or revoked token.
  me: { username: "alice", roles: ["STAFF"] } as { username: string; roles: string[] } | "fail",
  cafe: { data: undefined as unknown, isError: false },
  meCalls: 0,
  // Name of a page that fails while rendering, to prove one broken page cannot blank the console.
  crash: undefined as string | undefined,
}));

const pageOf = vi.hoisted(() => async (name: string) => {
  const { createElement } = await import("react");
  return () => {
    if (state.crash === name) throw new Error("render failure in " + name);
    return createElement("section", { "data-testid": "page" }, "page:" + name);
  };
});

vi.mock("../../src/services/api", async (importOriginal) => {
  const original = await importOriginal<typeof import("../../src/services/api")>();
  return {
    ...original,
    apiClient: {
      get: vi.fn(async (url: string) => {
        if (url === "/auth/me") {
          state.meCalls += 1;
          if (state.me === "fail") throw new Error("401");
          return { data: state.me };
        }
        return { data: [] };
      }),
      post: vi.fn(),
      put: vi.fn(),
      patch: vi.fn(),
      delete: vi.fn(),
    },
    logoutBackendSession: vi.fn(async () => undefined),
  };
});
// The logo is an SVG component loaded by the bundler plugin; it is not part of what is tested here.
vi.mock("../../shared-ui/src/BrandLogo", () => ({ BrandLogo: () => null }));
vi.mock("../../src/services/notifications-api", () => ({ getUnreadNotificationCount: vi.fn(async () => 0) }));
vi.mock("../../src/services/signalr", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../../src/services/signalr")>()),
  stopSignalR: vi.fn(async () => undefined),
}));
vi.mock("./services/live", async (importOriginal) => ({
  ...(await importOriginal<typeof import("./services/live")>()),
  useLiveUpdates: () => "Connected",
}));
vi.mock("./services/cafe", async (importOriginal) => ({
  ...(await importOriginal<typeof import("./services/cafe")>()),
  useCafe: () => ({ data: state.cafe.data, isError: state.cafe.isError, error: undefined, refetch: vi.fn() }),
}));
vi.mock("./features/device-operations", async () => ({
  DeviceApproval: await pageOf("device-approval"),
  RemoteCommands: await pageOf("remote-commands"),
  usePendingDevices: () => ({ data: [], isError: false }),
}));
vi.mock("./features/sessions/pages/Sessions", async () => ({ Sessions: await pageOf("sessions"), ExtendForm: () => null }));
vi.mock("./features/overview/pages/Overview", async () => ({ Overview: await pageOf("overview") }));
vi.mock("./features/floor/pages/Floor", async () => ({ Floor: await pageOf("floor") }));
vi.mock("./features/food/pages/Food", async () => ({ Food: await pageOf("food") }));
vi.mock("./features/bookings/pages/Bookings", async () => ({ Bookings: await pageOf("bookings") }));
vi.mock("./features/games/pages/Games", async () => ({ Games: await pageOf("games") }));
vi.mock("./features/tournaments/pages/Tournaments", async () => ({ Tournaments: await pageOf("tournaments") }));
vi.mock("./features/settings/pages/OffersPage", async () => ({ OffersPage: await pageOf("offers") }));
vi.mock("./features/design-system/pages/DesignSystem", async () => ({ DesignSystem: await pageOf("design-system") }));
vi.mock("./features/operations/Expenses", async () => ({ Expenses: await pageOf("expenses") }));
vi.mock("./features/operations/CashDrawer", async () => ({ CashDrawer: await pageOf("cash-drawer") }));
vi.mock("./features/operations/AuditBackup", async () => ({ AuditBackup: await pageOf("audit-backup") }));
vi.mock("./features/operations/Help", async () => ({ Help: await pageOf("help") }));
vi.mock("./features/operations/Display", async () => ({ Display: await pageOf("display") }));
vi.mock("../../src/pages/SessionsPage", async () => ({ SessionsPage: await pageOf("session-manager") }));
vi.mock("../../src/pages/UsersPage", async () => ({ UsersPage: await pageOf("users") }));
vi.mock("../../src/pages/RolesPage", async () => ({ RolesPage: await pageOf("roles") }));
vi.mock("../../src/pages/AuditLogsPage", async () => ({ AuditLogsPage: await pageOf("audit-logs") }));
vi.mock("../../src/pages/SecurityEventsPage", async () => ({ SecurityEventsPage: await pageOf("security-events") }));
vi.mock("../../src/pages/SecurityPoliciesPage", async () => ({ SecurityPoliciesPage: await pageOf("security-policies") }));
vi.mock("../../src/pages/BillingPage", async () => ({ BillingPage: await pageOf("billing") }));
vi.mock("../../src/pages/customerPage", async () => ({ CustomerPage: await pageOf("customers") }));
vi.mock("../../src/pages/ReportsPage", async () => ({ ReportsPage: await pageOf("reports") }));
vi.mock("../../src/pages/NotificationsPage", async () => ({ NotificationsPage: await pageOf("notifications") }));
vi.mock("../../src/pages/SettingsPage", async () => ({ SettingsPage: await pageOf("settings") }));

type Persona = "Owner" | "Manager" | "Cashier";
const serverRoles: Record<Persona, string[]> = {
  Owner: ["SUPER_ADMIN"],
  Manager: ["ADMIN"],
  Cashier: ["STAFF"],
};

function LocationProbe() {
  const { pathname, search, hash } = useLocation();
  return <output data-testid="location">{pathname + search + hash}</output>;
}

function open(path: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <MemoryRouter initialEntries={[path]}>
      <QueryClientProvider client={client}>
        <App />
        <LocationProbe />
      </QueryClientProvider>
    </MemoryRouter>,
  );
}

const here = () => screen.getByTestId("location").textContent;
async function pageMarker() {
  return (await screen.findByTestId("page")).textContent;
}

function signInAs(persona: Persona) {
  state.me = { username: "alice", roles: serverRoles[persona] };
  localStorage.setItem("gcms_token", "test-token");
  useAuth.getState().signIn("alice", persona);
}

beforeEach(() => {
  localStorage.clear();
  useAuth.getState().signOut();
  state.me = { username: "alice", roles: ["STAFF"] };
  state.cafe = { data: emptyCafe(), isError: false };
  state.meCalls = 0;
  state.crash = undefined;
});
afterEach(() => cleanup());

// Every page of the primary app, the roles that may open it, and the screen it must show.
const pages: { path: string; page: string; roles: Persona[] }[] = [
  { path: "/", page: "overview", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/dashboard", page: "overview", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/floor", page: "floor", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/floor/PC-01", page: "floor", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/sessions", page: "sessions", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/sessions/manage", page: "session-manager", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/bookings", page: "bookings", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/cash-drawer", page: "cash-drawer", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/devices", page: "device-approval", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/remote-commands", page: "remote-commands", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/billing", page: "billing", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/food", page: "food", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/customers", page: "customers", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/members", page: "customers", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/expenses", page: "expenses", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/notifications", page: "notifications", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/security-events", page: "security-events", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/help", page: "help", roles: ["Owner", "Manager", "Cashier"] },
  { path: "/games", page: "games", roles: ["Owner", "Manager"] },
  { path: "/tournaments", page: "tournaments", roles: ["Owner", "Manager"] },
  { path: "/staff", page: "users", roles: ["Owner", "Manager"] },
  { path: "/users", page: "users", roles: ["Owner", "Manager"] },
  { path: "/roles", page: "roles", roles: ["Owner", "Manager"] },
  { path: "/audit-logs", page: "audit-logs", roles: ["Owner", "Manager"] },
  { path: "/audit", page: "audit-backup", roles: ["Owner", "Manager"] },
  { path: "/security-policies", page: "security-policies", roles: ["Owner", "Manager"] },
  { path: "/reports", page: "reports", roles: ["Owner", "Manager"] },
  { path: "/settings", page: "settings", roles: ["Owner", "Manager"] },
  { path: "/settings/offers", page: "offers", roles: ["Owner"] },
];
const everyone: Persona[] = ["Owner", "Manager", "Cashier"];
const cases = pages.flatMap(({ path, page, roles }) =>
  everyone.map((persona) => ({ path, page, persona, allowed: roles.includes(persona) })));

describe("Admin app: direct links, refresh and role restrictions", () => {
  it.each(cases)("opening $path directly as $persona -> allowed: $allowed", async ({ path, page, persona, allowed }) => {
    signInAs(persona);
    open(path);
    if (allowed) {
      expect(await pageMarker()).toBe("page:" + page);
    } else {
      expect(await screen.findByText("Access restricted")).toBeInTheDocument();
      expect(screen.queryByTestId("page")).toBeNull();
    }
    // The URL the person typed or refreshed on is kept; no silent redirect to another page.
    expect(here()).toBe(path);
  });

  it("covers every route the navigation can link to", () => {
    // If a page is added to the app, this list has to be extended with its role rule.
    const listed = new Set(pages.map((p) => p.path));
    for (const path of ["/", "/floor", "/sessions", "/sessions/manage", "/bookings", "/cash-drawer", "/devices",
      "/remote-commands", "/billing", "/food", "/customers", "/users", "/roles", "/games", "/tournaments",
      "/settings/offers", "/reports", "/expenses", "/security-policies", "/security-events", "/audit-logs",
      "/settings", "/notifications", "/audit", "/help"]) {
      expect(listed.has(path), path).toBe(true);
    }
  });
});

describe("Admin app: navigation menu", () => {
  const labelsFor = async (persona: Persona) => {
    signInAs(persona);
    open("/");
    const nav = await screen.findByRole("navigation", { name: "Main navigation" });
    return within(nav).getAllByRole("link").map((link) => link.getAttribute("aria-label"));
  };

  it("shows each role only the pages it may open, each exactly once", async () => {
    const owner = await labelsFor("Owner");
    cleanup(); useAuth.getState().signOut();
    const manager = await labelsFor("Manager");
    cleanup(); useAuth.getState().signOut();
    const cashier = await labelsFor("Cashier");

    for (const labels of [owner, manager, cashier]) expect(new Set(labels).size).toBe(labels.length);
    const managerPages = ["Games library", "Tournaments", "Users", "Roles & permissions", "Audit logs", "Security policies", "Reports", "Settings", "Audit & backup"];
    for (const label of managerPages) {
      expect(owner, label).toContain(label);
      expect(manager, label).toContain(label);
      expect(cashier, label).not.toContain(label);
    }
    expect(owner).toContain("Offers");
    expect(manager).not.toContain("Offers");
    expect(cashier).not.toContain("Offers");
    // Everything a cashier needs on the floor stays reachable.
    for (const label of ["Overview", "Live floor map", "Sessions", "Session manager", "Device approval", "Remote commands", "Billing & POS", "Customers", "Notifications"]) {
      expect(cashier, label).toContain(label);
    }
  });

  it("links the only entry point to the old operations page as a secondary link", async () => {
    signInAs("Owner");
    open("/");
    const nav = await screen.findByRole("navigation", { name: "Main navigation" });
    expect(within(nav).queryByText(/operations console/i)).toBeNull();
    expect(await screen.findByRole("link", { name: "Backend operations" })).toHaveAttribute("href", "/operations.html");
  });
});

describe("Admin app: old addresses and redirects", () => {
  it("moves /approvals to the device approval page and keeps the query string", async () => {
    signInAs("Manager");
    open("/approvals?device=abc");
    expect(await pageMarker()).toBe("page:device-approval");
    expect(here()).toBe("/devices?device=abc");
  });

  it("moves /commands to remote commands and keeps query string and hash", async () => {
    signInAs("Manager");
    open("/commands?device=abc#history");
    expect(await pageMarker()).toBe("page:remote-commands");
    expect(here()).toBe("/remote-commands?device=abc#history");
  });

  it("sends /login to the overview when already signed in", async () => {
    signInAs("Cashier");
    open("/login");
    expect(await pageMarker()).toBe("page:overview");
    expect(here()).toBe("/");
  });

  it("sends an old member link to the customers page", async () => {
    signInAs("Cashier");
    open("/members/42");
    expect(await pageMarker()).toBe("page:customers");
    expect(here()).toBe("/customers");
  });

  it("shows page not found for an unknown address and never a restricted or other page", async () => {
    signInAs("Owner");
    open("/does-not-exist");
    expect(await screen.findByText("Page not found")).toBeInTheDocument();
    expect(screen.queryByTestId("page")).toBeNull();
  });

  it("does not offer the sample design-system page to a cashier", async () => {
    signInAs("Cashier");
    open("/design-system");
    expect(await screen.findByText("Page not found")).toBeInTheDocument();
  });

  it("opens the customer display without any sign-in", async () => {
    open("/display");
    expect(await pageMarker()).toBe("page:display");
    expect(state.meCalls).toBe(0);
  });
});

describe("Admin app: sign-in gate and server-confirmed role", () => {
  it.each(["/floor", "/reports", "/devices", "/"])("sends a signed-out visitor from %s to the sign-in page", async (path) => {
    open(path);
    expect(await screen.findByRole("heading", { name: "Staff sign in" })).toBeInTheDocument();
    expect(here()).toBe("/login");
    expect(screen.queryByTestId("page")).toBeNull();
    expect(state.meCalls).toBe(0);
  });

  it("does not trust a remembered role without a token", async () => {
    useAuth.getState().signIn("alice", "Owner");
    open("/settings/offers");
    expect(await screen.findByRole("heading", { name: "Staff sign in" })).toBeInTheDocument();
    expect(screen.queryByTestId("page")).toBeNull();
  });

  it("takes the role from the server on every load, not from the remembered one", async () => {
    // The browser remembers Owner, the server says this account is a cashier.
    localStorage.setItem("gcms_token", "test-token");
    useAuth.getState().signIn("alice", "Owner");
    state.me = { username: "alice", roles: ["STAFF"] };
    open("/settings/offers");
    expect(await screen.findByText("Access restricted")).toBeInTheDocument();
    expect(screen.queryByText("page:offers")).toBeNull();
    expect(state.meCalls).toBeGreaterThan(0);
    await waitFor(() => expect(useAuth.getState().user?.role).toBe("Cashier"));
  });

  it("shows no page body while the account check is still running", async () => {
    signInAs("Owner");
    open("/settings/offers");
    // Before the check finishes only the loading skeleton may be on screen.
    expect(screen.queryByTestId("page")).toBeNull();
    expect(await pageMarker()).toBe("page:offers");
  });

  it("signs the person out and shows the sign-in page when the server rejects the token", async () => {
    signInAs("Owner");
    state.me = "fail";
    open("/reports");
    expect(await screen.findByRole("heading", { name: "Staff sign in" })).toBeInTheDocument();
    expect(here()).toBe("/login");
    expect(localStorage.getItem("gcms_token")).toBeNull();
    expect(useAuth.getState().user).toBeNull();
  });

  it("does not open the dashboard for an account that has no staff role", async () => {
    // The sign-in form already refuses such an account; a stored token must not bypass that on refresh.
    signInAs("Cashier");
    state.me = { username: "alice", roles: ["TRAINEE"] };
    open("/billing");
    expect(await screen.findByRole("heading", { name: "Staff sign in" })).toBeInTheDocument();
    expect(screen.queryByTestId("page")).toBeNull();
    expect(useAuth.getState().user).toBeNull();
  });
});

describe("Admin app: dashboard data failures", () => {
  it("shows a retryable error instead of an old snapshot when the data cannot load", async () => {
    signInAs("Owner");
    state.cafe = { data: undefined, isError: true };
    open("/floor");
    expect(await screen.findByRole("alert")).toHaveTextContent("Could not load the data");
    expect(screen.getByRole("button", { name: "Retry" })).toBeInTheDocument();
    expect(screen.queryByTestId("page")).toBeNull();
  });

  it("keeps the device pages usable when the cafe snapshot is unavailable", async () => {
    signInAs("Manager");
    state.cafe = { data: undefined, isError: true };
    open("/devices");
    expect(await pageMarker()).toBe("page:device-approval");
  });

  it("does not show the last snapshot when a refresh failed", async () => {
    signInAs("Manager");
    state.cafe = { data: emptyCafe(), isError: true };
    open("/billing");
    expect(await screen.findByRole("alert")).toHaveTextContent("Could not load the data");
    expect(screen.queryByTestId("page")).toBeNull();
  });
});

describe("Admin app: a page that fails to render", () => {
  beforeEach(() => { vi.spyOn(console, "error").mockImplementation(() => undefined); });
  afterEach(() => { vi.restoreAllMocks(); });

  it("shows a message inside the shell instead of a blank screen, and the menu still works", async () => {
    signInAs("Manager");
    state.crash = "reports";
    open("/reports");
    expect(await screen.findByText("This page could not be displayed")).toBeInTheDocument();
    // The navigation and the account menu are still there.
    const nav = screen.getByRole("navigation", { name: "Main navigation" });
    expect(within(nav).getByRole("link", { name: "Billing & POS" })).toBeInTheDocument();
    // Choosing another page recovers without reloading the browser.
    state.crash = undefined;
    within(nav).getByRole("link", { name: "Billing & POS" }).click();
    expect(await pageMarker()).toBe("page:billing");
    expect(screen.queryByText("This page could not be displayed")).toBeNull();
  });

  it("'Try again' shows the page again once the problem is gone", async () => {
    signInAs("Manager");
    state.crash = "reports";
    open("/reports");
    await screen.findByText("This page could not be displayed");
    state.crash = undefined;
    screen.getByRole("button", { name: "Try again" }).click();
    expect(await pageMarker()).toBe("page:reports");
  });
});

describe("Admin app: one primary app", () => {
  it("the HTML entry point loads the AdminDashboard app and operations.html loads no app of its own", async () => {
    expect(indexHtml).toMatch(/src="\/AdminDashboard\/src\/main\.tsx"/);
    expect(operationsHtml).not.toMatch(/<script[^>]*\ssrc=/);
  });

  it.each([
    ["#/approvals", "/approvals"],
    ["#/commands?device=1", "/commands?device=1"],
    ["#/floor/PC-01", "/floor/PC-01"],
    ["", "/"],
    ["#", "/"],
    ["#approvals", "/"],
    ["#//evil.example/phish", "/"],
    ["#/\\evil.example", "/"],
    ["#https://evil.example", "/"],
    ["#javascript:alert(1)", "/"],
  ])("operations.html forwards %j to %j and never to another site", (hash, expected) => {
    const script = /<script>([\s\S]*?)<\/script>/.exec(operationsHtml)?.[1];
    expect(script).toBeTruthy();
    const target: string[] = [];
    new Function("location", script!)({ hash, replace: (to: string) => target.push(to) });
    expect(target).toEqual([expected]);
  });
});

describe("Admin app: operational alerts reach the notification badge", () => {
  afterEach(() => vi.useRealTimers());

  it("asks the server for the unread count again every 30 seconds while signed in, so a new alert shows without a page change", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const unread = vi.mocked(getUnreadNotificationCount);
    unread.mockClear();
    signInAs("Manager");
    open("/floor");
    await pageMarker();
    await waitFor(() => expect(unread).toHaveBeenCalledTimes(1));

    await vi.advanceTimersByTimeAsync(29_000);
    expect(unread).toHaveBeenCalledTimes(1);
    await vi.advanceTimersByTimeAsync(2_000);
    await waitFor(() => expect(unread).toHaveBeenCalledTimes(2));
    await vi.advanceTimersByTimeAsync(30_000);
    await waitFor(() => expect(unread).toHaveBeenCalledTimes(3));
  });
});
