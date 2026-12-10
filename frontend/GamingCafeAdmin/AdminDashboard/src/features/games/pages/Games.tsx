import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { apiClient } from "../../../../../src/services/api";
import type { Device } from "../../../../../src/types";
import { gamesApi, type GameDto, type GameDeviceLaunchInput } from "../../../services/modulesApi";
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
  const [artworkDataUri, setArtworkDataUri] = useState("");
  const [isAvailable, setIsAvailable] = useState(true);
  const [selectedDevices, setSelectedDevices] = useState<string[]>([]);
  const [deviceLaunches, setDeviceLaunches] = useState<Record<string, GameDeviceLaunchInput>>({});
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");
  // The update endpoint replaces all assignments and silently drops PCs that
  // are no longer approved. Do not turn an unrelated edit into data loss.
  const missingAssignments = !!editingId && devices.isSuccess && selectedDevices.some(id => !devices.data.some(d => d.id === id));

  function resetForm() {
    setEditingId(""); setTitle(""); setCategory("FPS"); setPublisher("");
    setArtworkDataUri(""); setIsAvailable(true); setSelectedDevices([]); setDeviceLaunches({});
  }

  function startEdit(g: GameDto) {
    setEditingId(g.id);
    setTitle(g.title);
    setCategory(g.category);
    setPublisher(g.publisher ?? "");
    setArtworkDataUri(g.artworkDataUri ?? "");
    setIsAvailable(g.isAvailable);
    setSelectedDevices(g.supportedDevices.map(d => d.deviceId));
    setDeviceLaunches(Object.fromEntries(g.supportedDevices.map(d => [d.deviceId, {
      deviceId: d.deviceId, executablePath: d.executablePath ?? "", workingDirectory: d.workingDirectory ?? "",
      launchArguments: (() => { try { return d.launchArgumentsJson ? JSON.parse(d.launchArgumentsJson) : []; } catch { return []; } })(),
    }])));
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      const payload = {
        title, category, publisher: publisher || undefined, artworkDataUri: artworkDataUri || undefined, isAvailable, deviceIds: selectedDevices,
        deviceLaunches: selectedDevices.map(id => deviceLaunches[id] ?? { deviceId: id }),
      };
      if (editingId) await gamesApi.update(editingId, payload);
      else await gamesApi.create(payload);
      resetForm();
      await cache.invalidateQueries({ queryKey: ["games"] });
      setMessage(editingId ? "Game updated." : "Game added to library.");
    } catch (err) { setMessage(readApiError(err).message || "Could not save game."); }
    finally { setBusy(false); }
  }

  function selectArtwork(file?: File) {
    if (!file) return;
    if (!['image/png', 'image/jpeg', 'image/webp'].includes(file.type) || file.size > 1_000_000) {
      setMessage("Artwork must be a PNG, JPEG, or WebP image smaller than 1 MB.");
      return;
    }
    const reader = new FileReader();
    reader.onload = () => setArtworkDataUri(typeof reader.result === "string" ? reader.result : "");
    reader.onerror = () => setMessage("Artwork file could not be read.");
    reader.readAsDataURL(file);
  }

  async function setStationMaintenance(device: Device, isMaintenance: boolean) {
    setBusy(true); setMessage("");
    try {
      await apiClient.patch(`/devices/${device.id}/maintenance`, {
        isMaintenance,
        reason: isMaintenance ? `Game installation/configuration: ${title || "new game"}` : undefined,
        durationMinutes: isMaintenance ? 120 : undefined,
      });
      await cache.invalidateQueries({ queryKey: ["devices-list"] });
      setMessage(isMaintenance ? `${device.displayName || device.deviceCode} is in maintenance mode for authorized game installation.` : `${device.displayName || device.deviceCode} is available for sessions again.`);
    } catch (err) { setMessage(readApiError(err).message || "Could not change station maintenance mode."); }
    finally { setBusy(false); }
  }

  return (
    <div className="stack">
      <PageHeading title="Games library" description="Server-backed game catalog and supported gaming PC mapping." />
      {message && <p role="status">{message}</p>}
      {games.isError && <p role="alert">Could not load games library from the server.</p>}
      {devices.isError && <div role="alert">Could not load supported PCs from the server. Retry before changing game assignments. {" "}
        <button type="button" disabled={devices.isFetching} onClick={() => void devices.refetch()}>Retry supported PCs</button>
      </div>}
      {missingAssignments && <p role="alert">This game has assignments to PCs that are not currently available in the approved PC list. Resolve those assignments before saving.</p>}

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
          <label className="stack">Custom artwork (PNG, JPEG or WebP, max 1 MB)
            <input aria-label="Custom artwork" type="file" accept="image/png,image/jpeg,image/webp" onChange={e => selectArtwork(e.target.files?.[0])} />
          </label>
          {artworkDataUri && <img src={artworkDataUri} alt="Game artwork preview" width={76} height={76} style={{ objectFit: "cover", borderRadius: 8 }} />}
          {artworkDataUri && <button type="button" className="secondary" onClick={() => setArtworkDataUri("")}>Remove artwork</button>}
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
        {selectedDevices.map(id => {
          const device = devices.data?.find(d => d.id === id);
          const launch = deviceLaunches[id] ?? { deviceId: id, executablePath: "", workingDirectory: "", launchArguments: [] };
          return <div className="row" key={`${id}-launch`}>
            <span>{device?.displayName || device?.deviceCode || id}</span>
            <input aria-label={`Executable path for ${device?.displayName || device?.deviceCode || id}`} placeholder="C:\\Games\\Game\\game.exe"
              value={launch.executablePath ?? ""} onChange={e => setDeviceLaunches(prev => ({ ...prev, [id]: { ...launch, executablePath: e.target.value } }))} />
            <input aria-label={`Working directory for ${device?.displayName || device?.deviceCode || id}`} placeholder="Optional working directory"
              value={launch.workingDirectory ?? ""} onChange={e => setDeviceLaunches(prev => ({ ...prev, [id]: { ...launch, workingDirectory: e.target.value } }))} />
            <input aria-label={`Arguments for ${device?.displayName || device?.deviceCode || id}`} placeholder="One argument per comma"
              value={(launch.launchArguments ?? []).join(", ")} onChange={e => setDeviceLaunches(prev => ({ ...prev, [id]: { ...launch, launchArguments: e.target.value.split(",").map(v => v.trim()).filter(Boolean) } }))} />
            {device && <button type="button" className="secondary" disabled={busy} onClick={() => void setStationMaintenance(device, !device.isMaintenance)}>
              {device.isMaintenance ? "Finish installation" : "Prepare for installation"}
            </button>}
          </div>;
        })}
        {selectedDevices.length > 0 && <p>Prepare a station only when it has no active or paused paid session. Install with an authorized Windows administrator, configure its local executable path above, save the game, then finish installation to return the station to service.</p>}
        <div className="row">
          <button className="primary" disabled={busy || devices.isError || devices.isLoading || missingAssignments}>{editingId ? "Save game" : "Add game"}</button>
          {editingId && <button type="button" className="secondary" onClick={resetForm}>Cancel edit</button>}
        </div>
      </form>

      <DataTable
        rows={games.data ?? []}
        columns={[
          { label: "Title", value: r => r.title, render: r => r.artworkDataUri ? <span className="row"><img src={r.artworkDataUri} alt="" width={28} height={28} style={{ objectFit: "cover", borderRadius: 4 }} />{r.title}</span> : r.title },
          { label: "Category", value: r => r.category },
          { label: "Publisher", value: r => r.publisher ?? "-" },
          { label: "Supported PCs", value: r => r.supportedDevices.map(d => d.device?.displayName || d.device?.deviceCode || d.deviceId).join(", ") || "None" },
          { label: "Launch setup", value: r => `${r.supportedDevices.filter(d => d.executablePath).length}/${r.supportedDevices.length} PCs configured` },
          { label: "Status", value: r => r.isAvailable ? "Available" : "Unavailable" },
        ]}
        actions={r => <button className="secondary" onClick={() => startEdit(r)}>Edit</button>}
      />
    </div>
  );
}
