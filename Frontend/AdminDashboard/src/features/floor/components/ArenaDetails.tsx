import { hasLiveSessionTime } from "../../../services/sessions";
import { hourly, usage, minute } from "../../../services/session-billing";
import { useEffect, useRef, useState } from "react";
import { motion } from "framer-motion";
import { Activity, CalendarDays, Wifi, WifiLow, WifiOff, X } from "lucide-react";
import {
  EmptyState,
  FormField,
  SessionTimer,
  StatusBadge,
  money,
} from "../../../../../shared-ui/src/ui";
import { StationIcon } from "./ArenaPlan";
import {
  bookingTime,
  durations,
  HEARTBEAT_LATE_MS,
  heartbeatLate,
  initials,
  specs,
  stationLabel,
  type ArenaStation,
} from "./arena";
import type { Cafe } from "../../../types";
import type { FloorSelection } from "../../../../../shared-ui/src/floor";
interface Props {
  data: Cafe;
  stations: ArenaStation[];
  selected: ArenaStation[];
  selection: FloorSelection;
  hours: number;
  setHours: (hours: number) => void;
  now: number;
  busy: boolean;
  onClose: () => void;
  onRemove: (id: string) => void;
  onBook: () => void;
  onStart?: (member: string, mode: "Prepaid" | "Postpaid") => void;
  canDispatchCommands: boolean;
  onAction: (action: "extend" | "transfer" | "message" | "end") => void;
  onChange: (op: "pause" | "lock") => void;
  onStatus: () => void;
  onReservation: (operation: "check-in" | "cancel") => void;
}
function Summary({
  data,
  stations,
  now,
}: {
  data: Cafe;
  stations: ArenaStation[];
  now: number;
}) {
  const live = stations.filter((s) => s.session);
  const percent = stations.length
    ? Math.round((live.length * 100) / stations.length)
    : 0;
  const revenue = (data.sessionPayments ?? data.invoices)
    .filter((i) => i.time <= now && i.time >= now - 3600000)
    .reduce((sum, i) => sum + ("amount" in i ? i.amount : i.total), 0);
  const longest = live.reduce<ArenaStation | undefined>(
    (best, s) =>
      !best || s.session!.started < best.session!.started ? s : best,
    undefined,
  );
  const upcoming = data.bookings
    .filter((b) => b.state === "Confirmed" && bookingTime(b) >= now)
    .sort((a, b) => bookingTime(a) - bookingTime(b))
    .slice(0, 4);
  return (
    <>
      <h2>Floor summary</h2>
      <div className="arena-utilization">
        <svg viewBox="0 0 100 100" aria-hidden="true">
          <circle cx="50" cy="50" r="41" />
          <circle
            cx="50"
            cy="50"
            r="41"
            pathLength="100"
            strokeDasharray={percent + " 100"}
          />
        </svg>
        <strong>{percent}%</strong>
      </div>
      <p>
        {!stations.length
          ? "No PCs registered yet."
          : live.length
            ? live.length + " active of " + stations.length + " PCs"
            : "No active sessions on " + stations.length + " PCs."}
      </p>
      <dl className="arena-facts">
        <div>
          <dt>{data.liveSummary ? "Net session payments this hour" : "Revenue this hour"}</dt>
          <dd>{money(revenue)}</dd>
        </div>
        <div>
          <dt>Longest live session</dt>
          <dd>
            {longest
              ? stationLabel(longest) +
                " · " +
                Math.max(
                  0,
                  Math.floor((now - longest.session!.started) / 60000),
                ) +
                "m"
              : "—"}
          </dd>
        </div>
      </dl>
      <h3 className="row">
        <CalendarDays size={17} /> Next reservations
      </h3>
      {upcoming.length ? (
        <ul className="arena-reservations">
          {upcoming.map((b) => (
            <li key={b.id}>
              <strong>
                {data.stations.find((s) => s.id === b.station)?.name ??
                  b.station}
              </strong>
              <small>
                {new Date(bookingTime(b)).toLocaleString("en-IN", {
                  month: "short",
                  day: "numeric",
                  hour: "numeric",
                  minute: "2-digit",
                })}
              </small>
            </li>
          ))}
        </ul>
      ) : (
        <p>No reservations coming up.</p>
      )}
    </>
  );
}
function Duration({
  value,
  onChange,
}: {
  value: number;
  onChange: (n: number) => void;
}) {
  return (
    <div className="row arena-chips" role="group" aria-label="Session duration">
      {durations.map((d) => (
        <button
          type="button"
          className="secondary"
          key={d.value}
          aria-pressed={d.value === value}
          onClick={() => onChange(d.value)}
        >
          {d.label}
        </button>
      ))}
    </div>
  );
}
function Available({
  item,
  data,
  props,
}: {
  item: ArenaStation;
  data: Cafe;
  props: Props;
}) {
  const [query, setQuery] = useState("");
  const [member, setMember] = useState("Guest");
  const [mode, setMode] = useState<"Prepaid" | "Postpaid">("Prepaid");
  const matches = data.members
    .filter(
      (m) =>
        !m.banned &&
        (m.name + " " + m.id + " " + m.phone)
          .toLowerCase()
          .includes(query.trim().toLowerCase()),
    )
    .slice(0, 5);
  return (
    <>
      <dl className="arena-facts">
        <div>
          <dt>Equipment</dt>
          <dd>{specs(item)}</dd>
        </div>
      </dl>
      <h3>Duration</h3>
      <Duration value={props.hours} onChange={props.setHours} />
      {props.selection.slot ? (
        <button
          className="primary"
          disabled={!props.selection.ids.length}
          onClick={props.onBook}
        >
          Book station
        </button>
      ) : props.onStart && (
        <>
          <FormField label="Find a member">
            <input
              value={query}
              placeholder="Name, ID or phone"
              onChange={(e) => setQuery(e.target.value)}
            />
          </FormField>
          <div className="stack arena-member-options">
            <button
              className="secondary"
              aria-pressed={member === "Guest"}
              onClick={() => setMember("Guest")}
            >
              Guest
            </button>
            {query &&
              matches.map((m) => (
                <button
                  className="secondary"
                  key={m.id}
                  aria-pressed={member === m.id}
                  onClick={() => {
                    setMember(m.id);
                    setQuery("");
                  }}
                >
                  {m.phone ? `${m.name} · ${m.phone}` : m.name}
                </button>
              ))}
            {query && !matches.length && <small>No matching members.</small>}
            {member !== "Guest" && (
              <small>
                Selected: {data.members.find((m) => m.id === member)?.name}
              </small>
            )}
          </div>
          <div className="row arena-chips" role="group" aria-label="Billing mode">
            {(["Prepaid", "Postpaid"] as const).map((value) => (
              <button
                className="secondary"
                key={value}
                aria-pressed={mode === value}
                onClick={() => setMode(value)}
              >
                {value}
              </button>
            ))}
          </div>
          <p className="muted">The server calculates the price in the start dialog.</p>
          <button
            className="primary"
            disabled={props.busy || !props.selection.ids.length}
            onClick={() => props.onStart?.(member, mode)}
          >
            Start session
          </button>
        </>
      )}
    </>
  );
}
export function since(time: number, now: number) {
  const seconds = Math.max(0, Math.round((now - time) / 1000));
  if (seconds < 60) return seconds + " s ago";
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return minutes + " min ago";
  const hours = Math.floor(minutes / 60);
  if (hours < 24) return hours + " h ago";
  return Math.floor(hours / 24) + " d ago";
}
const stamp = (time: number) =>
  new Date(time).toLocaleString("en-IN", { day: "numeric", month: "short", hour: "numeric", minute: "2-digit", second: "2-digit" });
export function Connection({ item, now }: { item: ArenaStation; now: number }) {
  const link = item.connection;
  if (!link) return null;
  const late = heartbeatLate(item, now);
  return (
    <section className="stack arena-connection" aria-label="Connection information" data-late={late || undefined}>
      <h3 className="row" role="status">
        {late ? <WifiLow size={17} /> : link.online ? <Wifi size={17} /> : <WifiOff size={17} />}
        {late ? "Heartbeat late" : link.online ? "Agent connected" : "Agent disconnected"}
      </h3>
      {late && <small>No heartbeat for over {HEARTBEAT_LATE_MS / 1000} s. The PC will show as offline if none arrives soon.</small>}
      <dl className="arena-facts">
        <div>
          <dt>Last heartbeat</dt>
          <dd title={link.lastHeartbeat ? stamp(link.lastHeartbeat) : undefined}>
            {link.lastHeartbeat ? since(link.lastHeartbeat, now) + " · " + stamp(link.lastHeartbeat) : "Never received"}
          </dd>
        </div>
        <div>
          <dt>IP address</dt>
          <dd>{link.ipAddress ?? "Unknown"}</dd>
        </div>
        <div>
          <dt>Power state</dt>
          <dd>
            {link.powerState ?? "Unknown"}
            {link.powerStateSince ? " since " + stamp(link.powerStateSince) : ""}
          </dd>
        </div>
        <div>
          <dt>Agent version</dt>
          <dd>{link.agentVersion ?? "Unknown"}</dd>
        </div>
      </dl>
    </section>
  );
}
function Live({ item, props }: { item: ArenaStation; props: Props }) {
  const session = item.session;
  if (!session) return <EmptyState title="Session information unavailable" />;
  const name = item.member?.name ?? session.member;
  return (
    <>
      <div className="row">
        <span className="avatar">{initials(name)}</span>
        <div>
          <strong>{name}</strong>
          <div>
            {item.member && (
              <span className="tier-badge" data-tier={item.member.tier}>
                {item.member.tier}
              </span>
            )}
          </div>
        </div>
      </div>
      <div className="arena-session-time">
        <SessionTimer
          ends={session.ends}
          paused={session.state === "Paused" ? session.remaining : undefined}
        />
        <small>
          {!hasLiveSessionTime(session, props.now)
            ? "Time is unavailable or expired. End this session if it is still open."
            : session.state === "Paused"
              ? "Paused"
              : "Time remaining"}
        </small>
      </div>
      <progress
        aria-label="Session time remaining"
        max={1}
        value={item.progress}
      />
      <dl className="arena-facts">
        <div>
          <dt>Playing</dt>
          <dd>{item.game ?? "Game not logged"}</dd>
        </div>
        <div>
          <dt>{props.data.liveSummary ? "Session amount (server)" : "Amount so far"}</dt>
          <dd>{money(props.data.liveSummary ? session.amount : ((usage(session) / minute) * hourly(session)) / 60)}</dd>
        </div>
      </dl>
      <div className="arena-action-grid">
        <button className="secondary" disabled={props.busy || !hasLiveSessionTime(session, props.now)} onClick={() => props.onAction("extend")}>
          Extend
        </button>
        <button
          className="secondary"
          disabled={props.busy || !hasLiveSessionTime(session, props.now)}
          onClick={() => props.onChange("pause")}
        >
          {session.state === "Paused" ? "Resume" : "Pause"}
        </button>
        {props.canDispatchCommands && <button
          className="secondary"
          onClick={() => props.onAction("transfer")}
        >
          Transfer
        </button>}
        <button className="secondary" onClick={() => props.onAction("message")}>
          Message
        </button>
        {props.canDispatchCommands && <button
          className="secondary"
          disabled={props.busy || session.awaitingCheckout}
          onClick={() => props.onChange("lock")}
        >
          {item.locked ? "Unlock" : "Lock"}
        </button>}
        <button className="primary" onClick={() => props.onAction("end")}>
          End session
        </button>
      </div>
    </>
  );
}
export function ArenaDetails(props: Props) {
  const { selected, data, stations, now } = props;
  const item = selected[0];
  const panel = useRef<HTMLElement>(null);
  const heading = useRef<HTMLHeadingElement>(null);
  const itemId = item?.id;
  const shown = useRef(itemId);
  // Keyboard users land in the panel when a station opens (on phones it is a
  // bottom sheet after every station in the tab order), and go back to the
  // station button that opened it when it closes.
  useEffect(() => {
    const previous = shown.current;
    shown.current = itemId;
    if (previous === itemId) return;
    if (itemId) {
      heading.current?.focus();
      return;
    }
    const lost = document.activeElement === document.body || !document.activeElement?.isConnected || panel.current?.contains(document.activeElement);
    if (previous && lost) {
      document.querySelector<HTMLElement>(`[data-station-opener="${CSS.escape(previous)}"], [data-arena-station="${CSS.escape(previous)}"]`)?.focus();
    }
  }, [itemId]);
  return (
    <aside
      ref={panel}
      className="arena-inspector"
      data-selected={!!item}
      aria-label="Station details"
      onKeyDown={(event) => {
        if (event.key === "Escape" && item && !event.defaultPrevented) {
          event.preventDefault();
          props.onClose();
        }
      }}
    >
      <motion.div
        key={selected.map((s) => s.id).join() || "summary"}
        className="panel stack arena-inspector-inner"
        initial={{ opacity: 0, x: 8 }}
        animate={{ opacity: 1, x: 0 }}
        transition={{ duration: 0.15 }}
      >
        <div className="row spread">
          <span className="arena-section-label">
            <Activity size={16} /> Station details
          </span>
          {item && (
            <button
              className="icon"
              aria-label="Clear station selection"
              onClick={props.onClose}
            >
              <X size={17} />
            </button>
          )}
        </div>
        {!item ? (
          <Summary data={data} stations={stations} now={now} />
        ) : selected.length > 1 ? (
          <>
            <h2 ref={heading} tabIndex={-1}>Group checkout</h2>
            <div className="row arena-chips">
              {selected.map((s) => (
                <button
                  className="secondary"
                  key={s.id}
                  onClick={() => props.onRemove(s.id)}
                  aria-label={"Remove " + stationLabel(s)}
                >
                  {stationLabel(s)} ×
                </button>
              ))}
            </div>
            <Duration value={props.hours} onChange={props.setHours} />
            {props.selection.ids.length < selected.length && (
              <small role="status">
                Some selected stations are unavailable for this slot.
              </small>
            )}
            {!data.liveSummary && <strong>
              {money(props.selection.total)} <small>including tax</small>
            </strong>}
            <button
              className="primary"
              disabled={!!data.liveSummary || props.selection.ids.length !== selected.length}
              onClick={props.onBook}
            >
              Book {selected.length} stations
            </button>
          </>
        ) : (
          <>
            <div className="row">
              <span className="arena-hero-icon">
                <StationIcon station={item} size={28} />
              </span>
              <div>
                <h2 ref={heading} tabIndex={-1}>{stationLabel(item)}</h2>
                <span className="muted">Windows PC</span>
              </div>
            </div>
            <div>
              <StatusBadge status={item.status} />
            </div>
            <Connection item={item} now={now} />
            {item.status === "Available" ? (
              <Available key={item.id} item={item} data={data} props={props} />
            ) : item.status === "In Use" ? (
              <Live item={item} props={props} />
            ) : item.status === "Reserved" ? (
              item.heldByCommand ? (
                <p>
                  Waiting for the result of a {item.heldByCommand} command on this PC. A session can start when it is
                  confirmed, or after a successful Get status.
                </p>
              ) : item.reservation ? (
                <>
                  <dl className="arena-facts">
                    <div>
                      <dt>Reserved for</dt>
                      <dd>
                        {data.members.find(
                          (m) => m.id === item.reservation?.member,
                        )?.name ?? item.reservation.member}
                      </dd>
                    </div>
                    <div>
                      <dt>Booking</dt>
                      <dd>{item.reservation.id}</dd>
                    </div>
                    <div>
                      <dt>Starts</dt>
                      <dd>
                        {new Date(bookingTime(item.reservation)).toLocaleString(
                          "en-IN",
                        )}
                      </dd>
                    </div>
                  </dl>
                  <div className="row">
                    <button
                      className="primary"
                      disabled={props.busy}
                      onClick={() => props.onReservation("check-in")}
                    >
                      Check-in
                    </button>
                    <button
                      className="secondary danger"
                      disabled={props.busy}
                      onClick={() => props.onReservation("cancel")}
                    >
                      Cancel
                    </button>
                  </div>
                </>
              ) : (
                <>
                  <p>No linked booking for this reservation.</p>
                  <button
                    className="secondary"
                    disabled={props.busy}
                    onClick={props.onStatus}
                  >
                    Clear reservation
                  </button>
                </>
              )
            ) : (
              <>
                <p>
                  {item.status === "Maintenance"
                    ? "This station is undergoing maintenance."
                    : "This station is currently offline."}
                </p>
                <small>{item.notes ?? "No staff notes recorded."}</small>
                {item.status === "Offline" && (
                  <small id={"offline-reason-" + item.id}>
                    An offline PC can't be marked available by hand.
                  </small>
                )}
                {props.canDispatchCommands ? (
                  <button
                    className="primary"
                    disabled={props.busy || item.status === "Offline"}
                    aria-describedby={item.status === "Offline" ? "offline-reason-" + item.id : undefined}
                    onClick={props.onStatus}
                  >
                    Mark as available
                  </button>
                ) : (
                  // The server only lets an owner or manager clear maintenance; do not offer a button that is refused.
                  <small>Only an Owner or Manager can return this station to service.</small>
                )}
              </>
            )}
          </>
        )}
      </motion.div>
    </aside>
  );
}
