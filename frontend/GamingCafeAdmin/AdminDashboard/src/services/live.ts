import { devices } from "../../../src/services/devices";
import { routes } from "../../../src/services/routes";
import { useToasts } from "../../../shared-ui/src/store";
import { useEffect, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import { API_BASE, apiClient } from "../../../src/services/api";
import type { DashboardSummary, GamingSession } from "../../../src/types";
import type { Cafe, Session } from "../types";

const events = [
  "DeviceConnected",
  "DeviceDisconnected",
  "DeviceStatusChanged",
  "HeartbeatReceived",
  "CommandAcknowledged",
  "ExtensionRequestReceived",
];

export function useLiveUpdates() {
  const cache = useQueryClient();
  const [state, setState] = useState("Connecting");
  useEffect(() => {
    let disposed = false;
    let refresh: number | undefined;
    const hub = new HubConnectionBuilder()
      .withUrl(`${API_BASE}${routes.deviceHub}`, { accessTokenFactory: () => localStorage.getItem("gcms_token") ?? "" })
      .withAutomaticReconnect()
      .build();
    const invalidate = () => {
      if (disposed || refresh !== undefined) return;
      refresh = window.setTimeout(() => {
        refresh = undefined;
        void cache.invalidateQueries({ queryKey: ["cafe"] });
      }, 1000);
    };
    const change = (value: string) => { if (!disposed) setState(value); };
    events.forEach(event => hub.on(event, invalidate));
    hub.onreconnecting(() => change("Reconnecting"));
    hub.onreconnected(() => { change("Connected"); invalidate(); });
    hub.onclose(() => change("Offline"));
    const start = async () => {
      if (hub.state !== HubConnectionState.Disconnected || disposed) return;
      try { await hub.start(); change("Connected"); }
      catch { change("Offline"); }
    };
    void start();
    const retry = window.setInterval(() => void start(), 15000);
    return () => {
      disposed = true;
      window.clearInterval(retry);
      window.clearTimeout(refresh);
      events.forEach(event => hub.off(event, invalidate));
      void hub.stop().catch(() => undefined);
    };
  }, [cache]);
  return state;
}

type Customer = { id: string; name: string; phone: string | null; isActive: boolean; createdAtUtc: string };

export async function loadLiveCafe(data: Cafe): Promise<Cafe> {
  const [stations, sessions, active, customers, summary, payments] = await Promise.all([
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
  return {
    ...data,
    liveSummary: summary.data,
    sessionPayments: payments.data.map(payment => ({ time: Date.parse(payment.time), amount: payment.amount })),
    stations: stations.filter(device => device.registrationStatus === "APPROVED").map(device => ({
      id: device.id,
      name: device.displayName || device.deviceCode,
      type: "PC",
      status: !device.isOnline ? "Offline" : records.some(s => s.station === device.id && s.state !== "Ended") ? "In Use" : "Available",
    })),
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
    } catch {
      notify("The session action could not be completed. Check your permissions and station state.");
    } finally {
      setBusy(false);
    }
  }
  return { busy, act, run };
}
