import type { MouseEvent } from "react";
import { ArenaTile } from "./ArenaPlan";
import type { ArenaStation } from "./arena";
import type { LayoutDetails } from "../../../services/layouts";

const SCALE = 4;
export function ServerArenaPlan({ layout, stations, selected, onPick, onStop }: {
  layout: LayoutDetails; stations: ArenaStation[]; selected: string[];
  onPick: (id: string, event: MouseEvent) => void; onStop: (id: string) => void;
}) {
  const mapped = new Map(stations.map(station => [station.id, station]));
  const placed = layout.stations.filter(s => s.deviceId && mapped.has(s.deviceId));
  const ids = new Set(placed.map(s => s.deviceId));
  const unassigned = stations.filter(s => !ids.has(s.id));
  const width = Math.max(400, ...placed.map(s => (s.x + s.width) * SCALE));
  const height = Math.max(220, ...placed.map(s => (s.y + s.height) * SCALE));
  return <section className="panel stack" aria-label="Arena floor plan">
    <h2>{layout.name}</h2>
    <div className="server-arena-viewport">
      <div className="server-arena-canvas" style={{ width, height }}>
        {placed.map(s => {
          const item = mapped.get(s.deviceId!)!;
          return <div key={s.id} className="server-arena-position" style={{ left: s.x * SCALE, top: s.y * SCALE, width: s.width * SCALE, height: s.height * SCALE }}>
            <ArenaTile item={item} selected={selected.includes(item.id)} onPick={e => onPick(item.id, e)} onStop={onStop} showRate={false} />
          </div>;
        })}
      </div>
    </div>
    {!!unassigned.length && <><h3>Unassigned PCs</h3><div className="row">{unassigned.map(item => <ArenaTile key={item.id} item={item} selected={selected.includes(item.id)} onPick={e => onPick(item.id, e)} onStop={onStop} showRate={false} />)}</div></>}
  </section>;
}
