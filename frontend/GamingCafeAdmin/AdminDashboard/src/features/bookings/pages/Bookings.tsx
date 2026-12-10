import { useRef, useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useSearchParams } from "react-router-dom";
import axios from "axios";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import type { Device } from "../../../../../src/types";
import {
  bookingsApi,
  type BookingConflictSlotDto,
  type StationBookingDto,
} from "../../../services/modulesApi";
import { readApiError } from "../../../../../src/services/api-error";

interface CustomerOption {
  id: string;
  name: string;
  isActive: boolean;
}

function toLocalDateTimeInput(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "";
  const tzOffsetMs = d.getTimezoneOffset() * 60_000;
  return new Date(d.getTime() - tzOffsetMs).toISOString().slice(0, 16);
}

function readConflictDetails(err: unknown): { message: string; conflicts: BookingConflictSlotDto[] } {
  const parsed = readApiError(err);
  if (axios.isAxiosError(err) && err.response) {
    const data = err.response.data as { message?: string; conflicts?: BookingConflictSlotDto[] } | undefined;
    const conflicts = Array.isArray(data?.conflicts) ? data.conflicts : [];
    const status = err.response.status;
    if (status === 409) {
      return {
        message: data?.message || parsed.message || "Selected slot conflicts with an existing booking or active session.",
        conflicts,
      };
    }
    if (status === 403) {
      return { message: data?.message || "You do not have permission for this booking operation.", conflicts: [] };
    }
    if (status === 401) {
      return { message: "Your session expired. Sign in again to continue.", conflicts: [] };
    }
    if (status === 404) {
      return { message: data?.message || "Customer, station, or booking was not found.", conflicts: [] };
    }
    if (status >= 500) {
      return { message: "Server error while processing the booking. Please try again.", conflicts: [] };
    }
  }
  return { message: parsed.message || "Booking request failed.", conflicts: [] };
}

export function Bookings() {
  const cache = useQueryClient();
  const [search] = useSearchParams();
  const [statusFilter, setStatusFilter] = useState("");
  const [customerFilter, setCustomerFilter] = useState("");
  const [deviceFilter, setDeviceFilter] = useState("");
  const [editingId, setEditingId] = useState<string | null>(null);
  const [customerId, setCustomerId] = useState("");
  const [deviceId, setDeviceId] = useState(() => search.get("deviceId") ?? "");
  const [startTime, setStartTime] = useState(() =>
    toLocalDateTimeInput(new Date(Date.now() + 3600_000).toISOString()),
  );
  const [durationMinutes, setDurationMinutes] = useState("60");
  const [notes, setNotes] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [errorMessage, setErrorMessage] = useState("");
  const [conflictSlots, setConflictSlots] = useState<BookingConflictSlotDto[]>([]);
  const submittingRef = useRef(false);

  const parsedStartMs = Date.parse(startTime);
  const parsedDuration = Number(durationMinutes);
  const slotValid =
    Number.isFinite(parsedStartMs) &&
    Number.isInteger(parsedDuration) &&
    parsedDuration >= 15 &&
    parsedDuration <= 1440;
  const startIso = slotValid ? new Date(parsedStartMs).toISOString() : "";

  const bookingFilterParams = statusFilter || customerFilter || deviceFilter
    ? {
        ...(statusFilter ? { status: statusFilter } : {}),
        ...(customerFilter ? { customerId: customerFilter } : {}),
        ...(deviceFilter ? { deviceId: deviceFilter } : {}),
      }
    : undefined;

  const bookings = useQuery({
    queryKey: ["bookings", statusFilter, customerFilter, deviceFilter],
    queryFn: () => bookingsApi.list(bookingFilterParams),
  });
  const customers = useQuery({
    queryKey: ["customers-list"],
    queryFn: () =>
      apiClient.get<CustomerOption[]>("/customers", { params: { limit: 100 } }).then(r => r.data),
  });
  const devices = useQuery({
    queryKey: ["devices-list"],
    queryFn: () =>
      apiClient.get<Device[]>("/devices").then(r => r.data.filter(d => d.registrationStatus === "APPROVED")),
  });
  const availability = useQuery({
    queryKey: ["booking-availability", startIso, parsedDuration, editingId ?? ""],
    queryFn: () =>
      bookingsApi.availability({
        startTimeUtc: startIso,
        durationMinutes: parsedDuration,
        ...(editingId ? { excludeBookingId: editingId } : {}),
      }),
    enabled: slotValid,
  });

  const availabilityByDevice = new Map(
    (availability.data?.stations ?? []).map(s => [s.deviceId, s]),
  );
  const selectedStationAvailability = deviceId ? availabilityByDevice.get(deviceId) : undefined;
  const slotConfirmed = slotValid && !availability.isFetching && !availability.isError
    && selectedStationAvailability?.available === true;

  async function refresh() {
    await Promise.all([
      cache.invalidateQueries({ queryKey: ["bookings"] }),
      cache.invalidateQueries({ queryKey: ["booking-availability"] }),
      cache.invalidateQueries({ queryKey: ["cafe"] }),
      cache.invalidateQueries({ queryKey: ["session-manager"] }),
    ]);
  }

  function resetForm() {
    setEditingId(null);
    setCustomerId("");
    setDeviceId("");
    setDurationMinutes("60");
    setNotes("");
    setConflictSlots([]);
  }

  function startEdit(row: StationBookingDto) {
    setEditingId(row.id);
    setCustomerId(row.customerId);
    setDeviceId(row.deviceId);
    setStartTime(toLocalDateTimeInput(row.startTimeUtc));
    setDurationMinutes(String(row.durationMinutes));
    setNotes(row.notes ?? "");
    setErrorMessage("");
    setMessage("");
    setConflictSlots([]);
  }

  async function submitBooking(e: FormEvent) {
    e.preventDefault();
    if (submittingRef.current) return;
    setErrorMessage("");
    setMessage("");
    setConflictSlots([]);

    if (!customerId) {
      setErrorMessage("Select an active customer.");
      return;
    }
    const chosenCustomer = (customers.data ?? []).find(c => c.id === customerId);
    if (chosenCustomer && !chosenCustomer.isActive) {
      setErrorMessage("Selected customer is inactive.");
      return;
    }
    if (!deviceId) {
      setErrorMessage("Select an approved station.");
      return;
    }
    const startMs = Date.parse(startTime);
    if (!Number.isFinite(startMs)) {
      setErrorMessage("Enter a valid booking date and time.");
      return;
    }
    if (startMs < Date.now() - 5 * 60_000) {
      setErrorMessage("Booking start time cannot be in the past.");
      return;
    }
    const mins = Number(durationMinutes);
    if (!Number.isInteger(mins) || mins < 15 || mins > 1440) {
      setErrorMessage("Booking duration must be between 15 and 1440 minutes.");
      return;
    }
    if (!slotConfirmed) {
      setErrorMessage("Availability could not be confirmed for the selected station. Try again.");
      return;
    }

    const startTimeUtc = new Date(startMs).toISOString();
    submittingRef.current = true;
    setBusy(true);
    try {
      const liveCheck = await bookingsApi.availability({
        startTimeUtc,
        durationMinutes: mins,
        deviceId,
        ...(editingId ? { excludeBookingId: editingId } : {}),
      });
      const stationCheck = liveCheck?.stations?.find(s => s.deviceId === deviceId);
      if (!stationCheck || typeof stationCheck.available !== "boolean") {
        setErrorMessage("Availability could not be confirmed for the selected station. Try again.");
        return;
      }
      if (!stationCheck.available) {
        setConflictSlots(stationCheck.conflicts ?? []);
        setErrorMessage(stationCheck.unavailableReason || "Selected station is unavailable for this slot.");
        return;
      }

      const payload = {
        customerId,
        deviceId,
        startTimeUtc,
        durationMinutes: mins,
        notes: notes.trim() || undefined,
      };
      if (editingId) {
        const updated = await bookingsApi.update(editingId, payload);
        resetForm();
        await refresh();
        setMessage(`Booking updated (Status: ${updated.status}).`);
      } else {
        const created = await bookingsApi.create(payload);
        resetForm();
        await refresh();
        setMessage(`Booking created (Status: ${created.status}).`);
      }
    } catch (err) {
      const details = readConflictDetails(err);
      setErrorMessage(details.message);
      setConflictSlots(details.conflicts);
    } finally {
      submittingRef.current = false;
      setBusy(false);
    }
  }

  async function runAction(fn: () => Promise<unknown>, okText: string) {
    if (submittingRef.current) return;
    submittingRef.current = true;
    setBusy(true);
    setErrorMessage("");
    setMessage("");
    setConflictSlots([]);
    try {
      await fn();
      await refresh();
      setMessage(okText);
    } catch (err) {
      const details = readConflictDetails(err);
      setErrorMessage(details.message);
      setConflictSlots(details.conflicts);
    } finally {
      submittingRef.current = false;
      setBusy(false);
    }
  }

  return (
    <div className="stack">
      <PageHeading
        title="Bookings"
        description="Server-validated station reservations with live slot availability, conflict detection, and session conversion."
      />
      {errorMessage && (
        <div role="alert" className="panel stack">
          <p>{errorMessage}</p>
          {conflictSlots.length > 0 && (
            <ul>
              {conflictSlots.map(slot => (
                <li key={`${slot.source}-${slot.referenceId}`}>
                  {slot.source === "ACTIVE_SESSION" ? "Active session" : `Booking (${slot.status})`} ·{" "}
                  {new Date(slot.startTimeUtc).toLocaleString()} – {new Date(slot.endTimeUtc).toLocaleTimeString()}
                  {slot.customerName ? ` (${slot.customerName})` : ""}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}
      {message && <p role="status">{message}</p>}
      {bookings.isError && <p role="alert">Could not load bookings from the server.</p>}

      <form className="panel row" onSubmit={e => void submitBooking(e)} noValidate>
        <select required aria-label="Customer" value={customerId} onChange={e => setCustomerId(e.target.value)}>
          <option value="">Select customer</option>
          {(customers.data ?? []).filter(c => c.isActive).map(c => (
            <option key={c.id} value={c.id}>{c.name}</option>
          ))}
        </select>
        <select required aria-label="Station" value={deviceId} onChange={e => setDeviceId(e.target.value)}>
          <option value="">Select station</option>
          {(devices.data ?? []).map(d => {
            const avail = availabilityByDevice.get(d.id);
            const tag = avail ? (avail.available ? " [Available]" : " [Unavailable]") : "";
            return (
              <option key={d.id} value={d.id}>
                {(d.displayName || d.deviceCode) + tag}
              </option>
            );
          })}
        </select>
        <input
          type="datetime-local"
          aria-label="Booking start time"
          required
          value={startTime}
          onChange={e => setStartTime(e.target.value)}
        />
        <input
          type="number"
          aria-label="Booking duration minutes"
          min="15"
          max="1440"
          step="15"
          required
          value={durationMinutes}
          onChange={e => setDurationMinutes(e.target.value)}
        />
        <input
          aria-label="Booking notes"
          placeholder="Notes (optional)"
          value={notes}
          onChange={e => setNotes(e.target.value)}
        />
        <button className="primary" disabled={busy || !customerId || !slotConfirmed}>
          {editingId ? "Save booking changes" : "Create booking"}
        </button>
        {editingId && (
          <button type="button" className="secondary" disabled={busy} onClick={resetForm}>
            Cancel edit
          </button>
        )}
        <button
          type="button"
          className="secondary"
          disabled={!slotValid || availability.isFetching}
          onClick={() => void availability.refetch()}
        >
          {availability.isFetching ? "Checking availability…" : "Check availability"}
        </button>
      </form>

      {selectedStationAvailability && !selectedStationAvailability.available && (
        <div role="alert" className="panel stack">
          <strong>
            Slot conflict on {selectedStationAvailability.displayName}: {selectedStationAvailability.unavailableReason}
          </strong>
          {selectedStationAvailability.conflicts.length > 0 && (
            <ul>
              {selectedStationAvailability.conflicts.map(c => (
                <li key={`${c.source}-${c.referenceId}`}>
                  {c.source === "ACTIVE_SESSION" ? "Active session" : `Existing ${c.status} booking`} ·{" "}
                  {new Date(c.startTimeUtc).toLocaleString()} – {new Date(c.endTimeUtc).toLocaleTimeString()}
                </li>
              ))}
            </ul>
          )}
        </div>
      )}

      {slotConfirmed && selectedStationAvailability && (
        <p role="status">
          {selectedStationAvailability.displayName} is available for the selected slot.
        </p>
      )}
      {deviceId && slotValid && !availability.isError && !selectedStationAvailability && (
        <p role="status">{availability.isFetching ? "Checking station availability…" : "Availability could not be confirmed for the selected station."}</p>
      )}

      {availability.isError && (
        <p role="alert">Could not check station availability from the server.</p>
      )}

      <div className="panel row">
        <label className="row">
          <span>Filter status</span>
          <select
            aria-label="Filter bookings by status"
            value={statusFilter}
            onChange={e => setStatusFilter(e.target.value)}
          >
            <option value="">All statuses</option>
            <option value="PENDING">PENDING</option>
            <option value="CONFIRMED">CONFIRMED</option>
            <option value="CANCELLED">CANCELLED</option>
            <option value="CONVERTED">CONVERTED</option>
          </select>
        </label>
        <label className="row">
          <span>Filter customer</span>
          <select
            aria-label="Filter bookings by customer"
            value={customerFilter}
            onChange={e => setCustomerFilter(e.target.value)}
          >
            <option value="">All customers</option>
            {(customers.data ?? []).map(c => (
              <option key={c.id} value={c.id}>{c.name}</option>
            ))}
          </select>
        </label>
        <label className="row">
          <span>Filter station</span>
          <select
            aria-label="Filter bookings by station"
            value={deviceFilter}
            onChange={e => setDeviceFilter(e.target.value)}
          >
            <option value="">All stations</option>
            {(devices.data ?? []).map(d => (
              <option key={d.id} value={d.id}>{d.displayName || d.deviceCode}</option>
            ))}
          </select>
        </label>
        <button type="button" className="secondary" disabled={bookings.isFetching} onClick={() => void refresh()}>
          Refresh bookings
        </button>
      </div>

      {bookings.isLoading ? (
        <p role="status">Loading bookings…</p>
      ) : (bookings.data ?? []).length === 0 ? (
        <p role="status">No bookings found for the current selection.</p>
      ) : (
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
              {(r.status === "PENDING" || r.status === "CONFIRMED") && (
                <button className="secondary" disabled={busy} onClick={() => startEdit(r)}>
                  Edit
                </button>
              )}
              {r.status === "PENDING" && (
                <button
                  className="secondary"
                  disabled={busy}
                  onClick={() => void runAction(() => bookingsApi.confirm(r.id), "Booking confirmed.")}
                >
                  Confirm
                </button>
              )}
              {r.status === "CONFIRMED" && (
                <button
                  className="primary"
                  disabled={busy}
                  onClick={() =>
                    void runAction(() => bookingsApi.convertToSession(r.id), "Booking converted to a session.")
                  }
                >
                  Start session
                </button>
              )}
              {(r.status === "PENDING" || r.status === "CONFIRMED") && (
                <button
                  className="secondary"
                  disabled={busy}
                  onClick={() => void runAction(() => bookingsApi.cancel(r.id), "Booking cancelled.")}
                >
                  Cancel
                </button>
              )}
            </span>
          )}
        />
      )}
    </div>
  );
}
