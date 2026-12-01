import { useSessionAction } from "../../../services/live";
import { useSearchParams } from "react-router-dom";
import { useState } from "react";
import {
  DataTable,
  FormField,
  PageHeading,
  SessionTimer,
  StatusBadge,
  Tabs,
  money,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { StartForm } from "../components/StartForm";
import { useCafeUpdate } from "../../../services/cafe";
import {
  extendSession,
  pauseSession,
  resumeSession,
  mayManageSessions,
} from "../../../services/sessions";
import { duration, usage } from "../../../services/session-billing";
import { useSessionCheckout } from "../components/EndSession";
import type { Cafe, Session } from "../../../types";
export function ExtendForm({
  session,
  close,
}: {
  session: Session;
  close: () => void;
}) {
  const { act, busy } = useSessionAction();
  return (
    <RecordForm
      title="Extend session"
      close={close}
      busy={busy}
      submit={(v) => void act("/sessions/" + session.id + "/extend", { additionalMinutes: Number(v.minutes), paymentMethod: String(v.payment) }, close)}
    >
      <FormField label="Additional minutes">
        <input
          name="minutes"
          type="number"
          min="1"
          max="480"
          defaultValue="30"
          required
        />
      </FormField>
      <FormField label="Payment received"><select name="payment"><option value="CASH">Cash</option><option value="UPI">UPI</option><option value="CARD">Card</option></select></FormField>
    </RecordForm>
  );
}
export function Sessions({ data }: { data: Cafe }) {
  const [search] = useSearchParams();
  const [starting, setStarting] = useState(search.has("new"));
  const [extending, setExtending] = useState<Session | null>(null);
  const [chosen, setChosen] = useState<string[]>([]);
  const open = useSessionCheckout((s) => s.open);
  const { act, busy } = useSessionAction();
  const active = data.sessions.filter((s) => s.state !== "Ended");
  const selected = active.filter((s) => chosen.includes(s.id));
  const canManage = mayManageSessions();
  const columns = [
    { label: "Session", value: (s: Session) => s.id },
    {
      label: "Station",
      value: (s: Session) =>
        data.stations.find((r) => r.id === s.station)?.name ?? s.station,
    },
    {
      label: "Player",
      value: (s: Session) =>
        data.members.find((m) => m.id === s.member)?.name ?? s.member,
    },
    { label: "Mode", value: (s: Session) => s.mode },
    {
      label: "Started",
      value: (s: Session) => s.started,
      render: (s: Session) => new Date(s.started).toLocaleString("en-IN"),
    },
    {
      label: "Amount",
      value: (s: Session) => s.amount,
      render: (s: Session) => money(s.amount),
    },
    {
      label: "Status",
      value: (s: Session) =>
        s.state === "Ended"
          ? "Completed"
          : s.awaitingCheckout
            ? "Locked"
            : s.state,
      render: (s: Session) => (
        <StatusBadge
          status={
            s.state === "Ended"
              ? "Completed"
              : s.awaitingCheckout
                ? "Locked"
                : s.state
          }
        />
      ),
    },
  ];
  return (
    <>
      <PageHeading
        title="Sessions"
        description="Track play time and review completed visits."
        actions={
          <button className="primary" onClick={() => setStarting(true)}>
            Start session
          </button>
        }
      />
      <Tabs
        items={[
          {
            label: "Active",
            content: (
              <div className="stack">
                <div className="row">
                  <button
                    className="primary"
                    disabled={!selected.length || !canManage}
                    onClick={() => {
                      open(selected.map((s) => s.id));
                    }}
                  >
                    End selected ({selected.length})
                  </button>
                  <button
                    className="secondary"
                    disabled={!selected.length}
                    onClick={() => setChosen([])}
                  >
                    Clear selection
                  </button>
                </div>
                <DataTable
                  rows={active}
                  columns={[
                    ...columns,
                    {
                      label: "Time remaining",
                      value: (s) => s.remaining ?? s.ends,
                      render: (s) => (
                        <SessionTimer
                          ends={s.ends}
                          paused={
                            s.state === "Paused" ? s.remaining : undefined
                          }
                        />
                      ),
                    },
                  ]}
                  actions={(s) => (
                    <div className="row">
                      <label className="row">
                        <input
                          type="checkbox"
                          aria-label={"Select " + s.id}
                          checked={chosen.includes(s.id)}
                          onChange={(e) =>
                            setChosen(
                              e.target.checked
                                ? [...chosen, s.id]
                                : chosen.filter((id) => id !== s.id),
                            )
                          }
                        />
                        Select
                      </label>
                      <button
                        className="secondary"
                        disabled={!canManage}
                        onClick={() => setExtending(s)}
                      >
                        Extend
                      </button>
                      <button
                        className="secondary"
                        disabled={busy || !canManage || s.awaitingCheckout}
                        onClick={() => void act("/sessions/" + s.id + (s.state === "Paused" ? "/resume" : "/pause"))}
                      >
                        {s.state === "Paused" ? "Resume" : "Pause"}
                      </button>
                      <button
                        className="primary"
                        disabled={!canManage}
                        onClick={() => open([s.id])}
                      >
                        End session
                      </button>
                    </div>
                  )}
                />
              </div>
            ),
          },
          {
            label: "History",
            content: (
              <DataTable
                rows={data.sessions.filter((s) => s.state === "Ended")}
                columns={[
                  ...columns,
                  {
                    label: "Duration used",
                    value: (s) => usage(s),
                    render: (s) => duration(usage(s)),
                  },
                  {
                    label: "Completed at",
                    value: (s) => s.ends,
                    render: (s) => new Date(s.ends).toLocaleString("en-IN"),
                  },
                  { label: "Payment", value: (s) => s.payment ?? "?" },
                ]}
                actions={(s) => {
                  const invoice = data.invoices.find(
                    (i) => i.id === s.invoiceId,
                  );
                  return (
                    invoice && (
                      <button
                        className="secondary"
                        onClick={() =>
                          useSessionCheckout.getState().show([invoice])
                        }
                      >
                        Receipt
                      </button>
                    )
                  );
                }}
              />
            ),
          },
        ]}
      />
      {starting && <StartForm data={data} close={() => setStarting(false)} />}{" "}
      {extending && (
        <ExtendForm session={extending} close={() => setExtending(null)} />
      )}
    </>
  );
}
