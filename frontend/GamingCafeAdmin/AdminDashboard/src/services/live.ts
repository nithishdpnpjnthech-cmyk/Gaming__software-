import { useToasts } from "../../../shared-ui/src/store";
import { useEffect, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { getSignalRConnection, startSignalR, subscribeSignalRState } from "../../../src/services/signalr";
import { apiClient } from "../../../src/services/api";
import type { DashboardSummary, Device, GamingSession } from "../../../src/types";
import type { Cafe, Session } from "../types";
import { floorLayout } from "../../../shared-ui/src/floor";
import axios from "axios";

const events = [
  "DeviceConnected",
  "DeviceDisconnected",
  "DeviceStatusChanged",
  "HeartbeatReceived",
  "CommandAcknowledged",
  "ExtensionRequestReceived",
  "ExtensionReviewed",
  "ActiveSessionsUpdated",
  "KioskStateUpdated",
];

export function useLiveUpdates() {
  const cache = useQueryClient();
  const [state, setState] = useState("Connecting");
  useEffect(() => {
    let disposed = false;
    let startTimer: number | undefined;
    let refresh: number | undefined;
    const hub = getSignalRConnection();
    const invalidate = () => {
      if (disposed || refresh !== undefined) return;
      refresh = window.setTimeout(() => {
        refresh = undefined;
        void cache.invalidateQueries({ queryKey: ["cafe"] });
      }, 1000);
    };
    const change = (value: string) => { if (!disposed) setState(value); };
    events.forEach(event => hub.on(event, invalidate));
    const unsubscribe = subscribeSignalRState(value => { change(value); if (value === "Connected") invalidate(); });
    const start = async () => {
      if (disposed) return;
      await startSignalR(() => change("Connected"));
    };
    startTimer = window.setTimeout(() => {
      startTimer = undefined;
      void start();
    }, 0);
    const retry = window.setInterval(() => void start(), 15000);
    return () => {
      disposed = true;
      if (startTimer !== undefined) window.clearTimeout(startTimer);
      window.clearInterval(retry);
      window.clearTimeout(refresh);
      events.forEach(event => hub.off(event, invalidate));
      unsubscribe();
    };
  }, [cache]);
  return state;
}

type Customer = { id: string; name: string; phone: string | null; isActive: boolean; createdAtUtc: string };
const epoch = (iso?: string) => { const ms = iso ? Date.parse(iso) : NaN; return Number.isNaN(ms) ? undefined : ms; };

export async function loadLiveCafe(data: Cafe): Promise<Cafe> {
  const [devices, sessions, active, customers, summary, payments] = await Promise.all([
    apiClient.get<Device[]>("/devices"),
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
  const stations: Cafe["stations"] = devices.data.filter(device => device.registrationStatus === "APPROVED").map(device => ({
    id: device.id,
    name: device.displayName || device.deviceCode,
    type: "PC",
    status: device.isMaintenance ? "Maintenance" : !device.isOnline ? "Offline" : records.some(s => s.station === device.id && s.state !== "Ended") ? "In Use" : "Available",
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
    setBusy(true);
    try {
      await apiClient.post(path, payload);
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
  return { busy, act };
}
