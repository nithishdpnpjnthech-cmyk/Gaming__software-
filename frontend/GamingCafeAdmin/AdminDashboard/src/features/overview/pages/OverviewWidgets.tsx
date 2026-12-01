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

export function NeedsAttention({ data, now }: { data: Cafe; now: Date }) {
  const items = [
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
  ].filter((item) => {
    if (data.liveSummary) return item.path === "/floor" && data.liveSummary.offlineDevices > 0;
    return item.total > 0;
  }).map(item => data.liveSummary ? { ...item, total: data.liveSummary.offlineDevices } : item);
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
          detail={data.liveSummary ? "The backend reports no offline PCs." : "Stock, stations, orders and bookings are clear."}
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
