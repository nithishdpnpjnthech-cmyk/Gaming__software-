import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSearchParams } from "react-router-dom";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import type { Device } from "../../../../../src/types";
import { bookingsApi } from "../../../services/modulesApi";
import { toLocalDateTimeInput } from "../../../services/localDateTime";
import { readApiError } from "../../../../../src/services/api-error";

interface CustomerOption { id: string; name: string; isActive: boolean; }

export function Bookings() {
  const cache = useQueryClient();
  const [search] = useSearchParams();
  const bookings = useQuery({ queryKey: ["bookings"], queryFn: () => bookingsApi.list() });
  const customers = useQuery({ queryKey: ["customers-list"], queryFn: () => apiClient.get<CustomerOption[]>("/customers", { params: { limit: 100 } }).then(r => r.data) });
  const devices = useQuery({ queryKey: ["devices-list"], queryFn: () => apiClient.get<Device[]>("/devices").then(r => r.data.filter(d => d.registrationStatus === "APPROVED")) });

  const [customerId, setCustomerId] = useState("");
  const [deviceId, setDeviceId] = useState(() => search.get("deviceId") ?? "");
  const [startTime, setStartTime] = useState(() => toLocalDateTimeInput(new Date(Date.now() + 3600000)));
  const [durationMinutes, setDurationMinutes] = useState("60");
  const [notes, setNotes] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["bookings"] }),
      cache.invalidateQueries({ queryKey: ["cafe"] }),
    ]);
  }

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      await bookingsApi.create({
        customerId, deviceId, startTimeUtc: new Date(startTime).toISOString(), durationMinutes: Number(durationMinutes), notes: notes || undefined,
      });
      setNotes("");
      await refresh();
      setMessage("Booking created.");
    } catch (err) { setMessage(readApiError(err).message || "Could not create booking."); }
    finally { setBusy(false); }
  }

  async function runAction(fn: () => Promise<unknown>, okText: string) {
    setBusy(true); setMessage("");
    try { await fn(); await refresh(); setMessage(okText); }
    catch (err) { setMessage(readApiError(err).message || "Booking action failed."); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Bookings" description="Server-validated station reservations with overlap protection and session conversion." />
      {message && <p role="status">{message}</p>}
      {bookings.isError && <p role="alert">Could not load bookings from the server.</p>}

      <form className="panel row" onSubmit={create}>
        <select required aria-label="Customer" value={customerId} onChange={e => setCustomerId(e.target.value)}>
          <option value="">Select customer</option>
          {(customers.data ?? []).filter(c => c.isActive).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
        </select>
        <select required aria-label="Station" value={deviceId} onChange={e => setDeviceId(e.target.value)}>
          <option value="">Select station</option>
          {(devices.data ?? []).map(d => <option key={d.id} value={d.id}>{d.displayName || d.deviceCode}</option>)}
        </select>
        <input type="datetime-local" aria-label="Start time" required value={startTime} onChange={e => setStartTime(e.target.value)} />
        <input type="number" aria-label="Duration in minutes" min="15" step="15" required value={durationMinutes} onChange={e => setDurationMinutes(e.target.value)} />
        <input placeholder="Notes (optional)" value={notes} onChange={e => setNotes(e.target.value)} />
        <button className="primary" disabled={busy || !customerId || !deviceId}>Create booking</button>
      </form>

      <DataTable
        rows={bookings.data ?? []}
        columns={[
          { label: "Customer", value: r => r.customer?.name ?? r.customerId },
          { label: "Station", value: r => r.device?.displayName || r.device?.deviceCode || r.deviceId },
          { label: "Start", value: r => new Date(r.startTimeUtc).toLocaleString() },
          { label: "Duration", value: r => `${r.durationMinutes} min` },
          { label: "Status", value: r => r.status },
        ]}
        actions={r => (
          <span className="row">
            {r.status === "PENDING" && <button className="secondary" disabled={busy} onClick={() => void runAction(() => bookingsApi.confirm(r.id), "Booking confirmed.")}>Confirm</button>}
            {r.status === "CONFIRMED" && <button className="primary" disabled={busy} onClick={() => void runAction(() => bookingsApi.convertToSession(r.id), "Booking converted to active session.")}>Start session</button>}
            {(r.status === "PENDING" || r.status === "CONFIRMED") && <button className="secondary" disabled={busy} onClick={() => void runAction(() => bookingsApi.cancel(r.id), "Booking cancelled.")}>Cancel</button>}
          </span>
        )}
      />
    </div>
  );
}
