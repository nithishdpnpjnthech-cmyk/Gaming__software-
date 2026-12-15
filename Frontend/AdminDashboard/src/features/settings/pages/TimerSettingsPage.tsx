import { useEffect, useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { PageHeading } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import { readApiError } from "../../../../../src/services/api-error";

export interface TimerSettings {
  warningMinutes: number[];
  warningDisplaySeconds: number;
  hudAutoShow: boolean;
  hudStartExpanded: boolean;
  hudShortcut: string;
  hudPosition: "TopRight" | "TopLeft" | "BottomRight" | "BottomLeft";
  hudOpacity: number;
}

export const timerSettingsApi = {
  get: () => apiClient.get<TimerSettings>("/settings/timer").then((r) => r.data),
  save: (s: TimerSettings) => apiClient.put<TimerSettings>("/settings/timer", s).then((r) => r.data),
};

const positions: { value: TimerSettings["hudPosition"]; label: string }[] = [
  { value: "TopRight", label: "Top right" },
  { value: "TopLeft", label: "Top left" },
  { value: "BottomRight", label: "Bottom right" },
  { value: "BottomLeft", label: "Bottom left" },
];

/** Parses "15, 10, 5" into minutes; null when an entry is not a whole number from 1 to 120. */
export function parseWarningMinutes(text: string): number[] | null {
  const parts = text.split(",").map((p) => p.trim()).filter((p) => p.length > 0);
  const values = parts.map((p) => (/^\d+$/.test(p) ? Number(p) : NaN));
  if (values.some((v) => !Number.isInteger(v) || v < 1 || v > 120)) return null;
  if (new Set(values).size !== values.length || values.length > 12) return null;
  return values.sort((a, b) => b - a);
}

/** Admin: how the floating timer and the time warnings behave on every gaming PC (applied by the stations within moments). */
export function TimerSettingsPage() {
  const cache = useQueryClient();
  const settings = useQuery({ queryKey: ["timer-settings"], queryFn: timerSettingsApi.get });
  const [form, setForm] = useState<TimerSettings | null>(null);
  const [minutesText, setMinutesText] = useState("");
  const [message, setMessage] = useState("");
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (settings.data && !form) {
      setForm(settings.data);
      setMinutesText(settings.data.warningMinutes.join(", "));
    }
  }, [settings.data, form]);

  async function save(e: FormEvent) {
    e.preventDefault();
    if (!form) return;
    setMessage(""); setError("");
    const warningMinutes = parseWarningMinutes(minutesText);
    if (!warningMinutes) { setError("Warning times must be different whole minutes from 1 to 120, separated by commas."); return; }
    setBusy(true);
    try {
      const saved = await timerSettingsApi.save({ ...form, warningMinutes });
      setForm(saved);
      setMinutesText(saved.warningMinutes.join(", "));
      await cache.invalidateQueries({ queryKey: ["timer-settings"] });
      setMessage("Saved. Gaming PCs apply the new settings within moments.");
    } catch (err) { setError(readApiError(err).message || "The settings could not be saved."); }
    finally { setBusy(false); }
  }

  const set = <K extends keyof TimerSettings>(key: K, value: TimerSettings[K]) => setForm((f) => (f ? { ...f, [key]: value } : f));

  return (
    <div className="stack">
      <PageHeading title="Gamer PC timer" description="Floating timer and time warnings shown to players on every gaming PC." />
      {settings.isError && <p role="alert">Could not load the timer settings from the server.</p>}
      {message && <p role="status">{message}</p>}
      {error && <p role="alert">{error}</p>}
      {form && (
        <form className="panel stack" onSubmit={save}>
          <label>
            Warning times (minutes before the end)
            <input aria-label="Warning times" value={minutesText} onChange={(e) => setMinutesText(e.target.value)} placeholder="15, 10, 5, 4, 3, 2, 1" />
          </label>
          <label>
            Warning stays on screen (seconds)
            <input aria-label="Warning display seconds" type="number" min={3} max={60} value={form.warningDisplaySeconds}
              onChange={(e) => set("warningDisplaySeconds", Number(e.target.value))} />
          </label>
          <label className="row">
            <input type="checkbox" checked={form.hudAutoShow} onChange={(e) => set("hudAutoShow", e.target.checked)} />
            Show the floating timer automatically when gaming starts
          </label>
          <label className="row">
            <input type="checkbox" checked={form.hudStartExpanded} onChange={(e) => set("hudStartExpanded", e.target.checked)} />
            Start the timer expanded (player name, end time, Player Hub)
          </label>
          <label>
            Show / hide shortcut
            <input aria-label="Shortcut" value={form.hudShortcut} onChange={(e) => set("hudShortcut", e.target.value)} placeholder="Ctrl+Shift+G" />
          </label>
          <label>
            Default position
            <select aria-label="Default position" value={form.hudPosition} onChange={(e) => set("hudPosition", e.target.value as TimerSettings["hudPosition"])}>
              {positions.map((p) => <option key={p.value} value={p.value}>{p.label}</option>)}
            </select>
          </label>
          <label>
            Opacity ({Math.round(form.hudOpacity * 100)}%)
            <input aria-label="Opacity" type="range" min={0.4} max={1} step={0.02} value={form.hudOpacity}
              onChange={(e) => set("hudOpacity", Number(e.target.value))} />
          </label>
          <p className="muted">Players can drag the timer, minimize it and hide it with the shortcut. It always returns to the default position for the next session. The PC still locks automatically when time runs out.</p>
          <div className="row">
            <button type="submit" disabled={busy}>{busy ? "Saving…" : "Save timer settings"}</button>
          </div>
        </form>
      )}
    </div>
  );
}
