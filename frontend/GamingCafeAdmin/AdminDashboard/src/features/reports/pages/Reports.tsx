import { branches, useBranch } from "../../../services/branches";
import { BrandLogo } from "../../../../../shared-ui/src/BrandLogo";
import { usage } from "../../../services/session-billing";
import { useState } from "react";
import {
  DataTable,
  FormField,
  PageHeading,
  StatCard,
  localDate,
  money,
} from "../../../../../shared-ui/src/ui";
import { csv } from "../../../utils/exports";
import type { Cafe } from "../../../types";
const kinds = ["Revenue", "Utilization", "Staff", "Inventory"];
export function Reports({ data }: { data: Cafe }) {
  const [from, setFrom] = useState(() => {
    const day = new Date();
    day.setDate(day.getDate() - 7);
    return localDate(day);
  });
  const [to, setTo] = useState(localDate);
  const branchName = useBranch((state) => branches[state.branch]);
  const [type, setType] = useState(kinds[0]);
  const inRange = (time: number) => {
    const day = localDate(new Date(time));
    return day >= from && day <= to;
  };
  const sessions = data.sessions.filter(
    (s) => s.state === "Ended" && inRange(s.ends),
  );
  const invoices = data.invoices.filter((i) => inRange(i.time));
  const rows: {
    id: string;
    name: string;
    detail: string;
    value: string | number;
  }[] =
    type === "Revenue"
      ? [
          ...sessions
            .filter(
              (s) =>
                !data.invoices.some((i) =>
                  i.lines.some((l) => l.label === s.id),
                ),
            )
            .map((s) => ({
              id: s.id,
              name: s.id,
              detail: localDate(new Date(s.ends)),
              value: s.amount,
            })),
          ...invoices.map((i) => ({
            id: i.id,
            name: i.id,
            detail: localDate(new Date(i.time)),
            value: i.total,
          })),
        ]
      : type === "Utilization"
        ? data.stations.map((s) => {
            const visits = sessions.filter((v) => v.station === s.id);
            return {
              id: s.id,
              name: s.name,
              detail: visits.length + " sessions",
              value: Math.round(
                visits.reduce((n, v) => n + usage(v), 0) / 60000,
              ),
            };
          })
        : type === "Staff"
          ? data.staff.map((s) => ({
              id: s.id,
              name: s.name,
              detail: s.role + " · " + s.shift,
              value: s.present ? "Checked in" : "Checked out",
            }))
          : data.menu.map((m) => ({
              id: m.id,
              name: m.name,
              detail: m.category,
              value: m.stock,
            }));
  const labels =
    type === "Revenue"
      ? ["Transaction", "Date", "Amount (₹)"]
      : type === "Utilization"
        ? ["Station", "Visits", "Minutes"]
        : type === "Staff"
          ? ["Staff", "Shift", "Attendance"]
          : ["Item", "Category", "Stock"];
  return (
    <div className="stack">
      <PageHeading
        title="Reports"
        description={branchName + " branch reports"}
      />
      <div className="panel row">
        <FormField label="Report">
          <select value={type} onChange={(e) => setType(e.target.value)}>
            {kinds.map((k) => (
              <option key={k}>{k}</option>
            ))}
          </select>
        </FormField>
        <FormField
          label="From"
          error={
            from > to
              ? "Start date must be on or before the end date."
              : undefined
          }
        >
          <input
            type="date"
            max={to}
            value={from}
            disabled={type === "Staff" || type === "Inventory"}
            onChange={(e) => setFrom(e.target.value)}
          />
        </FormField>
        <FormField label="To">
          <input
            type="date"
            min={from}
            value={to}
            disabled={type === "Staff" || type === "Inventory"}
            onChange={(e) => setTo(e.target.value)}
          />
        </FormField>
        <button
          className="secondary"
          disabled={!rows.length || from > to}
          onClick={() =>
            csv(type.toLowerCase(), [
              labels,
              ...rows.map((r) => [r.name, r.detail, r.value]),
            ])
          }
        >
          Export CSV
        </button>
        <button
          className="primary"
          disabled={!rows.length || from > to}
          onClick={() => window.print()}
        >
          Export PDF
        </button>
      </div>
      <StatCard
        label={type === "Revenue" ? "Total recorded revenue" : "Records"}
        value={
          type === "Revenue"
            ? money(rows.reduce((n, r) => n + Number(r.value), 0))
            : rows.length
        }
      />
      <div className="report-table">
        <DataTable
          rows={rows}
          columns={[
            { label: labels[0], value: (r) => r.name },
            { label: labels[1], value: (r) => r.detail },
            {
              label: labels[2],
              value: (r) => r.value,
              render: (r) =>
                type === "Revenue" ? money(Number(r.value)) : r.value,
            },
          ]}
        />
      </div>
      <div className="print-area report-print">
        <BrandLogo showText />
        <h2>
          {data.settings.business} · {type} report
        </h2>
        <p>
          {type === "Staff" || type === "Inventory"
            ? "Current snapshot"
            : from + " to " + to}
        </p>
        <table>
          <thead>
            <tr>
              {labels.map((l) => (
                <th key={l}>{l}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.id}>
                <td>{r.name}</td>
                <td>{r.detail}</td>
                <td>{r.value}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
