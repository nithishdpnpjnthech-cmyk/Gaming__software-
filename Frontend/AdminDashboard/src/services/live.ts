import { deviceOperationsKeys } from "./device-operations";
import { useToasts } from "../../../shared-ui/src/store";
import { useEffect, useRef, useState } from "react";
import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import type { HubConnection } from "@microsoft/signalr";
import { getSignalRConnection, paymentEvents, startSignalR, subscribeSignalRState } from "../../../src/services/signalr";
import { apiClient } from "../../../src/services/api";
import { readApiError, sessionActionError } from "../../../src/services/api-error";
import type { DashboardSummary, Device, GamingSession } from "../../../src/types";
import type { Cafe, Session, StationType } from "../types";
import { floorLayout } from "../../../shared-ui/src/floor";
import axios from "axios";
import { deadlineFrom, steadyDeadline } from "../../../src/services/session-clock";

/** Shared with the Session manager page, which lists the same requests. */
export const pendingExtensionsKey = ["session-manager", "extensions"] as const;

/** Events that change what the dashboard shows and need a reload of the live data. */
export const refreshEvents = [
  "DeviceConnected",
  "DeviceDisconnected",
  "DeviceStatusChanged",
  "DeviceMaintenanceChanged",
  "CommandAcknowledged",
  "ExtensionRequestReceived",
  "ExtensionReviewed",
  "KioskStateUpdated",
  ...paymentEvents,
];
/** Reloads are at most this often, however many events arrive. */
export const REFRESH_EVERY_MS = 3000;

type HeartbeatEvent = { deviceId?: string; timestamp?: string };
type ActiveSessionEvent = {
  id: string;
  sessionStatus?: string;
  remainingSeconds?: number;
  allocatedDurationMinutes?: number;
};

/**
 * A heartbeat only moves the station's "last heartbeat" time, so patch it into the
 * cached data instead of reloading six endpoints. Reload only when the heartbeat
 * changes what the floor shows (unknown station, or an offline station came back).
 */
export function applyHeartbeat(cafe: Cafe, event: HeartbeatEvent): { cafe: Cafe; refresh: boolean } {
  const station = cafe.stations.find(s => s.id === event.deviceId);
  if (!station) return { cafe, refresh: true };
  const time = event.timestamp ? Date.parse(event.timestamp) : Date.now();
  const lastHeartbeat = Number.isNaN(time) ? Date.now() : time;
  const refresh = station.status === "Offline" || station.connection?.online === false;
  return {
    refresh,
    cafe: {
      ...cafe,
      stations: cafe.stations.map(s => s.id === station.id
        ? { ...s, connection: { ...(s.connection ?? { online: true }), online: true, lastHeartbeat } }
        : s),
    },
  };
}

/**
 * The server re-sends every active session every 2 s (ActiveSessionsUpdated). Timers are
 * patched from it straight away, so pause, resume and extend show without a reload and the
 * floor counts the same time as the PC. A full reload is only asked for when a session
 * started, ended, was paused/resumed or got more minutes (amounts and station status change).
 * A session the server no longer lists is shown as ended at once.
 */
export function applyActiveSessions(cafe: Cafe, active: ActiveSessionEvent[], receivedAt = Date.now()): { cafe: Cafe; refresh: boolean } {
  const live = new Map(active
    .filter(next => next && (next.sessionStatus === "ACTIVE" || next.sessionStatus === "PAUSED"))
    .map(next => [next.id, next]));
  const shown = cafe.sessions.filter(s => s.state !== "Ended");
  let refresh = shown.length !== live.size || shown.some(s => !live.has(s.id));
  let touched = false;
  const sessions = cafe.sessions.map(mine => {
    if (mine.state === "Ended") return mine;
    const next = live.get(mine.id);
    if (!next) {
      touched = true;
      return { ...mine, state: "Ended" as const, remaining: 0 };
    }
    const state = next.sessionStatus === "PAUSED" ? "Paused" as const : "Active" as const;
    const plannedMs = typeof next.allocatedDurationMinutes === "number" ? next.allocatedDurationMinutes * 60_000 : mine.plannedMs;
    if (state !== mine.state || plannedMs !== mine.plannedMs) refresh = true;
    const deadline = deadlineFrom(next.remainingSeconds, receivedAt);
    if (!Number.isFinite(deadline)) return mine;
    const ends = state === mine.state ? steadyDeadline(mine.ends, deadline) : deadline;
    const remaining = deadline - receivedAt;
    if (state === mine.state && ends === mine.ends && (state === "Active" || remaining === mine.remaining) && plannedMs === mine.plannedMs) return mine;
    touched = true;
    return { ...mine, state, ends, remaining, plannedMs };
  });
  return { cafe: touched ? { ...cafe, sessions } : cafe, refresh };
}

/** Runs `run` soon after the first call, then at most once per `wait` ms. */
export function throttle(run: () => void, wait: number, lead = 300) {
  let timer: number | undefined;
  let last = -Infinity;
  const schedule = () => {
    if (timer !== undefined) return;
    timer = window.setTimeout(() => {
      timer = undefined;
      last = Date.now();
      run();
    }, Math.max(lead, last + wait - Date.now()));
  };
  schedule.cancel = () => window.clearTimeout(timer);
  return schedule;
}

type SharedLifecycle = { subscribe: (listener: (state: string) => void) => () => void; start: () => Promise<void> };
export function subscribeToLiveUpdates(hub: HubConnection, cache: QueryClient, setState: (state: string) => void, lifecycle?: SharedLifecycle) {
    let disposed = false;
    let refreshTimer: number | undefined;
    let refreshInventory = false;
    let refreshLayout = false;
    let recoveringConnection = false;
    const invalidate = () => {
      if (disposed || refreshTimer !== undefined) return;
      refreshTimer = window.setTimeout(() => {
        refreshTimer = undefined;
        if (disposed) return;
        if (refreshInventory) { refreshInventory = false; void cache.invalidateQueries({ queryKey: deviceOperationsKeys.devices }); }
        if (refreshLayout) {
          refreshLayout = false;
          void cache.invalidateQueries({ queryKey: ["server-layouts"] });
          void cache.invalidateQueries({ queryKey: ["server-layout"] });
        }
        void cache.invalidateQueries({ queryKey: ["cafe"] });
      }, 1000);
    };
    const invalidateDevices = () => { if (!disposed) { refreshInventory = true; invalidate(); } };
    const invalidateLayout = () => { if (!disposed) { refreshLayout = true; invalidate(); } };
    const invalidateEnrollment = () => {
      if (disposed) return;
      void cache.invalidateQueries({ queryKey: deviceOperationsKeys.pending });
      void cache.invalidateQueries({ queryKey: deviceOperationsKeys.devices });
      invalidate();
    };
    // A command's outcome is what the administrator is watching for: it does not wait for the page reload below.
    const reloadHistory = throttle(() => { if (!disposed) void cache.invalidateQueries({ queryKey: deviceOperationsKeys.history }); }, 500, 100);
    const invalidateCommandHistory = () => {
      if (disposed) return;
      reloadHistory();
      invalidate();
    };
    const invalidateExtensionRequests = () => {
      if (!disposed) void cache.invalidateQueries({ queryKey: pendingExtensionsKey });
    };
    // The request list is small and reloads at once; the page reload follows on the usual schedule.
    const onExtensionEvent = () => { invalidateExtensionRequests(); invalidate(); };
    const extensionEvents = ["ExtensionRequestReceived", "ExtensionReviewed"];
    const onHeartbeat = (event: HeartbeatEvent) => {
      let reload = false;
      if (typeof cache.setQueriesData !== "function") { invalidateDevices(); return; }
      cache.setQueriesData<Cafe>({ queryKey: ["cafe"] }, data => {
        if (!data) return data;
        const result = applyHeartbeat(data, event ?? {});
        reload ||= result.refresh;
        return result.cafe;
      });
      if (reload) invalidateDevices();
    };
    const onActiveSessions = (active: ActiveSessionEvent[]) => {
      if (disposed || !Array.isArray(active)) return;
      let reload = false;
      const receivedAt = Date.now();
      cache.setQueriesData<Cafe>({ queryKey: ["cafe"] }, data => {
        if (!data) return data;
        const result = applyActiveSessions(data, active, receivedAt);
        reload ||= result.refresh;
        return result.cafe;
      });
      if (reload) invalidate();
    };
    const change = (value: string) => { if (!disposed) setState(value); };
    const presence = ["DeviceConnected", "DeviceDisconnected", "DeviceStatusChanged"];
    const reloadOnly = refreshEvents.filter(event => !presence.includes(event) && event !== "CommandAcknowledged" && !extensionEvents.includes(event));
    reloadOnly.forEach(event => hub.on(event, invalidate));
    hub.on("CommandAcknowledged", invalidateCommandHistory);
    extensionEvents.forEach(event => hub.on(event, onExtensionEvent));
    presence.forEach(event => hub.on(event, invalidateDevices));
    hub.on("DeviceEnrollmentChanged", invalidateEnrollment);
    hub.on("LayoutChanged", invalidateLayout);
    hub.on("HeartbeatReceived", onHeartbeat);
    hub.on("ActiveSessionsUpdated", onActiveSessions);
    const stateChanged = (value: string) => {
      if (disposed) return;
      change(value);
      if (value === "Reconnecting" || value === "Offline") recoveringConnection = true;
      if (value === "Connected") {
        if (recoveringConnection) { invalidateCommandHistory(); invalidateExtensionRequests(); }
        recoveringConnection = false;
        // Reload the authoritative session state after a (re)connect; timers re-anchor to it.
        void cache.invalidateQueries({ queryKey: ["session-manager", "active"] });
        invalidateEnrollment();
      }
    };
    let unsubscribe: (() => void) | undefined;
    if (lifecycle) unsubscribe = lifecycle.subscribe(stateChanged);
    else {
      hub.onreconnecting(() => stateChanged("Reconnecting"));
      hub.onreconnected(() => stateChanged("Connected"));
      hub.onclose(() => stateChanged("Offline"));
    }
    const start = async () => {
      if (disposed) return;
      if (lifecycle) { await lifecycle.start(); return; }
      if (hub.state !== "Disconnected") return;
      try { await hub.start(); stateChanged("Connected"); } catch { stateChanged("Offline"); }
    };
    void start();
    const retry = window.setInterval(() => void start(), 15000);
    return () => {
      disposed = true;
      window.clearInterval(retry);
      if (refreshTimer !== undefined) window.clearTimeout(refreshTimer);
      reloadOnly.forEach(event => hub.off(event, invalidate));
      hub.off("CommandAcknowledged", invalidateCommandHistory);
      reloadHistory.cancel();
      extensionEvents.forEach(event => hub.off(event, onExtensionEvent));
      presence.forEach(event => hub.off(event, invalidateDevices));
      hub.off("DeviceEnrollmentChanged", invalidateEnrollment);
      hub.off("LayoutChanged", invalidateLayout);
      hub.off("HeartbeatReceived", onHeartbeat);
      hub.off("ActiveSessionsUpdated", onActiveSessions);
      unsubscribe?.();
    };
}
export function useLiveUpdates() {
  const cache = useQueryClient();
  const [state, setState] = useState("Connecting");
  useEffect(() => subscribeToLiveUpdates(getSignalRConnection(), cache, setState,
    { subscribe: subscribeSignalRState, start: () => startSignalR() }), [cache]);
  return state;
}

type Customer = { id: string; name: string; phone: string | null; isActive: boolean; createdAtUtc: string };
const epoch = (iso?: string) => { const ms = iso ? Date.parse(iso) : NaN; return Number.isNaN(ms) ? undefined : ms; };

// Station rows from /api/stations. A station links one approved device to its floor name and type.
interface StationRecord {
  id: string;
  deviceId: string | null;
  code: string;
  displayName: string;
  stationType: string;
  isActive: boolean;
}

// Only Windows PCs running the client agent can register, so every floor station is a PC.
// Old PS5/XBOX/VIP station rows stay in the database unchanged; the floor just shows them as PCs.
export function floorType(_stationType?: string): StationType {
  return "PC";
}

export function mergeSessionReads(history: GamingSession[], active: GamingSession[]): GamingSession[] {
  const isActive = (session: GamingSession) => session.sessionStatus === "ACTIVE" || session.sessionStatus === "PAUSED";
  const isTerminal = (session: GamingSession) =>
    session.sessionStatus === "COMPLETED" || session.sessionStatus === "CANCELLED" || session.sessionStatus === "TERMINATED";
  const sessions = new Map(history.filter(session => !isActive(session)).map(session => [session.id, session]));
  for (const session of active) {
    const historical = sessions.get(session.id);
    if (isActive(session) && (!historical || !isTerminal(historical))) sessions.set(session.id, session);
  }
  return [...sessions.values()];
}

interface ApiBookingDto {
  id: string;
  customerId: string;
  customer?: { name: string };
  deviceId: string;
  startTimeUtc: string;
  durationMinutes: number;
  status: string;
}

interface ApiGameDto {
  id: string;
  title: string;
  category: string;
  publisher?: string | null;
  isAvailable: boolean;
}

interface ApiCustomerBenefitDto {
  customerId: string;
  walletBalance: number;
  remainingMinutes: number;
  tierName: string;
}

function toLocalBookingDateTime(startTimeUtc: string): { date: string; time: string } {
  const dt = new Date(startTimeUtc);
  if (!Number.isFinite(dt.getTime())) return { date: "1970-01-01", time: "00:00:00" };
  const pad = (n: number) => String(n).padStart(2, "0");
  return {
    date: `${dt.getFullYear()}-${pad(dt.getMonth() + 1)}-${pad(dt.getDate())}`,
    time: `${pad(dt.getHours())}:${pad(dt.getMinutes())}:${pad(dt.getSeconds())}`,
  };
}

export async function loadLiveCafe(data: Cafe): Promise<Cafe> {
  // Games and bookings are independently useful dashboard modules. They do not
  // make the operational floor unavailable if an older server lacks a route,
  // but a failed read remains distinguishable from a genuinely empty list.
  const optionalList = <T,>(path: string) => apiClient.get<T[]>(path)
    .then(response => ({ items: Array.isArray(response.data) ? response.data : [] as T[], unavailable: false }))
    .catch(() => ({ items: [] as T[], unavailable: true }));
  const [devices, sessions, active, customers, summary, payments, settings, stationList, serverBookings, serverGames, benefits] = await Promise.all([
    apiClient.get<Device[]>("/devices"),
    apiClient.get<GamingSession[]>("/sessions", { params: { limit: 100 } }),
    apiClient.get<GamingSession[]>("/sessions/active"),
    apiClient.get<Customer[]>("/customers", { params: { limit: 100 } }),
    apiClient.get<DashboardSummary>("/dashboard"),
    apiClient.get<{ time: string; amount: number }[]>("/dashboard/session-payments"),
    // Only used to warn when the GST rate is missing; a failure here must not hide the dashboard.
    apiClient.get<Record<string, string>>("/settings").catch(() => ({ data: undefined })),
    // Older servers have no stations API; the floor then falls back to device names.
    apiClient.get<StationRecord[]>("/stations").catch(() => ({ data: [] as StationRecord[] })),
    optionalList<ApiBookingDto>("/bookings"),
    optionalList<ApiGameDto>("/games"),
    apiClient.get<ApiCustomerBenefitDto[]>("/customers/benefits/summary").catch(() => ({ data: [] as ApiCustomerBenefitDto[] })),
  ]);
  const liveBookings: Cafe["bookings"] = serverBookings.items.map((b) => {
    const { date, time } = toLocalBookingDateTime(b.startTimeUtc);
    return {
      id: b.id,
      station: b.deviceId,
      member: b.customer?.name || b.customerId,
      date,
      time,
      hours: Math.max(0.25, Math.round((b.durationMinutes / 60) * 100) / 100),
      state: b.status === "CANCELLED" ? "Cancelled" : b.status === "CONVERTED" ? "Checked in" : "Confirmed",
    };
  });
  const liveGames: Cafe["games"] = serverGames.items.map((game) => ({
    id: game.id,
    name: game.title,
    category: game.category,
    platform: game.publisher?.trim() || "PC",
    status: game.isAvailable ? "Available" : "Unavailable",
    color: game.isAvailable ? "#f43f5e" : "#64748b",
  }));
  const benefitByCustomer = new Map(
    (Array.isArray(benefits.data) ? benefits.data : []).map((b) => [b.customerId, b]),
  );
  const stationByDevice = new Map(
    (Array.isArray(stationList.data) ? stationList.data : [])
      .filter(station => station.isActive && station.deviceId)
      .map(station => [station.deviceId as string, station]),
  );
  // Only /sessions/active decides membership; terminal history stays terminal.
  const all = mergeSessionReads(sessions.data, active.data);
  // Count down from the server's remainingSeconds, not endTimeUtc: the browser clock may differ from the server and the PC.
  const receivedAt = Date.now();
  const shownById = new Map(data.sessions.map(session => [session.id, session]));
  const maintenanceStations = new Set((summary.data.devices ?? []).filter(device => device.isInMaintenance).map(device => device.id));
  const records: Session[] = all.map(session => {
    const state = session.sessionStatus === "ACTIVE" ? "Active" : session.sessionStatus === "PAUSED" ? "Paused" : "Ended";
    const deadline = state === "Ended" ? NaN : deadlineFrom(session.remainingSeconds, receivedAt);
    const shown = shownById.get(session.id);
    return {
      id: session.id,
      station: session.deviceId,
      member: session.customerName,
      started: Date.parse(session.startTimeUtc ?? session.createdAt),
      ends: Number.isFinite(deadline)
        ? (shown?.state === state ? steadyDeadline(shown.ends, deadline) : deadline)
        : Date.parse(session.endTimeUtc ?? session.actualEndTimeUtc ?? session.createdAt),
      plannedMs: Number.isFinite(session.allocatedDurationMinutes) ? session.allocatedDurationMinutes * 60_000 : undefined,
      mode: "Prepaid",
      state,
      remaining: Math.max(0, session.remainingSeconds) * 1000,
      amount: session.totalAmount,
    };
  });
  const stations: Cafe["stations"] = devices.data.filter(device => device.registrationStatus === "APPROVED").map(device => ({
    id: device.id,
    name: stationByDevice.get(device.id)?.displayName || device.displayName || device.deviceCode,
    type: floorType(stationByDevice.get(device.id)?.stationType),
    status: (device.isMaintenance || maintenanceStations.has(device.id)) ? "Maintenance" : !device.isOnline ? "Offline" : records.some(s => s.station === device.id && s.state !== "Ended") ? "In Use" : device.heldByCommand ? "Reserved" : "Available",
    heldByCommand: device.heldByCommand ?? undefined,
    adminLocked: !!device.adminLocked,
    connection: {
      online: device.isOnline === true,
      lastHeartbeat: epoch(device.status?.lastSeenAt),
      ipAddress: device.status?.lastIpAddress || undefined,
      powerState: device.status?.reportedPowerState || undefined,
      powerStateSince: epoch(device.status?.lastStatusChangeAt),
      agentVersion: device.agentVersion || undefined,
    },
  }));
  const stationIds = new Set(stations.map(station => station.id));
  const saved = data.floorLayout ?? [];
  const assigned = new Set(saved.flatMap(zone => zone.rows.flatMap(row => row.seats.filter((id): id is string => id !== null && stationIds.has(id)))));
  const layout = saved.map(zone => ({ ...zone, rows: zone.rows.map(row => ({ ...row, seats: row.seats.map(id => id && stationIds.has(id) ? id : null) })) }));
  const unassigned = stations.filter(station => !assigned.has(station.id));
  const serverSettings = settings.data && typeof settings.data === "object" && !Array.isArray(settings.data)
    ? settings.data
    : undefined;
  // Settings values are stored JSON encoded ("\"Cafe\"", "\"18\"").
  const setting = (key: string) => serverSettings?.[key]?.replace(/"/g, "").trim();
  const taxText = setting("billing.tax_percent");
  const taxPercent = taxText ? Number(taxText) : NaN;
  return {
    ...data,
    // Only server values; never fall back to settings kept in the browser.
    settings: {
      business: setting("cafe_name") || "",
      hours: "", coupon: "", discount: 0, stationGroups: "", alerts: false,
      tax: Number.isFinite(taxPercent) ? taxPercent : 0,
    },
    liveSummary: summary.data,
    // undefined = unknown (settings could not be read); false = no rate, sessions cannot be priced.
    taxRateSet: settings.data && typeof settings.data === "object" && !Array.isArray(settings.data)
      ? !!settings.data["billing.tax_percent"]?.trim()
      : undefined,
    sessionPayments: payments.data.map(payment => ({ time: Date.parse(payment.time), amount: payment.amount })),
    // Never mix browser-local demo records into a live snapshot.
    games: liveGames,
    gamesUnavailable: serverGames.unavailable,
    notices: [],
    bookings: liveBookings,
    bookingsUnavailable: serverBookings.unavailable,
    menu: [],
    orders: [],
    staff: [],
    tournaments: [],
    plans: [],
    invoices: [],
    expenses: [],
    shifts: [],
    audit: [],
    activity: [],
    activityTimes: [],
    lastBackup: undefined,
    stations,
    floorLayout: [...layout, ...floorLayout(unassigned).filter(zone => zone.rows.length > 0).map(zone => ({ ...zone, id: `live-${zone.id}` }))],
    sessions: records,
    members: customers.data.map(customer => {
      const benefit = benefitByCustomer.get(customer.id);
      return {
        id: customer.id,
        name: customer.name,
        phone: customer.phone ?? "",
        banned: !customer.isActive,
        wallet: benefit?.walletBalance ?? 0,
        points: benefit?.remainingMinutes ?? 0,
        tier: benefit?.tierName ?? "Standard",
        joined: Date.parse(customer.createdAtUtc),
      };
    }),
  };
}

export function useSessionAction() {
  const cache = useQueryClient();
  const notify = useToasts(s => s.notify);
  const [busy, setBusy] = useState(false);
  const submitting = useRef(false);
  async function act(path: string, payload?: object, onSuccess?: () => void) {
    return run(() => apiClient.post(path, payload), onSuccess, path);
  }
  async function run(request: () => Promise<unknown>, onSuccess?: () => void, path?: string) {
    setBusy(true);
    try {
      await request();
      void cache.invalidateQueries({ queryKey: ["cafe"] });
      void cache.invalidateQueries({ queryKey: ["session-manager"] });
      onSuccess?.();
    } catch (error) {
      const body = axios.isAxiosError(error) ? error.response?.data : undefined;
      const validation = body?.errors && typeof body.errors === "object" ? Object.values(body.errors).flat().filter((item): item is string => typeof item === "string").join(" ") : "";
      const info = readApiError(error);
      const message = info.network ? info.message
        : typeof body?.message === "string" ? body.message : validation || (typeof body?.title === "string" ? body.title : "The action could not be completed. Check your permissions and station state.");
      notify(path ? sessionActionError(path, message) : message);
    } finally {
      submitting.current = false;
      setBusy(false);
    }
  }
  return { busy, act, run };
}
