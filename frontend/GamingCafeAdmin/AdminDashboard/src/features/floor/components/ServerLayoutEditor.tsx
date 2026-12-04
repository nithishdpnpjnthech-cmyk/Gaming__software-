import { useEffect, useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import axios from "axios";
import { layoutsApi, type LayoutStation } from "../../../services/layouts";

const empty = { name: "", x: 0, y: 0, width: 10, height: 10 };
type LocalStation = { name?: string; x?: number; y?: number; width?: number; height?: number };
function readLocalLayoutStations(): { name: string; x: number; y: number; width: number; height: number }[] {
  try {
    const raw = localStorage.getItem("gcms-cafe-v1");
    if (!raw) return [];
    const parsed = JSON.parse(raw) as { stations?: LocalStation[] };
    if (!Array.isArray(parsed.stations)) return [];
    return parsed.stations
      .filter((s) => typeof s?.name === "string" && s.name.trim().length > 0)
      .map((s, idx) => ({
        name: s.name!.trim().slice(0, 100),
        x: Number.isFinite(s.x) && (s.x ?? 0) >= 0 ? Number(s.x) : (idx % 6) * 14,
        y: Number.isFinite(s.y) && (s.y ?? 0) >= 0 ? Number(s.y) : Math.floor(idx / 6) * 14,
        width: Number.isFinite(s.width) && (s.width ?? 0) > 0 ? Number(s.width) : 10,
        height: Number.isFinite(s.height) && (s.height ?? 0) > 0 ? Number(s.height) : 10,
      }));
  } catch {
    return [];
  }
}

export function ServerLayoutEditor({ selectedId, onSelect, close }: {
  selectedId: string; onSelect: (id: string) => void; close: () => void;
}) {
  const cache = useQueryClient();
  const list = useQuery({ queryKey: ["server-layouts"], queryFn: layoutsApi.list });
  const detail = useQuery({ queryKey: ["server-layout", selectedId], queryFn: () => layoutsApi.get(selectedId), enabled: !!selectedId });
  const available = useQuery({ queryKey: ["server-layout-available", selectedId], queryFn: () => layoutsApi.available(selectedId), enabled: !!selectedId });
  const [layoutName, setLayoutName] = useState("Gaming Arena");
  const [stationId, setStationId] = useState("");
  const [form, setForm] = useState(empty);
  const [deviceId, setDeviceId] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  const [resizing, setResizing] = useState<{ startX: number; startY: number; startW: number; startH: number } | null>(null);
  const localStations = readLocalLayoutStations();
  const station = detail.data?.stations.find(s => s.id === stationId);

  useEffect(() => {
    if (!resizing) return;
    const onMove = (e: MouseEvent) => {
      const nextW = Math.max(4, Math.round(resizing.startW + (e.clientX - resizing.startX) / 4));
      const nextH = Math.max(4, Math.round(resizing.startH + (e.clientY - resizing.startY) / 4));
      setForm(prev => ({ ...prev, width: nextW, height: nextH }));
    };
    const onUp = () => {
      setResizing(null);
      setMessage("Size changed locally. Select Save station to persist it.");
    };
    window.addEventListener("mousemove", onMove);
    window.addEventListener("mouseup", onUp);
    return () => { window.removeEventListener("mousemove", onMove); window.removeEventListener("mouseup", onUp); };
  }, [resizing]);
  async function refresh() {
    await Promise.all([cache.invalidateQueries({ queryKey: ["server-layouts"] }), cache.invalidateQueries({ queryKey: ["server-layout"] }), cache.invalidateQueries({ queryKey: ["server-layout-available"] })]);
  }
  async function run(action: () => Promise<void>, success: string) {
    setBusy(true); setMessage("");
    try { await action(); await refresh(); setMessage(success); }
    catch (error) {
      await refresh();
      setMessage(axios.isAxiosError(error) && error.response?.status === 409
        ? "The layout changed or the device is already assigned, or the station overlaps another station. Reloaded the server state; review it before retrying."
        : "The server could not save this change. Check permissions and connection, then retry.");
    } finally { setBusy(false); }
  }
  function edit(s: LayoutStation) {
    setStationId(s.id); setForm({ name: s.name, x: s.x, y: s.y, width: s.width, height: s.height }); setDeviceId("");
  }
  function save(event: FormEvent) {
    event.preventDefault();
    if (!detail.data) return;
    const value = { ...form, name: form.name.trim(), revision: detail.data.revision };
    if (!value.name || [value.x, value.y, value.width, value.height].some(n => !Number.isFinite(n)) || value.x < 0 || value.y < 0 || value.width <= 0 || value.height <= 0) { setMessage("Enter a station name and valid coordinates and dimensions."); return; }
    void run(async () => {
      if (stationId) await layoutsApi.updateStation(selectedId, stationId, value);
      else { const created = await layoutsApi.addStation(selectedId, value); setStationId(created.id); }
    }, "Station saved on the server.");
  }
  return <section className="panel stack">
    <div className="row spread"><h2>Server floor layout</h2><button className="secondary" onClick={close}>Done</button></div>
    <p>Drag a station to change its position, edit its dimensions below, then save. Each change is saved separately; device records are not deleted.</p>
    {message && <p role="status">{message}</p>}
    {list.isError && <p role="alert">Layouts could not be loaded. <button onClick={() => void list.refetch()}>Retry</button></p>}
    <label>Layout <select value={selectedId} onChange={e => { onSelect(e.target.value); setStationId(""); setForm(empty); }}>
      <option value="">Choose a layout</option>{list.data?.map(l => <option key={l.id} value={l.id}>{l.name}</option>)}
    </select></label>
    <form className="row" onSubmit={e => { e.preventDefault(); if (layoutName.trim()) void run(async () => { const layout = await layoutsApi.create(layoutName.trim()); onSelect(layout.id); setStationId(""); setForm(empty); }, "Layout created on the server."); }}>
      <label>New layout name <input required maxLength={100} value={layoutName} onChange={e => setLayoutName(e.target.value)} /></label><button disabled={busy}>Create layout</button>
    </form>
    {localStations.length > 0 && <div className="row">
      <button type="button" disabled={busy} onClick={() => void run(async () => {
        const created = await layoutsApi.create(`Imported Local Layout (${new Date().toISOString().slice(0, 10)})`);
        let rev = 1;
        let imported = 0;
        let skipped = 0;
        for (const st of localStations) {
          try {
            await layoutsApi.addStation(created.id, { ...st, revision: rev });
            rev += 1;
            imported += 1;
          } catch {
            skipped += 1;
          }
        }
        onSelect(created.id);
        setStationId("");
        setForm(empty);
        if (skipped > 0) throw new Error(`Imported ${imported} stations; skipped ${skipped} invalid or overlapping local stations.`);
      }, `Imported ${localStations.length} local stations into a new server layout without altering browser storage.`)}>Import local layout ({localStations.length} stations)</button>
    </div>}
    {selectedId && detail.isError && <p role="alert">This layout could not be loaded. <button onClick={() => void detail.refetch()}>Retry</button></p>}
    {detail.data && <>
      <p>Revision {detail.data.revision}. Select a station to edit it, or add a new station.</p>
      <div className="server-arena-viewport"><div className="server-arena-canvas" aria-label="Layout editing canvas" style={{ width: Math.max(400, ...detail.data.stations.map(s => (s.x + s.width) * 4)), height: Math.max(220, ...detail.data.stations.map(s => (s.y + s.height) * 4)) }} onDragOver={e => e.preventDefault()} onDrop={e => {
        e.preventDefault();
        const moved = detail.data!.stations.find(s => s.id === e.dataTransfer.getData("text/plain"));
        if (!moved) return;
        const rect = e.currentTarget.getBoundingClientRect();
        setStationId(moved.id);
        setForm({ name: moved.name, x: Math.max(0, Math.round((e.clientX - rect.left) / 4)), y: Math.max(0, Math.round((e.clientY - rect.top) / 4)), width: moved.width, height: moved.height });
        setMessage("Position changed locally. Select Save station to persist it.");
      }}>
        {detail.data.stations.map(s => {
          const p = stationId === s.id ? form : s;
          return <div key={s.id} className="server-layout-station-wrap" style={{ left: p.x * 4, top: p.y * 4, width: p.width * 4, height: p.height * 4 }}>
            <button type="button" draggable className="server-layout-station" onClick={() => edit(s)} onDragStart={e => e.dataTransfer.setData("text/plain", s.id)}>{s.name}</button>
            {stationId === s.id && <button type="button" aria-label={`Resize ${s.name}`} className="server-layout-resize-handle" onMouseDown={e => { e.stopPropagation(); setResizing({ startX: e.clientX, startY: e.clientY, startW: p.width, startH: p.height }); }} />}
          </div>;
        })}
      </div></div>
      <div className="row"><button type="button" onClick={() => { setStationId(""); setForm(empty); }}>New station</button>{detail.data.stations.map(s => <button type="button" key={s.id} aria-pressed={s.id === stationId} onClick={() => edit(s)}>{s.name}</button>)}</div>
      <form className="stack" onSubmit={save}>
        <label>Station name <input required maxLength={100} value={form.name} onChange={e => setForm({ ...form, name: e.target.value })} /></label>
        <div className="row">{(["x", "y", "width", "height"] as const).map(key => <label key={key}>{key.toUpperCase()} <input type="number" min={key === "width" || key === "height" ? 0.01 : 0} max={100000} step="any" required value={form[key]} onChange={e => setForm({ ...form, [key]: e.target.valueAsNumber })} /></label>)}</div>
        <button className="primary" disabled={busy}>{stationId ? "Save station" : "Create station"}</button>
      </form>
      {station && <div className="stack">
        <p>Assigned device: {station.deviceId ?? "None"}</p>
        {!station.deviceId && <button disabled={busy} onClick={() => void run(async () => { await layoutsApi.deleteStation(selectedId, station.id, detail.data!.revision); setStationId(""); setForm(empty); }, "Unassigned station removed.")}>Remove unassigned station</button>}
        {station.deviceId ? <button disabled={busy} onClick={() => void run(() => layoutsApi.unassign(selectedId, station.id, detail.data!.revision), "Device unassigned.")}>Unassign device</button> : <>
          {available.isError && <p role="alert">Available devices could not be loaded.</p>}
          <label>Available device <select value={deviceId} onChange={e => setDeviceId(e.target.value)}><option value="">Choose a device</option>{available.data?.map(d => <option key={d.id} value={d.id}>{d.displayName || d.deviceCode}</option>)}</select></label>
          <button disabled={busy || !deviceId} onClick={() => void run(() => layoutsApi.assign(selectedId, station.id, deviceId, detail.data!.revision), "Device assigned.")}>Assign device</button>
        </>}
      </div>}
    </>}
  </section>;
}
