import { useState } from "react";
import { Link } from "react-router-dom";
import { useAuth } from "../../../../../shared-ui/src/store";
import { Activity, IndianRupee, Monitor, Receipt, Users } from "lucide-react";
import {
  Area,
  AreaChart,
  CartesianGrid,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from "recharts";
import {
  ChartCard,
  EmptyState,
  PageHeading,
  StatCard,
  localDate,
  money,
} from "../../../../../shared-ui/src/ui";
import type { Cafe } from "../../../types";
import {
  BookingsToday,
  NeedsAttention,
  SessionsEnding,
} from "./OverviewWidgets";
import "./overview.css";

const periods = ["Day", "Week", "Month"] as const;
type Period = (typeof periods)[number];
const dateLabel = (date: Date) =>
  date.toLocaleDateString("en-IN", { day: "numeric", month: "short" });

function Sparkline({ values, label }: { values: number[]; label: string }) {
  const min = Math.min(...values);
  const range = Math.max(...values) - min || 1;
  return (
    <svg
      className="kpi-trend"
      viewBox="0 0 120 22"
      role="img"
      aria-label={label}
      preserveAspectRatio="none"
    >
      <polyline
        points={values
          .map((value, index) =>
            [
              2 + (index * 116) / (values.length - 1),
              19 - ((value - min) * 16) / range,
            ].join(","),
          )
          .join(" ")}
        fill="none"
        stroke="currentColor"
        strokeWidth="1.5"
        vectorEffect="non-scaling-stroke"
      />
    </svg>
  );
}

export function Overview({ data }: { data: Cafe }) {
  const [period, setPeriod] = useState<Period>("Week");
  const now = new Date();
  const name = useAuth((state) => state.user?.name.split(" ")[0]) ?? "team";
  const greeting =
    now.getHours() < 12
      ? "Good morning"
      : now.getHours() < 18
        ? "Good afternoon"
        : "Good evening";
  const today = localDate(now);
  const completed = data.sessions.filter(
    (session) => session.state === "Ended",
  );
  const invoices = new Set(data.invoices.map((invoice) => invoice.id));
  const receipts = data.sessionPayments ?? [
    ...data.invoices.map((invoice) => ({
      time: invoice.time,
      amount: invoice.total,
    })),
    ...completed
      .filter((session) => !invoices.has(session.invoiceId ?? ""))
      .map((session) => ({ time: session.ends, amount: session.amount })),
  ];
  const daily = Array.from({ length: 30 }, (_, index) => {
    const date = new Date(now);
    date.setDate(now.getDate() - 29 + index);
    const dateKey = localDate(date);
    const closing = new Date(date);
    if (dateKey !== today) closing.setHours(23, 59, 59, 999);
    const onDate = receipts.filter(
      (receipt) => localDate(new Date(receipt.time)) === dateKey,
    );
    const active = data.sessions.filter(
      (session) =>
        session.started <= closing.getTime() &&
        (session.state !== "Ended" || session.ends > closing.getTime()),
    ).length;
    return {
      label: dateLabel(date),
      amount: onDate.reduce((sum, receipt) => sum + receipt.amount, 0),
      count: onDate.filter(receipt => receipt.amount > 0).length,
      active,
      joins: data.members.filter(
        (member) => localDate(new Date(member.joined)) === dateKey,
      ).length,
    };
  });
  const todayStats = daily[daily.length - 1];
  const active = data.liveSummary?.activeSessions ?? data.sessions.filter(
    (session) => session.state !== "Ended",
  ).length;
  const free = data.stations.filter(
    (station) => station.status === "Available",
  ).length;
  const utilisation = data.stations.length
    ? Math.round(
        (data.stations.filter((station) => station.status === "In Use").length *
          100) /
          data.stations.length,
      )
    : 0;
  const week = daily.slice(-7);
  const points =
    period === "Day"
      ? Array.from({ length: 12 }, (_, index) => ({
          label: index * 2 + ":00",
          amount: receipts
            .filter((receipt) => {
              const date = new Date(receipt.time);
              return (
                localDate(date) === today &&
                Math.floor(date.getHours() / 2) === index
              );
            })
            .reduce((sum, receipt) => sum + receipt.amount, 0),
        }))
      : period === "Week"
        ? week
        : daily;
  const peak = Array.from({ length: 7 }, (_, day) =>
    Array.from(
      { length: 8 },
      (_, slot) =>
        completed.filter((session) => {
          const date = new Date(session.started);
          return (
            date.getDay() === day && Math.floor(date.getHours() / 3) === slot
          );
        }).length,
    ),
  );
  const history = (key: "amount" | "active" | "count" | "joins") =>
    week.map((day) => day[key]);
  return (
    <section className="stack overview">
      <div className="overview-banner stack">
        <PageHeading
          title={greeting + ", " + name + "!"}
          description={now.toLocaleDateString("en-IN", {
            weekday: "long",
            day: "numeric",
            month: "long",
            year: "numeric",
          })}
        />
        <div className="overview-hero-metrics">
          <Link className="overview-card-link" to="/billing" title="Open details">
            <StatCard
              label={data.liveSummary ? "Net session payments today" : "Demo revenue today"}
              value={todayStats.amount}
              format={money}
              icon={<IndianRupee size={18} />}
              detail={
                <Sparkline
                  label="Recorded revenue over the last seven days"
                  values={history("amount")}
                />
              }
            />
          </Link>
          <Link className="overview-card-link" to="/sessions" title="Open details">
            <StatCard
              label="Active sessions"
              value={active}
              icon={<Activity size={18} />}
              detail={
                <Sparkline
                  label="Open sessions over the last seven days"
                  values={history("active")}
                />
              }
            />
          </Link>
          <Link className="overview-card-link" to="/floor" title="Open details">
            <StatCard
              label="Free stations"
              value={free}
              icon={<Monitor size={18} />}
              detail={data.liveSummary
                ? `${data.liveSummary.totalDevices} registered · ${data.liveSummary.onlineDevices} online · ${data.liveSummary.offlineDevices} offline · ${data.liveSummary.pendingApprovals} pending`
                : data.stations.length + " demo stations total"}
            />
          </Link>
        </div>
      </div>
      <div className="overview-primary">
        <ChartCard
          title={data.liveSummary ? "Net session payments" : "Demo revenue"}
          actions={
            <div className="tabs" role="group" aria-label="Revenue period">
              {periods.map((option) => (
                <button
                  key={option}
                  type="button"
                  aria-pressed={period === option}
                  data-state={period === option ? "active" : "inactive"}
                  onClick={() => setPeriod(option)}
                >
                  {option}
                </button>
              ))}
            </div>
          }
        >
          <div className="chart" aria-label="Revenue chart">
            <ResponsiveContainer width="100%" height="100%" minWidth={0}>
              <AreaChart data={points}>
                <defs>
                  <linearGradient id="revenue" x1="0" x2="0" y1="0" y2="1">
                    <stop
                      offset="0%"
                      stopColor="var(--primary)"
                      stopOpacity={0.4}
                    />
                    <stop
                      offset="100%"
                      stopColor="var(--primary)"
                      stopOpacity={0.02}
                    />
                  </linearGradient>
                </defs>
                <CartesianGrid
                  vertical={false}
                  stroke="var(--border)"
                  strokeDasharray="3 4"
                />
                <XAxis dataKey="label" tick={{ fontSize: 11 }} />
                <YAxis tick={{ fontSize: 11 }} />
                <Tooltip
                  contentStyle={{
                    background: "var(--surface)",
                    borderColor: "var(--border)",
                  }}
                  formatter={(value: number) => [money(value), "Revenue"]}
                />
                <Area
                  dataKey="amount"
                  type="monotone"
                  stroke="var(--primary)"
                  strokeWidth={2}
                  fill="url(#revenue)"
                  isAnimationActive={false}
                />
              </AreaChart>
            </ResponsiveContainer>
          </div>
        </ChartCard>
        <ChartCard title="Station utilisation">
          <div
            className="utilisation-ring"
            style={{
              background:
                "conic-gradient(var(--primary) " +
                utilisation +
                "%, var(--raised) 0)",
            }}
          >
            <strong>{utilisation}%</strong>
          </div>
          <p>
            {
              data.stations.filter((station) => station.status === "In Use")
                .length
            }{" "}
            of {data.stations.length} stations in use
          </p>
        </ChartCard>
      </div>
      <div className="dashboard-grid">
        <SessionsEnding data={data} />
        <NeedsAttention data={data} now={now} />
      </div>
      <div className="dashboard-grid">
        <ChartCard title="Peak hours">
          <div className="table-scroll">
            <table className="heatmap">
              <thead>
                <tr>
                  <th scope="col">Day</th>
                  {Array.from({ length: 8 }, (_, index) => (
                    <th scope="col" key={index}>
                      {index * 3}:00
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {peak.map((row, index) => (
                  <tr key={index}>
                    <th scope="row">
                      {["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"][index]}
                    </th>
                    {row.map((value, slot) => (
                      <td key={slot}>
                        <span
                          style={{
                            background:
                              "color-mix(in srgb, var(--chart-secondary) " +
                              Math.min(35, value * 8) +
                              "%, var(--raised))",
                          }}
                        >
                          {value}
                        </span>
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </ChartCard>
        <ChartCard title="Top games">
          <ol className="activity">
            {data.games.slice(0, 5).map((game) => (
              <li key={game.id}>
                <span>
                  <strong>{game.name}</strong>
                  <br />
                  <small>{game.category}</small>
                </span>
              </li>
            ))}
          </ol>
          {!data.games.length && <EmptyState title={data.liveSummary ? "Games library unavailable" : "No games in the library"} detail={data.liveSummary ? "The server does not provide game library data." : undefined} />}
        </ChartCard>
      </div>
      <div className="dashboard-grid">
        {data.liveSummary ? (
          <ChartCard title="Bookings">
            <EmptyState title="Live booking data unavailable" />
          </ChartCard>
        ) : <BookingsToday data={data} now={now} />}
        <ChartCard title="Recent activity">
          <ul className="activity">
            {(data.liveSummary ? [] : data.activity).slice(0, 6).map((message, index) => (
              <li key={index}>
                <Activity size={15} />
                <span>{message}</span>
                {data.activityTimes?.[index] != null && (
                  <time className="activity-time">
                    {new Date(data.activityTimes[index]).toLocaleTimeString(
                      "en-IN",
                      { hour: "2-digit", minute: "2-digit" },
                    )}
                  </time>
                )}
              </li>
            ))}
          </ul>
          {(data.liveSummary || !data.activity.length) && (
            <EmptyState
              title="Nothing to show yet"
              detail={data.liveSummary ? "View persisted events in the operations console." : "Changes made by staff appear here."}
            />
          )}
        </ChartCard>
      </div>
      <div className="overview-secondary-metrics">
        <Link className="overview-card-link" to="/customers" title="Open details">
          <StatCard
            label={data.liveSummary ? "New customer profiles today" : "New members today"}
            value={todayStats.joins}
            icon={<Users size={18} />}
            detail={
              <Sparkline
                label="New members over the last seven days"
                values={history("joins")}
              />
            }
          />
        </Link>
        <Link className="overview-card-link" to="/billing" title="Open details">
          <StatCard
            label={data.liveSummary ? "Session payments received today" : "Recorded sales today"}
            value={todayStats.count}
            icon={<Receipt size={18} />}
            detail={
              <Sparkline
                label="Sales over the last seven days"
                values={history("count")}
              />
            }
          />
        </Link>
      </div>
    </section>
  );
}
