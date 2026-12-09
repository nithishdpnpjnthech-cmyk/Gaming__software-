import { commands } from "../../../../../src/services/commands";
import { verifySessionAction } from "../../../../../src/services/session-actions";
import { apiClient } from "../../../../../src/services/api";
import { arenaApi } from "../../../services/modulesApi";
import { useSessionAction } from "../../../services/live";
import { useState, type MouseEvent } from "react";
import { useNavigate, useParams } from "react-router-dom";
import {
  FormField,
  PageHeading,
  EmptyState,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useSessionCheckout } from "../../sessions/components/EndSession";
import { ExtendForm } from "../../sessions/pages/Sessions";
import { useCafeUpdate } from "../../../services/cafe";
import {
  activeFor,
  hasLiveSessionTime,
  mayManageSessions,
  mayStartSession,
  start,
} from "../../../services/sessions";
import type { Cafe, Status } from "../../../types";

import { useAuth } from "../../../../../shared-ui/src/store";
import { useClock } from "../../../../../shared-ui/src/ui";
import {
  floorLayout,
  overlaps,
  type FloorSelection,
} from "../../../../../shared-ui/src/floor";
import { ServerLayoutEditor } from "../components/ServerLayoutEditor";
import { ServerArenaPlan } from "../components/ServerArenaPlan";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { deviceOperationsKeys } from "../../../services/device-operations";
import { layoutsApi, layoutRows } from "../../../services/layouts";
import { GroupBooking, floorStatus } from "../components/GroupBooking";

import { useToasts } from "../../../../../shared-ui/src/store";
import { ArenaPlan } from "../components/ArenaPlan";
import { ArenaDetails } from "../components/ArenaDetails";
import { ArenaViews } from "../components/ArenaViews";
import { StartForm } from "../../sessions/components/StartForm";
import { PendingPcReviewPanel } from "../../device-operations";
import {
  bookingTime,
  heartbeatLate,
  stationLabel,
  statuses,
  type ArenaStation,
} from "../components/arena";
import "../arena.css";
const viewNames = ["Floor Plan", "Cards", "List"] as const;
export function Floor({ data }: { data: Cafe }) {
  const navigate = useNavigate();
  const { stationId: id = "" } = useParams();
  const setId = (value: string) =>
    navigate(value ? "/floor/" + value : "/floor");
  const [group, setGroup] = useState<FloorSelection | null>(null);
  const [editing, setEditing] = useState(false);
  // The database is the source of truth for layouts. The choice of layout is
  // only kept for this page visit; without one the first saved layout is shown.
  const [chosenLayout, setChosenLayout] = useState("");
  const serverLayouts = useQuery({ queryKey: ["server-layouts"], queryFn: layoutsApi.list, enabled: !!data.liveSummary });
  const selectedLayout = serverLayouts.data?.some(l => l.id === chosenLayout) ? chosenLayout : (serverLayouts.data?.[0]?.id ?? "");
  const serverLayout = useQuery({ queryKey: ["server-layout", selectedLayout], queryFn: () => layoutsApi.get(selectedLayout), enabled: !!data.liveSummary && !!selectedLayout });
  const [view, setView] = useState<(typeof viewNames)[number]>(() =>
    window.matchMedia("(max-width: 680px)").matches ? "Cards" : "Floor Plan",
  );
  const [status, setStatus] = useState<Status | "All">("All");
  const [slot, setSlot] = useState("");
  const [hours, setHours] = useState(1);
  const [extra, setExtra] = useState<string[]>([]);
  const notify = useToasts((s) => s.notify);
  const role = useAuth((s) => s.user?.role);
  // Matches the server: only SUPER_ADMIN (Owner) and ADMIN (Manager) may edit layouts.
  const canEditLayout = !!data.liveSummary && (role === "Owner" || role === "Manager");
  const canStart = mayStartSession(role);
  const now = useClock();
  const [action, setAction] = useState("");
  const [starting, setStarting] = useState(false);
  const openCheckout = useSessionCheckout((s) => s.open);
  const stop = (sessionId: string) => openCheckout([sessionId]);
  const { save, busy: localBusy } = useCafeUpdate();
  const cache = useQueryClient();
  const { run, busy: liveBusy } = useSessionAction();
  const busy = localBusy || liveBusy;
  const station = data.stations.find((s) => s.id === id);
  const session = activeFor(data, id);
  const close = () => setAction("");
  function change(operation: "pause" | "lock") {
    if (!station || !session) return;
    if (operation === "lock") {
      if (!canStart || busy) return;
      void run(async () => {
        const result = await commands.dispatch({
          deviceId: station.id, commandType: station.locked ? "UNLOCK" : "LOCK",
          reason: "Floor operator action", expirySeconds: 300,
        });
        void cache.invalidateQueries({ queryKey: deviceOperationsKeys.history });
        const status = result.commandStatus;
        notify(result.errorMessage || (status === "PENDING" ? "Command queued."
          : status === "DISPATCHED" ? "Dispatch attempted. Check command history for the device outcome."
          : status ? `Server reported ${status}. Check command history for details.`
          : "Dispatch outcome unavailable. Check command history."));
      }, close);
      return;
    }
    if (!mayManageSessions() || !hasLiveSessionTime(session)) return;
    const action = session.state === "Paused" ? "resume" : "pause";
    void run(async () => {
      await verifySessionAction(session.id, action);
      return apiClient.post("/sessions/" + session.id + "/" + action);
    }, close);
  }

  const zones = serverLayout.data ? layoutRows(serverLayout.data, data.stations.map(s => s.id)) : data.floorLayout ?? floorLayout(data.stations);
  const zoneByStation = new Map(
    zones.flatMap((zone) =>
      zone.rows.flatMap((row) => row.seats.map((id) => [id, zone] as const)),
    ),
  );
  const relevantBookings = data.bookings
    .filter((b) => b.state === "Confirmed")
    .sort((a, b) => bookingTime(a) - bookingTime(b));
  const slotStart = slot ? Date.parse(slot) : now;
  const items: ArenaStation[] = data.stations.map((station) => {
    const session = activeFor(data, station.id);
    const remaining = session
      ? session.state === "Paused"
        ? (session.remaining ?? 0)
        : Math.max(0, session.ends - now)
      : 0;
    const progress = session
      ? Math.min(
          1,
          remaining /
            Math.max(1, session.plannedMs ?? session.ends - session.started),
        )
      : 0;
    const state = floorStatus(data, station.id, slot, hours);
    const bookings = relevantBookings.filter((b) => b.station === station.id);
    const reservation =
      bookings.find((b) =>
        overlaps(slotStart, hours, bookingTime(b), b.hours ?? 1),
      ) ?? bookings.find((b) => bookingTime(b) >= now);
    const games = data.games.filter(
      (g) => g.platform === station.type && g.status === "Installed",
    );
    return {
      ...station,
      status: state,
      zone: zoneByStation.get(station.id),
      session,
      member: data.members.find((m) => m.id === session?.member),
      reservation,
      remaining,
      progress,
      late: heartbeatLate({ ...station, status: state }, now),
      game:
        session && games.length
          ? games[Math.abs(session.started) % games.length]?.name
          : undefined,
    };
  });
  const selectedIds = id ? [id, ...extra.filter((value) => value !== id)] : [];
  const selected = selectedIds.flatMap((value) =>
    items.filter((s) => s.id === value),
  );
  const selectionItems = selected.filter((s) => s.status === "Available");
  const seatPrices = Object.fromEntries(
    selectionItems.map((s) => [s.id, (s.zone?.rate ?? 0) * hours]),
  );
  const subtotal = Object.values(seatPrices).reduce((a, b) => a + b, 0);
  const selection: FloorSelection = {
    ids: selectionItems.map((s) => s.id),
    labels: selectionItems.map(stationLabel),
    seatPrices,
    subtotal,
    hours,
    slot,
    total: Math.round(subtotal * (100 + data.settings.tax)) / 100,
  };
  // Every floor station is a registered Windows PC, so there is no type filter.
  const typed = items;
  const visible = typed.filter((s) => status === "All" || s.status === status);
  function clear() {
    setExtra([]);
    setId("");
  }
  function pick(value: string, event?: MouseEvent) {
    if (
      !(
        event &&
        (event.shiftKey || event.ctrlKey || event.metaKey)
      ) ||
      !id
    ) {
      setExtra([]);
      setId(value);
      return;
    }
    if (selectedIds.includes(value)) {
      remove(value);
      return;
    }
    if (selectedIds.length >= 10) {
      notify("Choose up to 10 stations for a group.");
      return;
    }
    if (
      selected.some((s) => s.status !== "Available") ||
      items.find((s) => s.id === value)?.status !== "Available"
    ) {
      notify("Group bookings require available stations.");
      return;
    }
    setExtra([...extra, value]);
  }
  function remove(value: string) {
    const rest = selectedIds.filter((s) => s !== value);
    setExtra(rest.slice(1));
    if (value === id) setId(rest[0] ?? "");
  }
  function markAvailable() {
    if (data.liveSummary) {
      if (station?.status === "Offline") {
        notify("Offline devices cannot be marked available manually.");
        return;
      }
      if (session) {
        notify("Cannot clear maintenance while a session is active.");
        return;
      }
      void run(() => apiClient.patch(`/devices/${id}/maintenance`, { isMaintenance: false }), () => notify("Maintenance mode cleared."));
      return;
    }
    save((d) => {
      const target = d.stations.find((s) => s.id === id);
      if (!target || activeFor(d, id))
        throw new Error("That station has an active session.");
      target.status = "Available";
      target.notes = undefined;
    }, "Station is available.");
  }
  function reservationAction(operation: "check-in" | "cancel") {
    const bookingId = selected[0]?.reservation?.id;
    save(
      (d) => {
        const booking = d.bookings.find(
          (b) => b.id === bookingId && b.state === "Confirmed",
        );
        const target = d.stations.find((s) => s.id === id);
        if (!booking || !target)
          throw new Error("This reservation has changed.");
        if (operation === "cancel") {
          booking.state = "Cancelled";
          if (target.status === "Reserved") target.status = "Available";
          return;
        }
        const duration = booking.hours ?? 1;
        if (
          bookingTime(booking) > Date.now() + 30 * 60000 ||
          bookingTime(booking) + duration * 3600000 <= Date.now()
        )
          throw new Error(
            "Check-in opens 30 minutes before the reservation and closes when it ends.",
          );
        if (
          d.bookings.some(
            (b) =>
              b.id !== booking.id &&
              b.station === id &&
              b.state === "Confirmed" &&
              overlaps(Date.now(), duration, bookingTime(b), b.hours ?? 1),
          )
        )
          throw new Error("Another reservation overlaps this session.");
        start(
          d,
          id,
          booking.member,
          duration * 60,
          "Prepaid",
          (zoneByStation.get(id)?.rate ?? 0) * duration,
        );
        booking.state = "Checked in";
      },
      operation === "cancel" ? "Reservation cancelled." : "Player checked in.",
      () => {
        if (operation === "check-in") setSlot("");
      },
    );
  }
  return (
    <div className="arena-page stack">
      <PageHeading
        title="Live floor map"
        description="Live stations and sessions from the server."
        actions={
          canEditLayout && !editing && (
            <button className="secondary" onClick={() => setEditing(true)}>
              Floor layout editor
            </button>
          )
        }
      />
      {editing ? (
        <ServerLayoutEditor selectedId={selectedLayout} onSelect={setChosenLayout} close={() => setEditing(false)} />
      ) : (
        <>
          {data.liveSummary && <div className="row">
            {serverLayouts.isError ? <p role="alert">Saved layouts could not be loaded, so PCs are shown in default order. <button onClick={() => void serverLayouts.refetch()}>Retry</button></p> : <label>Server layout <select value={selectedLayout} onChange={e => setChosenLayout(e.target.value)}><option value="">{serverLayouts.data?.length ? "Choose a layout" : "No server layout"}</option>{serverLayouts.data?.map(l => <option key={l.id} value={l.id}>{l.name}</option>)}</select></label>}
            {serverLayout.isError && <p role="alert">The selected layout could not be loaded, so PCs are shown in default order. <button onClick={() => void serverLayout.refetch()}>Retry</button></p>}
            {serverLayouts.isSuccess && !serverLayouts.data.length && <span>No floor layout has been saved yet, so PCs are shown in default order.{canEditLayout ? " Open the floor layout editor to create one." : ""}</span>}
          </div>}
          <PendingPcReviewPanel />
          <section
            className="panel arena-toolbar stack"
            aria-label="Floor controls"
          >
            <div className="row spread">
              <div
                className="row arena-live-stats"
                aria-label="Live station counts"
              >
                {statuses.map((state) => (
                  <span key={state} data-state={state}>
                    <i /> {state}{" "}
                    <strong>
                      {
                        data.stations.filter(
                          (s) => floorStatus(data, s.id, "", 1) === state,
                        ).length
                      }
                    </strong>
                  </span>
                ))}
              </div>
              <div className="row arena-chips" aria-label="View mode">
                {viewNames.map((value) => (
                  <button
                    key={value}
                    className="secondary"
                    aria-pressed={view === value}
                    onClick={() => setView(value)}
                  >
                    {value}
                  </button>
                ))}
              </div>
            </div>
            <div className="row arena-chips" aria-label="Station status filter">
              {(["All", ...statuses] as const).map((value) => (
                <button
                  key={value}
                  className="secondary"
                  aria-pressed={status === value}
                  onClick={() => setStatus(value)}
                >
                  {value === "All" ? "All statuses" : value}{" "}
                  <span>
                    {value === "All"
                      ? typed.length
                      : typed.filter((s) => s.status === value).length}
                  </span>
                </button>
              ))}
            </div>
          </section>
          <div className="arena-main">
            <div className="arena-primary stack">
              {!data.stations.length ? (
                <section className="panel">
                  <EmptyState
                    title="No PCs registered"
                    detail="Only approved Windows PCs running the client agent appear here. Approve a PC in Devices to add it to the floor."
                  />
                </section>
              ) : view === "Floor Plan" ? (
                visible.length ? (
                  serverLayout.data ? <ServerArenaPlan layout={serverLayout.data} stations={visible} selected={selectedIds} onPick={pick} onStop={stop} /> : <ArenaPlan
                    zones={zones}
                    stations={visible}
                    selected={selectedIds}
                    onPick={pick}
                    onStop={stop}
                  />
                ) : (
                  <section className="panel">
                    <EmptyState
                      title="No stations match these filters"
                      detail="Clear a filter to see the arena."
                    />
                  </section>
                )
              ) : (
                <ArenaViews
                  view={view}
                  items={visible}
                  selected={selectedIds}
                  onPick={pick}
                  onOpen={pick}
                  onStop={stop}
                />
              )}
              <small>
                Shift- or Ctrl-click available stations to create a group.
              </small>
            </div>
            <ArenaDetails
              data={data}
              stations={items}
              selected={selected}
              selection={selection}
              hours={hours}
              setHours={setHours}
              now={now}
              busy={busy}
              onClose={clear}
              onRemove={remove}
              onBook={() => {
                if (data.liveSummary) {
                  navigate(id ? `/bookings?deviceId=${id}` : "/bookings");
                  return;
                }
                if (slot && Date.parse(slot) <= Date.now()) {
                  notify("Choose a future booking slot.");
                  return;
                }
                setGroup(selection);
              }}
              onStart={canStart ? () => setStarting(true) : undefined}
              canDispatchCommands={canStart}
              onAction={(next) => {
                if (next === "end" && session) {
                  stop(session.id);
                  return;
                }
                setAction(next);
              }}
              onChange={change}
              onStatus={markAvailable}
              onReservation={reservationAction}
            />
          </div>
        </>
      )}
      {group && (
        <GroupBooking
          data={data}
          selection={group}
          close={() => setGroup(null)}
          done={() => {
            setGroup(null);
            clear();
          }}
        />
      )}
      {canStart && starting && <StartForm data={data} station={id} close={() => setStarting(false)} />}
      {action === "extend" && session && (
        <ExtendForm session={session} close={close} />
      )}{" "}
      {action === "transfer" && (
        <RecordForm
          title="Transfer session"
          close={close}
          busy={busy}
          submit={(v) => {
            if (data.liveSummary && session) {
              void run(
                () => arenaApi.transfer(session.id, String(v.station)),
                () => {
                  notify("Session transferred.");
                  close();
                  setId(String(v.station));
                },
              );
              return;
            }
            save(
              (d) => {
                const from = d.stations.find((s) => s.id === id);
                const to = d.stations.find((s) => s.id === v.station);
                const current = activeFor(d, id);
                if (!from || !to || !current || to.status !== "Available")
                  throw new Error("Select an available destination.");
                current.station = to.id;
                from.status = "Available";
                to.status = "In Use";
                to.locked = from.locked;
                from.locked = false;
              },
              "Session transferred",
              () => {
                close();
                setId(String(v.station));
              },
            );
          }}
        >
          <FormField label="New station">
            <select name="station" required>
              <option value="">Choose a station</option>
              {data.stations
                .filter((s) => s.status === "Available")
                .map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
            </select>
          </FormField>
        </RecordForm>
      )}
      {action === "message" && (
        <RecordForm
          title="Message player"
          label="Send message"
          close={close}
          busy={busy}
          submit={(v) => {
            if (data.liveSummary) {
              void run(async () => {
                const res = await arenaApi.sendMessage(id, String(v.message));
                notify(res.deliveryStatus === "DELIVERED" ? "Message delivered to station." : `Delivery failed: ${res.failureReason ?? "Station offline"}`);
              }, close);
              return;
            }
            save(
              (d) => {
                d.notices.unshift({
                  id: crypto.randomUUID(),
                  title: "Message to " + station?.name,
                  detail: String(v.message),
                  read: false,
                });
              },
              "Station message sent",
              close,
            );
          }}
        >
          <FormField label="Message">
            <textarea name="message" maxLength={240} required />
          </FormField>
        </RecordForm>
      )}
    </div>
  );
}
