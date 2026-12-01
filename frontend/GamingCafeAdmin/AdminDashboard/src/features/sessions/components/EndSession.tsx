import { apiClient } from "../../../../../src/services/api";
import { useQueryClient } from "@tanstack/react-query";
import { useRef, useState } from "react";
import { create } from "zustand";
import {
  FormField,
  Modal,
  money,
  useClock,
} from "../../../../../shared-ui/src/ui";
import {
  ReceiptDialog,
  type Receipt,
} from "../../../../../shared-ui/src/ReceiptDialog";
import { useCafeUpdate } from "../../../services/cafe";
import { endSession, mayManageSessions } from "../../../services/sessions";
import {
  duration,
  payments,
  quote,
  type EndPayload,
} from "../../../services/session-billing";
import type { Cafe, Session } from "../../../types";
interface CheckoutState {
  ids: string[];
  receipts: Receipt[];
  open: (ids: string[]) => void;
  close: () => void;
  show: (receipts: Receipt[]) => void;
}
export const useSessionCheckout = create<CheckoutState>((set) => ({
  ids: [],
  receipts: [],
  open: (ids) => set({ ids, receipts: [] }),
  close: () => set({ ids: [], receipts: [] }),
  show: (receipts) => set({ ids: [], receipts }),
}));
const initial: EndPayload = {
  payment: "Cash",
  extra: [],
  coupon: "",
  discount: 0,
  maintenance: false,
};
function Checkout({
  data,
  ids,
  close,
  show,
}: {
  data: Cafe;
  ids: string[];
  close: () => void;
  show: (r: Receipt[]) => void;
}) {
  const [options, setOptions] = useState(initial);
  const [extraName, setExtraName] = useState("");
  const [extraAmount, setExtraAmount] = useState(0);
  const [error, setError] = useState("");
  const lock = useRef(false);
  const cache = useQueryClient();
  const [busy, setBusy] = useState(false);
  const now = useClock();
  const sessions = ids.flatMap((id) =>
    data.sessions.filter((s) => s.id === id && s.state !== "Ended"),
  );
  const station = (s: Session) =>
    data.stations.find((item) => item.id === s.station)?.name ?? s.station;
  const player = (s: Session) =>
    data.members.find((item) => item.id === s.member)?.name ?? s.member;
  const bills = sessions.map((s) => ({
    session: s,
    ...quote(data, s, options, now),
  }));
  const total = bills.reduce((sum, b) => sum + b.total, 0);
  const missing = sessions.length !== ids.length;
  const invalidCoupon =
    !!options.coupon.trim() && bills.some((b) => !b.couponValid);
  const walletGuest =
    options.payment === "Wallet" &&
    sessions.some((s) => !data.members.some((m) => m.id === s.member));
  async function confirm() {
    if (
      lock.current ||
      missing ||
      invalidCoupon ||
      walletGuest ||
      !mayManageSessions()
    )
      return;
    lock.current = true;
    setError("");
    setBusy(true);
    try {
      for (const id of ids) await apiClient.post("/sessions/" + id + "/end");
      close();
    } catch (error) {
      setError(
        error instanceof Error ? error.message : "Could not complete checkout.",
      );
    } finally {
      lock.current = false;
      setBusy(false);
      void cache.invalidateQueries({ queryKey: ["cafe"] });
    }
  }
  return (
    <Modal
      title={ids.length === 1 ? "End session" : "End selected sessions"}
      open
      onOpen={(open) => {
        if (!open && !lock.current) close();
      }}
      className="end-session-modal"
    >
      <p className="muted">The server ends the session using its recorded charges. Checkout adjustments shown here are a local preview.</p>
      <div className="stack">
        {missing && (
          <p role="alert">
            A selected session has already ended. Close checkout and try again.
          </p>
        )}
        {bills.map((b) => (
          <section
            className="panel stack checkout-breakdown"
            key={b.session.id}
          >
            <div className="row spread">
              <h3>{station(b.session)}</h3>
              <strong>{player(b.session)}</strong>
            </div>
            <small>
              Started {new Date(b.session.started).toLocaleString("en-IN")} ·{" "}
              {duration(b.used)} used · {money(b.rate)}/hr
            </small>
            <div className="row spread">
              <span>Session charges</span>
              <strong>{money(b.sessionCharge)}</strong>
            </div>
            {b.food.length ? (
              b.food.map((food) => (
                <div className="row spread" key={food.id}>
                  <span>{food.label}</span>
                  <span>{money(food.amount)}</span>
                </div>
              ))
            ) : (
              <small>No food orders added.</small>
            )}
            {options.extra.map((line, i) => (
              <div className="row spread" key={i}>
                <span>{line.label}</span>
                <span>{money(line.amount)}</span>
              </div>
            ))}
            <div className="row spread">
              <span>Discount / coupon</span>
              <span>{money(b.discount)}</span>
            </div>
            <div className="row spread">
              <span>Tax ({data.settings.tax}%)</span>
              <span>{money(b.tax)}</span>
            </div>
            <div className="row spread">
              <strong>Total payable</strong>
              <strong>{money(b.total)}</strong>
            </div>
            {b.session.mode === "Prepaid" && (
              <>
                <div className="row spread">
                  <span>Prepaid credit</span>
                  <span>{money(b.credit)}</span>
                </div>
                <div className="row spread">
                  <strong>{b.balance < 0 ? "Refund" : "Balance due"}</strong>
                  <strong>{money(Math.abs(b.balance))}</strong>
                </div>
              </>
            )}
          </section>
        ))}
        {ids.length === 1 && (
          <details>
            <summary>Add food / extra charge</summary>
            <div className="stack">
              <FormField label="Charge name">
                <input
                  value={extraName}
                  onChange={(e) => setExtraName(e.target.value)}
                  maxLength={80}
                />
              </FormField>
              <FormField label="Amount (₹)">
                <input
                  type="number"
                  min=".01"
                  step=".01"
                  value={extraAmount || ""}
                  onChange={(e) => setExtraAmount(e.target.valueAsNumber || 0)}
                />
              </FormField>
              <button
                className="secondary"
                disabled={!extraName.trim() || extraAmount <= 0 || busy}
                onClick={() => {
                  setOptions({
                    ...options,
                    extra: [
                      ...options.extra,
                      { label: extraName.trim(), amount: extraAmount },
                    ],
                  });
                  setExtraName("");
                  setExtraAmount(0);
                }}
              >
                Add charge
              </button>
              {options.extra.map((line, i) => (
                <button
                  className="secondary"
                  key={i}
                  disabled={busy}
                  onClick={() =>
                    setOptions({
                      ...options,
                      extra: options.extra.filter((_, index) => index !== i),
                    })
                  }
                >
                  Remove {line.label}
                </button>
              ))}
            </div>
          </details>
        )}
        <details>
          <summary>Apply discount / coupon</summary>
          <div className="two">
            <FormField label="Discount per session (₹)">
              <input
                type="number"
                min="0"
                step=".01"
                value={options.discount || ""}
                onChange={(e) =>
                  setOptions({
                    ...options,
                    discount: Math.max(0, e.target.valueAsNumber || 0),
                  })
                }
              />
            </FormField>
            <FormField
              label="Coupon code"
              error={invalidCoupon ? "This coupon is unavailable." : undefined}
            >
              <input
                value={options.coupon}
                onChange={(e) =>
                  setOptions({ ...options, coupon: e.target.value })
                }
              />
            </FormField>
          </div>
          <small>A valid coupon replaces the manual discount.</small>
        </details>
        <FormField
          label="Payment mode"
          error={walletGuest ? "Wallet requires a member account." : undefined}
        >
          <select
            value={options.payment}
            onChange={(e) => {
              const payment = payments.find((p) => p === e.target.value);
              if (payment) setOptions({ ...options, payment });
            }}
          >
            {payments.map((p) => (
              <option key={p}>{p}</option>
            ))}
          </select>
        </FormField>
        <label className="row">
          <input
            type="checkbox"
            checked={options.maintenance}
            onChange={(e) =>
              setOptions({ ...options, maintenance: e.target.checked })
            }
          />
          Needs cleaning / maintenance
        </label>
        {ids.length > 1 && <strong>Combined total {money(total)}</strong>}
        {error && (
          <p role="alert" className="danger">
            {error}
          </p>
        )}
        <div className="row">
          <button
            className="primary"
            disabled={
              busy ||
              missing ||
              invalidCoupon ||
              walletGuest ||
              !mayManageSessions()
            }
            onClick={() => void confirm()}
          >
            {busy
              ? "Ending…"
              : ids.length === 1
                ? "Confirm & End Session"
                : "Confirm & End Sessions"}
          </button>
          <button className="secondary" disabled={busy} onClick={close}>
            Cancel
          </button>
        </div>
      </div>
    </Modal>
  );
}
export function SessionCheckout({ data }: { data: Cafe }) {
  const { ids, receipts, close, show } = useSessionCheckout();
  if (receipts.length)
    return (
      <ReceiptDialog
        business={data.settings.business}
        receipts={receipts}
        close={close}
      />
    );
  return ids.length ? (
    <Checkout
      key={ids.join()}
      data={data}
      ids={ids}
      close={close}
      show={show}
    />
  ) : null;
}
