import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import type { Device } from "../../../../../src/types";
import { gamesApi, type GameDto } from "../../../services/modulesApi";
import { readApiError } from "../../../../../src/services/api-error";

export function Games() {
  const cache = useQueryClient();
  const [search, setSearch] = useState("");
  const [categoryFilter, setCategoryFilter] = useState("");
  const games = useQuery({
    queryKey: ["games", search, categoryFilter],
    queryFn: () => gamesApi.list({ search: search || undefined, category: categoryFilter || undefined }),
  });
  const devices = useQuery({
    queryKey: ["devices-list"],
    queryFn: () => apiClient.get<Device[]>("/devices").then(r => r.data.filter(d => d.registrationStatus === "APPROVED")),
  });

  const [editingId, setEditingId] = useState("");
  const [title, setTitle] = useState("");
  const [category, setCategory] = useState("FPS");
  const [publisher, setPublisher] = useState("");
  const [isAvailable, setIsAvailable] = useState(true);
  const [selectedDevices, setSelectedDevices] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  function startEdit(g: GameDto) {
    setEditingId(g.id);
    setTitle(g.title);
    setCategory(g.category);
    setPublisher(g.publisher ?? "");
    setIsAvailable(g.isAvailable);
    setSelectedDevices(g.supportedDevices.map(d => d.deviceId));
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      const payload = { title, category, publisher: publisher || undefined, isAvailable, deviceIds: selectedDevices };
      if (editingId) await gamesApi.update(editingId, payload);
      else await gamesApi.create(payload);
      setEditingId(""); setTitle(""); setPublisher(""); setSelectedDevices([]);
      await cache.invalidateQueries({ queryKey: ["games"] });
      setMessage(editingId ? "Game updated." : "Game added to library.");
    } catch (err) { setMessage(readApiError(err).message || "Could not save game."); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Games library" description="Server-backed game catalog and supported gaming PC mapping." />
      {message && <p role="status">{message}</p>}
      {games.isError && <p role="alert">Could not load games library from the server.</p>}

      <div className="panel row">
        <input placeholder="Search title or publisher..." value={search} onChange={e => setSearch(e.target.value)} />
        <input placeholder="Filter category..." value={categoryFilter} onChange={e => setCategoryFilter(e.target.value)} />
      </div>

      <form className="panel stack" onSubmit={save}>
        <div className="row">
          <input required placeholder="Game title" value={title} onChange={e => setTitle(e.target.value)} />
          <input required placeholder="Category (e.g. FPS, MOBA)" value={category} onChange={e => setCategory(e.target.value)} />
          <input placeholder="Publisher (optional)" value={publisher} onChange={e => setPublisher(e.target.value)} />
          <label className="row"><input type="checkbox" checked={isAvailable} onChange={e => setIsAvailable(e.target.checked)} /> Available</label>
        </div>
        <div className="row">
          <span>Supported PCs:</span>
          {(devices.data ?? []).map(d => (
            <label key={d.id} className="row">
              <input
                type="checkbox"
                checked={selectedDevices.includes(d.id)}
                onChange={e => setSelectedDevices(prev => e.target.checked ? [...prev, d.id] : prev.filter(x => x !== d.id))}
              />
              {d.displayName || d.deviceCode}
            </label>
          ))}
        </div>
        <div className="row">
          <button className="primary" disabled={busy}>{editingId ? "Save game" : "Add game"}</button>
          {editingId && <button type="button" className="secondary" onClick={() => { setEditingId(""); setTitle(""); setPublisher(""); setSelectedDevices([]); }}>Cancel edit</button>}
        </div>
      </form>

      <DataTable
        rows={games.data ?? []}
        columns={[
          { label: "Title", value: r => r.title },
          { label: "Category", value: r => r.category },
          { label: "Publisher", value: r => r.publisher ?? "-" },
          { label: "Supported PCs", value: r => r.supportedDevices.map(d => d.device?.displayName || d.device?.deviceCode || d.deviceId).join(", ") || "None" },
          { label: "Status", value: r => r.isAvailable ? "Available" : "Unavailable" },
        ]}
        actions={r => <button className="secondary" onClick={() => startEdit(r)}>Edit</button>}
      />
    </div>
  );
}
