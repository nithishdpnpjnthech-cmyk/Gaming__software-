import { Link } from "react-router-dom";
import { useState } from "react";
import {
  ChartCard,
  EmptyState,
  FormField,
  PageHeading,
  Tabs,
  StatusBadge,
  localDate,
  money,
} from "../../../../../shared-ui/src/ui";
import { RecordForm } from "../../../components/ui/RecordForm";
import { useCafeUpdate } from "../../../services/cafe";
import type { Cafe } from "../../../types";
export function Tournaments({ data }: { data: Cafe }) {
  const [id, setId] = useState("");
  const [action, setAction] = useState("");
  const { save, busy } = useCafeUpdate();
  const event =
    data.tournaments.find((t) => t.id === id) ?? data.tournaments[0];
  const rankings = (event?.results ?? []).slice().reverse();
  return (
    <div className="stack">
      <PageHeading
        title="Tournaments"
        description="Manage event registration, results and prizes."
        actions={
          <div className="row">
            <Link
              className="secondary"
              to="/display"
              target="_blank"
              rel="noopener"
            >
              Open TV display
            </Link>
            <button className="primary" onClick={() => setAction("create")}>
              Create event
            </button>
          </div>
        }
      />
      <div className="grid">
        {data.tournaments.map((t) => (
          <button
            className="panel station"
            key={t.id}
            aria-pressed={event?.id === t.id}
            onClick={() => setId(t.id)}
          >
            <strong>{t.name}</strong>
            <small>
              {t.game} · {t.date}
            </small>
            <span className="accent">{money(t.prize)} prize pool</span>
          </button>
        ))}
      </div>
      {event && (
        <Tabs
          key={event.id}
          items={[
            {
              label: "Registration",
              content: (
                <ChartCard
                  title={event.name}
                  actions={
                    <button
                      className="primary"
                      onClick={() => setAction("register")}
                    >
                      Register player
                    </button>
                  }
                >
                  {event.players.length ? (
                    <ul className="activity">
                      {event.players.map((name) => (
                        <li key={name}>{name}</li>
                      ))}
                    </ul>
                  ) : (
                    <EmptyState title="No players registered" />
                  )}
                </ChartCard>
              ),
            },
            {
              label: "Bracket",
              content: (
                <ChartCard title="Opening round">
                  {event.players.length ? (
                    <div className="grid">
                      {Array.from(
                        { length: Math.ceil(event.players.length / 2) },
                        (_, i) => (
                          <div className="panel stack" key={i}>
                            <StatusBadge status={"Match " + (i + 1)} />
                            <strong>{event.players[i * 2]}</strong>
                            <span>{event.players[i * 2 + 1] ?? "Bye"}</span>
                          </div>
                        ),
                      )}
                    </div>
                  ) : (
                    <EmptyState title="Register players to seed the bracket" />
                  )}
                </ChartCard>
              ),
            },
            {
              label: "Leaderboard",
              content: (
                <ChartCard
                  title="Recorded winners"
                  actions={
                    <button
                      className="secondary"
                      disabled={!event.players.length}
                      onClick={() => setAction("result")}
                    >
                      Record winner
                    </button>
                  }
                >
                  {rankings.length ? (
                    <ol className="activity">
                      {rankings.map((name, index) => (
                        <li key={name}>
                          <strong className="accent">{index + 1}</strong> {name}
                        </li>
                      ))}
                    </ol>
                  ) : (
                    <EmptyState title="No results yet" />
                  )}
                </ChartCard>
              ),
            },
          ]}
        />
      )}{" "}
      {action === "create" && (
        <RecordForm
          title="Create tournament"
          close={() => setAction("")}
          busy={busy}
          submit={(v) => {
            const next = crypto.randomUUID();
            save(
              (d) => {
                const name = String(v.name).trim();
                if (!name) throw new Error("Enter an event name.");
                d.tournaments.unshift({
                  id: next,
                  name,
                  game: String(v.game),
                  date: String(v.date),
                  prize: Number(v.prize),
                  players: [],
                  results: [],
                });
              },
              "Tournament created",
              () => {
                setId(next);
                setAction("");
              },
            );
          }}
        >
          <FormField label="Name">
            <input name="name" required />
          </FormField>
          <FormField label="Game">
            <select name="game">
              {data.games.map((g) => (
                <option key={g.id}>{g.name}</option>
              ))}
            </select>
          </FormField>
          <FormField label="Date">
            <input name="date" type="date" min={localDate()} required />
          </FormField>
          <FormField label="Prize pool (₹)">
            <input name="prize" type="number" min="0" required />
          </FormField>
        </RecordForm>
      )}
      {event && action === "register" && (
        <RecordForm
          title="Register player"
          close={() => setAction("")}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const current = d.tournaments.find((t) => t.id === event.id);
                const name = String(v.player).trim();
                if (
                  !name ||
                  !current ||
                  current.players.some(
                    (p) => p.toLowerCase() === name.toLowerCase(),
                  )
                )
                  throw new Error("Enter a new player name.");
                current.players.push(name);
              },
              "Player registered",
              () => setAction(""),
            )
          }
        >
          <FormField label="Player name">
            <input name="player" required />
          </FormField>
        </RecordForm>
      )}
      {event && action === "result" && (
        <RecordForm
          title="Record winner"
          close={() => setAction("")}
          busy={busy}
          submit={(v) =>
            save(
              (d) => {
                const current = d.tournaments.find((t) => t.id === event.id);
                if (current)
                  current.results = [
                    ...(current.results ?? []).filter((p) => p !== v.player),
                    String(v.player),
                  ];
              },
              "Winner recorded",
              () => setAction(""),
            )
          }
        >
          <FormField label="Player">
            <select name="player">
              {event.players.map((p) => (
                <option key={p}>{p}</option>
              ))}
            </select>
          </FormField>
        </RecordForm>
      )}
    </div>
  );
}
