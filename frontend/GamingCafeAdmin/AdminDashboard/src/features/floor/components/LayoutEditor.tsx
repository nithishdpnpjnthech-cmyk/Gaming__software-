import { useState, type CSSProperties } from "react";
import { FormField, money } from "../../../../../shared-ui/src/ui";
import {
  floorLayout,
  rowLabel,
  type FloorZone,
} from "../../../../../shared-ui/src/floor";
import { stationTypes, type Station } from "../../../../../shared-ui/src/types";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe } from "../../../types";
import { roomNames, roomSpan } from "./arena";
export function LayoutEditor({
  data,
  close,
}: {
  data: Cafe;
  close: () => void;
}) {
  const [zones, setZones] = useState(() =>
    structuredClone(
      data.floorLayout ??
        floorLayout(data.stations).map((z) => ({
          ...z,
          title: roomNames[z.id] ?? z.title,
        })),
    ),
  );
  const [added, setAdded] = useState<Station[]>([]);
  const [removed, setRemoved] = useState<string[]>([]);
  const [picked, setPicked] = useState("");
  const [name, setName] = useState("");
  const [type, setType] = useState<Station["type"]>("PC");
  const { busy, save } = useCafeUpdate();
  const stations = [...data.stations, ...added].filter(
    (s) => !removed.includes(s.id),
  );
  const placed = new Set(zones.flatMap((z) => z.rows.flatMap((r) => r.seats)));
  const edits = (zoneId: string, change: (zone: FloorZone) => FloorZone) =>
    setZones((current) =>
      current.map((z) => (z.id === zoneId ? change(z) : z)),
    );
  function moveRoom(id: string, target: number) {
    setZones((current) => {
      const from = current.findIndex((z) => z.id === id);
      if (from < 0 || target < 0 || target >= current.length || from === target)
        return current;
      const next = [...current];
      const [moved] = next.splice(from, 1);
      next.splice(target, 0, moved);
      return next;
    });
  }
  function place(id: string, zoneId: string, rowId: string, index: number) {
    if (!stations.some((s) => s.id === id)) return;
    setZones((current) =>
      current.map((zone) => ({
        ...zone,
        rows: zone.rows.map((row) => {
          const seats = row.seats.map((s) => (s === id ? null : s));
          if (zone.id === zoneId && row.id === rowId) seats[index] = id;
          return { ...row, seats };
        }),
      })),
    );
    setPicked("");
  }
  function remove(id: string) {
    setRemoved((current) => [...current, id]);
    setZones((current) =>
      current.map((zone) => ({
        ...zone,
        rows: zone.rows.map((row) => ({
          ...row,
          seats: row.seats.map((seat) => (seat === id ? null : seat)),
        })),
      })),
    );
    setPicked("");
  }
  function persist() {
    save(
      (d) => {
        if (stations.some((s) => !placed.has(s.id)))
          throw new Error(
            "Give every station a slot or remove it from the tray before saving.",
          );
        if (
          zones.some(
            (z) => !z.title.trim() || !Number.isFinite(z.rate) || z.rate <= 0,
          )
        )
          throw new Error("Give each zone a name and a positive hourly rate.");
        if (
          removed.some(
            (id) =>
              d.sessions.some((s) => s.station === id && s.state !== "Ended") ||
              d.bookings.some(
                (b) =>
                  b.station === id &&
                  b.state === "Confirmed" &&
                  Date.parse(b.date + "T" + b.time) >= Date.now(),
              ),
          )
        )
          throw new Error(
            "End active sessions and move upcoming bookings before removing those stations.",
          );
        d.stations = [...d.stations, ...added].filter(
          (s) => !removed.includes(s.id),
        );
        d.floorLayout = zones;
      },
      "Your floor layout is saved.",
      close,
    );
  }
  function stationButton(id: string) {
    const station = stations.find((s) => s.id === id);
    return (
      station && (
        <button
          type="button"
          draggable
          onDragStart={(e) => e.dataTransfer.setData("text/plain", id)}
          aria-pressed={picked === id}
          className={picked === id ? "primary" : "secondary"}
          onClick={() => setPicked(picked === id ? "" : id)}
        >
          {station.name}
        </button>
      )
    );
  }
  return (
    <section className="panel stack">
      <div className="row spread">
        <h2>Floor layout editor</h2>
        <div className="row">
          <button className="secondary" onClick={close}>
            Discard changes
          </button>
          <button className="primary" disabled={busy} onClick={persist}>
            Save layout
          </button>
        </div>
      </div>
      <p>
        Drag stations into a slot, or select a station and choose its
        destination with the keyboard. Moving onto an occupied slot returns that
        station to the tray.
      </p>
      <form
        className="row"
        onSubmit={(e) => {
          e.preventDefault();
          const label = name.trim();
          if (!label) return;
          const id = crypto.randomUUID();
          setAdded([...added, { id, name: label, type, status: "Available" }]);
          setPicked(id);
          setName("");
        }}
      >
        <FormField label="Station name">
          <input
            value={name}
            onChange={(e) => setName(e.target.value)}
            required
          />
        </FormField>
        <FormField label="Station type">
          <select
            value={type}
            onChange={(e) => {
              const next = stationTypes.find((t) => t === e.target.value);
              if (next) setType(next);
            }}
          >
            {stationTypes.map((t) => (
              <option key={t}>{t}</option>
            ))}
          </select>
        </FormField>
        <button className="secondary">Add station</button>
      </form>
      <div className="row">
        <strong>Station tray</strong>
        {stations
          .filter((s) => !placed.has(s.id))
          .map((s) => (
            <span key={s.id}>{stationButton(s.id)}</span>
          ))}
      </div>
      <button
        type="button"
        className="secondary danger"
        disabled={!picked}
        onClick={() => remove(picked)}
        onDragOver={(e) => e.preventDefault()}
        onDrop={(e) => {
          e.preventDefault();
          const id = e.dataTransfer.getData("text/plain");
          if (stations.some((s) => s.id === id)) remove(id);
        }}
      >
        Remove station
      </button>
      <div className="arena-editor-rooms">
        {zones.map((zone, zi) => (
          <section
            className="panel stack arena-editor-room"
            key={zone.id}
            style={
              {
                "--room-width": roomSpan(zone),
                "--room-height": (zone.arenaHeight ?? 0) + "px",
              } as CSSProperties
            }
            onDragOver={(e) => {
              if (e.dataTransfer.types.includes("application/x-gcms-room"))
                e.preventDefault();
            }}
            onDrop={(e) => {
              const room = e.dataTransfer.getData("application/x-gcms-room");
              if (room) {
                e.preventDefault();
                moveRoom(room, zi);
              }
            }}
          >
            <div className="row">
              <button
                type="button"
                className="secondary arena-editor-room-handle"
                draggable
                onDragStart={(e) =>
                  e.dataTransfer.setData("application/x-gcms-room", zone.id)
                }
              >
                Drag room
              </button>
              <button
                type="button"
                className="secondary"
                disabled={!zi}
                onClick={() => moveRoom(zone.id, zi - 1)}
              >
                Move before
              </button>
              <button
                type="button"
                className="secondary"
                disabled={zi === zones.length - 1}
                onClick={() => moveRoom(zone.id, zi + 1)}
              >
                Move after
              </button>
            </div>
            <div className="row">
              <FormField label="Width (grid columns)">
                <input
                  aria-label={"Width for " + zone.title}
                  type="number"
                  min={3}
                  max={12}
                  value={roomSpan(zone)}
                  onChange={(e) => {
                    const value = e.target.valueAsNumber;
                    if (Number.isFinite(value))
                      edits(zone.id, (z) => ({
                        ...z,
                        arenaWidth: Math.max(3, Math.min(12, value)),
                      }));
                  }}
                />
              </FormField>
              <FormField label="Minimum room height">
                <input
                  aria-label={"Minimum height for " + zone.title}
                  type="number"
                  min={0}
                  max={700}
                  step={10}
                  value={zone.arenaHeight ?? 0}
                  onChange={(e) => {
                    const value = e.target.valueAsNumber;
                    if (Number.isFinite(value))
                      edits(zone.id, (z) => ({
                        ...z,
                        arenaHeight: Math.max(0, Math.min(700, value)),
                      }));
                  }}
                />
              </FormField>
            </div>
            <div className="row">
              <FormField label="Zone name">
                <input
                  value={zone.title}
                  onChange={(e) =>
                    edits(zone.id, (z) => ({ ...z, title: e.target.value }))
                  }
                />
              </FormField>
              <FormField label="Hourly rate">
                <input
                  type="number"
                  min="0"
                  value={zone.rate}
                  onChange={(e) =>
                    edits(zone.id, (z) => ({
                      ...z,
                      rate: Math.max(0, Number(e.target.value)),
                    }))
                  }
                />
              </FormField>
              <span>{money(zone.rate)}/hr</span>
            </div>
            {zone.rows.map((row, ri) => (
              <div className="row" key={row.id}>
                <strong>
                  {rowLabel(
                    zones.slice(0, zi).reduce((n, z) => n + z.rows.length, 0) +
                      ri,
                  )}
                </strong>
                {row.seats.map((id, i) => (
                  <div
                    className="row"
                    key={i}
                    onDragOver={(e) => e.preventDefault()}
                    onDrop={(e) => {
                      e.preventDefault();
                      place(
                        e.dataTransfer.getData("text/plain"),
                        zone.id,
                        row.id,
                        i,
                      );
                    }}
                  >
                    {id && picked !== id && !picked ? (
                      stationButton(id)
                    ) : (
                      <button
                        className="secondary"
                        disabled={!picked && !id}
                        onClick={() =>
                          picked
                            ? place(picked, zone.id, row.id, i)
                            : id && setPicked(id)
                        }
                      >
                        {id
                          ? stations.find((s) => s.id === id)?.name
                          : "Empty slot " + (i + 1)}
                      </button>
                    )}
                  </div>
                ))}
                <button
                  className="secondary"
                  onClick={() =>
                    edits(zone.id, (z) => ({
                      ...z,
                      rows: z.rows.map((r) =>
                        r.id === row.id
                          ? { ...r, seats: [...r.seats, null] }
                          : r,
                      ),
                    }))
                  }
                >
                  Add slot
                </button>
              </div>
            ))}
            <div>
              <button
                className="secondary"
                onClick={() =>
                  edits(zone.id, (z) => ({
                    ...z,
                    rows: [
                      ...z.rows,
                      {
                        id: crypto.randomUUID(),
                        seats: Array<string | null>(6).fill(null),
                      },
                    ],
                  }))
                }
              >
                Add row
              </button>
            </div>
          </section>
        ))}
      </div>
      <div>
        <button
          className="secondary"
          onClick={() =>
            setZones([
              ...zones,
              {
                id: crypto.randomUUID(),
                title: "New zone",
                rate: 120,
                rows: [
                  {
                    id: crypto.randomUUID(),
                    seats: Array<string | null>(6).fill(null),
                  },
                ],
              },
            ])
          }
        >
          Add zone
        </button>
      </div>
    </section>
  );
}
