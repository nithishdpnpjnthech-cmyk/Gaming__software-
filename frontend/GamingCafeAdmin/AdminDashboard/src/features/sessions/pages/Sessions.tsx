import { apiClient } from "../../../../../src/services/api";
import { verifySessionAction } from "../../../../../src/services/session-actions";
import { useSessionAction } from "../../../services/live";
import { useSearchParams } from "react-router-dom";
import { useState } from "react";
import { useAuth } from "../../../../../shared-ui/src/store";
import { SessionHistory } from "../../../../../src/pages/SessionHistory";
import {
  DataTable,
  FormField,
  PageHeading,
  SessionTimer,
  StatusBadge,
  Tabs,
  money,
  useClock,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { StartForm } from "../components/StartForm";
import { hasLiveSessionTime, mayManageSessions, mayStartSession } from "../../../services/sessions";
import { useSessionCheckout } from "../components/EndSession";
import type { Cafe, Session } from "../../../types";
export function ExtendForm({
  session,
  close,
}: {
  session: Session;
  close: () => void;
}) {
  const { run, busy } = useSessionAction();
  const now = useClock();
  return (
    <RecordForm
      title="Extend session"
      close={close}
      busy={busy}
      disabled={!hasLiveSessionTime(session, now)}
      submit={(v) => {
        if (!mayManageSessions() || !hasLiveSessionTime(session)) return;
        void run(async () => {
          await verifySessionAction(session.id, "extend");
          return apiClient.post("/sessions/" + session.id + "/extend", { additionalMinutes: Number(v.minutes) });
        }, close);
      }}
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
      <p>Extending issues an unpaid invoice. Record payment separately in Billing.</p>
    </RecordForm>
  );
}
export function Sessions({ data }: { data: Cafe }) {
  const [search] = useSearchParams();
  const canStart = useAuth(state => mayStartSession(state.user?.role));
  const [starting, setStarting] = useState(search.has("new"));
  const [extending, setExtending] = useState<Session | null>(null);
  const [chosen, setChosen] = useState<string[]>([]);
  const open = useSessionCheckout((s) => s.open);
  const { run, busy } = useSessionAction();
  const now = useClock();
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
        actions={canStart && (
          <button className="primary" onClick={() => setStarting(true)}>
            Start session
          </button>
        )}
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
                        disabled={busy || !canManage || !hasLiveSessionTime(s, now)}
                        onClick={() => setExtending(s)}
                      >
                        Extend
                      </button>
                      <button
                        className="secondary"
                        disabled={busy || !canManage || !hasLiveSessionTime(s, now)}
                        onClick={() => {
                          if (!mayManageSessions() || !hasLiveSessionTime(s)) return;
                          const action = s.state === "Paused" ? "resume" : "pause";
                          void run(async () => {
                            await verifySessionAction(s.id, action);
                            return apiClient.post("/sessions/" + s.id + "/" + action);
                          });
                        }}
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
            content: <SessionHistory />,
          },
        ]}
      />
      {canStart && starting && <StartForm data={data} close={() => setStarting(false)} />}
      {extending && (
        <ExtendForm session={extending} close={() => setExtending(null)} />
      )}
    </>
  );
}
