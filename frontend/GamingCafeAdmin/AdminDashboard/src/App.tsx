import {
  Navigate,
  Route,
  Routes,
  useLocation,
  useNavigate,
} from "react-router-dom";
import axios from "axios";
import {
  Component,
  CircleHelp,
  ClipboardList,
  Megaphone,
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
import { apiClient } from "../../src/services/api";
import { useLiveUpdates } from "./services/live";
import { BrandLogo } from "../../shared-ui/src/BrandLogo";
import { useQueryClient } from "@tanstack/react-query";
import { useForm } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { AppShell, FormField, PageHeading } from "../../shared-ui/src/ui";
import { useAuth } from "../../shared-ui/src/store";
import { roles, type Role } from "../../shared-ui/src/types";
import { Overview } from "./features/overview/pages/Overview";
import { Floor } from "./features/floor/pages/Floor";
import { Sessions } from "./features/sessions/pages/Sessions";
import { Billing } from "./features/billing/pages/Billing";
import { useCafe } from "./services/cafe";
import { QueryState } from "../../shared-ui/src/ui";
import { readApiError, readLoginError } from "../../src/services/api-error";
import { Food } from "./features/food/pages/Food";
import { Bookings } from "./features/bookings/pages/Bookings";
import { Games } from "./features/games/pages/Games";
import { Tournaments } from "./features/tournaments/pages/Tournaments";
import { Reports } from "./features/reports/pages/Reports";
import { SettingsPage } from "./features/settings/pages/SettingsPage";
import { OffersPage } from "./features/settings/pages/OffersPage";
import { Notifications } from "./features/notifications/pages/Notifications";
import type { ComponentType, ReactNode } from "react";
import type { Cafe } from "./types";
import { useEffect, useRef, useState } from "react";
import {
  SessionCheckout,
  useSessionCheckout,
} from "./features/sessions/components/EndSession";
import { ExtendForm } from "./features/sessions/pages/Sessions";
import { useToasts } from "../../shared-ui/src/store";
import { mayStartSession, minute } from "./services/sessions";
import { EmptyState, useClock } from "../../shared-ui/src/ui";
import "./admin.css";
import "./shell.css";
import { DeviceApproval, RemoteCommands, usePendingDevices } from "./features/device-operations";
import "./features/device-operations.css";
import { StartForm } from "./features/sessions/components/StartForm";
import { DesignSystem } from "./features/design-system/pages/DesignSystem";
import { Expenses } from "./features/operations/Expenses";
import { CashDrawer } from "./features/operations/CashDrawer";
import { AuditBackup } from "./features/operations/AuditBackup";
import { Help } from "./features/operations/Help";
import { branches, useBranch, type Branch } from "./services/branches";
import { Display } from "./features/operations/Display";
import { AuthProvider, useAuth as useAccount } from "../../src/contexts/AuthContext";
import { SessionsPage } from "../../src/pages/SessionsPage";
import { stopSignalR } from "../../src/services/signalr";
import { DevicesPage } from "../../src/pages/DevicesPage";
import { PendingApprovalsPage } from "../../src/pages/PendingApprovalsPage";
import { UsersPage } from "../../src/pages/UsersPage";
import { RolesPage } from "../../src/pages/RolesPage";
import { AuditLogsPage } from "../../src/pages/AuditLogsPage";
import { SecurityEventsPage } from "../../src/pages/SecurityEventsPage";
import { SecurityPoliciesPage } from "../../src/pages/SecurityPoliciesPage";
import { BillingPage } from "../../src/pages/BillingPage";
import { CustomerPage } from "../../src/pages/customerPage";
import { ReportsPage } from "../../src/pages/ReportsPage";
import { NotificationsPage } from "../../src/pages/NotificationsPage";
import { SettingsPage as SystemSettingsPage } from "../../src/pages/SettingsPage";
import "./operations-utilities.css";
const schema = z.object({
  username: z.string().trim().min(1, "Enter your username."),
  password: z.string().min(1, "Enter your password."),
});
// Backend roles (JWT) → shell roles. The server stays the source of truth.
function toRole(serverRoles: string[] = []): Role {
  if (serverRoles.includes("SUPER_ADMIN")) return "Owner";
  if (serverRoles.includes("ADMIN")) return "Manager";
  return "Cashier";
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
                user: { username: string; roles: string[] };
              }>("/auth/login", values);
              const role: Role | undefined = data.user.roles.includes("SUPER_ADMIN") ? "Owner"
                : data.user.roles.includes("ADMIN") ? "Manager"
                : data.user.roles.includes("STAFF") ? "Cashier" : undefined;
              if (!role) {
                setFeedback("You don't have permission to sign in to this dashboard.");
                return;
              }
              localStorage.setItem("gcms_token", data.token);
              localStorage.setItem("gcms_user", JSON.stringify(data.user));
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
    allowed: ["Owner"],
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
  { label: "Devices", path: "/devices", icon: <Monitor size={17} />, Screen: DevicesPage },
  { label: "Pending approvals", path: "/approvals", icon: <ClipboardList size={17} />, Screen: PendingApprovalsPage },
  { label: "Users", path: "/users", icon: <Users size={17} />, Screen: UsersPage, allowed: ["Owner", "Manager"] },
  { label: "Roles & permissions", path: "/roles", icon: <UserRoundCog size={17} />, Screen: RolesPage, allowed: ["Owner", "Manager"] },
  { label: "Audit logs", path: "/audit-logs", icon: <ClipboardList size={17} />, Screen: AuditLogsPage, allowed: ["Owner", "Manager"] },
  { label: "Security policies", path: "/security-policies", icon: <Monitor size={17} />, Screen: SecurityPoliciesPage, allowed: ["Owner", "Manager"] },
  { label: "Security events", path: "/security-events", icon: <Monitor size={17} />, Screen: SecurityEventsPage }
);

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
  { label: "Sales", paths: ["/billing", "/food"] },
  { label: "People", paths: ["/customers", "/members", "/staff", "/users", "/roles"] },
  { label: "Content", paths: ["/games", "/tournaments", "/settings/offers"] },
  { label: "Business", paths: ["/reports", "/expenses"] },
  {
    label: "System",
    paths: ["/devices", "/approvals", "/security-policies", "/security-events", "/audit-logs", "/settings", "/notifications", "/audit", "/help"],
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
  { label: "Add member", path: "/members?new=1" },
  { label: "Take order", path: "/food?new=1" },
  { label: "Add expense", path: "/expenses?new=1" },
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
                <button className="secondary" onClick={() => setExtend(s.id)}>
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
  const navigate = useNavigate();
  const { user, signOut } = useAuth();
  const canStart = mayStartSession(user?.role);
  const canReadDevices = !!user && deviceReadRoles.includes(user.role);
  const pending = usePendingDevices({ enabled: canReadDevices, announce: true });
  const [starting, setStarting] = useState(false);
  const { branch, selectBranch } = useBranch();
  const closeCheckout = useSessionCheckout((s) => s.close);
  const query = useCafe();
  const data = query.data;
  const loadError = query.isError ? readApiError(query.error) : undefined;
  const permitted = (module: Module) =>
    !module.allowed || (!!user && module.allowed.includes(user.role));
  const groups = navigation.map(({ label, paths }) => ({
    label,
    links: paths.flatMap((path) =>
      [
        ...modules.filter(module => module.path === path && permitted(module)),
        ...(path === sessionManagerPath ? [sessionManagerLink] : []),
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
  groups.push({ label: "Developer", links: [designModule] });
  const searchItems = data
    ? [
        ...data.members.map((m) => ({
          label: m.name + " · " + m.id,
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
  return (
    <AppShell
      key={branch}
      groups={groups}
      branchPicker={
        <select
          aria-label="Branch"
          className="branch-picker"
          value={branch}
          onChange={(event) => {
            closeCheckout();
            setStarting(false);
            const params = new URLSearchParams(search);
            if (params.has("new")) {
              params.delete("new");
              navigate(
                { pathname, search: params.toString() },
                { replace: true },
              );
            }
            selectBranch(event.target.value as Branch);
          }}
        >
          {Object.entries(branches).map(([id, name]) => (
            <option key={id} value={id}>
              {name}
            </option>
          ))}
        </select>
      }
      unread={data?.notices.filter((notice) => !notice.read).length ?? 0}
      shiftLabel="Shift status unavailable"
      onQuickStart={data && canStart ? () => setStarting(true) : undefined}
      quickActions={quickActions}
      searchItems={searchItems}
      user={user ?? undefined}
      onLogout={() => {
        closeCheckout();
        localStorage.removeItem("gcms_token");
        localStorage.removeItem("gcms_user");
        void stopSignalR();
        signOut();
      }}
    >
      <div className="muted" role="status">Admin browser SignalR feed: {connection} · <a href="/operations.html">Backend operations</a></div>
      {data && !query.isError && connection !== "Connected" && (
        <p role="status">Live updates are unavailable. Dashboard data still refreshes through the API.</p>
      )}
      {data && query.isError && <div className="row">
        <p role="status">Dashboard data is stale. Showing the last successful update.</p>
        <button className="secondary" disabled={query.isFetching} onClick={() => void query.refetch()}>Retry</button>
      </div>}
      {data && canStart && starting && (
        <StartForm data={data} close={() => setStarting(false)} />
      )}
      {data && <Expiration data={data} showWarning={pathname !== "/"} />}
      {data && <SessionCheckout data={data} />}
      <Routes>
        <Route path={sessionManagerPath} element={<SessionsPage />} />
        <Route path="/commands" element={<Navigate to={{ pathname: remoteCommandsPath, search, hash }} replace />} />
        {deviceModules.map(({ path, Screen }) => (
          <Route key={path} path={path} element={canReadDevices
            ? <Screen />
            : <EmptyState title="Access restricted" detail="This page is unavailable for your role." />}
          />
        ))}
        {(
          <Route path="/design-system" element={<DesignSystem />} />
        )}
        {data ? (
          <>
            {modules.map(({ Screen, ...module }) => (
              <Route
                key={module.path}
                path={module.path}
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
            <Route path="/floor/:stationId" element={<Floor data={data} />} />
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
                  : loadError && `Dashboard data is unavailable. ${loadError.message}. Try again.`}
                retry={() => void query.refetch()}
              />
            }
          />
        )}
      </Routes>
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
  const role = account ? toRole(account.roles) : null;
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
    <Routes>
      <Route path="/display" element={<Display />} />
      <Route path="*" element={<StaffApp />} />
    </Routes>
  );
}
