import { overlaps } from "../../../../../shared-ui/src/floor";
import { activeFor } from "../../../services/sessions";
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
