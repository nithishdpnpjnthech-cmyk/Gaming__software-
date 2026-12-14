import { Component, useEffect, useState, type ReactNode, type FormEvent } from "react";
import * as Dialog from "@radix-ui/react-dialog";
import * as RadixTabs from "@radix-ui/react-tabs";
import { MotionConfig, animate, motion, useReducedMotion } from "framer-motion";
import {
  Menu,
  Search,
  X,
  ArrowUpDown,
  Monitor,
  Bell,
  Plus,
  UserRound,
} from "lucide-react";
import { NavLink, useLocation, useNavigate } from "react-router-dom";
import { BrandLogo } from "./BrandLogo";
import { useToasts } from "./store";
import type { Station } from "./types";

export type Column<T> = {
  label: string;
  value: (row: T) => string | number;
  render?: (row: T) => ReactNode;
};
export type LinkItem = { label: string; path: string; icon?: ReactNode };
export const money = (amount: number) =>
  new Intl.NumberFormat("en-IN", {
    style: "currency",
    currency: "INR",
    maximumFractionDigits: 2,
  }).format(amount);
export const localDate = (date = new Date()) =>
  [
    date.getFullYear(),
    String(date.getMonth() + 1).padStart(2, "0"),
    String(date.getDate()).padStart(2, "0"),
  ].join("-");

export function Providers({ children }: { children: ReactNode }) {
  const { messages, dismiss } = useToasts();
  return (
    <MotionConfig reducedMotion="user">
      {children}
      <div className="toasts" role="status">
        {messages.map((m) => (
          <div key={m.id} className="panel toast">
            {m.text}
            <button
              className="icon"
              aria-label="Dismiss notification"
              onClick={() => dismiss(m.id)}
            >
              <X size={16} />
            </button>
          </div>
        ))}
      </div>
    </MotionConfig>
  );
}
export function Modal({
  title,
  open,
  onOpen,
  children,
  side = false,
  className,
}: {
  title: string;
  open: boolean;
  onOpen: (open: boolean) => void;
  children: ReactNode;
  side?: boolean;
  className?: string;
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpen}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content
          className={["dialog", side ? "drawer" : "", className]
            .filter(Boolean)
            .join(" ")}
          aria-describedby={undefined}
          onCloseAutoFocus={(event) => {
            if (document.activeElement === document.body) {
              const main = document.getElementById("main");
              main?.focus();
            }
            event.preventDefault();
          }}
        >
          <div className="row spread">
            <Dialog.Title>{title}</Dialog.Title>
            <Dialog.Close className="icon" aria-label="Close">
              <X size={19} />
            </Dialog.Close>
          </div>
          {children}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}
export function Drawer(props: Omit<Parameters<typeof Modal>[0], "side">) {
  return <Modal {...props} side />;
}
export function CommandPalette({
  items,
  open,
  onOpen,
}: {
  items: LinkItem[];
  open: boolean;
  onOpen: (open: boolean) => void;
}) {
  const [query, setQuery] = useState("");
  const navigate = useNavigate();
  const matches = items.filter((item) =>
    item.label.toLowerCase().includes(query.toLowerCase()),
  );
  useEffect(() => {
    const handle = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        onOpen(true);
      }
    };
    window.addEventListener("keydown", handle);
    return () => window.removeEventListener("keydown", handle);
  }, [onOpen]);
  return (
    <Modal title="Global search" open={open} onOpen={onOpen}>
      <input
        aria-label="Search pages and records"
        value={query}
        onChange={(e) => setQuery(e.target.value)}
        placeholder="Search pages and records…"
      />
      <div className="stack results">
        {matches.length ? (
          matches.map((item) => (
            <button
              className="secondary"
              key={item.path + item.label}
              onClick={() => {
                navigate(item.path);
                onOpen(false);
                setQuery("");
              }}
            >
              {item.icon}
              {item.label}
            </button>
          ))
        ) : (
          <EmptyState title="No matches" />
        )}
      </div>
    </Modal>
  );
}
function ShellClock() {
  const now = useClock();
  return (
    <time className="shell-clock">
      {new Date(now).toLocaleTimeString("en-IN", {
        hour: "2-digit",
        minute: "2-digit",
      })}
    </time>
  );
}

export function AppShell({
  groups,
  branchPicker,
  searchItems = [],
  quickActions = [],
  children,
  user,
  unread = 0,
  shiftLabel,
  onQuickStart,
  onLogout,
}: {
  groups: { label: string; links: LinkItem[] }[];
  branchPicker?: ReactNode;
  searchItems?: LinkItem[];
  quickActions?: LinkItem[];
  children: ReactNode;
  user?: { name: string; role: string };
  unread?: number;
  shiftLabel?: string;
  onQuickStart?: () => void;
  onLogout?: () => void;
}) {
  const location = useLocation();
  const [collapsed, setCollapsed] = useState(false);
  const [navigationOpen, setNavigationOpen] = useState(false);
  const [search, setSearch] = useState(false);
  const [quick, setQuick] = useState(false);
  const [profile, setProfile] = useState(false);
  const [sidebarProfile, setSidebarProfile] = useState(false);
  const links = groups.flatMap((group) => group.links);
  const current =
    links.find((link) => link.path === location.pathname) ??
    links.find(({ path }) =>
      path === "/"
        ? location.pathname === "/"
        : location.pathname === path ||
          location.pathname.startsWith(path + "/"),
    );
  const avatar = user?.name
    .trim()
    .split(/\s+/)
    .slice(0, 2)
    .map((word) => word[0])
    .join("")
    .toUpperCase();

  return (
    <div
      className={collapsed ? "shell collapsed" : "shell"}
      onKeyDown={(event) => {
        if (event.key === "Escape") {
          setNavigationOpen(false);
          setProfile(false);
          setSidebarProfile(false);
          setQuick(false);
        }
      }}
    >
      <a className="skip" href="#main">
        Skip to content
      </a>
      {navigationOpen && (
        <button
          className="nav-backdrop"
          aria-label="Close navigation"
          onClick={() => setNavigationOpen(false)}
        />
      )}
      <aside className="sidebar" data-open={navigationOpen}>
        <BrandLogo size="sidebar" showText={!collapsed || navigationOpen} />
        <nav aria-label="Main navigation">
          {groups
            .filter((group) => group.links.length)
            .map((group) => (
              <div className="nav-group" key={group.label}>
                <p>{group.label}</p>
                {group.links.map((link) => (
                  <NavLink
                    key={link.path}
                    to={link.path}
                    end={!["/floor", "/members"].includes(link.path)}
                    title={link.label}
                    aria-label={link.label}
                    onClick={() => setNavigationOpen(false)}
                  >
                    {link.icon}
                    <span>{link.label}</span>
                  </NavLink>
                ))}
              </div>
            ))}
        </nav>
        {user && (
          <div className="sidebar-footer staff-card">
            {sidebarProfile && (
              <div className="panel staff-menu">
                <button className="secondary" onClick={onLogout}>
                  Sign out
                </button>
              </div>
            )}
            <button
              className="secondary staff-trigger"
              aria-label={user.name + ", " + user.role}
              aria-expanded={sidebarProfile}
              title={user.name + " · " + user.role}
              onClick={() => setSidebarProfile(!sidebarProfile)}
            >
              <span className="staff-avatar" aria-hidden="true">
                {avatar}
              </span>
              <span className="staff-details">
                <strong>{user.name}</strong>
                <small>{user.role}</small>
              </span>
            </button>
          </div>
        )}
      </aside>
      <div className="shell-main">
        <header className="topbar">
          <button
            className="icon desktop-nav-toggle"
            aria-label={collapsed ? "Expand navigation" : "Collapse navigation"}
            aria-expanded={!collapsed}
            onClick={() => setCollapsed(!collapsed)}
          >
            <Menu size={20} />
          </button>
          <button
            className="icon mobile-nav-toggle"
            aria-label={navigationOpen ? "Close navigation" : "Open navigation"}
            aria-expanded={navigationOpen}
            onClick={() => setNavigationOpen(!navigationOpen)}
          >
            <Menu size={20} />
          </button>
          <nav className="shell-breadcrumb" aria-label="Breadcrumb">
            {current?.path === "/" ? (
              <span aria-current="page">Overview</span>
            ) : (
              <>
                <NavLink to="/">Overview</NavLink>
                <span aria-hidden="true"> / </span>
                <span aria-current="page">{current?.label}</span>
              </>
            )}
          </nav>
          <div className="row top-actions">
            {branchPicker}
            <button
              className="search-trigger"
              aria-label="Search, Control K"
              onClick={() => setSearch(true)}
            >
              <Search size={17} />
              <span>Search</span>
              <kbd>Ctrl K</kbd>
            </button>
            {onQuickStart && (
              <button
                className="primary quick-start"
                aria-label="Quick start session"
                onClick={onQuickStart}
              >
                <Plus size={17} />
                <span>Quick start session</span>
              </button>
            )}
            <ShellClock />
            {shiftLabel && (
              <span className="shift-indicator">{shiftLabel}</span>
            )}
            <NavLink
              className="icon notification-link"
              aria-label={
                unread ? unread + " unread notifications" : "Notifications"
              }
              to="/notifications"
            >
              <Bell size={19} />
              {unread > 0 && <span aria-hidden="true">{unread}</span>}
            </NavLink>
            {user && (
              <div className="profile-control">
                <button
                  className="icon"
                  aria-label="Profile menu"
                  aria-expanded={profile}
                  onClick={() => setProfile(!profile)}
                >
                  <UserRound size={18} />
                </button>
                {profile && (
                  <div className="panel staff-menu stack">
                    <strong>{user.name}</strong>
                    <small>{user.role}</small>
                    <button className="secondary" onClick={onLogout}>
                      Sign out
                    </button>
                  </div>
                )}
              </div>
            )}
          </div>
        </header>
        <motion.main
          // Re-create the page only when the section changes (/floor → /users),
          // not for a sub-path like /floor/<station>, which would drop keyboard focus.
          key={"/" + (location.pathname.split("/")[1] ?? "")}
          id="main"
          tabIndex={-1}
          initial={{ opacity: 0 }}
          animate={{ opacity: 1 }}
          transition={{ duration: 0.18 }}
        >
          {children}
        </motion.main>
      </div>
      <div
        className="floating-actions"
        onKeyDown={(event) => {
          if (event.key === "Escape") setQuick(false);
        }}
      >
        {quick && (
          <div className="panel stack">
            {onQuickStart && (
              <button
                className="secondary"
                onClick={() => {
                  setQuick(false);
                  onQuickStart();
                }}
              >
                Start session
              </button>
            )}
            {quickActions.map((action) => (
              <NavLink
                className="secondary"
                key={action.path}
                to={action.path}
                onClick={() => setQuick(false)}
              >
                {action.label}
              </NavLink>
            ))}
          </div>
        )}
        <button
          className="primary"
          aria-label="Quick actions"
          aria-expanded={quick}
          onClick={() => setQuick(!quick)}
        >
          <Plus size={24} />
        </button>
      </div>
      <CommandPalette
        items={[...links, ...searchItems]}
        open={search}
        onOpen={setSearch}
      />
    </div>
  );
}
export function PageHeading({
  title,
  description,
  actions,
}: {
  title: ReactNode;
  description?: ReactNode;
  actions?: ReactNode;
}) {
  return (
    <div className="row spread heading">
      <div>
        <h1>{title}</h1>
        {description && <p>{description}</p>}
      </div>
      {actions}
    </div>
  );
}
function CountUp({
  value,
  format = Math.round,
}: {
  value: number;
  format?: (value: number) => ReactNode;
}) {
  const reduced = useReducedMotion();
  const [display, setDisplay] = useState(value);
  useEffect(() => {
    if (reduced) return;
    const animation = animate(0, value, {
      duration: 0.45,
      onUpdate: (current) => setDisplay(Math.round(current)),
    });
    return () => animation.stop();
  }, [value, reduced]);
  return (
    <>
      <span aria-hidden="true">{format(reduced ? value : display)}</span>
      <span className="sr-only">{format(value)}</span>
    </>
  );
}
export function StatCard({
  label,
  value,
  detail,
  icon,
  format,
}: {
  label: string;
  value: ReactNode;
  detail?: ReactNode;
  icon?: ReactNode;
  format?: (value: number) => ReactNode;
}) {
  return (
    <motion.article
      initial={{ opacity: 0, y: 6 }}
      animate={{ opacity: 1, y: 0 }}
      className="panel stat"
    >
      <div className="row spread">
        <span>{label}</span>
        <span className="accent">{icon}</span>
      </div>
      <strong>
        {typeof value === "number" ? (
          <CountUp value={value} format={format} />
        ) : (
          value
        )}
      </strong>
      {detail && <small>{detail}</small>}
    </motion.article>
  );
}
export function ChartCard({
  title,
  actions,
  children,
}: {
  title: string;
  actions?: ReactNode;
  children: ReactNode;
}) {
  return (
    <section className="panel stack">
      <div className="row spread">
        <h2>{title}</h2>
        {actions}
      </div>
      {children}
    </section>
  );
}
export function StatusBadge({ status }: { status: string }) {
  return (
    <span className="badge" data-status={status}>
      <span aria-hidden="true" />
      {status}
    </span>
  );
}
export function StationCard({
  station,
  onClick,
}: {
  station: Station;
  onClick: () => void;
}) {
  return (
    <button
      className="panel station"
      data-status={station.status}
      onClick={onClick}
    >
      <Monitor size={23} />
      <strong>{station.name}</strong>
      <small>
        {station.type}
        {station.locked ? " · Locked" : ""}
      </small>
      <StatusBadge status={station.status} />
    </button>
  );
}
export function useClock() {
  const [now, setNow] = useState(Date.now);
  useEffect(() => {
    const interval = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(interval);
  }, []);
  return now;
}
export function SessionTimer({
  ends,
  paused,
}: {
  ends: number;
  paused?: number;
}) {
  // useClock re-renders every second; read the time now so fresh server data never shows a second extra.
  useClock();
  const total = Math.max(0, Math.ceil((paused ?? ends - Date.now()) / 1000));
  return (
    <time className="timer">
      {[Math.floor(total / 3600), Math.floor(total / 60) % 60, total % 60]
        .map((v) => String(v).padStart(2, "0"))
        .join(":")}
    </time>
  );
}
/**
 * Keeps one page that fails while rendering from blanking the whole console.
 * The message replaces only the page; the menu stays usable. `resetKey` clears the
 * message when the person goes to another page. No error details are shown or logged here.
 */
export class PageErrorBoundary extends Component<
  { children: ReactNode; resetKey?: string },
  { failed: boolean }
> {
  state = { failed: false };
  static getDerivedStateFromError() {
    return { failed: true };
  }
  componentDidUpdate(previous: { resetKey?: string }) {
    if (this.state.failed && previous.resetKey !== this.props.resetKey) {
      this.setState({ failed: false });
    }
  }
  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <div role="alert" className="panel stack">
        <EmptyState
          title="This page could not be displayed"
          detail="Something went wrong while showing this page. Your data is not affected. Try again, or choose another page from the menu."
        />
        <div className="row">
          <button className="secondary" onClick={() => this.setState({ failed: false })}>
            Try again
          </button>
          <button className="secondary" onClick={() => window.location.reload()}>
            Reload
          </button>
        </div>
      </div>
    );
  }
}
export function EmptyState({
  title,
  detail,
}: {
  title: string;
  detail?: string;
}) {
  return (
    <div className="empty">
      <svg
        className="empty-art"
        viewBox="0 0 76 62"
        fill="none"
        aria-hidden="true"
      >
        <ellipse
          cx="38"
          cy="52"
          rx="27"
          ry="7"
          fill="currentColor"
          opacity=".13"
        />
        <path
          d="M15 30l8-16h30l8 16v18a4 4 0 0 1-4 4H19a4 4 0 0 1-4-4V30z"
          fill="currentColor"
          opacity=".2"
        />
        <path
          d="M15 30l8-16h30l8 16v18a4 4 0 0 1-4 4H19a4 4 0 0 1-4-4V30zm0 0h15l4 6h8l4-6h15M38 5v5m22 4l4-4m-49 4l-4-4"
          stroke="currentColor"
          strokeWidth="2.5"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </svg>
      <strong>{title}</strong>
      {detail && <p>{detail}</p>}
    </div>
  );
}
export function QueryState({
  error,
  errorDetail,
  retry,
}: {
  error?: boolean;
  errorDetail?: string;
  retry?: () => void;
}) {
  return error ? (
    <div role="alert" className="panel stack">
      <EmptyState
        title="Could not load the data"
        detail={errorDetail ?? "Give it another try in a moment."}
      />
      <button className="secondary" onClick={retry}>
        Retry
      </button>
    </div>
  ) : (
    <div className="stack" role="status" aria-label="Loading">
      {[0, 1, 2].map((index) => (
        <div key={index} className="skeleton" />
      ))}
    </div>
  );
}
export function FormField({
  label,
  error,
  children,
}: {
  label: string;
  error?: string;
  children: ReactNode;
}) {
  return (
    <label className="field">
      <span>{label}</span>
      {children}
      {error && <small role="alert">{error}</small>}
    </label>
  );
}
export function Tabs({
  items,
}: {
  items: { label: string; content: ReactNode }[];
}) {
  return (
    <RadixTabs.Root defaultValue={items[0]?.label}>
      <RadixTabs.List className="tabs" aria-label="Views">
        {items.map((item) => (
          <RadixTabs.Trigger key={item.label} value={item.label}>
            {item.label}
          </RadixTabs.Trigger>
        ))}
      </RadixTabs.List>
      {items.map((item) => (
        <RadixTabs.Content
          className="tab-content"
          key={item.label}
          value={item.label}
        >
          {item.content}
        </RadixTabs.Content>
      ))}
    </RadixTabs.Root>
  );
}
export function DataTable<T extends { id: string }>({
  rows,
  columns,
  actions,
}: {
  rows: T[];
  columns: Column<T>[];
  actions?: (row: T) => ReactNode;
}) {
  const [filter, setFilter] = useState("");
  const [sort, setSort] = useState<{ index: number; desc: boolean } | null>(
    null,
  );
  const [page, setPage] = useState(0);
  const size = 10;
  const matches = rows.filter((row) =>
    columns.some((column) =>
      String(column.value(row)).toLowerCase().includes(filter.toLowerCase()),
    ),
  );
  if (sort) {
    const column = columns[sort.index];
    matches.sort((a, b) => {
      const first = column.value(a),
        second = column.value(b);
      return (
        (typeof first === "number" && typeof second === "number"
          ? first - second
          : String(first).localeCompare(String(second), undefined, {
              numeric: true,
            })) * (sort.desc ? -1 : 1)
      );
    });
  }
  const current = Math.min(
    page,
    Math.max(0, Math.ceil(matches.length / size) - 1),
  );
  return (
    <div className="panel stack data-table">
      <div className="row spread">
        <input
          aria-label="Filter table"
          placeholder="Filter records…"
          value={filter}
          onChange={(e) => {
            setFilter(e.target.value);
            setPage(0);
          }}
        />
        <small>{matches.length} records</small>
      </div>
      {matches.length ? (
        <div className="table-scroll">
          <table role="table">
            <thead role="rowgroup">
              <tr role="row">
                {columns.map((column, index) => (
                  <th
                    role="columnheader"
                    scope="col"
                    key={column.label}
                    aria-sort={
                      sort?.index === index
                        ? sort.desc
                          ? "descending"
                          : "ascending"
                        : "none"
                    }
                  >
                    <button
                      onClick={() =>
                        setSort({
                          index,
                          desc: sort?.index === index ? !sort.desc : false,
                        })
                      }
                    >
                      {column.label} <ArrowUpDown size={13} />
                    </button>
                  </th>
                ))}
                {actions && (
                  <th role="columnheader" scope="col">
                    Actions
                  </th>
                )}
              </tr>
            </thead>
            <tbody role="rowgroup">
              {matches
                .slice(current * size, (current + 1) * size)
                .map((row) => (
                  <tr key={row.id} role="row">
                    {columns.map((column) => (
                      <td key={column.label} role="cell">
                        <span className="mobile-cell-label" aria-hidden="true">
                          {column.label}
                        </span>
                        {column.render ? column.render(row) : column.value(row)}
                      </td>
                    ))}
                    {actions && (
                      <td role="cell">
                        <span className="mobile-cell-label" aria-hidden="true">
                          Actions
                        </span>
                        {actions(row)}
                      </td>
                    )}
                  </tr>
                ))}
            </tbody>
          </table>
        </div>
      ) : (
        <EmptyState title="No records found" detail="Try a different filter." />
      )}
      <div className="row spread">
        <button
          className="secondary"
          disabled={current === 0}
          onClick={() => setPage(current - 1)}
        >
          Previous
        </button>
        <small>
          Page {current + 1} of {Math.max(1, Math.ceil(matches.length / size))}
        </small>
        <button
          className="secondary"
          disabled={(current + 1) * size >= matches.length}
          onClick={() => setPage(current + 1)}
        >
          Next
        </button>
      </div>
    </div>
  );
}
export function formValues(event: FormEvent<HTMLFormElement>) {
  event.preventDefault();
  return Object.fromEntries(new FormData(event.currentTarget));
}
