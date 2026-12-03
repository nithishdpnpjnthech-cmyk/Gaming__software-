import { deviceOperationsKeys } from "./device-operations";
import { devices } from "../../../src/services/devices";
import { routes } from "../../../src/services/routes";
import { useToasts } from "../../../shared-ui/src/store";
import { useEffect, useState } from "react";
import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import { HubConnectionBuilder, HubConnectionState, type HubConnection } from "@microsoft/signalr";
import { API_BASE, apiClient } from "../../../src/services/api";
import type { DashboardSummary, GamingSession } from "../../../src/types";
import type { Cafe, Session } from "../types";
import { floorLayout } from "../../../shared-ui/src/floor";
import axios from "axios";

const presenceEvents = ["DeviceConnected", "DeviceDisconnected", "DeviceStatusChanged", "HeartbeatReceived"];
const cafeEvents = ["CommandAcknowledged", "ExtensionRequestReceived"];

export function subscribeToLiveUpdates(hub: HubConnection, cache: QueryClient, setState: (state: string) => void) {
  let disposed = false;
  let refresh: number | undefined;
  let refreshInventory = false;

  const scheduleRefresh = () => {
    if (disposed || refresh !== undefined) return;
    refresh = window.setTimeout(() => {
      refresh = undefined;
      if (refreshInventory) {
        refreshInventory = false;
        void cache.invalidateQueries({ queryKey: deviceOperationsKeys.devices }, { cancelRefetch: false });
      }
      void cache.invalidateQueries({ queryKey: ["cafe"] });
    }, 1000);
  };
  const invalidatePresence = () => {
    refreshInventory = true;
    scheduleRefresh();
  };
  const invalidateEnrollment = () => {
    if (disposed) return;
    void cache.invalidateQueries({ queryKey: deviceOperationsKeys.pending });
    void cache.invalidateQueries({ queryKey: deviceOperationsKeys.devices });
    scheduleRefresh();
  };
  const change = (value: string) => { if (!disposed) setState(value); };
  presenceEvents.forEach(event => hub.on(event, invalidatePresence));
  cafeEvents.forEach(event => hub.on(event, scheduleRefresh));
  hub.on("DeviceEnrollmentChanged", invalidateEnrollment);
  hub.onreconnecting(() => change("Reconnecting"));
  hub.onreconnected(() => { change("Connected"); invalidateEnrollment(); });
  hub.onclose(() => change("Offline"));
  const start = async () => {
    if (hub.state !== HubConnectionState.Disconnected || disposed) return;
    try { await hub.start(); change("Connected"); invalidateEnrollment(); }
    catch { change("Offline"); }
  };
  void start();
  const retry = window.setInterval(() => void start(), 15000);
  return () => {
    disposed = true;
    window.clearInterval(retry);
    window.clearTimeout(refresh);
    presenceEvents.forEach(event => hub.off(event, invalidatePresence));
    cafeEvents.forEach(event => hub.off(event, scheduleRefresh));
    hub.off("DeviceEnrollmentChanged", invalidateEnrollment);
    void hub.stop().catch(() => undefined);
  };
}

export function useLiveUpdates() {
  const cache = useQueryClient();
  const [state, setState] = useState("Connecting");
  useEffect(() => {
    const hub = new HubConnectionBuilder()
      .withUrl(`${API_BASE}${routes.deviceHub}`, { accessTokenFactory: () => localStorage.getItem("gcms_token") ?? "" })
      .withAutomaticReconnect()
      .build();
    return subscribeToLiveUpdates(hub, cache, setState);
  }, [cache]);
  return state;
}

type Customer = { id: string; name: string; phone: string | null; isActive: boolean; createdAtUtc: string };

export async function loadLiveCafe(data: Cafe): Promise<Cafe> {
  const [deviceList, sessions, active, customers, summary, payments] = await Promise.all([
    devices.list(),
    apiClient.get<GamingSession[]>("/sessions", { params: { limit: 100 } }),
    apiClient.get<GamingSession[]>("/sessions/active"),
    apiClient.get<Customer[]>("/customers", { params: { limit: 100 } }),
    apiClient.get<DashboardSummary>("/dashboard"),
    apiClient.get<{ time: string; amount: number }[]>("/dashboard/session-payments"),
  ]);
  const all = new Map([...sessions.data, ...active.data].map(session => [session.id, session]));
  const records: Session[] = [...all.values()].map(session => ({
    id: session.id,
    station: session.deviceId,
    member: session.customerName,
    started: Date.parse(session.startTimeUtc ?? session.createdAt),
    ends: Date.parse(session.endTimeUtc ?? session.actualEndTimeUtc ?? session.createdAt),
    mode: "Prepaid",
    state: session.sessionStatus === "ACTIVE" ? "Active" : session.sessionStatus === "PAUSED" ? "Paused" : "Ended",
    remaining: session.remainingSeconds * 1000,
    amount: session.totalAmount,
  }));
  const stations: Cafe["stations"] = deviceList.filter(device => device.registrationStatus === "APPROVED").map(device => ({
    id: device.id,
    name: device.displayName || device.deviceCode,
    type: "PC",
    status: device.isMaintenance ? "Maintenance" : !device.isOnline ? "Offline" : records.some(s => s.station === device.id && s.state !== "Ended") ? "In Use" : "Available",
  }));
  const stationIds = new Set(stations.map(station => station.id));
  const saved = data.floorLayout ?? [];
  const assigned = new Set(saved.flatMap(zone => zone.rows.flatMap(row => row.seats.filter((id): id is string => id !== null && stationIds.has(id)))));
  const layout = saved.map(zone => ({ ...zone, rows: zone.rows.map(row => ({ ...row, seats: row.seats.map(id => id && stationIds.has(id) ? id : null) })) }));
  const unassigned = stations.filter(station => !assigned.has(station.id));
  return {
    ...data,
    liveSummary: summary.data,
    sessionPayments: payments.data.map(payment => ({ time: Date.parse(payment.time), amount: payment.amount })),
    stations,
    floorLayout: [...layout, ...floorLayout(unassigned).filter(zone => zone.rows.length > 0).map(zone => ({ ...zone, id: `live-${zone.id}` }))],
    sessions: records,
    members: customers.data.map(customer => ({
      id: customer.id,
      name: customer.name,
      phone: customer.phone ?? "",
      banned: !customer.isActive,
      wallet: 0,
      points: 0,
      tier: "Bronze",
      joined: Date.parse(customer.createdAtUtc),
    })),
  };
}

export function useSessionAction() {
  const cache = useQueryClient();
  const notify = useToasts(s => s.notify);
  const [busy, setBusy] = useState(false);
  async function act(path: string, payload?: object, onSuccess?: () => void) {
    return run(() => apiClient.post(path, payload), onSuccess);
  }
  async function run(request: () => Promise<unknown>, onSuccess?: () => void) {
    setBusy(true);
    try {
      await request();
      void cache.invalidateQueries({ queryKey: ["cafe"] });
      onSuccess?.();
    } catch (error) {
      const body = axios.isAxiosError(error) ? error.response?.data : undefined;
      const validation = body?.errors && typeof body.errors === "object" ? Object.values(body.errors).flat().filter((item): item is string => typeof item === "string").join(" ") : "";
      const message = typeof body?.message === "string" ? body.message : validation || (typeof body?.title === "string" ? body.title : "The action could not be completed. Check your permissions and station state.");
      notify(message);
    } finally {
      setBusy(false);
    }
  }
  return { busy, act, run };
}
