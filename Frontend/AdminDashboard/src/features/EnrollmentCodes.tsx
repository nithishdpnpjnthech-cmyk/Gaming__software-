import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { apiClient } from "../../../src/services/api";
import { readApiError } from "../../../src/services/api-error";

export interface EnrollmentCodeView {
  id: string;
  stationName: string | null;
  createdAtUtc: string;
  expiresAtUtc: string;
  maxUses: number;
  useCount: number;
  status: "ACTIVE" | "USED" | "EXPIRED" | "REVOKED";
}

interface IssuedCode { id: string; code: string; stationName: string | null; expiresAtUtc: string; maxUses: number }

/**
 * Admin-issued device enrollment codes: a new gaming PC that enters a valid code in Client Setup is approved at
 * registration. The code is shown once. This is not the certificate verification (pairing) code.
 */
export function EnrollmentCodes() {
  const cache = useQueryClient();
  const codes = useQuery({
    queryKey: ["device-enrollment-codes"],
    queryFn: () => apiClient.get<EnrollmentCodeView[]>("/devices/enrollment-codes").then((r) => r.data),
    retry: false,
  });
  const [stationName, setStationName] = useState("");
  const [validMinutes, setValidMinutes] = useState(60);
  const [issued, setIssued] = useState<IssuedCode>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const create = async () => {
    setBusy(true);
    setError(undefined);
    try {
      const res = await apiClient.post<IssuedCode>("/devices/enrollment-codes", { stationName: stationName.trim() || null, validMinutes, maxUses: 1 });
      setIssued(res.data);
      setStationName("");
      await cache.invalidateQueries({ queryKey: ["device-enrollment-codes"] });
    } catch (err) {
      setError(readApiError(err).message);
    } finally {
      setBusy(false);
    }
  };
  const revoke = async (id: string) => {
    try {
      await apiClient.post(`/devices/enrollment-codes/${id}/revoke`);
      await cache.invalidateQueries({ queryKey: ["device-enrollment-codes"] });
    } catch (err) {
      setError(readApiError(err).message);
    }
  };

  return (
    <section className="stack" aria-label="Device enrollment codes">
      <h3>Enrollment codes</h3>
      <p>Give a code to whoever installs a new gaming PC: entering it in Client Setup approves that PC immediately. Codes work once and expire.</p>
      <div className="row">
        <input aria-label="Station name for the new PC" placeholder="Station name (optional), e.g. VIP-07" value={stationName} maxLength={100}
          onChange={(e) => setStationName(e.target.value)} />
        <select aria-label="Code valid for" value={validMinutes} onChange={(e) => setValidMinutes(Number(e.target.value))}>
          <option value={30}>Valid 30 minutes</option>
          <option value={60}>Valid 1 hour</option>
          <option value={240}>Valid 4 hours</option>
          <option value={1440}>Valid 24 hours</option>
        </select>
        <button className="primary" disabled={busy} onClick={() => void create()}>Create code</button>
      </div>
      {issued && (
        <div role="status" className="card">
          <strong>New enrollment code: <code>{issued.code}</code></strong>
          <p>Shown only now. Valid until {new Date(issued.expiresAtUtc).toLocaleString("en-IN")}{issued.stationName ? ` for station ${issued.stationName}` : ""}. Single use.</p>
        </div>
      )}
      {error && <p role="alert" className="error">{error}</p>}
      <table>
        <thead><tr><th>Station</th><th>Created</th><th>Expires</th><th>Uses</th><th>Status</th><th /></tr></thead>
        <tbody>
          {(codes.data ?? []).map((c) => (
            <tr key={c.id}>
              <td>{c.stationName ?? "Any"}</td>
              <td>{new Date(c.createdAtUtc).toLocaleString("en-IN")}</td>
              <td>{new Date(c.expiresAtUtc).toLocaleString("en-IN")}</td>
              <td>{c.useCount}/{c.maxUses}</td>
              <td>{c.status}</td>
              <td>{c.status === "ACTIVE" && <button className="secondary" onClick={() => void revoke(c.id)}>Revoke</button>}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
