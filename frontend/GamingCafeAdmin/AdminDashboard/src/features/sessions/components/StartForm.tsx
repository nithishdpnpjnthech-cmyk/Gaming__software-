import { FormField } from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useSessionAction } from "../../../services/live";
import { activeFor } from "../../../services/sessions";
import type { Cafe } from "../../../types";
export function StartForm({
  data,
  station,
  close,
}: {
  data: Cafe;
  station?: string;
  close: () => void;
}) {
  const { act, busy } = useSessionAction();
  return (
    <RecordForm
      title="Start session"
      label="Start session"
      close={close}
      busy={busy}
      submit={(v) => {
        const member = data.members.find(m => m.id === String(v.member));
        void act("/sessions/start", {
          deviceId: String(v.station), customerId: member?.id,
          customerName: member?.name ?? "Guest", durationMinutes: Number(v.minutes),
          pricingType: "HOURLY", paymentMethod: String(v.payment),
        }, close);
      }}
    >
      <FormField label="Station">
        <select name="station" defaultValue={station} required>
          {data.stations
            .filter(
              (s) =>
                !["Maintenance", "Offline"].includes(s.status) &&
                !activeFor(data, s.id),
            )
            .map((s) => (
              <option key={s.id} value={s.id}>
                {s.name}
              </option>
            ))}
        </select>
      </FormField>
      <FormField label="Member">
        <select name="member">
          <option>Guest</option>
          {data.members
            .filter((m) => !m.banned)
            .map((m) => (
              <option key={m.id} value={m.id}>
                {m.name} · {m.id}
              </option>
            ))}
        </select>
      </FormField>
      <FormField label="Duration in minutes">
        <input
          name="minutes"
          type="number"
          min="1"
          max="720"
          defaultValue="60"
          required
        />
      </FormField>
      <FormField label="Payment received">
        <select name="payment">
          <option value="CASH">Cash</option>
          <option value="UPI">UPI</option><option value="CARD">Card</option>
        </select>
      </FormField>
    </RecordForm>
  );
}
