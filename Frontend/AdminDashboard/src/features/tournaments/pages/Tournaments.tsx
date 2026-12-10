import { useState, type FormEvent } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { DataTable, PageHeading } from "../../../../../shared-ui/src/ui";
import { gamesApi, tournamentsApi, type TournamentDto } from "../../../services/modulesApi";
import { toLocalDateTimeInput } from "../../../services/localDateTime";
import { readApiError } from "../../../../../src/services/api-error";

export function Tournaments() {
  const cache = useQueryClient();
  const tournaments = useQuery({ queryKey: ["tournaments"], queryFn: tournamentsApi.list });
  const games = useQuery({ queryKey: ["games-all"], queryFn: () => gamesApi.list() });

  const [name, setName] = useState("");
  const [gameId, setGameId] = useState("");
  const [scheduledAt, setScheduledAt] = useState(() => toLocalDateTimeInput(new Date(Date.now() + 86400000)));
  const [maxParticipants, setMaxParticipants] = useState("16");
  const [selectedId, setSelectedId] = useState("");
  const [participantName, setParticipantName] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState("");

  async function refresh() {
    await cache.invalidateQueries({ queryKey: ["tournaments"] });
  }

  async function create(e: FormEvent) {
    e.preventDefault();
    setBusy(true); setMessage("");
    try {
      const created = await tournamentsApi.create({
        name, gameId, scheduledAtUtc: new Date(scheduledAt).toISOString(), maxParticipants: Number(maxParticipants),
      });
      setName(""); setSelectedId(created.id);
      await refresh();
      setMessage("Tournament created.");
    } catch (err) { setMessage(readApiError(err).message || "Could not create tournament."); }
    finally { setBusy(false); }
  }

  async function addParticipant(e: FormEvent) {
    e.preventDefault();
    if (!selectedId || !participantName.trim()) return;
    setBusy(true); setMessage("");
    try {
      await tournamentsApi.registerParticipant(selectedId, participantName.trim());
      setParticipantName("");
      await refresh();
      setMessage("Participant registered.");
    } catch (err) { setMessage(readApiError(err).message || "Could not register participant."); }
    finally { setBusy(false); }
  }

  async function recordWinner(t: TournamentDto) {
    const winnerId = window.prompt(
      `Enter winner participant ID (or leave blank for notes-only):\n${t.participants.map(p => `${p.participantName}: ${p.id}`).join("\n")}`
    );
    const notes = window.prompt("Result summary / notes:");
    if (winnerId === null && notes === null) return;
    setBusy(true); setMessage("");
    try {
      await tournamentsApi.recordResult(t.id, winnerId?.trim() || undefined, notes?.trim() || undefined);
      await refresh();
      setMessage("Tournament result recorded.");
    } catch (err) { setMessage(readApiError(err).message || "Could not record tournament result."); }
    finally { setBusy(false); }
  }

  const active = (tournaments.data ?? []).find(t => t.id === selectedId);

  return (
    <div className="stack">
      <PageHeading title="Tournaments" description="Schedule tournaments, manage registered participants, and record official results." />
      {message && <p role="status">{message}</p>}
      {tournaments.isError && <p role="alert">Could not load tournaments from the server.</p>}

      <form className="panel row" onSubmit={create}>
        <input required placeholder="Tournament name" value={name} onChange={e => setName(e.target.value)} />
        <select required aria-label="Tournament game" value={gameId} onChange={e => setGameId(e.target.value)}>
          <option value="">Select game</option>
          {(games.data ?? []).map(g => <option key={g.id} value={g.id}>{g.title}</option>)}
        </select>
        <input type="datetime-local" required value={scheduledAt} onChange={e => setScheduledAt(e.target.value)} />
        <input type="number" min="2" required value={maxParticipants} onChange={e => setMaxParticipants(e.target.value)} />
        <button className="primary" disabled={busy || !gameId}>Create tournament</button>
      </form>

      <DataTable
        rows={tournaments.data ?? []}
        columns={[
          { label: "Tournament", value: r => r.name },
          { label: "Game", value: r => r.game?.title ?? "-" },
          { label: "Scheduled", value: r => new Date(r.scheduledAtUtc).toLocaleString() },
          { label: "Participants", value: r => `${r.participants.length} / ${r.maxParticipants}` },
          { label: "Status", value: r => r.status },
        ]}
        actions={r => (
          <span className="row">
            <button className="secondary" onClick={() => setSelectedId(r.id)}>Manage</button>
            {r.status !== "COMPLETED" && <button className="primary" disabled={busy} onClick={() => void recordWinner(r)}>Record result</button>}
          </span>
        )}
      />

      {active && (
        <section className="panel stack">
          <h3>{active.name} — Participants ({active.participants.length}/{active.maxParticipants})</h3>
          <form className="row" onSubmit={addParticipant}>
            <input required placeholder="Participant name" value={participantName} onChange={e => setParticipantName(e.target.value)} />
            <button className="primary" disabled={busy}>Register participant</button>
          </form>
          <ul>
            {active.participants.map(p => (
              <li key={p.id} className="row">
                <span>{p.participantName} {active.winnerParticipantId === p.id ? "(Winner)" : ""}</span>
                <button className="secondary" disabled={busy} onClick={() => void tournamentsApi.removeParticipant(active.id, p.id).then(refresh)}>Remove</button>
              </li>
            ))}
          </ul>
          {active.resultNotes && <p>Result notes: {active.resultNotes}</p>}
        </section>
      )}
    </div>
  );
}
