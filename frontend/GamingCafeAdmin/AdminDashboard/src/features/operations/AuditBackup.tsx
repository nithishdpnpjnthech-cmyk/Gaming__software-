import { useState } from "react";
import { useToasts } from "../../../../shared-ui/src/store";
import {
  ChartCard,
  DataTable,
  FormField,
  PageHeading,
} from "../../../../shared-ui/src/ui";
import { useCafeUpdate } from "../../services/cafe";
import { csv } from "../../utils/exports";
import type { Cafe } from "../../types";

export function AuditBackup({ data }: { data: Cafe }) {
  const { busy, saveAsync } = useCafeUpdate();
  const notify = useToasts((state) => state.notify);
  const [filter, setFilter] = useState("");
  const rows = [
    ...(data.audit ?? []),
    ...data.activity
      .slice((data.audit ?? []).length)
      .map((action, index, history) => ({
        action,
        staff: "Unknown",
        time:
          data.activityTimes?.[data.activity.length - history.length + index] ??
          0,
      })),
  ]
    .map((entry, index) => ({ ...entry, id: String(index) }))
    .filter((entry) =>
      (entry.staff + " " + entry.action)
        .toLowerCase()
        .includes(filter.trim().toLowerCase()),
    );
  const timestamp = (time: number) =>
    time ? new Date(time).toLocaleString("en-IN") : "Unknown";
  async function backup() {
    try {
      const snapshot = await saveAsync((draft) => {
        draft.lastBackup = Date.now();
      }, "Backup created");
      const url = URL.createObjectURL(
        new Blob([JSON.stringify(snapshot, null, 2)], {
          type: "application/json",
        }),
      );
      const link = document.createElement("a");
      link.href = url;
      link.download = "gcms-demo-backup.json";
      link.click();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch {
      // The update service reports errors through the shared toast.
    }
  }
  return (
    <div className="stack">
      <PageHeading
        title="Audit & backup"
        description="Review changes recorded in this browser and download a demo data snapshot."
      />
      <ChartCard
        title="Backup"
        actions={
          <button
            className="primary"
            disabled={busy}
            onClick={() => void backup()}
          >
            Backup now
          </button>
        }
      >
        <p>
          {data.lastBackup
            ? "Last backup " + timestamp(data.lastBackup)
            : "No backup created yet."}
        </p>
      </ChartCard>
      <div className="row spread">
        <FormField label="Filter by staff or action">
          <input
            value={filter}
            onChange={(event) => setFilter(event.target.value)}
          />
        </FormField>
        <button
          className="secondary"
          disabled={!rows.length}
          onClick={() => {
            csv("gcms-audit", [
              ["Staff", "Action", "Time"],
              ...rows.map((row) => [
                row.staff,
                row.action,
                timestamp(row.time),
              ]),
            ]);
            notify("Audit exported");
          }}
        >
          Export CSV
        </button>
      </div>
      <DataTable
        rows={rows}
        columns={[
          { label: "Staff", value: (row) => row.staff },
          { label: "Action", value: (row) => row.action },
          {
            label: "Time",
            value: (row) => row.time,
            render: (row) => timestamp(row.time),
          },
        ]}
      />
    </div>
  );
}
