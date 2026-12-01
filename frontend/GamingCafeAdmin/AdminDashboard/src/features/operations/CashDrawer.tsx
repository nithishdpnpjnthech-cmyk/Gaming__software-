import { useState } from "react";
import { useAuth } from "../../../../shared-ui/src/store";
import {
  ChartCard,
  DataTable,
  FormField,
  PageHeading,
  money,
} from "../../../../shared-ui/src/ui";
import { RecordForm } from "../../components/ui/RecordForm";
import { useCafeUpdate } from "../../services/cafe";
import { amount, expectedCash } from "../../services/operations";
import type { Cafe } from "../../types";

type DrawerAction = "Open shift" | "Cash in" | "Cash out" | "Close shift";
const toast: Record<DrawerAction, string> = {
  "Open shift": "Shift opened",
  "Cash in": "Cash in recorded",
  "Cash out": "Cash out recorded",
  "Close shift": "Shift closed",
};

export function CashDrawer({ data }: { data: Cafe }) {
  const [action, setAction] = useState<DrawerAction | null>(null);
  const cashier = useAuth((state) => state.user?.name);
  const { save, busy } = useCafeUpdate();
  const latestShift = data.shifts?.[0];
  const shift = latestShift?.closed ? undefined : latestShift;
  const history = (data.shifts ?? []).flatMap(({ cashier, started, closed }) =>
    closed ? [{ id: String(started), cashier, started, ...closed }] : [],
  );
  return (
    <div className="stack">
      <PageHeading
        title="Cash drawer"
        description="Track opening cash, cash payments and handover notes."
        actions={
          <div className="row">
            {shift ? (
              <>
                <button
                  className="secondary"
                  onClick={() => setAction("Cash in")}
                >
                  Cash in
                </button>
                <button
                  className="secondary"
                  onClick={() => setAction("Cash out")}
                >
                  Cash out
                </button>
                <button
                  className="primary"
                  onClick={() => setAction("Close shift")}
                >
                  Close shift
                </button>
              </>
            ) : (
              <button
                className="primary"
                onClick={() => setAction("Open shift")}
              >
                Open shift
              </button>
            )}
          </div>
        }
      />
      <ChartCard title={shift ? "Current shift" : "Drawer closed"}>
        {shift ? (
          <>
            <p>
              {shift.cashier} · Opened{" "}
              {new Date(shift.started).toLocaleString("en-IN")}
            </p>
            <p>
              Opening cash {money(shift.opening)} · Expected cash{" "}
              {money(expectedCash(data, shift))}
            </p>
            {shift.movements.map((movement, index) => (
              <div className="row spread" key={index}>
                <span>{movement.note}</span>
                <strong>{money(movement.amount)}</strong>
              </div>
            ))}
          </>
        ) : (
          <p>Open a shift to record the starting cash in your drawer.</p>
        )}
      </ChartCard>
      <h2>Shift history</h2>
      <DataTable
        rows={history}
        columns={[
          {
            label: "Closed",
            value: (row) => new Date(row.time).toLocaleString("en-IN"),
          },
          { label: "Cashier", value: (row) => row.cashier },
          {
            label: "Expected",
            value: (row) => row.expected,
            render: (row) => money(row.expected),
          },
          {
            label: "Counted",
            value: (row) => row.counted,
            render: (row) => money(row.counted),
          },
          {
            label: "Difference",
            value: (row) => row.counted - row.expected,
            render: (row) => money(row.counted - row.expected),
          },
          { label: "Handover", value: (row) => row.note },
        ]}
      />
      {action && (
        <RecordForm
          title={action}
          label={
            action === "Cash in" || action === "Cash out"
              ? "Record movement"
              : action
          }
          close={() => setAction(null)}
          busy={busy}
          submit={(values) =>
            save(
              (draft) => {
                const shifts = (draft.shifts ??= []);
                const active = shifts[0]?.closed ? undefined : shifts[0];
                const now = Date.now();
                const movement = action === "Cash in" || action === "Cash out";
                const value = amount(values.amount, movement ? 0.01 : 0);
                const note = String(values.note ?? "").trim();
                if (action === "Open shift") {
                  if (active || !cashier)
                    throw new Error(
                      "A shift is already open or staff details are unavailable.",
                    );
                  shifts.unshift({
                    cashier,
                    started: now,
                    opening: value,
                    movements: [],
                  });
                  return;
                }
                if (!active || active.started !== shift?.started)
                  throw new Error(
                    "The active shift changed. Reopen this form to continue.",
                  );
                const expected = expectedCash(draft, active);
                if (action === "Close shift") {
                  active.closed = { time: now, counted: value, expected, note };
                  return;
                }
                if (!note)
                  throw new Error("Enter a reason for the cash movement.");
                if (action === "Cash out" && value > expected)
                  throw new Error(
                    "Cash out exceeds the expected drawer balance.",
                  );
                active.movements.unshift({
                  time: now,
                  amount: action === "Cash in" ? value : -value,
                  note,
                });
              },
              toast[action],
              () => setAction(null),
            )
          }
        >
          <FormField
            label={
              action === "Open shift"
                ? "Opening cash (INR)"
                : action === "Close shift"
                  ? "Counted cash (INR)"
                  : "Amount (INR)"
            }
          >
            <input
              name="amount"
              type="number"
              step=".01"
              min={action === "Cash in" || action === "Cash out" ? ".01" : "0"}
              required
            />
          </FormField>
          {action !== "Open shift" && (
            <FormField
              label={action === "Close shift" ? "Handover note" : "Reason"}
            >
              <textarea
                name="note"
                maxLength={250}
                required={action !== "Close shift"}
              />
            </FormField>
          )}
        </RecordForm>
      )}
    </div>
  );
}
