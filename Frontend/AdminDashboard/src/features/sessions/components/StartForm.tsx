import { FormField, useClock } from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useSessionAction } from "../../../services/live";
import { activeFor } from "../../../services/sessions";
import type { Cafe } from "../../../types";
import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { apiClient } from "../../../../../src/services/api";
import type { PriceQuote, SessionPackage, SessionRate } from "../../../../../src/types";
import axios from "axios";
import { Link } from "react-router-dom";
import { useStartSessionCheck } from "../../../../../src/services/operational-state";
import { readApiError } from "../../../../../src/services/api-error";
import {
  listSessionRates,
  PREPAID_WALLET_STATUS,
  validateServerQuote,
} from "../../../../../src/services/session-billing-api";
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
  const now = useClock();
  const [pricingType, setPricingType] = useState<"HOURLY" | "PACKAGE">("HOURLY");
  const [rateId, setRateId] = useState("");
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
  const rates = useQuery({ queryKey: ["session-rates"], retry: false, queryFn: () => listSessionRates() });
  const rateList: SessionRate[] = (rates.data ?? []).filter(r => r.isActive);
  const packageList: SessionPackage[] = (packages.data ?? []).filter(p => p.isActive);
  useEffect(() => {
    if (pricingType === "HOURLY" && rateList.length > 0 && !rateList.some(r => r.id === rateId)) {
      const preferred = rateList.find(r => r.isDefault) ?? rateList[0];
      setRateId(preferred.id);
    }
  }, [pricingType, rateList, rateId]);
  const selectedPackage = packageList.find(p => p.id === packageId);
  const effectiveMinutes = pricingType === "PACKAGE" && selectedPackage ? selectedPackage.durationMinutes : minutes;
  const quote = useQuery({
    queryKey: ["session-quote", selected?.id, pricingType, packageId, rateId, effectiveMinutes],
    enabled: Number.isInteger(effectiveMinutes) && effectiveMinutes >= 1 && effectiveMinutes <= 720 && (pricingType !== "PACKAGE" || !!packageId),
    retry: false,
    refetchOnWindowFocus: false,
    queryFn: async () => (await apiClient.get<PriceQuote>("/sessions/calculate-price", {
      params: {
        pricingType,
        durationMinutes: effectiveMinutes,
        deviceId: selected?.id,
        packageId: packageId || undefined,
        rateId: pricingType === "HOURLY" && rateId ? rateId : undefined,
      },
    })).data,
  });
  const quoteValidation = validateServerQuote(
    quote.data ?? null,
    {
      pricingType,
      durationMinutes: effectiveMinutes,
      rateId: pricingType === "HOURLY" && rateId ? rateId : null,
      packageId: pricingType === "PACKAGE" && packageId ? packageId : null,
    },
    now,
  );
  return (
    <RecordForm
      title="Start session"
      label="Start session"
      close={close}
      busy={busy || checking}
      disabled={
        !quote.data ||
        quote.isFetching ||
        quote.isError ||
        !quoteValidation.valid ||
        (pricingType === "HOURLY" && rateList.length > 0 && !rateId) ||
        (pricingType === "PACKAGE" && !packageId) ||
        !Number.isInteger(effectiveMinutes) ||
        effectiveMinutes < 1 ||
        effectiveMinutes > 720 ||
        !selected ||
        !!startCheck.reason
      }
      submit={async (v) => {
        if (!quote.data || quote.isFetching || quote.isError || !quoteValidation.valid || !selected || startCheck.reason || checkingRef.current) return;
        checkingRef.current = true;
        setChecking(true);
        setCheckError("");
        const member = data.members.find(m => m.id === String(v.member));
        try {
          await startCheck.verify();
          const selectedQuote = member
            ? (await apiClient.get<PriceQuote>("/sessions/calculate-price", { params: {
              pricingType, durationMinutes: effectiveMinutes, deviceId: selected.id, customerId: member.id,
              packageId: packageId || undefined,
              rateId: pricingType === "HOURLY" && rateId ? rateId : undefined,
            } })).data
            : quote.data;
          if (selectedQuote.totalAmount !== quote.data.totalAmount) {
            await quote.refetch();
            setCheckError("The quoted total changed. Review the updated quote before starting.");
            return;
          }
          await act("/sessions/start", {
            deviceId: selected.id,
            customerId: member?.id,
            customerName: member?.name ?? "Guest",
            durationMinutes: effectiveMinutes,
            pricingType,
            rateId: pricingType === "HOURLY" && rateId ? rateId : null,
            packageId: pricingType === "PACKAGE" ? packageId : null,
            quoteId: selectedQuote.quoteId ?? null,
            quoteReference: selectedQuote.quoteReference ?? null,
            paymentMethod: String(v.payment),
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
      {selected?.adminLocked && <p role="status">
        This PC was locked by an administrator. Starting a session will not unlock it: send Unlock from Remote commands after starting.
      </p>}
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
        <select value={pricingType} onChange={(event) => { setPricingType(event.target.value as "HOURLY" | "PACKAGE"); setPackageId(""); }}>
          <option value="HOURLY">Hourly</option><option value="PACKAGE">Package</option>
        </select>
      </FormField>
      {pricingType === "HOURLY" && rateList.length > 0 && (
        <FormField label="Hourly rate plan">
          <select value={rateId} onChange={(event) => setRateId(event.target.value)}>
            {rateList.map(rate => (
              <option key={rate.id} value={rate.id}>
                {rate.name} — ₹{rate.hourlyRate}/hr{rate.isDefault ? " (Default)" : ""}
              </option>
            ))}
          </select>
        </FormField>
      )}
      {pricingType === "PACKAGE" && <FormField label="Package"><select required value={packageId} onChange={(event) => setPackageId(event.target.value)}><option value="">Choose a package</option>{packageList.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}</select></FormField>}
      {packages.isError && <p role="alert">Packages could not be loaded.</p>}
      {quote.isError && <p role="alert">{axios.isAxiosError(quote.error) && typeof quote.error.response?.data?.message === "string" ? quote.error.response.data.message : "Price could not be calculated. Check the server connection and pricing settings."} <Link to="/settings" onClick={close}>Open system settings</Link></p>}
      {quote.isFetching && <p role="status">Calculating price…</p>}
      {quote.data && (
        <div>
          <p>Server price: ₹{quote.data.totalAmount.toFixed(2)}</p>
          {typeof quote.data.baseAmount === "number" && (
            <p className="text-xs text-slate-400">
              {quote.data.appliedRateName ? `${quote.data.appliedRateName} · ` : ""}
              Subtotal ₹{quote.data.baseAmount.toFixed(2)}
              {typeof quote.data.discountAmount === "number" && quote.data.discountAmount > 0 ? ` · Discount -₹${quote.data.discountAmount.toFixed(2)}` : ""}
              {typeof quote.data.taxAmount === "number" ? ` · Tax ₹${quote.data.taxAmount.toFixed(2)}${typeof (quote.data.gstPercentage ?? quote.data.taxPercentage) === "number" ? ` (${quote.data.gstPercentage ?? quote.data.taxPercentage}%)` : ""}` : ""}
              {quote.data.taxPolicy ? ` · ${quote.data.taxPolicy}` : ""}
              {quoteValidation.secondsRemaining !== null ? ` · ${quoteValidation.expired ? "Quote expired" : `Expires in ${quoteValidation.secondsRemaining}s`}` : ""}
            </p>
          )}
          {!quoteValidation.valid && !quote.isError && (
            <p role="alert">
              {quoteValidation.reason}{" "}
              <button type="button" onClick={() => void quote.refetch()}>Refresh quote</button>
            </p>
          )}
        </div>
      )}
      <FormField label="Payment method (payment is confirmed separately)">
        <select name="payment">
          <option value="CASH">Cash (Postpaid Invoice)</option>
          <option value="WALLET" disabled>{PREPAID_WALLET_STATUS.label}</option>
        </select>
      </FormField>
    </RecordForm>
  );
}
