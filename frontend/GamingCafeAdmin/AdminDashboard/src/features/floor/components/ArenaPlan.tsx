import { useState, useLayoutEffect, useRef, type MouseEvent } from "react";
import { motion, useReducedMotion, type MotionStyle } from "framer-motion";
import {
  Armchair,
  CircleSlash,
  Clock3,
  Coffee,
  DoorOpen,
  Gamepad2,
  Maximize,
  Minus,
  Monitor,
  Move,
  Plus,
  Store,
  Wrench,
  Square,
} from "lucide-react";
import { money } from "../../../../../shared-ui/src/ui";
import type { FloorZone } from "../../../../../shared-ui/src/floor";
import {
  initials,
  roomNames,
  roomSpan,
  specs,
  stationLabel,
  type ArenaStation,
} from "./arena";
export function StationIcon({
  station,
  size = 19,
}: {
  station: ArenaStation;
  size?: number;
}) {
  const Icon =
    station.type === "PC"
      ? Monitor
      : station.type === "VIP room"
        ? Armchair
        : Gamepad2;
  return <Icon size={size} aria-hidden="true" />;
}
function Furniture({ item }: { item: ArenaStation }) {
  const console = item.type === "Xbox" || item.type === "PS5";
  const Status =
    item.status === "Reserved"
      ? Clock3
      : item.status === "Maintenance"
        ? Wrench
        : item.status === "Offline"
          ? CircleSlash
          : null;
  return (
    <span className="arena-furniture">
      <svg viewBox="0 0 100 78" aria-hidden="true">
        <rect
          className="arena-desk"
          x="10"
          y="7"
          width="80"
          height="34"
          rx="6"
          strokeDasharray={item.status === "Reserved" ? "5 3" : undefined}
        />
        <rect
          className="arena-monitor"
          x={console ? 24 : 33}
          y="11"
          width={console ? 52 : 34}
          height="8"
          rx="2"
        />
        <path className="arena-keyboard" d="M40 27h20m-16 5h12" />
        {console ? (
          <>
            <rect
              className="arena-chair"
              x="24"
              y="47"
              width="52"
              height="20"
              rx="6"
            />
            <path className="arena-back" d="M28 62h44m-44 0v-7m44 7v-7" />
          </>
        ) : (
          <>
            <circle className="arena-chair" cx="50" cy="55" r="11" />
            <path className="arena-back" d="M38 58a12 12 0 0 0 24 0" />
          </>
        )}
        {item.status === "In Use" && (
          <circle
            className="arena-time-ring"
            cx="50"
            cy="55"
            r="15"
            pathLength="100"
            strokeDasharray={item.progress * 100 + " 100"}
          />
        )}
      </svg>
      {item.status === "In Use" && item.member && (
        <span className="arena-initials">{initials(item.member.name)}</span>
      )}
      {Status && (
        <Status
          className="arena-furniture-state"
          size={14}
          aria-hidden="true"
        />
      )}
    </span>
  );
}
export function ArenaTile({
  item,
  selected,
  onPick,
  onStop,
  showRate = true,
}: {
  item: ArenaStation;
  selected: boolean;
  onPick: (event: MouseEvent) => void;
  onStop: (id: string) => void;
  showRate?: boolean;
}) {
  const reduced = useReducedMotion();
  return (
    <div className="arena-station-slot">
      <motion.button
        type="button"
        className="arena-desk-button"
        data-state={item.status}
        data-late={item.late || undefined}
        data-arena-station={item.id}
        aria-pressed={selected}
        aria-label={stationLabel(item) + ", " + item.status + (item.late ? ", heartbeat late" : "")}
        onClick={onPick}
        initial={reduced ? false : { opacity: 0, scale: 0.94 }}
        animate={{ opacity: 1, scale: 1 }}
      >
        <Furniture item={item} />
        <span className="arena-desk-caption">
          <i />
          {stationLabel(item)}
          {item.status === "In Use" && (
            <time>{Math.ceil(item.remaining / 60000)}m</time>
          )}
        </span>
        <span className="arena-tooltip">
          <strong>
            {stationLabel(item)} · {item.status}
          </strong>
          {item.late && <span className="arena-late-note">Heartbeat late</span>}
          <span>{specs(item)}</span>
          {showRate && <span>{money(item.zone?.rate ?? 120)}/hr</span>}
          {item.status === "In Use" && item.session && (
            <>
              <span>
                {item.member?.name ?? item.session.member} ·{" "}
                {item.game ?? "Game not logged"}
              </span>
              <span>{Math.ceil(item.remaining / 60000)} min left</span>
              <progress
                aria-label="Session time remaining"
                max={1}
                value={item.progress}
              />
            </>
          )}
        </span>
      </motion.button>
      {item.session && item.status === "In Use" && (
        <button
          type="button"
          className="icon arena-stop"
          title="Stop session"
          aria-label={"Stop session at " + stationLabel(item)}
          onClick={() => {
            if (item.session) onStop(item.session.id);
          }}
        >
          <Square size={12} fill="currentColor" />
        </button>
      )}
    </div>
  );
}
export function ArenaPlan({
  zones,
  stations,
  selected,
  onPick,
  onStop,
  showRates = true,
}: {
  zones: FloorZone[];
  stations: ArenaStation[];
  selected: string[];
  onPick: (id: string, event: MouseEvent) => void;
  onStop: (id: string) => void;
  showRates?: boolean;
}) {
  const root = useRef<HTMLDivElement>(null);
  const [walkway, setWalkway] = useState({ width: 1, height: 1, path: "" });
  const routeId = selected[0] ?? "";
  useLayoutEffect(() => {
    const node = root.current;
    if (!node || !routeId) {
      setWalkway({ width: 1, height: 1, path: "" });
      return;
    }
    function measure() {
      if (!node) return;
      const entrance = node.querySelector<HTMLElement>("[data-arena-entrance]");
      const target = Array.from(
        node.querySelectorAll<HTMLElement>("[data-arena-station]"),
      ).find((item) => item.dataset.arenaStation === routeId);
      const door = target
        ?.closest(".arena-room")
        ?.querySelector("svg.arena-door");
      if (!entrance || !target || !door) {
        setWalkway({ width: 1, height: 1, path: "" });
        return;
      }
      const bounds = node.getBoundingClientRect();
      const scale = bounds.width / Math.max(1, node.offsetWidth);
      const point = (element: Element) => {
        const rect = element.getBoundingClientRect();
        return {
          x: (rect.left + rect.width / 2 - bounds.left) / scale,
          y: (rect.top + rect.height / 2 - bounds.top) / scale,
        };
      };
      const a = point(entrance),
        b = point(door),
        c = point(target);
      const corridor = a.y - 30;
      const path = [
        "M",
        a.x,
        a.y,
        "V",
        corridor,
        "H",
        b.x,
        "V",
        b.y,
        "H",
        c.x,
        "V",
        c.y,
      ].join(" ");
      setWalkway({ width: node.offsetWidth, height: node.offsetHeight, path });
    }
    const observer = new ResizeObserver(measure);
    observer.observe(node);
    measure();
    return () => observer.disconnect();
  }, [routeId]);
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState(false);
  const [position, setPosition] = useState({ x: 0, y: 0 });
  const reduced = useReducedMotion();
  const byId = new Map(stations.map((station) => [station.id, station]));
  const selectedRooms = new Set(
    stations.filter((s) => selected.includes(s.id)).map((s) => s.zone?.id),
  );
  function shift(x: number, y: number) {
    setPosition((old) => ({
      x: Math.max(-300, Math.min(300, old.x + x)),
      y: Math.max(-300, Math.min(300, old.y + y)),
    }));
  }
  return (
    <section className="arena-blueprint" aria-label="Arena floor plan">
      <div
        className="arena-plan-viewport"
        data-zoomed={zoom !== 1 || position.x !== 0 || position.y !== 0}
      >
        <motion.div
          className="arena-rooms"
          ref={root}
          animate={{ scale: zoom, x: position.x, y: position.y }}
          transition={{ duration: reduced ? 0 : 0.2 }}
        >
          {zones.map((zone, index) => (
            <motion.section
              className="arena-room"
              key={zone.id}
              data-path={selectedRooms.has(zone.id)}
              style={
                {
                  "--room-width": roomSpan(zone),
                  "--room-height": (zone.arenaHeight ?? 0) + "px",
                } as MotionStyle
              }
              initial={reduced ? false : { opacity: 0, y: 6 }}
              animate={{ opacity: 1, y: 0 }}
              transition={{
                delay: reduced ? 0 : Math.min(0.22, index * 0.035),
              }}
            >
              <div className="arena-room-label">
                <strong>
                  {zone.title === roomNames[zone.id] ||
                  ![
                    "VIP rooms",
                    "PS5 lounge",
                    "Xbox lounge",
                    "High-end PCs",
                    "Standard PCs",
                  ].includes(zone.title)
                    ? zone.title
                    : (roomNames[zone.id] ?? zone.title)}
                </strong>
                {showRates && <small>{money(zone.rate)}/hr</small>}
              </div>
              <div className="arena-furniture-grid">
                {zone.rows
                  .flatMap((row) => row.seats)
                  .map((id, index) => {
                    const item = id ? byId.get(id) : undefined;
                    return item ? (
                      <ArenaTile
                        key={item.id}
                        item={item}
                        showRate={showRates}
                        selected={selected.includes(item.id)}
                        onPick={(event) => onPick(item.id, event)}
                        onStop={onStop}
                      />
                    ) : (
                      <span
                        className="arena-blank-slot"
                        key={"slot-" + index}
                        aria-hidden="true"
                      />
                    );
                  })}
              </div>
              <svg
                className="arena-door"
                viewBox="0 0 42 32"
                aria-hidden="true"
              >
                <path d="M2 30h36M5 30V4a26 26 0 0 1 26 26" />
              </svg>
            </motion.section>
          ))}
          <div
            className="arena-walkway"
            data-lit={selectedRooms.size > 0}
            aria-hidden="true"
          />
          {walkway.path && (
            <svg
              className="arena-route"
              aria-hidden="true"
              viewBox={`0 0 ${walkway.width} ${walkway.height}`}
            >
              <path d={walkway.path} />
            </svg>
          )}
          <div className="arena-amenities">
            <span data-arena-entrance>
              <DoorOpen /> Entrance
            </span>
            <span>
              <Store /> Reception
            </span>
            <span>
              <Coffee /> Snack bar
            </span>
            <span>
              <Monitor /> Big screen / stage
            </span>
          </div>
        </motion.div>
        {pan && (
          <motion.div
            className="arena-pan-layer"
            drag
            dragMomentum={false}
            dragConstraints={{ left: 0, right: 0, top: 0, bottom: 0 }}
            onDragEnd={(_, info) => shift(info.offset.x, info.offset.y)}
            aria-hidden="true"
          />
        )}
      </div>
      <div className="arena-map-footer row spread">
        <div className="row">
          <button
            className="icon"
            aria-label="Zoom out"
            onClick={() => setZoom(Math.max(0.8, zoom - 0.15))}
          >
            <Minus size={16} />
          </button>
          <button
            className="icon"
            aria-label="Zoom in"
            onClick={() => setZoom(Math.min(1.6, zoom + 0.15))}
          >
            <Plus size={16} />
          </button>
          <button
            className="secondary"
            aria-pressed={pan}
            onClick={() => setPan(!pan)}
          >
            <Move size={15} /> Pan
          </button>
          <button
            className="secondary"
            onClick={() => {
              setZoom(1);
              setPosition({ x: 0, y: 0 });
              setPan(false);
            }}
          >
            <Maximize size={15} /> Fit
          </button>
          {pan && (
            <div className="row">
              {[
                ["Left", -75, 0],
                ["Right", 75, 0],
                ["Up", 0, -75],
                ["Down", 0, 75],
              ].map(([label, x, y]) => (
                <button
                  className="secondary"
                  key={label}
                  onClick={() => shift(Number(x), Number(y))}
                >
                  {label}
                </button>
              ))}
            </div>
          )}
        </div>
        <div className="arena-minimap" aria-label="Miniature room layout">
          {zones.map((z) => (
            <span
              key={z.id}
              style={{ gridColumn: "span " + roomSpan(z) }}
              data-lit={selectedRooms.has(z.id)}
            />
          ))}
        </div>
      </div>
    </section>
  );
}
