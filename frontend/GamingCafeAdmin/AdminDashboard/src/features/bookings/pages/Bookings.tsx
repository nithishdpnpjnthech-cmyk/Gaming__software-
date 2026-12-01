import { useSearchParams } from "react-router-dom";
import { overlaps } from "../../../../../shared-ui/src/floor";
import { useState } from "react";
import {
  EmptyState,
  FormField,
  PageHeading,
  StatusBadge,
  localDate,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import type { Booking, Cafe } from "../../../types";
export function Bookings({ data }: { data: Cafe }) {
  const [view, setView] = useState("Month");
  const [anchor, setAnchor] = useState(() => new Date());
  const [selected, setSelected] = useState(localDate);
  const [search] = useSearchParams();
  const [edit, setEdit] = useState<Booking | null>(() =>
    search.has("new")
      ? {
          id: "",
          member: "",
          station: "",
          date: localDate(),
          time: "15:00",
          state: "Confirmed",
        }
      : null,
  );
  const { save, busy } = useCafeUpdate();
  const start = new Date(anchor);
  if (view === "Month") {
    start.setDate(1);
    start.setDate(1 - start.getDay());
  }
  if (view === "Week") start.setDate(start.getDate() - start.getDay());
  const days = Array.from(
    { length: view === "Month" ? 42 : view === "Week" ? 7 : 1 },
    (_, i) => {
      const date = new Date(start);
      date.setDate(start.getDate() + i);
      return date;
    },
  );
  const rows = data.bookings
    .filter((b) => b.date === selected)
    .sort((a, b) => a.time.localeCompare(b.time));
  function move(step: number) {
    const next = new Date(anchor);
    if (view === "Month") {
      next.setDate(1);
      next.setMonth(next.getMonth() + step);
    } else next.setDate(next.getDate() + step * (view === "Week" ? 7 : 1));
    setAnchor(next);
    setSelected(localDate(next));
  }
  return (
    <div className="stack">
      <PageHeading
        title="Bookings"
        description="Reserve station slots and manage upcoming bookings."
        actions={
          <button
            className="primary"
            onClick={() =>
              setEdit({
                id: "",
                member: "",
                station: "",
                date: selected,
                time: "15:00",
                state: "Confirmed",
              })
            }
          >
            Book slot
          </button>
        }
      />
      <section className="panel stack">
        <div className="row spread">
          <h2>
            {anchor.toLocaleDateString("en-IN", {
              month: "long",
              year: "numeric",
              ...(view === "Day" ? { day: "numeric" } : {}),
            })}
          </h2>
          <div className="row">
            <button className="secondary" onClick={() => move(-1)}>
              Previous
            </button>
            <button className="secondary" onClick={() => move(1)}>
              Next
            </button>
            <select
              aria-label="Calendar view"
              value={view}
              onChange={(e) => {
                setView(e.target.value);
                setAnchor(new Date(selected + "T12:00"));
              }}
            >
              {["Month", "Week", "Day"].map((v) => (
                <option key={v}>{v}</option>
              ))}
            </select>
          </div>
        </div>
        <div className={"calendar " + (view === "Day" ? "calendar-day" : "")}>
          {days.map((date) => {
            const key = localDate(date);
            const count = data.bookings.filter(
              (b) => b.date === key && b.state === "Confirmed",
            ).length;
            return (
              <button
                key={key}
                className="secondary"
                aria-label={date.toDateString() + ", " + count + " bookings"}
                aria-pressed={selected === key}
                onClick={() => setSelected(key)}
              >
                <span>
                  {date.toLocaleDateString("en-IN", {
                    weekday: "short",
                    day: "numeric",
                  })}
                </span>
                {count > 0 && <small>{count} booked</small>}
              </button>
            );
          })}
        </div>
      </section>
      <section className="panel stack">
        <h2>
          Bookings for{" "}
          {new Date(selected + "T12:00").toLocaleDateString("en-IN", {
            day: "numeric",
            month: "long",
          })}
        </h2>
        {rows.length ? (
          rows.map((row) => (
            <div className="row spread" key={row.id}>
              <span>
                <strong>{row.time}</strong> ·{" "}
                {data.stations.find((s) => s.id === row.station)?.name} ·{" "}
                {data.members.find((m) => m.id === row.member)?.name}
              </span>
              <div className="row">
                <StatusBadge status={row.state} />
                {row.state === "Confirmed" && (
                  <>
                    <button className="secondary" onClick={() => setEdit(row)}>
                      Reschedule
                    </button>
                    <button
                      className="secondary danger"
                      disabled={busy}
                      onClick={() =>
                        save((d) => {
                          const booking = d.bookings.find(
                            (b) => b.id === row.id,
                          );
                          if (booking) booking.state = "Cancelled";
                        }, "Booking cancelled")
                      }
                    >
                      Cancel booking
                    </button>
                  </>
                )}
              </div>
            </div>
          ))
        ) : (
          <EmptyState
            title="No bookings on this date"
            detail="Your first player will be here soon. Book a slot when they are ready."
          />
        )}
      </section>
      {edit && (
        <RecordForm
          title={edit.id ? "Reschedule booking" : "Book station slot"}
          close={() => setEdit(null)}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const booking: Booking = {
                  hours: edit.hours,
                  id: edit.id || "BK-" + crypto.randomUUID().slice(0, 6),
                  date: String(v.date),
                  time: String(v.time),
                  member: String(v.member),
                  station: String(v.station),
                  state: "Confirmed",
                };
                if (
                  d.bookings.some(
                    (b) =>
                      b.id !== booking.id &&
                      b.state === "Confirmed" &&
                      b.station === booking.station &&
                      overlaps(
                        Date.parse(booking.date + "T" + booking.time),
                        booking.hours ?? 1,
                        Date.parse(b.date + "T" + b.time),
                        b.hours ?? 1,
                      ),
                  )
                )
                  throw new Error(
                    "That station already has a booking that overlaps this slot.",
                  );
                d.bookings = edit.id
                  ? d.bookings.map((b) => (b.id === edit.id ? booking : b))
                  : [booking, ...d.bookings];
              },
              "Booking saved",
              () => {
                setSelected(String(v.date));
                setAnchor(new Date(String(v.date) + "T12:00"));
                setEdit(null);
              },
            )
          }
        >
          <FormField label="Station">
            <select name="station" defaultValue={edit.station} required>
              <option value="">Select station</option>
              {data.stations
                .filter(
                  (s) => s.status !== "Offline" && s.status !== "Maintenance",
                )
                .map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
            </select>
          </FormField>
          <FormField label="Member">
            <select name="member" defaultValue={edit.member} required>
              <option value="">Select member</option>
              {data.members
                .filter((m) => !m.banned)
                .map((m) => (
                  <option key={m.id} value={m.id}>
                    {m.name}
                  </option>
                ))}
            </select>
          </FormField>
          <FormField label="Date">
            <input
              name="date"
              type="date"
              required
              min={localDate()}
              defaultValue={edit.date}
            />
          </FormField>
          <FormField label="Start time">
            <input name="time" type="time" required defaultValue={edit.time} />
          </FormField>
        </RecordForm>
      )}
    </div>
  );
}
