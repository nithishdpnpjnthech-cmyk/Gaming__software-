# GCMS remote command latency report

## Update of 15 December 2026 (maintenance, update and queue work)

Measured on the development PC against an isolated server and a fresh test database, with a **simulated gaming PC** over the local loopback. **These are not measurements from PC-04 or from two physical PCs.** Network time and the time Windows takes to act come on top. The live database and the live server were not touched.

Server leg, 100 repeats (30 for maintenance), milliseconds:

| Command | Stage | p50 | p95 | p99 | Lost |
|---|---|---|---|---|---|
| Refresh status | Admin request answered | 59 | 80 | 95 | 0 |
| Refresh status | Delivered to agent | 55 | 74 | 89 | 0 |
| Refresh status | Outcome on admin screen | 137 | 170 | 211 | 0 |
| Lock | Outcome on admin screen | 102 | 134 | 171 | 0 |
| Player message | Admin request answered | 40 | 55 | 68 | 0 |
| Player message | Delivered to agent | 33 | 54 | 85 | 0 |
| Player message | Outcome on admin screen | 94 | 136 | 162 | 0 |
| Enter maintenance | Outcome on admin screen | 60 | 102 | 133 | 0 |
| Exit maintenance | Outcome on admin screen | 57 | 67 | 69 | 0 |
| Queued command | Delivered after reconnect (10 repeats) | 21 | 36 | 36 | 0 |
| Extension request | Shown to admin (30 repeats) | 28 | 56 | 182 | 0 |

Compared with the earlier run in this report the server leg is the same within normal variation (Lock outcome p95 90 ms before, 134 ms now; this run had the machine busy with a parallel build and test run). Every number is far inside the targets.

| Target | Target | Measured on the server leg |
|---|---|---|
| Lightweight command finished and shown | 2 s at p95 | 170 ms or less, plus the Agent's own time (under 50 ms) |
| Player message visible | 2 s | p99 162 ms |
| Maintenance transition | 3 s | Enter p99 133 ms, Exit p99 69 ms, **plus the Lock Screen change on the PC, which was not measured on hardware** |
| Admin screen refresh after the outcome | 1 s | Included in the outcome times above |

New behaviour measured in the same run:

- A second Enter maintenance for a PC already in maintenance was refused with HTTP 409 in **30 of 30** attempts.
- Update client without a stored release is refused at dispatch with a plain message (HTTP 400).
- All the other commands (Get status, Lock, Unlock, Player message, Launch game, Close app, Refresh configuration, Enter/Exit maintenance, Sleep, Hibernate, Shutdown, Restart) reached SUCCEEDED on the simulated PC. Wake was only DISPATCHED, as before (a Wake-on-LAN packet has no reply).
- No command was lost, and no receipt was refused.

Polling was not made more aggressive. The dashboard still refreshes on the server's push events plus its existing slow poll.

**Not measured:** end-to-end time on a real PC (Lock Screen change, Windows power action, update download over the LAN). *Awaiting physical confirmation on PC-04.*

---

## Earlier report (14 to 15 December 2026)

Measured 15 December 2026 on the development PC. **These are not measurements from two physical PCs.** The gaming PC was simulated, everything ran over the local loopback, and no Windows action was carried out. Network time and the time Windows takes to act come on top.

## Summary

- The server leg was already fast. The delay people saw on a used PC came from the **Agent**: its command history grew without limit and was rewritten on every command.
- Seven commands did not work at all, so they had no latency to measure (see below).
- All LAN targets are met on the server leg and on the local Agent to Lock Screen leg.

## The real delay: Agent command history

Time the Agent needed per command, by number of commands it had handled before.

| Commands in history | Before p50 | Before p95 | After p50 | After p95 |
|---|---|---|---|---|
| 0 | 27 ms | - | 27 to 36 ms | 38 to 48 ms |
| 1,000 | 255 ms | 358 ms | 27 to 36 ms | 38 to 48 ms |
| 5,000 | 1.2 s | 1.7 s | 27 to 36 ms | 38 to 48 ms |
| 20,000 | 3.4 s | 5.6 s | 27 to 36 ms | 38 to 48 ms |

"After" uses history that is a week old, which the Agent now clears. Finished commands are kept for 24 hours after they expire, so a PC that handles very many commands in one day keeps that day's history. The first command after an upgrade reads the old large file once (455 ms seen with 15 MB).

## Server leg, before and after

100 repeats of each command against a real server and PostgreSQL, in milliseconds. "Before" is the code as it was before this work. Both ran with the new database update, because without it the old code cannot store Player message at all.

| Command | Stage | Before p50 / p95 / p99 | After p50 / p95 / p99 |
|---|---|---|---|
| Refresh status | Admin request answered | 29 / 47 / 64 | 42 / 51 / 63 |
| Refresh status | Delivered to agent | 27 / 45 / 61 | 40 / 50 / 62 |
| Refresh status | Outcome on admin screen | 81 / 123 / 176 | 92 / 107 / 115 |
| Lock | Admin request answered | 23 / 28 / 31 | 29 / 43 / 46 |
| Lock | Delivered to agent | 22 / 26 / 29 | 28 / 41 / 44 |
| Lock | Outcome on admin screen | 64 / 76 / 95 | 68 / 90 / 95 |
| Player message | Admin request answered | 21 / 25 / 27 | 27 / 37 / 42 |
| Player message | Delivered to agent | 20 / 23 / 25 | 25 / 34 / 40 |
| Player message | Outcome on admin screen | 49 / 58 / 74 | 66 / 83 / 94 |
| Queued command | Delivered after reconnect (10 repeats) | 22 / 25 / 25 | 24 / 34 / 34 |
| Extension request | Shown to admin (30 repeats) | 27 / 42 / 159 | 35 / 50 / 194 |

**The new server is not faster; it is usually a few milliseconds slower.** It now checks for a conflicting command before sending one, and records the Agent's "received" notice for Player message. Differences of this size also vary between runs.

No command was lost in either run. Before the fix, the server refused the "received" notice for all 100 Player messages; after, for none.

## Agent to Lock Screen (same PC)

200 repeats, no failures: Lock p50 0.3 / p95 0.6 / p99 0.8 ms; Player message p50 0.3 / p95 0.5 / p99 0.7 ms.

## Against the targets

| Target on the LAN | Target | Measured, server and local legs |
|---|---|---|
| Admin request answered | 500 ms | p99 63 ms or less |
| Command delivered | 1 s | p99 62 ms or less |
| Lightweight command finished and shown | 2 s | p99 115 ms or less, plus the Agent's own time (under 50 ms) |
| Player message visible | 2 s | p99 about 100 ms |
| Extension request shown to admin | 2 s | p99 about 200 ms |
| Admin screen updated after the outcome is saved | 1 s | Included in the outcome times above |

To be confirmed on two PCs with `GCMS_TWO_PC_PHYSICAL_TEST_CHECKLIST.md`.

## Commands that did not work before

On the released database, Player message, Launch game, Enter maintenance, Exit maintenance, Refresh configuration, Close approved app and Update client failed at once with a server error. After the fix, each was sent, received and completed against PostgreSQL. Wake shows "dispatched" because no PC answers a wake packet.

## Still limiting

- A PC runs commands one after another. A long command (Update client, or Launch game up to 10 seconds) delays the next.
- A lost push to the dashboard is covered by polling: pending extension requests are re-read every 5 seconds.
