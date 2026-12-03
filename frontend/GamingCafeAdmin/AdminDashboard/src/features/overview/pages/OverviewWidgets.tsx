import { Link } from "react-router-dom";
import {
  ChartCard,
  EmptyState,
  SessionTimer,
  localDate,
  useClock,
} from "../../../../../shared-ui/src/ui";
import { useState } from "react";
import { ExtendForm } from "../../sessions/pages/Sessions";
import type { Cafe } from "../../../types";
import { useAuth } from "../../../../../shared-ui/src/store";
import type { Role } from "../../../../../shared-ui/src/types";

export function SessionsEnding({ data }: { data: Cafe }) {
  const now = useClock();
  const [selected, setSelected] = useState("");
  const ending = data.sessions
    .filter(
      (session) =>
        session.state === "Active" && session.ends <= now + 15 * 60_000,
    )
    .sort((a, b) => a.ends - b.ends)
    .slice(0, 5);
  const session = data.sessions.find(
    (session) => session.id === selected && session.state === "Active",
  );
  return (
    <ChartCard title="Sessions ending soon">
      {ending.length ? (
        ending.map((row) => (
          <div className="row spread overview-list-row" key={row.id}>
            <strong>
              {data.stations.find((station) => station.id === row.station)
                ?.name ?? row.station}
            </strong>
            {row.ends <= now ? (
              <span>Time expired</span>
            ) : (
              <SessionTimer ends={row.ends} />
            )}
            <button className="secondary" onClick={() => setSelected(row.id)}>
              Extend
            </button>
          </div>
        ))
      ) : (
        <EmptyState
          title="No sessions ending soon"
          detail="Sessions due in the next 15 minutes appear here."
        />
      )}
      {session && (
        <ExtendForm session={session} close={() => setSelected("")} />
      )}
    </ChartCard>
  );
}

export interface AttentionItem {
  label: string;
  path: string;
  total: number;
}
const DAY_MS = 86_400_000;
/**
 * What staff should act on, from live backend data. Items with a zero count are
 * dropped. Security failures come from the dashboard's latest security events,
 * so they're shown only to roles that can open the Security events page.
 */
export function liveAttention(data: Cafe, now: Date, role?: Role): AttentionItem[] {
  const summary = data.liveSummary;
  if (!summary) return [];
  const canSeeSecurity = role === "Owner" || role === "Manager";
  const failures = (summary.recentSecurityEvents ?? []).filter(event =>
    event.outcome !== "SUCCESS" && now.getTime() - Date.parse(event.occurredAt) <= DAY_MS).length;
  return [
    // Shown to everyone: staff can't start sessions until an owner sets the rate in Settings.
    { label: "GST rate not set: sessions can't start", path: "/settings", total: data.taxRateSet === false ? 1 : 0 },
    { label: "Devices awaiting approval", path: "/approvals", total: summary.pendingApprovals },
    { label: "Offline PCs", path: "/floor", total: summary.offlineDevices },
    { label: "Stations in maintenance", path: "/floor", total: data.stations.filter(s => s.status === "Maintenance").length },
    ...(canSeeSecurity ? [{ label: "Security failures (24 h)", path: "/security-events", total: failures }] : []),
  ].filter(item => item.total > 0);
}

export function NeedsAttention({ data, now }: { data: Cafe; now: Date }) {
  const role = useAuth((state) => state.user?.role);
  const demo = [
    {
      label: "Low-stock items",
      path: "/food",
      total: data.menu.filter((item) => item.stock < 5).length,
    },
    {
      label: "Offline PCs",
      path: "/floor",
      total: data.stations.filter(
        (station) => station.type === "PC" && station.status === "Offline",
      ).length,
    },
    {
      label: "Pending orders",
      path: "/food",
      total: data.orders.filter((order) => order.state === "Pending").length,
    },
    {
      label: "Overdue bookings",
      path: "/bookings",
      total: data.bookings.filter(
        (booking) =>
          booking.state === "Confirmed" &&
          new Date(booking.date + "T" + booking.time) < now,
      ).length,
    },
  ].filter((item) => item.total > 0);
  const items = data.liveSummary ? liveAttention(data, now, role) : demo;
  return (
    <ChartCard title="Needs attention">
      {items.length ? (
        items.map((item) => (
          <Link
            className="row spread overview-list-row"
            key={item.label}
            to={item.path}
          >
            <span>{item.label}</span>
            <strong>{item.total}</strong>
          </Link>
        ))
      ) : (
        <EmptyState
          title="All caught up"
          detail={data.liveSummary ? "No pending approvals, offline PCs, maintenance or security failures." : "Stock, stations, orders and bookings are clear."}
        />
      )}
    </ChartCard>
  );
}

export function BookingsToday({ data, now }: { data: Cafe; now: Date }) {
  const today = data.bookings
    .filter(
      (booking) =>
        booking.date === localDate(now) && booking.state !== "Cancelled",
    )
    .sort((a, b) => a.time.localeCompare(b.time));
  return (
    <ChartCard
      title="Today's bookings"
      actions={
        <Link className="secondary" to="/bookings">
          View bookings
        </Link>
      }
    >
      {today.length ? (
        <ol className="booking-timeline">
          {today.map((booking) => (
            <li key={booking.id}>
              <time>{booking.time}</time>
              <span>
                {data.stations.find((station) => station.id === booking.station)
                  ?.name ?? booking.station}
              </span>
              <small>{booking.state}</small>
            </li>
          ))}
        </ol>
      ) : (
        <EmptyState
          title="Nothing booked today"
          detail="New bookings appear here in time order."
        />
      )}
    </ChartCard>
  );
}
