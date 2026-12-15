import {
  Navigate,
  Route,
  Routes,
  useLocation,
  useNavigate,
} from "react-router-dom";
import {
  Component,
  CircleHelp,
  ClipboardList,
  Megaphone,
  AlarmClock,
  ChefHat,
  Wallet,
  LayoutDashboard,
  Monitor,
  ShieldCheck,
  Terminal,
  Timer,
  Receipt,
  Utensils,
  Users,
  CalendarDays,
  Gamepad2,
  Trophy,
  UserRoundCog,
  ChartNoAxesCombined,
  Settings,
  Bell,
} from "lucide-react";
import { z } from "zod";
import { apiClient, logoutBackendSession } from "../../src/services/api";
import { getUnreadNotificationCount } from "../../src/services/notifications-api";
import { useLiveUpdates } from "./services/live";
import { BrandLogo } from "../../shared-ui/src/BrandLogo";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { AppShell, FormField, PageErrorBoundary, PageHeading } from "../../shared-ui/src/ui";
import { useAuth } from "../../shared-ui/src/store";
import type { Role } from "../../shared-ui/src/types";
import { useCafe } from "./services/cafe";
import { QueryState } from "../../shared-ui/src/ui";
import { readApiError, readLoginError } from "../../src/services/api-error";
import type { ComponentType, ReactNode } from "react";
import type { Cafe } from "./types";
import { lazy, Suspense, useEffect, useRef, useState } from "react";
import {
  SessionCheckout,
  useSessionCheckout,
} from "./features/sessions/components/EndSession";
import { ExtendForm, Sessions } from "./features/sessions/pages/Sessions";
import { useToasts } from "../../shared-ui/src/store";
import { hasLiveSessionTime, mayStartSession, minute } from "./services/sessions";
import { EmptyState, useClock } from "../../shared-ui/src/ui";
import "./admin.css";
import "./shell.css";
import { DeviceApproval, RemoteCommands, usePendingDevices } from "./features/device-operations";
import { useExtensionRequestAlerts } from "./features/sessions/extensionAlerts";
import "./features/device-operations.css";
import { StartForm } from "./features/sessions/components/StartForm";
import { useBranch } from "./services/branches";
import { AuthProvider, useAuth as useAccount } from "../../src/contexts/AuthContext";
import { stopSignalR } from "../../src/services/signalr";
import "./operations-utilities.css";

const Overview = lazy(() => import("./features/overview/pages/Overview").then((m) => ({ default: m.Overview })));
const Floor = lazy(() => import("./features/floor/pages/Floor").then((m) => ({ default: m.Floor })));
const Food = lazy(() => import("./features/food/pages/Food").then((m) => ({ default: m.Food })));
const Kitchen = lazy(() => import("./features/food/pages/Kitchen").then((m) => ({ default: m.Kitchen })));
const Bookings = lazy(() => import("./features/bookings/pages/Bookings").then((m) => ({ default: m.Bookings })));
const Games = lazy(() => import("./features/games/pages/Games").then((m) => ({ default: m.Games })));
const Tournaments = lazy(() => import("./features/tournaments/pages/Tournaments").then((m) => ({ default: m.Tournaments })));
const OffersPage = lazy(() => import("./features/settings/pages/OffersPage").then((m) => ({ default: m.OffersPage })));
const TimerSettingsPage = lazy(() => import("./features/settings/pages/TimerSettingsPage").then((m) => ({ default: m.TimerSettingsPage })));
const DesignSystem = lazy(() => import("./features/design-system/pages/DesignSystem").then((m) => ({ default: m.DesignSystem })));
const Expenses = lazy(() => import("./features/operations/Expenses").then((m) => ({ default: m.Expenses })));
const CashDrawer = lazy(() => import("./features/operations/CashDrawer").then((m) => ({ default: m.CashDrawer })));
const AuditBackup = lazy(() => import("./features/operations/AuditBackup").then((m) => ({ default: m.AuditBackup })));
const Help = lazy(() => import("./features/operations/Help").then((m) => ({ default: m.Help })));
const Display = lazy(() => import("./features/operations/Display").then((m) => ({ default: m.Display })));
const SessionsPage = lazy(() => import("../../src/pages/SessionsPage").then((m) => ({ default: m.SessionsPage })));
const UsersPage = lazy(() => import("../../src/pages/UsersPage").then((m) => ({ default: m.UsersPage })));
const RolesPage = lazy(() => import("../../src/pages/RolesPage").then((m) => ({ default: m.RolesPage })));
const AuditLogsPage = lazy(() => import("../../src/pages/AuditLogsPage").then((m) => ({ default: m.AuditLogsPage })));
const SecurityEventsPage = lazy(() => import("../../src/pages/SecurityEventsPage").then((m) => ({ default: m.SecurityEventsPage })));
const SecurityPoliciesPage = lazy(() => import("../../src/pages/SecurityPoliciesPage").then((m) => ({ default: m.SecurityPoliciesPage })));
const BillingPage = lazy(() => import("../../src/pages/BillingPage").then((m) => ({ default: m.BillingPage })));
const CustomerPage = lazy(() => import("../../src/pages/customerPage").then((m) => ({ default: m.CustomerPage })));
const ReportsPage = lazy(() => import("../../src/pages/ReportsPage").then((m) => ({ default: m.ReportsPage })));
const NotificationsPage = lazy(() => import("../../src/pages/NotificationsPage").then((m) => ({ default: m.NotificationsPage })));
const SystemSettingsPage = lazy(() => import("../../src/pages/SettingsPage").then((m) => ({ default: m.SettingsPage })));
const schema = z.object({
  username: z.string().trim().min(1, "Enter your username."),
  password: z.string().min(1, "Enter your password."),
});
// Backend roles (JWT) → shell roles. The server stays the source of truth.
// An account with none of the staff roles gets no role: it can neither sign in nor
// keep a stored token on this dashboard (the same rule applies at sign-in and on every reload).
function toRole(serverRoles: string[] = []): Role | undefined {
  if (serverRoles.includes("SUPER_ADMIN")) return "Owner";
  if (serverRoles.includes("ADMIN")) return "Manager";
  if (serverRoles.includes("STAFF")) return "Cashier";
  return undefined;
}
function Login() {
  const navigate = useNavigate();
  const cache = useQueryClient();
  const { search } = useLocation();
  const [feedback, setFeedback] = useState<string | null>(null);
  const reauthenticate = new URLSearchParams(search).get("reason") === "session";
  const signIn = useAuth((s) => s.signIn);
  const { register, handleSubmit, formState: { errors, isSubmitting } } =
    useForm<z.infer<typeof schema>>({ resolver: zodResolver(schema) });
  return (
    <main className="split-login">
      <aside className="login-art"><h2>Make room for a great game.</h2></aside>
      <div className="centered">
        <section className="panel stack">
          <div className="login-brand"><span className="brand-logo-glow"><BrandLogo size="xl" showText /></span></div>
          <form className="stack" onSubmit={handleSubmit(async (values) => {
            setFeedback("");
            try {
              const { data } = await apiClient.post<{
                token: string;
                refreshToken?: string;
                user: { username: string; branchId?: string; roles: string[] };
              }>("/auth/login", values);
              const role = toRole(data.user.roles);
              if (!role) {
                setFeedback("You don't have permission to sign in to this dashboard.");
                return;
              }
              localStorage.setItem("gcms_token", data.token);
              if (data.refreshToken) localStorage.setItem("gcms_refresh_token", data.refreshToken);
              localStorage.setItem("gcms_user", JSON.stringify(data.user));
              if (data.user.branchId) useBranch.getState().setUserBranch(data.user.branchId);
              cache.clear();
              signIn(data.user.username, role);
              navigate("/", { replace: true });
            } catch (error) { setFeedback(readLoginError(error)); }
          })}>
            <PageHeading title="Staff sign in" description="Sign in with your Gaming Cafe account." />
            <FormField label="Username" error={errors.username?.message}>
              <input autoComplete="username" {...register("username")} />
            </FormField>
            <FormField label="Password" error={errors.password?.message}>
              <input type="password" autoComplete="current-password" {...register("password")} />
            </FormField>
            {feedback && <p role="alert">{feedback}</p>}
            {feedback === null && reauthenticate && <p role="status">Your session is no longer valid. Please sign in again.</p>}
            <button className="primary" disabled={isSubmitting}>{isSubmitting ? "Signing in?" : "Sign in"}</button>
          </form>
        </section>
      </div>
    </main>
  );
}
interface Module {
  label: string;
  path: string;
  icon: ReactNode;
  Screen: ComponentType<{ data: Cafe }>;
  allowed?: Role[];
}
const modules: Module[] = [
  {
    label: "Cash drawer",
    path: "/cash-drawer",
    icon: <Wallet size={17} />,
    Screen: CashDrawer,
  },
  {
    label: "Expenses",
    path: "/expenses",
    icon: <Receipt size={17} />,
    Screen: Expenses,
  },
  {
    label: "Audit & backup",
    path: "/audit",
    icon: <ClipboardList size={17} />,
    Screen: AuditBackup,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Help",
    path: "/help",
    icon: <CircleHelp size={17} />,
    Screen: Help,
  },
  {
    label: "Gamer PC timer",
    path: "/settings/timer",
    icon: <AlarmClock size={17} />,
    Screen: TimerSettingsPage,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Kitchen display",
    path: "/kitchen",
    icon: <ChefHat size={17} />,
    Screen: Kitchen,
  },
  {
    label: "Offers",
    path: "/settings/offers",
    icon: <Megaphone size={17} />,
    Screen: OffersPage,
    allowed: ["Owner"],
  },
  {
    label: "Overview",
    path: "/",
    icon: <LayoutDashboard size={17} />,
    Screen: Overview,
  },
  {
    label: "Live floor map",
    path: "/floor",
    icon: <Monitor size={17} />,
    Screen: Floor,
  },
  {
    label: "Sessions",
    path: "/sessions",
    icon: <Timer size={17} />,
    Screen: Sessions,
  },
  {
    label: "Billing & POS",
    path: "/billing",
    icon: <Receipt size={17} />,
    Screen: BillingPage,
  },
  {
    label: "Food & beverage",
    path: "/food",
    icon: <Utensils size={17} />,
    Screen: Food,
  },
  {
    label: "Members",
    path: "/members",
    icon: <Users size={17} />,
    Screen: CustomerPage,
  },
  {
    label: "Bookings",
    path: "/bookings",
    icon: <CalendarDays size={17} />,
    Screen: Bookings,
  },
  {
    label: "Games library",
    path: "/games",
    icon: <Gamepad2 size={17} />,
    Screen: Games,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Tournaments",
    path: "/tournaments",
    icon: <Trophy size={17} />,
    Screen: Tournaments,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Staff",
    path: "/staff",
    icon: <UserRoundCog size={17} />,
    Screen: UsersPage,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Reports",
    path: "/reports",
    icon: <ChartNoAxesCombined size={17} />,
    Screen: ReportsPage,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Settings",
    path: "/settings",
    icon: <Settings size={17} />,
    Screen: SystemSettingsPage,
    allowed: ["Owner", "Manager"],
  },
  {
    label: "Notifications",
    path: "/notifications",
    icon: <Bell size={17} />,
    Screen: NotificationsPage,
  },
];
const sessionManagerPath = "/sessions/manage";
const sessionManagerLink = { label: "Session manager", path: sessionManagerPath, icon: <Timer size={17} /> };
modules.push(
  { label: "Customers", path: "/customers", icon: <Users size={17} />, Screen: CustomerPage },
  { label: "Users", path: "/users", icon: <Users size={17} />, Screen: UsersPage, allowed: ["Owner", "Manager"] },
  { label: "Roles & permissions", path: "/roles", icon: <UserRoundCog size={17} />, Screen: RolesPage, allowed: ["Owner", "Manager"] },
  { label: "Audit logs", path: "/audit-logs", icon: <ClipboardList size={17} />, Screen: AuditLogsPage, allowed: ["Owner", "Manager"] },
  { label: "Security policies", path: "/security-policies", icon: <Monitor size={17} />, Screen: SecurityPoliciesPage, allowed: ["Owner", "Manager"] },
  { label: "Security events", path: "/security-events", icon: <Monitor size={17} />, Screen: SecurityEventsPage }
);

// Old operations console paths. The device pages below replaced them and cover the same actions.
const movedPaths: Record<string, string> = {
  "/approvals": "/devices",
  "/commands": "/remote-commands",
};
function Moved({ to }: { to: string }) {
  const { search } = useLocation();
  return <Navigate to={{ pathname: to, search }} replace />;
}
// These pages use the device API and can load independently of the cafe snapshot.
const remoteCommandsPath = "/remote-commands";
const deviceModules = [
  { label: "Device approval", path: "/devices", icon: <ShieldCheck size={17} />, Screen: DeviceApproval },
  { label: "Remote commands", path: remoteCommandsPath, icon: <Terminal size={17} />, Screen: RemoteCommands },
];
const deviceReadRoles: Role[] = ["Owner", "Manager", "Cashier"];
const unavailableDemoPaths = new Set<string>();

const navigation = [
  {
    label: "Operations",
    paths: ["/", "/floor", "/sessions", sessionManagerPath, "/bookings", "/cash-drawer", ...deviceModules.map(module => module.path)],
  },
  { label: "Sales", paths: ["/billing", "/food", "/kitchen"] },
  // /members and /staff open the same screens as /customers and /users, so only one of each is listed.
  { label: "People", paths: ["/customers", "/users", "/roles"] },
  { label: "Content", paths: ["/games", "/tournaments", "/settings/offers"] },
  { label: "Business", paths: ["/reports", "/expenses"] },
  {
    label: "System",
    paths: ["/security-policies", "/security-events", "/audit-logs", "/settings", "/notifications", "/audit", "/help"],
  },
];
const designModule = {
  label: "Design system",
  path: "/design-system",
  icon: <Component size={17} />,
  Screen: DesignSystem,
};
const quickActions = [
  { label: "New booking", path: "/bookings?new=1" },
  { label: "Add customer", path: "/customers" },
  { label: "Take order", path: "/food?new=1" },
  { label: "Add expense", path: "/expenses?new=1" },
  { label: "Session manager", path: "/sessions/manage" },
];

function Expiration({
  data,
  showWarning,
}: {
  data: Cafe;
  showWarning: boolean;
}) {
  const now = useClock();
  const notify = useToasts((s) => s.notify);
  const open = useSessionCheckout((s) => s.open);
  const seen = useRef(new Set<string>());
  const [extend, setExtend] = useState("");
  const prepaid = data.sessions.filter(
    (s) => s.mode === "Prepaid" && s.state === "Active",
  );
  const warnings = prepaid.filter((s) => s.ends <= now + 5 * minute);
  useEffect(() => {
    for (const session of warnings) {
      if (session.ends <= now) continue;
      const key = session.id + ":" + session.ends;
      if (seen.current.has(key)) continue;
      seen.current.add(key);
      const station =
        data.stations.find((s) => s.id === session.station)?.name ??
        session.station;
      notify(station + " has five minutes or less remaining.");
    }
  }, [data.stations, notify, now, warnings]);
  const selected = prepaid.find((s) => s.id === extend);
  return (
    <>
      {showWarning && warnings.length > 0 && (
        <section
          className="panel stack session-warning"
          aria-label="Sessions ending soon"
        >
          {warnings.map((s) => (
            <div className="row spread" key={s.id}>
              <span>
                {data.stations.find((station) => station.id === s.station)
                  ?.name ?? s.station}{" "}
                ·{" "}
                {s.ends <= now ? "Time expired — awaiting server completion; check server logs if this persists" : "Less than five minutes left"}
              </span>
              <div className="row">
                <button className="secondary" disabled={!hasLiveSessionTime(s, now)} onClick={() => setExtend(s.id)}>
                  Extend
                </button>
                <button
                  className="secondary danger"
                  onClick={() => open([s.id])}
                >
                  End session
                </button>
              </div>
            </div>
          ))}
        </section>
      )}
      {selected && (
        <ExtendForm session={selected} close={() => setExtend("")} />
      )}
    </>
  );
}
function Dashboard() {
  const connection = useLiveUpdates();
  const { pathname, search, hash } = useLocation();
  const { user, signOut } = useAuth();
  const canStart = mayStartSession(user?.role);
  const canReadDevices = !!user && deviceReadRoles.includes(user.role);
  const pending = usePendingDevices({ enabled: canReadDevices, announce: true });
  const [starting, setStarting] = useState(false);
  const cache = useQueryClient();
  const branch = useBranch((s) => s.branch);
  const branchItems = useBranch((s) => s.items);
  const selectBranch = useBranch((s) => s.selectBranch);
  const loadBranches = useBranch((s) => s.loadBranches);
  useEffect(() => {
    void loadBranches();
  }, [loadBranches]);
  const closeCheckout = useSessionCheckout((s) => s.close);
  const query = useCafe();
  const data = query.data;
  const extensionRequests = useExtensionRequestAlerts({
    enabled: !!user,
    stationName: id => data?.stations.find(station => station.id === id)?.name,
  });
  const unreadQuery = useQuery({
    queryKey: ["notifications", "unread-count"],
    queryFn: ({ signal }) => getUnreadNotificationCount(signal).catch(() => 0),
    enabled: !!user,
    staleTime: 15_000,
    // Operational alerts (stuck commands, lock-screen faults) arrive as notifications; the badge has to
    // notice them without the user having to switch pages. Only while this tab is in the foreground.
    refetchInterval: 30_000,
    retry: false,
  });
  useEffect(() => {
    const refreshUnread = () => {
      void cache.invalidateQueries({ queryKey: ["notifications", "unread-count"] });
    };
    window.addEventListener("gcms:notifications-changed", refreshUnread);
    return () => window.removeEventListener("gcms:notifications-changed", refreshUnread);
  }, [cache]);
  const loadError = query.isError ? readApiError(query.error) : undefined;
  const permitted = (module: Module) =>
    !module.allowed || (!!user && module.allowed.includes(user.role));
  const groups = navigation.map(({ label, paths }) => ({
    label,
    links: paths.flatMap((path) =>
      [
        ...modules.filter(module => module.path === path && permitted(module)),
        ...(path === sessionManagerPath ? [extensionRequests === 0 ? sessionManagerLink : {
          ...sessionManagerLink,
          icon: <span className="device-nav-icon">{sessionManagerLink.icon}<b title={extensionRequests + " extension requests waiting"}>{extensionRequests}</b></span>,
        }] : []),
        ...deviceModules.filter(module => module.path === path && canReadDevices).map(module => ({
          ...module,
          icon: module.path === "/devices" ? (
            <span className="device-nav-icon">
              {module.icon}
              {pending.data !== undefined && <b title={pending.data.length + " pending devices"}>{pending.data.length}</b>}
            </span>
          ) : module.icon,
        })),
      ],
    ),
  }));
  // The design system page uses sample data. Only show it to Owner/Manager in development builds.
  const showDesignSystem = import.meta.env.DEV && (user?.role === "Owner" || user?.role === "Manager");
  if (showDesignSystem) groups.push({ label: "Developer", links: [designModule] });
  const searchItems = data
    ? [
        ...data.members.map((m) => ({
          label: m.name + (m.phone ? " · " + m.phone : ""),
          path: "/customers",
        })),
        ...data.stations.map((s) => ({
          label: s.name + " · " + s.status,
          path: "/floor/" + s.id,
        })),
        ...data.notices.map((n) => ({
          label: n.title,
          path: "/notifications",
        })),
      ]
    : [];
  const activeBranch = branchItems.find((b) => b.id === branch);
  const branchPicker = branchItems.length > 0 ? (
    user?.role === "Owner" && branchItems.length > 1 ? (
      <select
        aria-label="Active branch"
        value={branch}
        onChange={(e) => {
          selectBranch(e.target.value);
          void cache.invalidateQueries();
        }}
        className="secondary"
      >
        {branchItems.map((b) => (
          <option key={b.id} value={b.id}>
            {b.name} ({b.code})
          </option>
        ))}
      </select>
    ) : (
      <span className="pill" title="Assigned branch">
        {activeBranch ? `${activeBranch.name} (${activeBranch.code})` : "Default"}
      </span>
    )
  ) : undefined;
  return (
    <AppShell
      key={branch}
      groups={groups}
      branchPicker={branchPicker}
      unread={unreadQuery.data ?? data?.notices.filter((notice) => !notice.read).length ?? 0}
      onQuickStart={data && canStart ? () => setStarting(true) : undefined}
      quickActions={quickActions}
      searchItems={searchItems}
      user={user ?? undefined}
      onLogout={() => {
        closeCheckout();
        void logoutBackendSession();
        localStorage.removeItem("gcms_token");
        localStorage.removeItem("gcms_refresh_token");
        localStorage.removeItem("gcms_user");
        void stopSignalR();
        signOut();
      }}
    >
      <div className="muted" role="status">Admin browser SignalR feed: {connection} · <a href="/operations.html">Backend operations</a></div>
      {data && !query.isError && connection !== "Connected" && (
        <p role="status">Live updates are unavailable. Dashboard data still refreshes through the API.</p>
      )}
      {data && canStart && starting && (
        <StartForm data={data} close={() => setStarting(false)} />
      )}
      {data && <Expiration data={data} showWarning={pathname !== "/"} />}
      {data && <SessionCheckout data={data} />}
      <PageErrorBoundary resetKey={pathname}>
      <Suspense fallback={<QueryState />}>
      <Routes>
        <Route path={sessionManagerPath} element={<SessionsPage />} />
        <Route path="/commands" element={<Navigate to={{ pathname: remoteCommandsPath, search, hash }} replace />} />
        {deviceModules.map(({ path, Screen }) => (
          <Route key={path} path={path} element={canReadDevices
            ? <Screen />
            : <EmptyState title="Access restricted" detail="This page is unavailable for your role." />}
          />
        ))}
        {Object.entries(movedPaths).map(([from, to]) => (
          <Route key={from} path={from} element={<Moved to={to} />} />
        ))}
        {showDesignSystem && (
          <Route path="/design-system" element={<DesignSystem />} />
        )}
        {/* A failed refresh shows the error, never the old snapshot as if it were live. */}
        {data && !query.isError ? (
          <>
            {modules.map(({ Screen, ...module }) => (
              <Route
                key={module.path}
                // One route for the floor and a selected station, so opening a
                // station keeps the page (and keyboard focus) instead of remounting it.
                path={module.path === "/floor" ? "/floor/:stationId?" : module.path}
                element={
                  permitted({ ...module, Screen }) ? (
                    unavailableDemoPaths.has(module.path) ? (
                      <EmptyState title={module.label + " unavailable"} detail="This feature is not connected to the server." />
                    ) : <Screen data={data} />
                  ) : (
                    <EmptyState
                      title="Access restricted"
                      detail="This page is unavailable for your role."
                    />
                  )
                }
              />
            ))}
            <Route path="/dashboard" element={<Overview data={data} />} />
            <Route path="/login" element={<Navigate to="/" replace />} />
            <Route path="/members/:id" element={<Navigate to="/customers" replace />} />
            <Route path="*" element={<EmptyState title="Page not found" detail="Choose a page from the navigation." />} />
          </>
        ) : (
          <Route
            path="*"
            element={
              <QueryState
                error={query.isError}
                errorDetail={loadError?.correlationId
                  ? `Dashboard data is unavailable. ${loadError.message} (Reference ${loadError.correlationId})`
                  : loadError && `Dashboard data is unavailable. ${loadError.message.replace(/\.+$/, "")}. Try again.`}
                retry={() => void query.refetch()}
              />
            }
          />
        )}
      </Routes>
      </Suspense>
      </PageErrorBoundary>
    </AppShell>
  );
}
function StaffApp() {
  const user = useAuth((s) => s.user);
  if (!user || !localStorage.getItem("gcms_token"))
    return (
      <Routes>
        <Route path="/login" element={<Login />} />
        <Route path="*" element={<Navigate to="/login" replace />} />
      </Routes>
    );
  return <AuthProvider><AccountSync><Dashboard /></AccountSync></AuthProvider>;
}
// On every load (incl. refresh / deep link) confirm the token with /auth/me and
// take the role from the server, so a stale or edited local role never opens a page.
function AccountSync({ children }: { children: ReactNode }) {
  const { user: account, isLoading } = useAccount();
  const current = useAuth((s) => s.user);
  const signIn = useAuth((s) => s.signIn);
  const signOut = useAuth((s) => s.signOut);
  const role = account ? toRole(account.roles) ?? null : null;
  const synced = !!account && current?.name === account.username && current.role === role;
  useEffect(() => {
    if (isLoading) return;
    if (!account || !role) { void stopSignalR(); signOut(); return; }
    if (!synced) signIn(account.username, role);
  }, [account, isLoading, role, signIn, signOut, synced]);
  if (isLoading || !synced) return <QueryState />;
  return <>{children}</>;
}

export function App() {
  return (
    <PageErrorBoundary>
      <Suspense fallback={<QueryState />}>
        <Routes>
          <Route path="/display" element={<Display />} />
          <Route path="*" element={<StaffApp />} />
        </Routes>
      </Suspense>
    </PageErrorBoundary>
  );
}
