import { useId, useRef, useState } from "react";
import { motion } from "framer-motion";
import {
  Armchair,
  Check,
  DoorOpen,
  Gamepad2,
  Maximize,
  Minus,
  Monitor,
  Move,
  Plus,
  Store,
  Coffee,
  CircleSlash,
  Wrench,
} from "lucide-react";
import { FormField, money } from "./ui";
import { stationTypes, type Status } from "./types";
import {
  floorLayout,
  floorTax,
  rowLabel,
  type FloorSeat,
  type FloorSelection,
  type FloorZone,
} from "./floor";
import "./seat-map.css";
const states = [
  "Available",
  "Selected",
  "In Use",
  "Reserved",
  "Maintenance",
  "Offline",
] as const;
const packages = [
  { hours: 1, label: "1h" },
  { hours: 2, label: "2h" },
  { hours: 3, label: "3h" },
  { hours: 8, label: "Night" },
];
interface Props {
  stations: FloorSeat[];
  layout?: FloorZone[];
  tax?: number;
  resolveStatus?: (seat: FloorSeat, slot: string, hours: number) => Status;
  onStation?: (id: string) => void;
  onContinue: (selection: FloorSelection) => void;
  bookingOnly?: boolean;
}
export function StationSeatMap({
  stations,
  layout = floorLayout(stations),
  tax = floorTax,
  resolveStatus,
  onStation,
  onContinue,
  bookingOnly,
}: Props) {
  const mapId = useId();
  const [ids, setIds] = useState<string[]>([]);
  const [type, setType] = useState("All");
  const [filter, setFilter] = useState("All");
  const [slot, setSlot] = useState("");
  const [hours, setHours] = useState(1);
  const [zoom, setZoom] = useState(1);
  const [fit, setFit] = useState(false);
  const [drag, setDrag] = useState(false);
  const [feedback, setFeedback] = useState("");
  const viewport = useRef<HTMLDivElement>(null);
  const origin = useRef<[number, number, number, number] | null>(null);
  const rows = layout.flatMap((zone) => zone.rows);
  const stationsById = new Map(
    stations.map((station) => [station.id, station]),
  );
  const statuses = new Map(
    stations.map((seat) => [
      seat.id,
      resolveStatus?.(seat, slot, hours) ?? seat.status,
    ]),
  );
  const status = (seat: FloorSeat) => statuses.get(seat.id) ?? seat.status;
  const mapped = layout.flatMap((zone) =>
    zone.rows.flatMap((row) =>
      row.seats.flatMap((id, index) => {
        const seat = id ? stationsById.get(id) : undefined;
        return seat
          ? [
              {
                seat,
                rate: zone.rate,
                label: rowLabel(rows.indexOf(row)) + (index + 1),
              },
            ]
          : [];
      }),
    ),
  );
  const selected = mapped.filter(
    (item) => ids.includes(item.seat.id) && status(item.seat) === "Available",
  );
  const subtotal = selected.reduce((sum, item) => sum + item.rate * hours, 0);
  const selection: FloorSelection = {
    ids: selected.map((item) => item.seat.id),
    labels: selected.map((item) => item.label),
    slot,
    hours,
    subtotal,
    seatPrices: Object.fromEntries(
      selected.map((item) => [item.seat.id, item.rate * hours]),
    ),
    total: Math.round(subtotal * (100 + tax)) / 100,
  };
  const kind = (seat: FloorSeat) => type === "All" || seat.type === type;
  const scoped = mapped.filter((item) => kind(item.seat));
  const available = scoped.filter(
    (item) => status(item.seat) === "Available",
  ).length;
  function toggle(id: string) {
    if (ids.includes(id)) {
      setIds(ids.filter((item) => item !== id));
      setFeedback("");
      return;
    }
    if (selected.length >= 10) {
      setFeedback("You can choose up to 10 stations per group.");
      return;
    }
    setIds([...selection.ids, id]);
    setFeedback("");
  }
  function scroll(x: number, y: number) {
    viewport.current?.scrollBy({ left: x, top: y, behavior: "smooth" });
  }
  return (
    <section className="seat-map stack" aria-label="Station seat map">
      <div className="panel seat-controls row spread">
        <div className="row">
          <FormField label="Station type">
            <select value={type} onChange={(e) => setType(e.target.value)}>
              <option value="All">All types</option>
              {stationTypes.map((item) => (
                <option key={item}>{item}</option>
              ))}
            </select>
          </FormField>
          <FormField label="Status">
            <select value={filter} onChange={(e) => setFilter(e.target.value)}>
              <option value="All">All statuses</option>
              {states
                .filter((s) => s !== "Selected")
                .map((item) => (
                  <option key={item}>{item}</option>
                ))}
            </select>
          </FormField>
          <FormField label="Date and time slot">
            <input
              type="datetime-local"
              required={bookingOnly}
              value={slot}
              onChange={(e) => {
                setSlot(e.target.value);
                setFeedback("");
              }}
            />
          </FormField>
        </div>
        <strong className="seat-count" aria-live="polite">
          {available} of {scoped.length} available
        </strong>
      </div>
      <div className="panel seat-board stack">
        <div className="row spread">
          <div className="row">
            <button
              className="icon"
              aria-label="Zoom out"
              disabled={zoom <= 0.7}
              onClick={() => {
                setFit(false);
                setZoom(Math.max(0.7, zoom - 0.15));
              }}
            >
              <Minus size={17} />
            </button>
            <button
              className="icon"
              aria-label="Zoom in"
              disabled={zoom >= 1.6}
              onClick={() => {
                setFit(false);
                setZoom(Math.min(1.6, zoom + 0.15));
              }}
            >
              <Plus size={17} />
            </button>
            <button
              className="secondary"
              onClick={() => {
                setFit(true);
                setZoom(1);
                viewport.current?.scrollTo(0, 0);
              }}
            >
              <Maximize size={16} />
              Fit to screen
            </button>
          </div>
          <div className="row">
            <button
              className="secondary"
              aria-pressed={drag}
              onClick={() => setDrag(!drag)}
            >
              <Move size={16} />
              Pan
            </button>
            {drag && (
              <>
                <button className="secondary" onClick={() => scroll(-150, 0)}>
                  Left
                </button>
                <button className="secondary" onClick={() => scroll(150, 0)}>
                  Right
                </button>
              </>
            )}
          </div>
        </div>
        <div
          className={"seat-viewport" + (drag ? " panning" : "")}
          ref={viewport}
          tabIndex={0}
          aria-label="Scrollable arena floor"
          onPointerDown={(e) => {
            if (!drag || e.button !== 0) return;
            const node = e.currentTarget;
            origin.current = [
              e.clientX,
              e.clientY,
              node.scrollLeft,
              node.scrollTop,
            ];
            node.setPointerCapture(e.pointerId);
          }}
          onPointerMove={(e) => {
            if (!origin.current) return;
            const [x, y, left, top] = origin.current;
            e.currentTarget.scrollTo(left + x - e.clientX, top + y - e.clientY);
          }}
          onLostPointerCapture={() => {
            origin.current = null;
          }}
        >
          <div
            className={"seat-plan" + (fit ? " seat-fit" : "")}
            style={{ zoom }}
          >
            <div className="seat-stage">ARENA STAGE / BIG SCREEN</div>
            <div className="seat-wall" aria-hidden="true">
              Arena wall
            </div>
            {layout.map((zone) => (
              <section className="seat-zone" key={zone.id}>
                <h3>
                  {zone.title} <span>{money(zone.rate)}/hr</span>
                </h3>
                {zone.rows.map((row) => {
                  const label = rowLabel(rows.indexOf(row));
                  return (
                    <motion.div
                      className="seat-row"
                      key={row.id}
                      initial={{ opacity: 0, scale: 0.98 }}
                      animate={{ opacity: 1, scale: 1 }}
                      transition={{
                        delay: Math.min(0.3, rows.indexOf(row) * 0.035),
                      }}
                    >
                      <span className="row-label">{label}</span>
                      {row.seats.map((id, index) => {
                        const seat = id ? stationsById.get(id) : undefined;
                        const code = label + (index + 1);
                        const aisle = index === 3 ? " seat-aisle" : "";
                        if (
                          !seat ||
                          !kind(seat) ||
                          (filter !== "All" && status(seat) !== filter)
                        )
                          return (
                            <span
                              key={index}
                              className={"seat-gap" + aisle}
                              aria-hidden="true"
                            />
                          );
                        const state = status(seat);
                        const picked = selection.ids.includes(seat.id);
                        const Icon = picked
                          ? Check
                          : state === "Maintenance"
                            ? Wrench
                            : seat.type === "PC"
                              ? Monitor
                              : seat.type === "VIP room"
                                ? Armchair
                                : Gamepad2;
                        const device =
                          seat.type === "PC"
                            ? zone.rate >= 120
                              ? "RTX 4070 · 240 Hz"
                              : "RTX 3060 · 144 Hz"
                            : seat.type === "VIP room"
                              ? "RTX 4080 · 240 Hz"
                              : "4K HDR · 120 Hz";
                        const minutes =
                          seat.remaining === undefined
                            ? null
                            : Math.ceil(seat.remaining / 60000);
                        const progress =
                          seat.sessionDuration && seat.remaining !== undefined
                            ? Math.min(
                                1,
                                Math.max(
                                  0,
                                  seat.remaining / seat.sessionDuration,
                                ),
                              )
                            : undefined;
                        return (
                          <span className={"seat-wrap" + aisle} key={seat.id}>
                            <motion.button
                              type="button"
                              className="arena-seat"
                              data-seat={picked ? "Selected" : state}
                              aria-pressed={picked}
                              aria-describedby={mapId + code}
                              aria-label={
                                code + " " + seat.name + " · " + state
                              }
                              animate={{ scale: picked ? [1, 1.12, 1] : 1 }}
                              transition={{ duration: 0.2 }}
                              whileTap={{ scale: 0.9 }}
                              onClick={() => {
                                if (state === "Available") toggle(seat.id);
                                else if (state === "In Use" && onStation)
                                  onStation(seat.id);
                              }}
                              aria-disabled={
                                state !== "Available" &&
                                !(state === "In Use" && onStation)
                              }
                            >
                              {state === "Offline" ? (
                                <CircleSlash size={16} aria-hidden="true" />
                              ) : (
                                <Icon size={16} aria-hidden="true" />
                              )}
                              {state === "In Use" && progress !== undefined && (
                                <svg
                                  className="seat-countdown"
                                  viewBox="0 0 18 18"
                                  aria-hidden="true"
                                >
                                  <circle cx="9" cy="9" r="7" />
                                  <circle
                                    cx="9"
                                    cy="9"
                                    r="7"
                                    pathLength="100"
                                    strokeDasharray={`${progress * 100} 100`}
                                  />
                                </svg>
                              )}
                              <span>{code}</span>
                            </motion.button>
                            <span
                              className="seat-tip"
                              id={mapId + code}
                              role="tooltip"
                            >
                              <strong>{seat.name}</strong>
                              <span>{device}</span>
                              <span>
                                {money(zone.rate)}/hr · {state}
                              </span>
                              {!slot && seat.player && (
                                <span>
                                  {seat.player}
                                  {minutes !== null
                                    ? " · " + minutes + " min left"
                                    : ""}
                                </span>
                              )}
                            </span>
                          </span>
                        );
                      })}
                      <span className="row-label">{label}</span>
                    </motion.div>
                  );
                })}
              </section>
            ))}
            <div className="seat-landmarks row spread">
              <span>
                <DoorOpen size={16} /> Entrance
              </span>
              <span>
                <Store size={16} /> Billing desk
              </span>
              <span>
                <Coffee size={16} /> Snack bar
              </span>
            </div>
          </div>
        </div>
        <div className="seat-legend row" aria-label="Seat legend">
          {states.map((item) => (
            <span key={item}>
              <i data-seat={item} aria-hidden="true" />
              {item}
            </span>
          ))}
        </div>
      </div>
      {bookingOnly && !slot && (
        <p>Choose a future date and time to book your seats.</p>
      )}
      {slot && Date.parse(slot) <= Date.now() && (
        <p role="status">Choose a future date and time.</p>
      )}
      {feedback && <p role="status">{feedback}</p>}
      {ids.length > 0 && (
        <div className="panel seat-checkout row spread">
          <div className="stack">
            <strong>{selected.length} selected</strong>
            {selected.length < ids.length && (
              <small role="status">
                Some seats are unavailable for this slot or duration.{" "}
                <button
                  className="secondary seat-chip"
                  onClick={() => setIds(selection.ids)}
                >
                  Clear unavailable seats
                </button>
              </small>
            )}
            <div className="row">
              {selected.map((item) => (
                <button
                  key={item.seat.id}
                  className="secondary seat-chip"
                  aria-label={"Remove " + item.label}
                  onClick={() => toggle(item.seat.id)}
                >
                  {item.label} ×
                </button>
              ))}
            </div>
          </div>
          <FormField label="Duration">
            <select
              value={hours}
              onChange={(e) => setHours(Number(e.target.value))}
            >
              {packages.map((pkg) => (
                <option key={pkg.hours} value={pkg.hours}>
                  {pkg.label}
                </option>
              ))}
            </select>
          </FormField>
          <div>
            <strong>{money(selection.total)}</strong>
            <p>
              <small>Includes {tax}% tax</small>
            </p>
          </div>
          <button
            className="primary"
            disabled={
              !selected.length ||
              (bookingOnly && !slot) ||
              (!!slot && Date.parse(slot) <= Date.now())
            }
            onClick={() => onContinue(selection)}
          >
            {slot || bookingOnly ? "Book now" : "Start session"}
          </button>
        </div>
      )}
    </section>
  );
}
