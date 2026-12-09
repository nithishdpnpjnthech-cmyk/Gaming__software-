import { FormField } from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useSessionAction } from "../../../services/live";
import { activeFor } from "../../../services/sessions";
import type { Cafe } from "../../../types";
import { useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { apiClient } from "../../../../../src/services/api";
import type { SessionPackage } from "../../../../../src/types";
import axios from "axios";
import { Link } from "react-router-dom";
import { useStartSessionCheck } from "../../../../../src/services/operational-state";
import { readApiError } from "../../../../../src/services/api-error";
export function StartForm({
  data,
  station,
  close,
}: {
  data: Cafe;
  station?: string;
  close: () => void;
}) {
  const { act, busy } = useSessionAction();
  const [pricingType, setPricingType] = useState("HOURLY");
  const [packageId, setPackageId] = useState("");
  const [minutes, setMinutes] = useState(60);
  const [stationId, setStationId] = useState(station ?? "");
  const [checking, setChecking] = useState(false);
  const [checkError, setCheckError] = useState("");
  const checkingRef = useRef(false);
  const available = data.stations.filter(s => s.status === "Available" && !activeFor(data, s.id));
  const selected = available.find(s => s.id === stationId) ?? (stationId ? undefined : available[0]);
  const startCheck = useStartSessionCheck(selected?.id ?? "");
  const packages = useQuery({ queryKey: ["session-packages"], queryFn: async () => (await apiClient.get<SessionPackage[]>("/sessions/packages")).data });
  const quote = useQuery({
    queryKey: ["session-quote", pricingType, packageId, minutes],
    enabled: minutes > 0 && (pricingType !== "PACKAGE" || !!packageId),
    retry: false,
    refetchOnWindowFocus: false,
    queryFn: async () => (await apiClient.get<{ totalAmount: number }>("/sessions/calculate-price", { params: { pricingType, durationMinutes: minutes, packageId: packageId || undefined } })).data,
  });
  return (
    <RecordForm
      title="Start session"
      label="Start session"
      close={close}
      busy={busy || checking}
      disabled={!quote.data || quote.isFetching || quote.isError || !Number.isInteger(minutes) || minutes < 1 || minutes > 720 || !selected || !!startCheck.reason}
      submit={async (v) => {
        if (!quote.data || quote.isFetching || quote.isError || !selected || startCheck.reason || checkingRef.current) return;
        checkingRef.current = true;
        setChecking(true);
        setCheckError("");
        const member = data.members.find(m => m.id === String(v.member));
        try {
          await startCheck.verify();
          await act("/sessions/start", {
            deviceId: selected.id, customerId: member?.id,
            customerName: member?.name ?? "Guest", durationMinutes: Number(v.minutes),
            pricingType, packageId: pricingType === "PACKAGE" ? packageId : null, paymentMethod: String(v.payment),
          }, close);
        } catch (error) {
          setCheckError(readApiError(error).message);
        } finally {
          checkingRef.current = false;
          setChecking(false);
        }
      }}
    >
      <FormField label="Station">
        <select name="station" value={selected?.id ?? ""} disabled={busy || checking}
          onChange={event => { setStationId(event.target.value); setCheckError(""); }} required>
          {!selected && <option value="">Choose an available station</option>}
          {available.map((s) => (
              <option key={s.id} value={s.id}>
                {s.name}
              </option>
            ))}
        </select>
      </FormField>
      {checkError && <p role="alert">{checkError}</p>}
      {selected && startCheck.reason && <p role="status">
        {startCheck.reason}{" "}
        <button type="button" disabled={checking || startCheck.refreshing} onClick={() => void startCheck.refresh()}>Refresh station state</button>
      </p>}
      <FormField label="Member">
        <select name="member">
          <option>Guest</option>
          {data.members
            .filter((m) => !m.banned)
            .map((m) => (
              <option key={m.id} value={m.id}>
                {m.phone ? `${m.name} · ${m.phone}` : m.name}
              </option>
            ))}
        </select>
      </FormField>
      <FormField label="Duration in minutes">
        <input
          name="minutes"
          type="number"
          min="1"
          max="720"
          value={minutes}
          onChange={(event) => setMinutes(Number(event.target.value))}
          required
        />
      </FormField>
      <FormField label="Pricing">
        <select value={pricingType} onChange={(event) => { setPricingType(event.target.value); setPackageId(""); }}>
          <option value="HOURLY">Hourly</option><option value="PACKAGE">Package</option>
        </select>
      </FormField>
      {pricingType === "PACKAGE" && <FormField label="Package"><select required value={packageId} onChange={(event) => setPackageId(event.target.value)}><option value="">Choose a package</option>{packages.data?.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}</select></FormField>}
      {packages.isError && <p role="alert">Packages could not be loaded.</p>}
      {quote.isError && <p role="alert">{axios.isAxiosError(quote.error) && typeof quote.error.response?.data?.message === "string" ? quote.error.response.data.message : "Price could not be calculated. Check the server connection and pricing settings."} <Link to="/settings" onClick={close}>Open system settings</Link></p>}
      {quote.isFetching && <p role="status">Calculating price…</p>}
      {quote.data && <p>Server price: ₹{quote.data.totalAmount.toFixed(2)}</p>}
      <FormField label="Payment method (payment is confirmed separately)">
        <select name="payment">
          <option value="CASH">Cash</option>
          <option value="UPI">UPI</option><option value="CARD">Card</option>
        </select>
      </FormField>
    </RecordForm>
  );
}
