import { FormField, money } from "../../../../../shared-ui/src/ui";
import {
  overlaps,
  type FloorSelection,
} from "../../../../../shared-ui/src/floor";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import { activeFor, cleanExpired, start } from "../../../services/sessions";
import type { Cafe } from "../../../types";
export function floorStatus(
  data: Cafe,
  id: string,
  slot: string,
  hours: number,
) {
  const station = data.stations.find((s) => s.id === id);
  if (!station) return "Offline";
  if (station.status === "Offline" || station.status === "Maintenance")
    return station.status;
  const current = activeFor(data, id);
  if (current && !slot) return "In Use";
  const startTime = slot ? Date.parse(slot) : Date.now();
  if (
    data.bookings.some(
      (b) =>
        b.station === id &&
        b.state === "Confirmed" &&
        overlaps(
          startTime,
          hours,
          Date.parse(b.date + "T" + b.time),
          b.hours ?? 1,
        ),
    )
  )
    return "Reserved";
  if (current && (current.state === "Paused" || current.ends > startTime))
    return "In Use";
  return slot || station.status === "In Use" ? "Available" : station.status;
}
export function GroupBooking({
  data,
  selection,
  close,
  done,
}: {
  data: Cafe;
  selection: FloorSelection;
  close: () => void;
  done: () => void;
}) {
  const { save, busy } = useCafeUpdate();
  const booking = !!selection.slot;
  return (
    <RecordForm
      title={booking ? "Book stations" : "Start group session"}
      label={booking ? "Confirm booking" : "Start session"}
      close={close}
      busy={busy}
      submit={(values) =>
        save(
          (d) => {
            const member = String(values.member);
            if (
              member !== "Guest" &&
              !d.members.some((m) => m.id === member && !m.banned)
            )
              throw new Error("Choose an eligible member.");
            if (booking && Date.parse(selection.slot) <= Date.now())
              throw new Error("Choose a future date and time.");
            cleanExpired(d);
            if (
              selection.ids.some(
                (id) =>
                  floorStatus(d, id, selection.slot, selection.hours) !==
                  "Available",
              )
            )
              throw new Error(
                "A selected seat is no longer available. Refresh your selection.",
              );
            for (const id of selection.ids) {
              if (booking) {
                const [date, time] = selection.slot.split("T");
                d.bookings.unshift({
                  id: "BK-" + crypto.randomUUID().slice(0, 8),
                  station: id,
                  member,
                  date,
                  time,
                  state: "Confirmed",
                  hours: selection.hours,
                });
              } else
                start(
                  d,
                  id,
                  member,
                  selection.hours * 60,
                  values.mode === "Postpaid" ? "Postpaid" : "Prepaid",
                  selection.seatPrices[id],
                );
            }
          },
          booking
            ? "Your stations are booked."
            : "Your players are ready to go.",
          done,
        )
      }
    >
      <p>
        {selection.labels.join(", ")} · {selection.hours}h ·{" "}
        {money(selection.total)} including tax
      </p>
      {booking && <p>{new Date(selection.slot).toLocaleString("en-IN")}</p>}
      <FormField label="Player">
        <select name="member">
          {!booking && <option>Guest</option>}
          {data.members
            .filter((m) => !m.banned)
            .map((m) => (
              <option key={m.id} value={m.id}>
                {m.name}
              </option>
            ))}
        </select>
      </FormField>
      {!booking && (
        <FormField label="Billing mode">
          <select name="mode">
            <option>Prepaid</option>
            <option>Postpaid</option>
          </select>
        </FormField>
      )}
    </RecordForm>
  );
}
