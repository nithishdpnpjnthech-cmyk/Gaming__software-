import { Square } from "lucide-react";
import { type MouseEvent } from "react";
import {
  DataTable,
  EmptyState,
  SessionTimer,
  StatusBadge,
} from "../../../../../shared-ui/src/ui";
import { connectivity, initials, sessionState, stationLabel, type ArenaStation } from "./arena";
import { StationIcon } from "./ArenaPlan";
export function ArenaViews({
  view,
  items,
  selected,
  onPick,
  onOpen,
  onStop,
}: {
  view: "Cards" | "List";
  items: ArenaStation[];
  selected: string[];
  onPick: (id: string, event: MouseEvent) => void;
  onOpen: (id: string) => void;
  onStop: (id: string) => void;
}) {
  if (!items.length)
    return (
      <section className="panel">
        <EmptyState
          title="No stations match these filters"
          detail="Clear a filter to see more of the arena."
        />
      </section>
    );
  if (view === "List")
    return (
      <DataTable
        rows={items}
        columns={[
          { label: "Station", value: stationLabel },
          {
            label: "Status",
            value: (s) => s.status,
            render: (s) => <StatusBadge status={s.status} />,
          },
          { label: "Connection", value: connectivity },
          { label: "Session", value: sessionState },
          {
            label: "Member",
            value: (s) => s.member?.name ?? s.session?.member ?? "—",
          },
          {
            label: "Time left",
            value: (s) => s.remaining,
            render: (s) =>
              s.session ? Math.ceil(s.remaining / 60000) + "m" : "—",
          },
        ]}
        actions={(s) => (
          <div className="row">
            <button
              className="secondary"
              data-station-opener={s.id}
              aria-label={"Details for " + stationLabel(s)}
              aria-pressed={selected.includes(s.id)}
              onClick={(e) => onPick(s.id, e)}
            >
              Details
            </button>
            {s.session && s.status === "In Use" && (
              <button
                className="primary"
                aria-label={"End session at " + stationLabel(s)}
                onClick={() => {
                  if (s.session) onStop(s.session.id);
                }}
              >
                End session
              </button>
            )}
          </div>
        )}
      />
    );
  return (
    <div className="arena-card-grid">
      {items.map((item) => (
        <article
          className="panel stack arena-player-card"
          data-picked={selected.includes(item.id)}
          key={item.id}
        >
          <div className="row spread">
            <span className="arena-hero-icon">
              <StationIcon station={item} />
            </span>
            <StatusBadge status={item.status} />
          </div>
          <h2>{stationLabel(item)}</h2>
          <dl className="arena-facts arena-states">
            <div><dt>Connection</dt><dd data-connection={connectivity(item)}>{connectivity(item)}</dd></div>
            <div><dt>Session</dt><dd>{sessionState(item)}</dd></div>
          </dl>
          {item.session && item.status === "In Use" && (
            <>
              <div className="row">
                <span className="avatar">
                  {initials(item.member?.name ?? item.session.member)}
                </span>
                {item.member?.name ?? item.session.member}
              </div>
              <SessionTimer
                ends={item.session.ends}
                paused={
                  item.session.state === "Paused"
                    ? item.session.remaining
                    : undefined
                }
              />
            </>
          )}
          <div className="row">
            <button
              className="secondary"
              data-station-opener={item.id}
              aria-label={"Details for " + stationLabel(item)}
              aria-pressed={selected.includes(item.id)}
              onClick={(e) => onPick(item.id, e)}
            >
              Details
            </button>
            {item.session && item.status === "In Use" && (
              <button
                className="icon arena-card-stop"
                title="Stop session"
                aria-label={"Stop session at " + stationLabel(item)}
                onClick={() => {
                  if (item.session) onStop(item.session.id);
                }}
              >
                <Square size={15} fill="currentColor" />
              </button>
            )}
            {["Available", "In Use"].includes(item.status) && (
              <button className="primary" aria-label={(item.status === "Available" ? "Set up session at " : "Manage session at ") + stationLabel(item)} onClick={() => onOpen(item.id)}>
                {item.status === "Available"
                  ? "Set up session"
                  : "Manage session"}
              </button>
            )}
          </div>
        </article>
      ))}
    </div>
  );
}
